import ipaddress
import logging
import re
from secrets import compare_digest
from typing import Annotated
from uuid import UUID

from fastapi import APIRouter, FastAPI, Header, Request, Response
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse, StreamingResponse
from langchain_core.messages import AIMessage, HumanMessage
from psycopg import Error as DatabaseError
from pydantic import BaseModel, Field

from rag_agent.api.contracts import (
    ChunkHit,
    Citation,
    Code,
    Message,
    Role,
    Route,
    RunRequest,
    RunResult,
    Thread,
)
from rag_agent.api.feedback import Feedback, FeedbackRequest
from rag_agent.api.runs import Run, RunFailure, execute, graph_config
from rag_agent.api.threads import ThreadStore
from rag_agent.caller_context import HEADER, caller_context, valid_context
from rag_agent.model_usage import ObservedModelUsage, model_usage
from rag_agent.nodes.pack import pack_chunks
from rag_agent.settings import Settings

router = APIRouter(prefix="/v1")
_LOG = logging.getLogger("rag_agent.quotas")


def _loopback(host: str | None) -> bool:
    try:
        return host is not None and ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def _owner(request: Request) -> str:
    settings: Settings = request.app.state.settings
    peer = request.client.host if request.client else None
    if settings.ragnav_mode == "azure":
        raise RunFailure(
            503, Code.upstream_unavailable, "The Azure identity adapter is unavailable."
        )
    if not _loopback(peer):
        raise RunFailure(403, Code.input_blocked, "Only local callers are allowed.")
    auth = request.headers.get("authorization", "")
    bff_token = settings.agent_bff_token
    if bff_token is not None and compare_digest(
        auth.encode(), f"Bearer {bff_token.get_secret_value()}".encode()
    ):
        owner = request.headers.get("x-bff-owner", "")
        if re.fullmatch(r"[0-9a-f]{64}", owner) is None:
            raise RunFailure(401, Code.input_blocked, "The BFF caller identity is invalid.")
        if settings.caller_context_public_key is not None:
            signed = request.headers.get(HEADER)
            if signed is None or not valid_context(
                settings.caller_context_public_key, signed, owner
            ):
                raise RunFailure(401, Code.input_blocked, "The signed caller identity is invalid.")
            request.state.signed_caller_context = signed
        return f"bff:{owner}"
    token = settings.agent_api_token
    if token is not None:
        expected = f"Bearer {token.get_secret_value()}"
        if not compare_digest(auth.encode(), expected.encode()):
            raise RunFailure(401, Code.input_blocked, "Agent authentication failed.")
    elif settings.ragnav_mode != "offline":
        raise RunFailure(503, Code.upstream_unavailable, "Agent authentication is unconfigured.")
    return "local"


def _graph(request: Request):
    graph = getattr(request.app.state, "graph", None)
    if graph is None:
        raise RunFailure(503, Code.upstream_unavailable, "Knowledge is unavailable.")
    return graph


async def _owned(request: Request, owner: str, thread_id: UUID) -> Thread:
    thread = await request.app.state.threads.get(owner, thread_id)
    if thread is None:
        raise RunFailure(404, Code.not_found, "The thread does not exist.")
    return thread


class PackPreview(BaseModel):
    question: str = Field(max_length=2000)
    chunks: list[ChunkHit] = Field(max_length=20)


@router.post("/retrieval/pack")
def preview_pack(request: Request, body: PackPreview) -> list[str]:
    _owner(request)
    settings: Settings = request.app.state.settings
    if not settings.agent_context_engineering:
        raise RunFailure(503, Code.upstream_unavailable, "Context packing is disabled.")
    packed, _, _ = pack_chunks(
        body.chunks,
        body.question,
        settings.agent_context_budget,
        settings.agent_context_per_source,
        settings.agent_context_compress,
    )
    return [chunk.chunk_id for chunk in packed]


@router.post("/threads", status_code=201, response_model_exclude_none=True)
async def create_thread(request: Request) -> Thread:
    return await request.app.state.threads.create(_owner(request))


@router.get("/threads", response_model_exclude_none=True)
async def list_threads(request: Request) -> list[Thread]:
    return await request.app.state.threads.list(_owner(request))


@router.get("/threads/{thread_id}", response_model_exclude_none=True)
async def get_thread(request: Request, thread_id: UUID) -> Thread:
    thread = await _owned(request, _owner(request), thread_id)
    graph = getattr(request.app.state, "graph", None)
    if graph is None:
        return thread
    snapshot = await graph.aget_state(graph_config(thread_id))
    for message in snapshot.values.get("messages", []):
        if isinstance(message, HumanMessage):
            thread.messages.append(Message(role=Role.user, content=message.text))
        elif isinstance(message, AIMessage):
            citations = [
                Citation.model_validate(item)
                for item in message.additional_kwargs.get("citations", [])
            ]
            thread.messages.append(
                Message(
                    role=Role.assistant,
                    content=message.text,
                    run_id=message.additional_kwargs.get("runId"),
                    citations=citations or None,
                )
            )
    return thread


async def _begin(
    request: Request, thread_id: UUID, body: RunRequest, after: int | None = None
) -> Run:
    owner = _owner(request)
    await _owned(request, owner, thread_id)
    settings: Settings = request.app.state.settings
    if not body.question.strip():
        raise RunFailure(400, Code.validation_failed, "Question must include text.")
    if body.debug and (
        not settings.agent_debug
        or (settings.agent_api_token is None and not owner.startswith("bff:"))
    ):
        raise RunFailure(403, Code.input_blocked, "The caller does not have the Debug role.")
    graph = _graph(request)
    await request.app.state.threads.set_title(owner, thread_id, body.question)

    async def store(result: RunResult) -> None:
        await request.app.state.threads.save_trace(owner, thread_id, result.run_id, result.trace_id)
        feedback: Feedback | None = request.app.state.feedback
        if feedback is not None:
            feedback.record_groundedness(result)

    async def work(run: Run) -> None:
        tracing = request.app.state.tracing
        threads: ThreadStore = request.app.state.threads
        baseline = run.request.route is Route.baseline and settings.ragnav_mode != "offline"
        unpriced = not settings.agent_input_usd_per_million and not (
            settings.agent_output_usd_per_million
        )
        observed = ObservedModelUsage(log_model_timings=settings.agent_log_model_timings)
        reserved = False

        async def reserve() -> bool:
            nonlocal reserved
            snapshot = await graph.aget_state(graph_config(thread_id))
            turns = sum(
                isinstance(message, HumanMessage) for message in snapshot.values.get("messages", [])
            )
            if turns >= settings.agent_max_turns:
                raise RunFailure(
                    429, Code.rate_limited, "Start a new thread to continue the conversation."
                )
            reserved = await threads.reserve_usage(
                owner,
                run.id,
                settings.agent_token_budget,
                0
                if unpriced and not baseline
                else round(settings.agent_cost_budget_usd * 1_000_000),
                settings.agent_daily_tokens,
                round(settings.agent_hourly_cost_usd * 1_000_000),
            )
            return reserved

        context_token = caller_context.set(getattr(request.state, "signed_caller_context", None))
        usage_token = model_usage.set(observed)
        try:
            await execute(
                run, graph, settings, tracing, store if tracing is not None else None, reserve
            )
        finally:
            model_usage.reset(usage_token)
            caller_context.reset(context_token)
            if reserved:
                try:
                    if not baseline:
                        cost = (
                            observed.input_tokens * settings.agent_input_usd_per_million
                            + observed.output_tokens * settings.agent_output_usd_per_million
                        )
                        complete = observed.unreported_calls == 0
                        await threads.settle_usage(
                            run.id,
                            observed.input_tokens + observed.output_tokens,
                            round(cost),
                            tokens_complete=complete,
                            cost_complete=complete or unpriced,
                        )
                    elif run.result is not None:
                        usage = run.result.usage
                        cost = usage.estimated_cost_usd
                        await threads.settle_usage(
                            run.id,
                            usage.input_tokens + usage.output_tokens,
                            round(cost * 1_000_000) if cost is not None else None,
                        )
                except DatabaseError:
                    _LOG.warning("Could not settle usage; the reservation remains charged")

    return request.app.state.runs.begin(owner, thread_id, body, work, after)


@router.post("/threads/{thread_id}/runs", response_model_exclude_none=True)
async def create_run(request: Request, thread_id: UUID, body: RunRequest) -> RunResult:
    run = await _begin(request, thread_id, body)
    assert run.task is not None
    await run.task
    if run.failure is not None:
        raise run.failure
    assert run.result is not None
    return run.result


@router.post("/threads/{thread_id}/runs/stream")
async def stream_run(
    request: Request,
    thread_id: UUID,
    body: RunRequest,
    last_event_id: Annotated[int | None, Header(ge=0)] = None,
) -> StreamingResponse:
    run = await _begin(request, thread_id, body, last_event_id)
    await run.admission.wait()
    if run.admission_failure is not None:
        raise run.admission_failure
    return StreamingResponse(
        run.stream(-1 if last_event_id is None else last_event_id),
        media_type="text/event-stream",
        headers={"Cache-Control": "no-store", "X-Accel-Buffering": "no"},
    )


@router.post("/runs/{run_id}/cancel", status_code=202)
async def cancel_run(request: Request, run_id: UUID) -> Response:
    request.app.state.runs.cancel(_owner(request), run_id)
    return Response(status_code=202)


@router.post("/runs/{run_id}/feedback", status_code=202)
async def write_feedback(request: Request, run_id: UUID, body: FeedbackRequest) -> Response:
    owner = _owner(request)
    feedback: Feedback | None = request.app.state.feedback
    if feedback is None:
        raise RunFailure(503, Code.upstream_unavailable, "Feedback requires local Langfuse.")
    trace_id = await request.app.state.threads.get_trace(owner, run_id)
    if trace_id is None:
        raise RunFailure(404, Code.not_found, "The completed run is unavailable.")
    await feedback.write(owner, run_id, trace_id, body)
    return Response(status_code=202)


async def _failure(_: Request, error: Exception) -> JSONResponse:
    assert isinstance(error, RunFailure)
    retry_after = error.retry_after if error.status != 429 else 60
    return JSONResponse(
        error.problem().model_dump(mode="json", by_alias=True, exclude_none=True),
        status_code=error.status,
        headers={"Retry-After": str(retry_after)} if retry_after is not None else None,
        media_type="application/problem+json",
    )


async def _invalid(request: Request, _: Exception) -> JSONResponse:
    return await _failure(
        request, RunFailure(400, Code.validation_failed, "The request does not match the contract.")
    )


def configure_api(app: FastAPI) -> None:
    app.include_router(router)
    app.add_exception_handler(RunFailure, _failure)
    app.add_exception_handler(RequestValidationError, _invalid)
