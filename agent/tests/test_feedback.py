from unittest.mock import Mock
from uuid import uuid4

import pytest

from rag_agent.api.feedback import Feedback, FeedbackRequest
from rag_agent.api.runs import RunFailure
from rag_agent.api.threads import ThreadStore
from rag_agent.settings import Settings
from rag_agent.tracing import RunTracing


async def test_score_targets_the_correct_trace_masks_comment_and_limits_retries() -> None:
    client = Mock()
    writer = Feedback(RunTracing(client, Settings(), "public", "fixture"))
    run = uuid4()
    for _ in range(12):
        await writer.write(
            "owner",
            run,
            "00112233445566778899001122334455",
            FeedbackRequest(rating=1, comment="person@example.com"),
        )
    submit = client.api.scores.create.call_args.kwargs
    assert submit["trace_id"] == "00112233445566778899001122334455"
    assert submit["id"] == f"feedback-{run}"
    assert submit["comment"].startswith("[pii:")
    with pytest.raises(RunFailure) as failure:
        await writer.write("owner", run, submit["trace_id"], FeedbackRequest(rating=1))
    assert failure.value.status == 429


async def test_trace_reference_survives_the_next_turn_and_checks_ownership() -> None:
    store = ThreadStore()
    thread = await store.create("owner")
    first, second = uuid4(), uuid4()
    await store.save_trace("owner", thread.thread_id, first, "trace1")
    await store.save_trace("owner", thread.thread_id, second, "trace2")
    assert await store.get_trace("owner", first) == "trace1"
    assert await store.get_trace("other", first) is None
