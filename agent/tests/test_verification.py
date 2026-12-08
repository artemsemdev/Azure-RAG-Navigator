import pytest
from langchain_core.language_models.fake_chat_models import GenericFakeChatModel

from rag_agent.api.contracts import ChunkHit, SearchKnowledgeBaseInput, SearchKnowledgeBaseOutput
from rag_agent.graph.build import build_agent_graph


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
            candidate_count=1,
            index_version="fixture",
        )


GOOD_ANSWER = (
    '{"claims":[{"text":"Check the replica",'
    '"supports":[{"chunk_id":"c1","source_id":"s1","quote":"Check the replica"}]}]}'
)
HALLUCINATED_CITATION = (
    '{"claims":[{"text":"Check the replica",'
    '"supports":[{"chunk_id":"invented","source_id":"s1","quote":"Check the replica"}]}]}'
)
GROUND = '{"grounded":true,"unsupported_claims":[]}'
UNGROUNDED = '{"grounded":false,"unsupported_claims":["unsupported"]}'


@pytest.mark.parametrize(
    ("drafts", "verdicts", "attempts", "low_confidence"),
    [
        ([GOOD_ANSWER], [GROUND], 1, False),
        ([HALLUCINATED_CITATION, GOOD_ANSWER], [GROUND], 2, False),
        ([GOOD_ANSWER, GOOD_ANSWER], [UNGROUNDED, GROUND], 2, False),
        ([GOOD_ANSWER, GOOD_ANSWER], [UNGROUNDED, UNGROUNDED], 2, True),
    ],
)
async def test_verifier_filters_and_retries_once(
    drafts: list[str], verdicts: list[str], attempts: int, low_confidence: bool
) -> None:
    fast = GenericFakeChatModel(messages=iter(['{"relevant":true,"reason":"match"}', *verdicts]))
    reasoning = GenericFakeChatModel(messages=iter(drafts))
    result = await build_agent_graph(Knowledge(), reasoning, fast).ainvoke(
        {
            "question": "What do I check?",
        }
    )
    assert result["verify_attempts"] == attempts
    assert result["verification"].low_confidence is low_confidence
    assert [citation.chunk_id for citation in result["citations"]] == ["c1"]
