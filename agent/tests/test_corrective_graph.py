import pytest
from langchain_core.language_models.fake_chat_models import GenericFakeChatModel

from rag_agent.api.contracts import ChunkHit, SearchKnowledgeBaseInput, SearchKnowledgeBaseOutput
from rag_agent.graph.build import build_agent_graph
from rag_agent.nodes.generate import INSUFFICIENT_CONTEXT


class Knowledge:
    def __init__(self) -> None:
        self.queries: list[str] = []

    async def search(self, request: SearchKnowledgeBaseInput) -> SearchKnowledgeBaseOutput:
        self.queries.append(request.query)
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
        return SearchKnowledgeBaseOutput(results=[chunk], index_version="test", candidate_count=1)


@pytest.mark.parametrize(
    ("grades", "expected_attempts", "answered"),
    [
        (['{"relevant":true,"reason":"match"}'], 1, True),
        (
            [
                '{"relevant":false,"reason":"different"}',
                '{"query":"replica health"}',
                '{"relevant":true,"reason":"match"}',
            ],
            2,
            True,
        ),
        (
            [
                '{"relevant":false,"reason":"different"}',
                '{"query":"replica health"}',
                '{"relevant":false,"reason":"different"}',
            ],
            2,
            False,
        ),
    ],
)
async def test_corrective_loop_is_bounded(
    grades: list[str], expected_attempts: int, answered: bool
) -> None:
    knowledge = Knowledge()
    if answered:
        grades = [*grades, '{"grounded":true,"unsupported_claims":[]}']
    fast = GenericFakeChatModel(messages=iter(grades))
    reasoning = GenericFakeChatModel(
        messages=iter(
            [
                (
                    '{"claims":[{"text":"Check the replica",'
                    '"supports":[{"chunk_id":"c1","source_id":"s1","quote":"Check the replica"}]}]}'
                )
            ]
            if answered
            else []
        )
    )
    result = await build_agent_graph(knowledge, reasoning, fast).ainvoke(
        {"question": "What do I check?"}
    )
    assert result["attempts"] == expected_attempts == len(knowledge.queries)
    assert (result["answer"] != INSUFFICIENT_CONTEXT) is answered
    if expected_attempts == 2:
        assert knowledge.queries[-1] == "replica health"
