import json
from datetime import datetime, timedelta
from types import SimpleNamespace
from unittest.mock import Mock

import pytest

from evals import promote_feedback

START = datetime(2026, 12, 8, 12, 0)


def observation(offset: int, data: object) -> SimpleNamespace:
    return SimpleNamespace(start_time=START + timedelta(seconds=offset), input=data)


def test_candidate_uses_the_graph_question_and_reviewer_answer() -> None:
    observations = [
        observation(
            2, json.dumps({"question": "Inner node question?", "messages": []})
        ),
        observation(0, None),
        observation(1, json.dumps({"question": "How long is the grace period?"})),
    ]
    row = promote_feedback.candidate("abc123", observations, "60 seconds.")
    assert row["question"] == "How long is the grace period?"
    assert row["reference_answer"] == "60 seconds."
    assert row["slice"] == "factoid" and "history" not in row
    assert row["review_status"] == "pending"
    assert row["generation"] == {"method": "negative-feedback", "trace_id": "abc123"}
    assert row["id"].startswith("feedback-")
    with pytest.raises(ValueError, match="no graph input"):
        promote_feedback.candidate("abc123", [observation(0, "text")], "Answer.")


def test_candidate_keeps_earlier_turns_as_history() -> None:
    turns = [
        {"type": "human", "content": "How does automatic SQL failover work?"},
        {"type": "ai", "content": "Azure promotes the secondary.", "tool_calls": []},
        {"type": "tool", "content": "ignored"},
    ]
    observations = [
        observation(0, json.dumps({"question": "What do I verify after it?"})),
        observation(
            1, json.dumps({"question": "What do I verify after it?", "messages": turns})
        ),
    ]
    row = promote_feedback.candidate("abc123", observations, "Health and endpoints.")
    assert row["slice"] == "follow-up"
    assert row["history"] == [
        {"role": "user", "content": "How does automatic SQL failover work?"},
        {"role": "assistant", "content": "Azure promotes the secondary."},
    ]


def test_only_completed_approvals_with_an_answer_are_exported() -> None:
    langfuse = Mock()
    queues = langfuse.api.annotation_queues
    queues.list_queues.return_value = SimpleNamespace(
        data=[SimpleNamespace(name=promote_feedback.QUEUE, id="queue")]
    )
    queues.list_queue_items.return_value = SimpleNamespace(
        data=[
            SimpleNamespace(status="COMPLETED", object_id="approved"),
            SimpleNamespace(status="COMPLETED", object_id="declined"),
            SimpleNamespace(status="COMPLETED", object_id="no-answer"),
            SimpleNamespace(status="PENDING", object_id="pending"),
        ]
    )
    verdicts = {
        "approved": SimpleNamespace(value=1, comment=" The listener hostname. "),
        "declined": SimpleNamespace(value=0, comment="Not a corpus question."),
        "no-answer": SimpleNamespace(value=1, comment=""),
    }

    def scores(
        trace_id: str, fields: str | None = None, **_: object
    ) -> SimpleNamespace:
        # The v3 API returns the comment only in the `details` field group.
        verdict = verdicts[trace_id]
        if "details" not in (fields or "").split(","):
            verdict = SimpleNamespace(value=verdict.value, comment=None)
        return SimpleNamespace(data=[verdict])

    langfuse.api.scores_v3.get_many_v3.side_effect = scores
    assert promote_feedback.completed_traces(langfuse) == [
        ("approved", "The listener hostname.")
    ]
