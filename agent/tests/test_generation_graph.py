from langchain_core.language_models.fake_chat_models import GenericFakeChatModel

from rag_agent.api.contracts import ChunkHit, SearchKnowledgeBaseInput, SearchKnowledgeBaseOutput
from rag_agent.graph.build import build_agent_graph
from rag_agent.nodes.generate import INSUFFICIENT_CONTEXT


class Knowledge:
    def __init__(self, chunks: list[ChunkHit]) -> None:
        self.chunks = chunks

    async def search(self, request: SearchKnowledgeBaseInput) -> SearchKnowledgeBaseOutput:
        return SearchKnowledgeBaseOutput(
            results=self.chunks, index_version="fixture", candidate_count=len(self.chunks)
        )


async def test_generation_returns_structured_citation_and_messages() -> None:
    chunk = ChunkHit.model_validate(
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
    model = GenericFakeChatModel(
        messages=iter(
            [
                (
                    '{"claims":[{"text":"Check the replica",'
                    '"supports":[{"chunk_id":"c1","source_id":"s1","quote":"Check the replica"}]}]}'
                )
            ]
        )
    )
    graph = build_agent_graph(Knowledge([chunk]), model)

    result = await graph.ainvoke({"question": "What do I check?"})
    assert result["answer"] == "1. Check the replica [1]"
    assert result["citations"][0].source_id == "s1"
    assert result["messages"][-1].content == result["answer"]
    assert graph.get_graph().draw_mermaid()


async def test_empty_context_abstains_without_using_model() -> None:
    graph = build_agent_graph(Knowledge([]), GenericFakeChatModel(messages=iter([])))

    result = await graph.ainvoke({"question": "Who owns the database?"})
    assert result["answer"] == INSUFFICIENT_CONTEXT
    assert result["citations"] == []
