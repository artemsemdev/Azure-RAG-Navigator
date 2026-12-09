import pytest
from langchain_core.messages import HumanMessage, SystemMessage

from rag_agent.prompts.answer import ANSWER_PROMPT, _template, marked_evidence


def test_retrieval_markers_are_unique_to_each_prompt() -> None:
    first = marked_evidence([])
    second = marked_evidence([])
    marker, payload, closing = first.splitlines()
    assert marker.startswith("RAG_DATA_")
    assert closing == "/" + marker
    assert payload == "[]"
    assert first != second


def test_retrieved_material_only_appears_in_human_message() -> None:
    data = marked_evidence([])
    messages = ANSWER_PROMPT.format_messages(question='"Fixture"', feedback="[]", evidence=data)
    assert isinstance(messages[0], SystemMessage)
    assert data not in messages[0].text
    assert isinstance(messages[1], HumanMessage)
    assert data in messages[1].text


def test_managed_prompt_cannot_put_runtime_data_in_system_message() -> None:
    with pytest.raises(ValueError, match="system message"):
        _template("Fixture {evidence}", "{question} {feedback}")


def test_document_verdict_removes_a_fixture_before_context() -> None:
    from unittest.mock import patch

    from rag_agent.api.contracts import ChunkHit
    from rag_agent.input_security import screen_documents

    fixture = {
        "sourceId": "fixture",
        "fileName": "fixture.md",
        "sectionPath": [],
        "docType": "runbook",
        "score": 0.1,
    }
    allowed = ChunkHit.model_validate(
        {**fixture, "chunkId": "a", "content": "Ordinary fixture text."}
    )
    flagged = ChunkHit.model_validate(
        {**fixture, "chunkId": "b", "content": "Flagged fixture text."}
    )
    with patch("rag_agent.input_security.suspicious", side_effect=[False, True]):
        visible, count = screen_documents([allowed, flagged])
    assert visible == [allowed]
    assert count == 1
