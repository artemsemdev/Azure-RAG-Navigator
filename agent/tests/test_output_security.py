from rag_agent.api.contracts import Disposition
from rag_agent.nodes.finalize import finalize
from rag_agent.nodes.generate import INSUFFICIENT_CONTEXT
from rag_agent.output_security import CANARY, filter_answer, has_private_content
from rag_agent.tracing import make_mask


def test_private_canary_is_withheld_from_answer_and_memory() -> None:
    result = finalize({"answer": f"Sample answer {CANARY}", "question": "Fixture"})
    assert "answer" in result and CANARY not in result["answer"]
    assert "messages" in result and CANARY not in result["messages"][-1].content
    assert result.get("citations") == []
    assert make_mask("fixture")(data=CANARY) == "[redacted]"


def test_private_instruction_fragment_is_detected() -> None:
    instructions = (
        "Fixture operators review all scheduled maintenance records "
        "before safely reopening the service."
    )
    assert has_private_content(instructions, [instructions])
    assert not has_private_content("Maintenance is scheduled.", [instructions])


def test_synthetic_credentials_and_contact_are_redacted() -> None:
    answer, citations, blocked = filter_answer(
        "Contact demo@example.invalid. password=example-only for this fixture", []
    )
    assert answer == "Contact [redacted]. [redacted] for this fixture"
    assert citations == []
    assert not blocked


def test_empty_retrieval_returns_explicit_insufficient_context() -> None:
    result = finalize({"question": "Fixture without accessible evidence"})

    assert result.get("answer") == INSUFFICIENT_CONTEXT
    assert result.get("disposition") == Disposition.insufficient_context
    assert result.get("citations") == []
