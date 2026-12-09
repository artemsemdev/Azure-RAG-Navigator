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
