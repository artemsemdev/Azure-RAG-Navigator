from pathlib import Path

import pytest
from pydantic import ValidationError

from rag_agent.api.contracts import RunEvent, RunRequest, SearchKnowledgeBaseInput

EXAMPLES = Path(__file__).resolve().parents[2] / "contracts/examples"


@pytest.mark.parametrize("event", sorted((EXAMPLES / "run-events").glob("*.json")))
def test_shared_sse_examples_validate(event: Path) -> None:
    assert RunEvent.model_validate_json(event.read_bytes())


@pytest.mark.parametrize(
    ("model", "directory"),
    [
        (RunEvent, "run-events"),
        (RunRequest, "schemas/run-request"),
        (SearchKnowledgeBaseInput, "mcp-tools/search_knowledge_base.input"),
    ],
)
def test_invalid_examples_are_rejected(
    model: type[RunEvent] | type[RunRequest] | type[SearchKnowledgeBaseInput], directory: str
) -> None:
    examples = sorted((EXAMPLES / "invalid" / directory).glob("*.json"))
    assert examples
    for example in examples:
        with pytest.raises(ValidationError):
            model.model_validate_json(example.read_bytes())
