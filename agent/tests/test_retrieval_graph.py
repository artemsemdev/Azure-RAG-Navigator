import os

import pytest
from pydantic import AnyHttpUrl

from rag_agent.api.contracts import Filters, SearchKnowledgeBaseInput, SearchKnowledgeBaseOutput
from rag_agent.graph.build import build_retrieval_graph
from rag_agent.settings import Settings
from rag_agent.tools.knowledge import KnowledgeTools


class FakeKnowledge:
    def __init__(self) -> None:
        self.request: SearchKnowledgeBaseInput | None = None

    async def search(self, request: SearchKnowledgeBaseInput) -> SearchKnowledgeBaseOutput:
        self.request = request
        return SearchKnowledgeBaseOutput(results=[], index_version="test", candidate_count=0)


async def test_retrieval_uses_rewritten_query_and_preserves_filters() -> None:
    knowledge = FakeKnowledge()
    graph = build_retrieval_graph(knowledge)

    result = await graph.ainvoke(
        {
            "question": "What about the database?",
            "rewritten_query": "What is the database failover policy?",
            "filters": Filters.model_validate({"docTypes": ["runbook"], "includeSuperseded": True}),
        }
    )

    assert result["retrieved_chunks"] == []
    assert result["attempts"] == 1
    assert knowledge.request is not None
    assert knowledge.request.query == "What is the database failover policy?"
    assert knowledge.request.filters is not None
    assert knowledge.request.filters.include_superseded is True


@pytest.mark.parametrize(
    ("question", "expected"),
    [
        ("How do we handle database failovers?", "runbook-database-failover.md"),
        ("What happened during the February API outage?", "postmortem-2024-02-api-outage.md"),
        ("Why did we choose an event-driven architecture?", "adr-001-event-driven-architecture.md"),
        ("What are our API design guidelines?", "standard-api-design-guidelines.md"),
        ("How does the RAG query pipeline work?", "06-query-sequence.md"),
    ],
)
async def test_retrieval_graph_on_offline_golden_corpus(question: str, expected: str) -> None:
    endpoint = os.environ.get("RAGNAV_TEST_KNOWLEDGE_ENDPOINT")
    if not endpoint:
        pytest.skip("Set RAGNAV_TEST_KNOWLEDGE_ENDPOINT to run against offline Knowledge.")
    knowledge = await KnowledgeTools.connect(
        Settings(ragnav_mode="offline", knowledge_endpoint=AnyHttpUrl(endpoint))
    )
    graph = build_retrieval_graph(knowledge)
    result = await graph.ainvoke({"question": question})
    assert expected in [chunk.file_name for chunk in result["retrieved_chunks"]]
