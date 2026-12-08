import json
from types import SimpleNamespace
from unittest.mock import Mock

import pytest

from evals import generate_testset


def test_promotion_requires_annotations_for_original_examples(monkeypatch, tmp_path):
    originals = [
        {
            "id": "original",
            "split": "test",
            "question": "Original?",
            "reference_answer": "Reference",
            "expected_sources": ["doc.md"],
        }
    ]
    candidates = [
        originals[0] | {"id": f"candidate-{index}", "split": "dev"}
        for index in range(149)
    ]
    monkeypatch.setattr(generate_testset, "load_examples", lambda: originals)
    client = Mock()
    monkeypatch.setattr(generate_testset, "review_client", lambda: client)
    monkeypatch.setattr(
        generate_testset, "find_queue", lambda _: SimpleNamespace(id="review")
    )
    endpoint = client.api.annotation_queues.list_queue_items
    reviewed = [
        SimpleNamespace(status="COMPLETED", object_id=generate_testset.trace_id(row))
        for row in candidates
    ]
    endpoint.side_effect = [
        SimpleNamespace(data=reviewed[:100]),
        SimpleNamespace(data=reviewed[100:]),
    ]
    scores = client.api.scores_v3.get_many_v3
    scores.return_value = SimpleNamespace(data=[SimpleNamespace(value=True)])
    output = tmp_path / "golden-v2.jsonl"
    with pytest.raises(ValueError, match="Only 149 examples"):
        generate_testset.promote(candidates, output, "maintainer")
    client.create_dataset.assert_not_called()
    assert not output.exists()

    reviewed.append(
        SimpleNamespace(
            status="COMPLETED", object_id=generate_testset.trace_id(originals[0])
        )
    )
    endpoint.side_effect = [
        SimpleNamespace(data=reviewed[:100]),
        SimpleNamespace(data=reviewed[100:]),
    ]
    generate_testset.promote(candidates, output, "maintainer")
    rows = [json.loads(line) for line in output.read_text().splitlines()]
    assert len(rows) == 150
    assert rows[0] == originals[0] | {
        "review_status": "approved",
        "reviewer": "maintainer",
    }
    assert all(call.kwargs["source"] == "ANNOTATION" for call in scores.call_args_list)
