import httpx
import pytest
from langchain_core.language_models.fake_chat_models import GenericFakeChatModel

from rag_agent.api.contracts import (
    Code,
    SearchKnowledgeBaseInput,
    SearchKnowledgeBaseOutput,
    SkippedReason,
    Usage,
)
from rag_agent.api.runs import Run, execute
from rag_agent.api.threads import open_thread_store
from rag_agent.graph.build import build_agent_graph
from rag_agent.nodes.verify import verify_node
from rag_agent.settings import Settings


class UnavailableKnowledge:
    def __init__(self) -> None:
        self.calls = 0

    async def search(self, request: SearchKnowledgeBaseInput) -> SearchKnowledgeBaseOutput:
        self.calls += 1
        upstream = httpx.Request("POST", "http://127.0.0.1/mcp")
        raise httpx.HTTPStatusError(
            "busy", request=upstream, response=httpx.Response(429, request=upstream)
        )


async def test_rate_limit_retries_then_emits_clean_failure() -> None:
    from rag_agent.api.contracts import RunRequest

    knowledge = UnavailableKnowledge()
    async with open_thread_store(None) as (store, saver):
        thread = await store.create("alice")
        graph = build_agent_graph(
            knowledge,
            GenericFakeChatModel(messages=iter([])),
            checkpointer=saver,
        )
        run = Run("alice", thread.thread_id, RunRequest(question="failover"))
        await execute(run, graph, Settings(ragnav_mode="offline"))
    assert knowledge.calls == 2
    assert run.failure is not None
    assert run.failure.code == Code.upstream_unavailable
    assert "run.failed" in run.events[-1]


@pytest.mark.parametrize(("tokens", "expected"), [(10, SkippedReason.budget_exceeded), (9, None)])
async def test_budget_skips_verification(tokens: int, expected: SkippedReason | None) -> None:
    node = verify_node(GenericFakeChatModel(messages=iter([])))
    result = await node(
        {
            "token_budget": 10,
            "usage": Usage(input_tokens=tokens, output_tokens=0, model_calls=1),
        }
    )
    verification = result.get("verification")
    assert verification is not None
    assert verification.skipped_reason == expected
