import json
from pathlib import Path

import pytest
from langchain_core.language_models.fake_chat_models import GenericFakeChatModel

from rag_agent.api.contracts import ChunkHit
from rag_agent.nodes.generate import generate_node

_CASES = json.loads((Path(__file__).parent / "data/grounded_answers.json").read_text())


@pytest.mark.parametrize("case", _CASES)
async def test_claim_level_quotes_and_calibrated_abstention(case: dict) -> None:
    hit = ChunkHit.model_validate(case["source"])
    model = GenericFakeChatModel(messages=iter([json.dumps(case["draft"])]))
    result = await generate_node(model)({"question": case["question"], "retrieved_chunks": [hit]})

    assert result.get("disposition") == case["expectedDisposition"]
    assert case["expectedText"] in result.get("answer", "")
    assert all(citation.quote in hit.content for citation in result.get("citations", []))
    if case["expectedDisposition"] == "insufficient_context":
        assert result.get("citations") == []
        assert result.get("invalid_citations") == 1


async def test_truncated_answer_keeps_the_complete_claims() -> None:
    case = _CASES[1]
    hit = ChunkHit.model_validate(case["source"])
    complete = case["draft"]["claims"][0]
    # The output token cap cut the last claim off mid-citation.
    draft = {"claims": [complete, {"text": "Cut off", "supports": [{"chunk_id": "db"}]}]}
    model = GenericFakeChatModel(messages=iter([json.dumps(draft)]))
    result = await generate_node(model)({"question": case["question"], "retrieved_chunks": [hit]})

    assert result.get("disposition") == "partially_answered"
    assert complete["text"] in result.get("answer", "")
    assert "Cut off" not in result.get("answer", "")
    assert len(result.get("citations", [])) == 1


async def test_answer_with_only_truncated_claims_abstains() -> None:
    case = _CASES[1]
    hit = ChunkHit.model_validate(case["source"])
    draft = {"claims": [{"text": "Cut off", "supports": [{"chunk_id": "db"}]}]}
    model = GenericFakeChatModel(messages=iter([json.dumps(draft)]))
    result = await generate_node(model)({"question": case["question"], "retrieved_chunks": [hit]})

    assert result.get("disposition") == "insufficient_context"
    assert result.get("citations") == []
