import asyncio
import os
from time import perf_counter

import pytest
from langchain_core.language_models.fake_chat_models import GenericFakeChatModel
from pydantic import AnyHttpUrl

from rag_agent.api.contracts import ChunkHit, SearchKnowledgeBaseInput, SearchKnowledgeBaseOutput
from rag_agent.graph.build import build_agent_graph, build_retrieval_graph
from rag_agent.graph.state import AgentState
from rag_agent.offline import OfflineChatModel
from rag_agent.settings import Settings
from rag_agent.tools.knowledge import KnowledgeTools


class ParallelKnowledge:
    def __init__(self) -> None:
        self.active = 0
        self.maximum_active = 0

    async def search(self, request: SearchKnowledgeBaseInput) -> SearchKnowledgeBaseOutput:
        self.active += 1
        self.maximum_active = max(self.maximum_active, self.active)
        await asyncio.sleep(0.02)
        self.active -= 1
        name = "db" if "database" in request.query else "incident"
        item = ChunkHit.model_validate(
            {
                "chunkId": name,
                "sourceId": name,
                "fileName": f"{name}.md",
                "sectionPath": [],
                "docType": "runbook",
                "content": "Evidence",
                "score": 0.02,
            }
        )
        return SearchKnowledgeBaseOutput(results=[item], index_version="test", candidate_count=1)


async def test_compound_fans_out_and_fuses_distinct_sources() -> None:
    knowledge = ParallelKnowledge()
    model = OfflineChatModel(messages=iter([]))
    graph = build_agent_graph(knowledge, model, model, plan_queries=True)

    result = await graph.ainvoke({"question": "Compare database failover and the API incident"})
    assert knowledge.maximum_active == 2
    assert {hit.chunk_id for hit in result["retrieved_chunks"]} == {"db", "incident"}
    assert result["attempts"] == 1


async def test_simple_question_does_not_invoke_the_planner() -> None:
    model = GenericFakeChatModel(
        messages=iter(
            [
                '{"relevant":true,"reason":"match"}',
                '{"grounded":true,"unsupported_claims":[]}',
            ]
        )
    )
    reasoning = GenericFakeChatModel(
        messages=iter(
            [
                (
                    '{"claims":[{"text":"Database evidence",'
                    '"supports":[{"chunk_id":"db","source_id":"db","quote":"Evidence"}]}]}'
                )
            ]
        )
    )
    graph = build_agent_graph(ParallelKnowledge(), reasoning, model, plan_queries=True)
    result = await graph.ainvoke({"question": "How does database failover work?"})
    assert "query_plan" not in result
    assert result["citations"][0].chunk_id == "db"


async def test_multihop_offline_corpus_recall() -> None:
    endpoint = os.environ.get("RAGNAV_TEST_KNOWLEDGE_ENDPOINT")
    if not endpoint:
        pytest.skip("Set RAGNAV_TEST_KNOWLEDGE_ENDPOINT for the offline corpus experiment.")
    knowledge = await KnowledgeTools.connect(
        Settings(ragnav_mode="offline", knowledge_endpoint=AnyHttpUrl(endpoint))
    )
    model = OfflineChatModel(messages=iter([]))
    graph = build_agent_graph(knowledge, model, model, plan_queries=True, top=8)
    baseline = build_retrieval_graph(knowledge)
    case: AgentState = {
        "question": "How do we handle database failovers and what happened "
        "during the February API outage?"
    }
    expected = {"runbook-database-failover.md", "postmortem-2024-02-api-outage.md"}
    start = perf_counter()
    direct = await baseline.ainvoke(case)
    baseline_ms = (perf_counter() - start) * 1000
    parallel = await graph.ainvoke(case)
    direct_names = {hit.file_name for hit in direct["retrieved_chunks"]}
    parallel_names = {hit.file_name for hit in parallel["retrieved_chunks"][:5]}
    print(
        f"Recall@5 direct={len(expected & direct_names)}/2, "
        f"parallel={len(expected & parallel_names)}/2, direct={baseline_ms:.1f} ms"
    )
    assert expected <= parallel_names
