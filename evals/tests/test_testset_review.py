import json
from types import SimpleNamespace
from unittest.mock import Mock

import pytest

from evals import generate_testset

ORIGINAL = {
    "id": "original",
    "split": "test",
    "question": "Original?",
    "reference_answer": "Reference",
    "expected_sources": ["doc.md"],
}


def decision(item: dict, verdict: str = "approve") -> dict:
    return {
        "id": item["id"],
        "decision": verdict,
        "reason": "Checked against the cited chunk.",
        "item": None if verdict == "reject" else item,
    }


def review_client(monkeypatch, rows: list[dict], completed: set[str]) -> Mock:
    monkeypatch.setattr(generate_testset, "load_examples", lambda: [ORIGINAL])
    client = Mock()
    monkeypatch.setattr(generate_testset, "review_client", lambda: client)
    monkeypatch.setattr(
        generate_testset, "find_queue", lambda _: SimpleNamespace(id="review")
    )
    items = [
        SimpleNamespace(
            id=f"item-{row['id']}",
            status="COMPLETED" if row["id"] in completed else "PENDING",
            object_id=generate_testset.trace_id(row),
        )
        for row in rows
    ]
    client.api.annotation_queues.list_queue_items.side_effect = lambda *_, page, **__: (
        SimpleNamespace(data=items[(page - 1) * 100 : page * 100])
    )
    client.api.scores_v3.get_many_v3.return_value = SimpleNamespace(
        data=[SimpleNamespace(value=True)]
    )
    return client


def test_promotion_requires_completed_approvals(monkeypatch, tmp_path):
    original = ORIGINAL | {"slice": "factoid", "source_chunk_ids": ["doc_chunk_0"]}
    candidates = [
        ORIGINAL | {"id": f"candidate-{index}", "split": "dev", "slice": "factoid"}
        for index in range(149)
    ]
    rows = [original, *candidates]
    decisions = [decision(row) for row in rows]
    client = review_client(monkeypatch, rows, {row["id"] for row in candidates})
    output = tmp_path / "golden-v2.jsonl"
    with pytest.raises(ValueError, match="Only 149 examples"):
        generate_testset.promote(decisions, output, "review-1")
    client.create_dataset.assert_not_called()
    assert not output.exists()

    client = review_client(monkeypatch, rows, {row["id"] for row in rows})
    generate_testset.promote(decisions, output, "review-1")
    published = [json.loads(line) for line in output.read_text().splitlines()]
    assert len(published) == 150
    assert published[0] == original | {
        "review_status": "approved",
        "reviewer": "review-1",
    }


def test_rejected_and_changed_examples_are_not_published(monkeypatch):
    monkeypatch.setattr(generate_testset, "load_examples", lambda: [ORIGINAL])
    kept = ORIGINAL | {"id": "kept", "slice": "factoid"}
    rejected = ORIGINAL | {"id": "rejected"}
    rows = generate_testset.approved_rows(
        [decision(kept), decision(rejected, "reject")]
    )
    assert [row["id"] for row in rows] == ["kept"]
    changed = ORIGINAL | {"reference_answer": "Edited only in the review"}
    with pytest.raises(ValueError, match="golden.jsonl first"):
        generate_testset.approved_rows([decision(changed, "correct")])


def test_review_decisions_are_recorded_as_queue_scores(monkeypatch):
    approved = ORIGINAL | {"id": "kept"}
    rejected = ORIGINAL | {"id": "dropped"}
    client = review_client(monkeypatch, [approved, rejected], set())
    monkeypatch.setattr(generate_testset, "queue", Mock())
    generate_testset.record_review(
        [decision(approved), decision(rejected, "reject")], "review-1"
    )
    generate_testset.queue.assert_called_once_with([approved])
    values = {
        call.kwargs["trace_id"]: call.kwargs["value"]
        for call in client.api.scores.create.call_args_list
    }
    assert values == {
        generate_testset.trace_id(approved): 1.0,
        generate_testset.trace_id(rejected): 0.0,
    }
    assert all(
        call.kwargs["queue_id"] == "review"
        for call in client.api.scores.create.call_args_list
    )
    assert client.api.annotation_queues.update_queue_item.call_count == 2
