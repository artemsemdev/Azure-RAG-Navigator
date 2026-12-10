import asyncio
import logging
from collections import OrderedDict
from collections.abc import AsyncIterator, Awaitable, Callable, Coroutine
from contextlib import nullcontext
from datetime import UTC, datetime
from time import perf_counter
from typing import Any, cast
from uuid import UUID, uuid4

import httpx
from langchain_core.callbacks import BaseCallbackHandler
from langchain_core.runnables import RunnableConfig
from langgraph.errors import GraphRecursionError, NodeTimeoutError
from opentelemetry.trace import get_current_span

from rag_agent.api.contracts import (
    Code,
    Disposition,
    Filters,
    Problem,
    Route,
    Route1,
    RunEvent,
    RunRequest,
    RunResult,
    Status1,
    Usage,
)
from rag_agent.graph.build import CompiledAgent
from rag_agent.graph.reliability import BudgetExceeded, retryable
from rag_agent.graph.state import AgentState
from rag_agent.nodes.generate import INSUFFICIENT_CONTEXT
from rag_agent.output_security import filter_answer, redact
from rag_agent.settings import Settings
from rag_agent.tools.knowledge import tool_budget
from rag_agent.trace_context import inject_trace_context, preserve_aspire_context
from rag_agent.tracing import RunTracing

_LOG = logging.getLogger("rag_agent.runs")
_KEEP_RUNS = 100


class RunFailure(Exception):
    def __init__(
        self, status: int, code: Code, message: str, *, retry_after: int | None = None
    ) -> None:
        super().__init__(message)
        self.status = status
        self.code = code
        self.retry_after = retry_after

    def problem(self, trace_id: str | None = None) -> Problem:
        return Problem(
            type=f"urn:ragnav:problem:{self.code}",
            title=str(self),
            status=self.status,
            code=self.code,
            trace_id=trace_id,
        )


class Run:
    def __init__(self, owner: str, thread_id: UUID, request: RunRequest) -> None:
        self.id = uuid4()
        self.owner = owner
        self.thread_id = thread_id
        self.request = request
        span = get_current_span().get_span_context()
        self.trace_id = f"{span.trace_id:032x}" if span.is_valid else uuid4().hex
        self.events: list[str] = []
        self.ready = asyncio.Event()
        self.admission = asyncio.Event()
        self.admission_failure: RunFailure | None = None
        self.task: asyncio.Task[None] | None = None
        self.result: RunResult | None = None
        self.failure: RunFailure | None = None
        self.finished = False

    def emit(self, kind: str, data: dict[str, Any]) -> None:
        sequence = len(self.events)
        envelope = RunEvent.model_validate(
            {
                "type": kind,
                "runId": self.id,
                "seq": sequence,
                "ts": datetime.now(UTC),
                "data": data,
            }
        )
        payload = envelope.model_dump_json(by_alias=True, exclude_none=True)
        self.events.append(f"event: {kind}\nid: {sequence}\ndata: {payload}\n\n")
        self.ready.set()

    def cancel(self) -> None:
        if self.task is not None and not self.finished:
            self.task.cancel()

    def fail(self, failure: RunFailure) -> None:
        self.failure = failure
        if not self.admission.is_set():
            self.admission_failure = failure
        _LOG.info("agent.run.failed")
        self.emit(
            "run.failed", failure.problem(self.trace_id).model_dump(mode="json", by_alias=True)
        )

    def complete(self) -> None:
        self.finished = True
        self.admission.set()
        self.ready.set()

    async def stream(self, after: int) -> AsyncIterator[str]:
        next_id = after + 1
        try:
            while True:
                while next_id < len(self.events):
                    yield self.events[next_id]
                    next_id += 1
                if self.finished:
                    break
                self.ready.clear()
                try:
                    await asyncio.wait_for(self.ready.wait(), timeout=15)
                except TimeoutError:
                    yield ": ping\n\n"
        finally:
            self.cancel()


class RunRegistry:
    def __init__(self, max_active: int | None = None) -> None:
        self._threads: OrderedDict[UUID, Run] = OrderedDict()
        self._runs: dict[UUID, Run] = {}
        self._max_active = max_active

    def begin(
        self,
        owner: str,
        thread_id: UUID,
        request: RunRequest,
        operation: Callable[[Run], Coroutine[Any, Any, None]],
        after: int | None,
    ) -> Run:
        existing = self._threads.get(thread_id)
        if after is not None:
            if (
                existing is None
                or existing.owner != owner
                or existing.request != request
                or after >= len(existing.events)
            ):
                raise RunFailure(404, Code.not_found, "The stream cursor is unavailable.")
            return existing
        if existing is not None and not existing.finished:
            raise RunFailure(409, Code.rate_limited, "A run is already active for this thread.")
        if self._max_active is not None and (
            sum(not run.finished for run in self._threads.values()) >= self._max_active
        ):
            get_current_span().add_event("local_inference_capacity_reached")
            raise RunFailure(
                503,
                Code.upstream_unavailable,
                "Local inference is busy. Retry shortly.",
                retry_after=1,
            )
        if existing is not None:
            self._runs.pop(existing.id, None)
        while len(self._threads) >= _KEEP_RUNS:
            expired = next((entry for entry in self._threads.values() if entry.finished), None)
            if expired is None:
                raise RunFailure(429, Code.rate_limited, "The agent is busy.")
            self._runs.pop(expired.id)
            self._threads.pop(expired.thread_id)
        run = Run(owner, thread_id, request)
        self._threads[thread_id] = self._runs[run.id] = run
        self._threads.move_to_end(thread_id)
        run.task = asyncio.create_task(operation(run))
        run.task.add_done_callback(lambda task: _cancel_before_start(run, task))
        return run

    def cancel(self, owner: str, run_id: UUID) -> None:
        run = self._runs.get(run_id)
        if run is not None and run.owner == owner:
            run.cancel()

    async def close(self) -> None:
        tasks = [run.task for run in self._runs.values() if run.task is not None]
        for task in tasks:
            task.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)


def _cancel_before_start(run: Run, task: asyncio.Task[None]) -> None:
    if task.cancelled() and not run.finished:
        run.emit("run.started", {"threadId": str(run.thread_id), "graphVersion": "agentic-v1"})
        run.fail(RunFailure(409, Code.run_cancelled, "The run was cancelled."))
        run.complete()


def graph_config(thread_id: UUID) -> RunnableConfig:
    return {"configurable": {"thread_id": str(thread_id)}, "recursion_limit": 30}


def initial_state(request: RunRequest) -> AgentState:
    return {
        "question": request.question,
        "rewritten_query": "",
        "attempts": 0,
        "verify_attempts": 0,
        "retrieved_chunks": [],
        "graded_chunks": [],
        "citations": [],
        "answer": "",
        "invalid_citations": 0,
        "relevant_count": 0,
        "route": Route1.agentic,
        "filters": request.filters or Filters(),
        "intent": "",
        "verification": None,
        "disposition": None,
        "packed_chunks": None,
        "context_tokens": 0,
        "context_truncated": False,
        "usage": Usage(input_tokens=0, output_tokens=0, model_calls=0),
    }


async def _baseline(run: Run, settings: Settings) -> RunResult:
    if settings.knowledge_endpoint is None or settings.knowledge_mcp_token is None:
        raise RunFailure(503, Code.upstream_unavailable, "The Baseline endpoint is unavailable.")
    async with httpx.AsyncClient(
        timeout=45, event_hooks={"request": [inject_trace_context]}
    ) as client:
        response = await client.post(
            str(settings.knowledge_endpoint).rstrip("/")
            + f"/internal/baseline/threads/{run.thread_id}/runs",
            headers={"Authorization": f"Bearer {settings.knowledge_mcp_token.get_secret_value()}"},
            json=run.request.model_dump(mode="json", by_alias=True, exclude_none=True),
        )
        response.raise_for_status()
        result = RunResult.model_validate(response.json())
        return result.model_copy(update={"run_id": run.id, "trace_id": run.trace_id})


async def execute(
    run: Run,
    graph: CompiledAgent,
    settings: Settings,
    tracing: RunTracing | None = None,
    save_trace: Callable[[RunResult], Awaitable[None]] | None = None,
    reserve_usage: Callable[[], Awaitable[bool]] | None = None,
) -> None:
    start = perf_counter()
    _LOG.info("agent.run.started")
    run.emit("run.started", {"threadId": str(run.thread_id), "graphVersion": "agentic-v1"})
    try:
        if reserve_usage is not None and not await reserve_usage():
            get_current_span().add_event("quota_exceeded", {"security.event": "quota_exceeded"})
            _LOG.warning("quota_exceeded", extra={"security.event": "quota_exceeded"})
            raise RunFailure(429, Code.rate_limited, "The usage budget has been reached.")
        run.admission.set()
        observation = (
            tracing.observe(
                run.trace_id, str(run.thread_id), run.owner, run.request.route or "auto"
            )
            if tracing is not None
            else nullcontext()
        )
        with (
            preserve_aspire_context(),
            observation as callback,
            tool_budget(settings.agent_tool_call_budget),
        ):
            async with asyncio.timeout(settings.agent_run_timeout_seconds):
                if run.request.route is Route.baseline and settings.ragnav_mode != "offline":
                    result = await _baseline(run, settings)
                else:
                    result = await _run_graph(
                        run,
                        graph,
                        start,
                        settings,
                        callback,
                        tracing.record_security_verdicts if tracing is not None else None,
                    )
        answer, citations, blocked = filter_answer(result.answer, result.citations)
        result.answer = answer
        result.citations = citations
        if blocked:
            result.status = Status1.abstained
            result.disposition = Disposition.insufficient_context
            result.verification = None
        elif result.verification is not None:
            result.verification.unsupported_claims = [
                claim.model_copy(update={"root": redact(claim.root)})
                for claim in result.verification.unsupported_claims
            ]
        if save_trace is not None:
            try:
                await save_trace(result)
            except Exception:
                _LOG.warning("Could not store the run trace reference")
        if result.answer:
            for offset in range(0, len(result.answer), 120):
                run.emit("token", {"delta": result.answer[offset : offset + 120]})
        if result.citations:
            run.emit(
                "citations",
                {
                    "citations": [
                        item.model_dump(mode="json", by_alias=True, exclude_none=True)
                        for item in result.citations
                    ],
                },
            )
        run.result = result
        run.emit("run.completed", result.model_dump(mode="json", by_alias=True, exclude_none=True))
    except asyncio.CancelledError:
        run.fail(RunFailure(409, Code.run_cancelled, "The run was cancelled."))
    except RunFailure as failure:
        run.fail(failure)
    except (BudgetExceeded, GraphRecursionError):
        run.fail(RunFailure(429, Code.budget_exceeded, "The agent run exceeded its budget."))
    except NodeTimeoutError:
        get_current_span().add_event("agent_node_timeout")
        run.fail(
            RunFailure(503, Code.upstream_unavailable, "An agent step timed out. Retry the run.")
        )
    except (httpx.HTTPError, TimeoutError) as error:
        _LOG.info("Upstream failure during agent run (%s)", type(error).__name__)
        run.fail(RunFailure(503, Code.upstream_unavailable, "An upstream service was unavailable."))
    except Exception as error:
        _LOG.warning("Agent run failed (%s)", type(error).__name__)
        failure = (
            RunFailure(503, Code.upstream_unavailable, "An upstream service was unavailable.")
            if retryable(error)
            else RunFailure(500, Code.internal_error, "The agent could not complete this run.")
        )
        run.fail(failure)
    finally:
        run.complete()


async def _run_graph(
    run: Run,
    graph: CompiledAgent,
    started: float,
    settings: Settings,
    callback: BaseCallbackHandler | None = None,
    security_verdicts: Callable[[bool, int], None] | None = None,
) -> RunResult:
    config = graph_config(run.thread_id)
    if callback is not None:
        config["callbacks"] = [callback]
    values: AgentState = {}
    running: dict[str, tuple[int, float]] = {}
    next_step = 0
    generation_prompt: str | None = None
    prompt_declined = False
    graded = False
    state = initial_state(run.request)
    state.update(
        run_id=str(run.id),
        include_debug=bool(run.request.debug),
        token_budget=settings.agent_token_budget,
        cost_budget_usd=settings.agent_cost_budget_usd,
        input_usd_per_million=settings.agent_input_usd_per_million,
        output_usd_per_million=settings.agent_output_usd_per_million,
    )
    async for mode, payload in graph.astream(
        state,
        config,
        stream_mode=["values", "updates", "messages", "custom", "tasks"],
        durability="exit",
    ):
        if not isinstance(payload, dict):
            continue
        if mode == "values":
            values = cast(AgentState, payload)
        if mode == "tasks":
            task_id, node = payload["id"], payload["name"]
            if "result" not in payload and "error" not in payload:
                running[task_id] = (next_step, perf_counter())
                run.emit("node.started", {"node": node, "step": next_step})
                next_step += 1
            elif task_id in running:
                step, task_start = running.pop(task_id)
                result = payload.get("result")
                summary = None
                if isinstance(result, dict):
                    if result.get("intent") == "suspected_injection":
                        summary = "Question declined by the agent guard"
                        prompt_declined = True
                    elif (
                        isinstance(rejected := result.get("document_chunks_filtered"), int)
                        and rejected > 0
                    ):
                        summary = f"Document screen withheld {rejected} chunk(s)"
                run.emit(
                    "node.completed",
                    {
                        "node": node,
                        "step": step,
                        "durationMs": int((perf_counter() - task_start) * 1000),
                        **({"summary": summary} if summary is not None else {}),
                    },
                )
        if not run.request.debug:
            continue
        if mode == "custom" and isinstance(prompt := payload.get("generation_prompt"), str):
            generation_prompt = prompt
        if mode == "updates" and "grade" in payload:
            graded = True
        if mode == "updates" and (retrieval := payload.get("retrieve")):
            run.emit(
                "retrieval.results",
                {
                    "query": values.get("rewritten_query") or run.request.question,
                    "attempt": retrieval.get("attempts", 1),
                    "results": [
                        hit.model_dump(mode="json", by_alias=True, exclude_none=True)
                        for hit in retrieval.get("retrieved_chunks", [])
                    ],
                },
            )
        if mode == "updates" and (packing := payload.get("pack_context")):
            run.emit(
                "retrieval.results",
                {
                    "query": values.get("rewritten_query") or run.request.question,
                    "packed": True,
                    "contextTokens": packing.get("context_tokens", 0),
                    "truncated": packing.get("context_truncated", False),
                    "results": [
                        hit.model_dump(mode="json", by_alias=True, exclude_none=True)
                        for hit in packing.get("packed_chunks", [])
                    ],
                },
            )
    if security_verdicts is not None:
        security_verdicts(prompt_declined, values.get("document_chunks_filtered", 0))
    answer = values.get("answer") or INSUFFICIENT_CONTEXT
    verdict = values.get("verification")
    route = values.get("route", Route1.agentic)
    if run.request.route is Route.baseline:
        route = Route1.baseline
    usage = values.get("usage") or Usage(input_tokens=0, output_tokens=0, model_calls=0)
    estimated_cost = (
        usage.input_tokens * settings.agent_input_usd_per_million
        + usage.output_tokens * settings.agent_output_usd_per_million
    ) / 1_000_000
    if estimated_cost:
        usage.estimated_cost_usd = estimated_cost
    span = get_current_span()
    span.set_attribute("rag.input_tokens", usage.input_tokens)
    span.set_attribute("rag.output_tokens", usage.output_tokens)
    if usage.tiers is not None:
        for tier, counts in (("fast", usage.tiers.fast), ("reasoning", usage.tiers.reasoning)):
            if counts is not None:
                span.set_attribute(f"rag.{tier}.input_tokens", counts.input_tokens)
                span.set_attribute(f"rag.{tier}.output_tokens", counts.output_tokens)
    return RunResult(
        run_id=run.id,
        thread_id=run.thread_id,
        answer=answer,
        status=Status1.abstained
        if answer == INSUFFICIENT_CONTEXT
        or route == Route1.out_of_scope
        or values.get("disposition") == Disposition.insufficient_context
        else Status1.answered,
        route=route,
        citations=values.get("citations", []),
        trace_id=run.trace_id,
        groundedness=float(verdict.grounded) if verdict is not None else None,
        verification=verdict,
        generation_prompt=generation_prompt,
        graded_chunk_ids=[hit.chunk_id for hit in values.get("graded_chunks", [])]
        if graded
        else None,
        disposition=values.get("disposition"),
        duration_ms=int((perf_counter() - started) * 1000),
        retrieved_chunks=(values.get("packed_chunks") or values.get("retrieved_chunks"))
        if run.request.debug
        else None,
        usage=usage,
    )
