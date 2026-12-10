import json
from collections.abc import Awaitable, Callable
from pathlib import Path
from unittest.mock import AsyncMock, patch

from fastapi.testclient import TestClient
from jsonschema import Draft202012Validator
from langchain_core.messages import AIMessage
from pydantic import AnyHttpUrl, SecretStr
from referencing import Registry, Resource

from rag_agent.api.contracts import (
    ChunkHit,
    Code,
    SearchKnowledgeBaseInput,
    SearchKnowledgeBaseOutput,
)
from rag_agent.api.runs import Run, RunFailure
from rag_agent.main import create_app
from rag_agent.model_usage import model_usage
from rag_agent.settings import Settings

ROOT = Path(__file__).resolve().parents[2] / "contracts"


class Knowledge:
    async def search(self, request: SearchKnowledgeBaseInput) -> SearchKnowledgeBaseOutput:
        return SearchKnowledgeBaseOutput(
            results=[
                ChunkHit.model_validate(
                    {
                        "chunkId": "c1",
                        "sourceId": "s1",
                        "fileName": "runbook.md",
                        "sectionPath": [],
                        "docType": "runbook",
                        "content": "Check the replica's health.",
                        "score": 0.02,
                    }
                )
            ],
            index_version="test",
            candidate_count=1,
        )


def _events(text: str) -> list[dict[str, object]]:
    return [
        json.loads(line.removeprefix("data: "))
        for line in text.splitlines()
        if line.startswith("data: ")
    ]


def _app():
    return create_app(
        Settings(
            ragnav_mode="offline",
            knowledge_endpoint=AnyHttpUrl("http://127.0.0.1:5002"),
            agent_debug=True,
            agent_api_token=SecretStr("fixture-token"),
        )
    )


def test_sync_and_stream_share_the_contract_and_preserve_turns() -> None:
    with (
        patch("rag_agent.main.KnowledgeTools.connect", new=AsyncMock(return_value=Knowledge())),
        TestClient(_app(), client=("127.0.0.1", 5001)) as client,
    ):
        assert client.post("/v1/threads").status_code == 401
        client.headers.update({"Authorization": "Bearer fixture-token"})
        thread = client.post("/v1/threads").json()
        path = f"/v1/threads/{thread['threadId']}"
        question = {"question": "What do I check before failover?", "debug": True}
        sync = client.post(f"{path}/runs", json=question)
        assert sync.status_code == 200, sync.text
        assert sync.json()["citations"][0]["chunkId"] == "c1"

        stream = client.post(f"{path}/runs/stream", json=question)
        assert stream.status_code == 200, stream.text
        events = _events(stream.text)
        assert events[0]["type"] == "run.started"
        assert events[-1]["type"] == "run.completed"
        assert {"node.started", "node.completed", "retrieval.results", "token", "citations"} <= {
            item["type"] for item in events
        }
        packed = next(
            event
            for event in events
            if event["type"] == "retrieval.results"
            and isinstance(event["data"], dict)
            and event["data"].get("packed")
        )
        assert isinstance(packed["data"], dict) and packed["data"]["contextTokens"] > 0
        completed_run = events[-1]["data"]
        assert isinstance(completed_run, dict)
        prompt = completed_run["generationPrompt"]
        assert completed_run["gradedChunkIds"] == ["c1"]
        assert "What do I check before failover?" in prompt
        assert "Check the replica's health." in prompt
        assert "You answer engineering knowledge questions" not in prompt
        assert [event["seq"] for event in events] == list(range(len(events)))

        schema = json.loads((ROOT / "run-events.schema.json").read_text())
        schema["$id"] = (ROOT / "run-events.schema.json").as_uri()
        registry = Registry().with_resources(
            (file.as_uri(), Resource.from_contents(json.loads(file.read_text())))
            for file in (ROOT / "schemas").glob("*.schema.json")
        )
        for event in events:
            Draft202012Validator(schema, registry=registry).validate(event)

        resumed = client.post(f"{path}/runs/stream", json=question, headers={"Last-Event-ID": "2"})
        assert _events(resumed.text) == events[3:]
        history = client.get(path).json()
        assert len(history["messages"]) == 4
        assert history["messages"][-1]["citations"][0]["chunkId"] == "c1"


def test_invalid_run_returns_problem_json() -> None:
    app = create_app(Settings(ragnav_mode="offline"))
    with TestClient(app, client=("127.0.0.1", 5001)) as client:
        response = client.post("/v1/threads/not-a-uuid/runs", json={"question": ""})
        assert response.status_code == 400
        assert response.headers["content-type"] == "application/problem+json"
        assert response.json()["code"] == "validation_failed"


async def test_cancellation_before_graph_starts_is_terminal() -> None:
    import asyncio
    from uuid import uuid4

    from rag_agent.api.contracts import RunRequest
    from rag_agent.api.runs import Run, RunRegistry

    registry = RunRegistry()

    async def work(_run: Run) -> None:
        await asyncio.sleep(10)

    run = registry.begin("alice", uuid4(), RunRequest(question="failover"), work, None)
    registry.cancel("bob", run.id)
    assert run.task is not None and run.task.cancelling() == 0
    registry.cancel("alice", run.id)
    async with asyncio.timeout(2):
        data = [item async for item in run.stream(-1)]
    assert _events("".join(data))[-1]["type"] == "run.failed"
    assert "run_cancelled" in data[-1]


def test_normal_stream_emits_timeline_without_debug_payloads() -> None:
    with (
        patch("rag_agent.main.KnowledgeTools.connect", new=AsyncMock(return_value=Knowledge())),
        TestClient(_app(), client=("127.0.0.1", 5001)) as client,
    ):
        client.headers.update({"Authorization": "Bearer fixture-token"})
        thread = client.post("/v1/threads").json()["threadId"]
        response = client.post(
            f"/v1/threads/{thread}/runs/stream",
            json={"question": "What do I check before failover?"},
        )
        events = _events(response.text)
        steps: dict[str, list[int]] = {"node.started": [], "node.completed": []}
        for event in events:
            kind = event["type"]
            if isinstance(kind, str) and kind in steps:
                data = event["data"]
                assert isinstance(data, dict)
                steps[kind].append(data["step"])
        starts, completed = steps["node.started"], steps["node.completed"]
        assert starts and sorted(starts) == sorted(completed)
        assert all(event["type"] != "retrieval.results" for event in events)
        completed_run = events[-1]["data"]
        assert isinstance(completed_run, dict)
        assert "retrievedChunks" not in completed_run
        assert "generationPrompt" not in completed_run
        assert "gradedChunkIds" not in completed_run


def test_stream_quota_is_an_http_response_before_any_sse() -> None:
    with (
        patch("rag_agent.main.KnowledgeTools.connect", new=AsyncMock(return_value=Knowledge())),
        patch("rag_agent.api.threads.ThreadStore.reserve_usage", new=AsyncMock(return_value=False)),
        TestClient(_app(), client=("127.0.0.1", 5001)) as client,
    ):
        client.headers.update({"Authorization": "Bearer fixture-token"})
        thread = client.post("/v1/threads").json()
        response = client.post(
            f"/v1/threads/{thread['threadId']}/runs/stream",
            json={"question": "What do I check before failover?"},
        )
        assert response.status_code == 429
        assert response.headers["retry-after"] == "60"
        assert response.json()["code"] == "rate_limited"


def test_failed_run_settles_observed_usage_with_unreported_calls() -> None:
    async def fail_after_model_call(
        run: Run,
        _graph: object,
        _settings: object,
        _tracing: object,
        _store: object,
        reserve: Callable[[], Awaitable[bool]],
    ) -> None:
        assert await reserve()
        observed = model_usage.get()
        assert observed is not None
        observed.unreported_calls += 2
        observed.observe(
            AIMessage(
                content="",
                usage_metadata={"input_tokens": 40, "output_tokens": 2, "total_tokens": 42},
            )
        )
        run.fail(RunFailure(503, Code.upstream_unavailable, "Fixture model timed out."))
        run.complete()

    settle = AsyncMock()
    with (
        patch("rag_agent.main.KnowledgeTools.connect", new=AsyncMock(return_value=Knowledge())),
        patch("rag_agent.api.endpoints.execute", new=fail_after_model_call),
        patch("rag_agent.api.threads.ThreadStore.settle_usage", new=settle),
        TestClient(_app(), client=("127.0.0.1", 5001)) as client,
    ):
        client.headers.update({"Authorization": "Bearer fixture-token"})
        thread = client.post("/v1/threads").json()["threadId"]
        response = client.post(f"/v1/threads/{thread}/runs", json={"question": "failover"})
        assert response.status_code == 503
    settle.assert_awaited_once()
    assert settle.call_args is not None
    assert settle.call_args.args[1:] == (42, 0)
    assert settle.call_args.kwargs == {"tokens_complete": False, "cost_complete": True}
