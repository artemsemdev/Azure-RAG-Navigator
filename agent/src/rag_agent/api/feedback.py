import asyncio
import logging
from collections import defaultdict, deque
from time import monotonic
from typing import Literal
from uuid import UUID

from langfuse.api import AnnotationQueueObjectType, ScoreConfigDataType, ScoreDataType
from pydantic import BaseModel, ConfigDict, Field

from rag_agent.api.contracts import Code, RunResult
from rag_agent.api.runs import RunFailure
from rag_agent.tracing import RunTracing, make_mask

_LOG = logging.getLogger("rag_agent.feedback")
_REVIEW_QUEUE = "rag-navigator-negative-feedback"
_REVIEW_SCORE = "feedback_reviewed"


class FeedbackRequest(BaseModel):
    model_config = ConfigDict(extra="forbid")
    rating: Literal[-1, 1]
    comment: str | None = Field(default=None, max_length=500)


class Feedback:
    def __init__(self, tracing: RunTracing) -> None:
        self._client = tracing.client
        self._sample_rate = (
            tracing.settings.langfuse_online_sample_rate
            if tracing.settings.ragnav_mode == "local"
            else 0
        )
        self._mask = make_mask(tracing.salt, tracing.settings.ragnav_mode == "azure")
        self._attempts: defaultdict[str, deque[float]] = defaultdict(deque)
        self._lock = asyncio.Lock()

    def record_groundedness(self, result: RunResult) -> None:
        verdict = result.verification
        sampled = int(result.trace_id[:8], 16) / 2**32 < self._sample_rate
        if verdict is None or not sampled:
            return
        try:
            self._client.create_score(
                name="online_groundedness",
                value=float(verdict.grounded),
                trace_id=result.trace_id,
                score_id=f"online-groundedness-{result.run_id}",
                data_type="BOOLEAN",
            )
        except Exception:
            _LOG.info("Could not queue the online groundedness score")

    async def write(
        self, owner: str, run_id: UUID, trace_id: str, feedback: FeedbackRequest
    ) -> None:
        now = monotonic()
        for key in list(self._attempts):
            timestamps = self._attempts[key]
            while timestamps and timestamps[0] <= now - 60:
                timestamps.popleft()
            if not timestamps:
                del self._attempts[key]
        attempts = self._attempts[owner]
        if len(attempts) >= 12:
            raise RunFailure(429, Code.rate_limited, "Feedback limit exceeded.")
        attempts.append(now)
        try:
            async with self._lock:
                await asyncio.to_thread(self._write, run_id, trace_id, feedback)
        except Exception as error:
            raise RunFailure(
                503, Code.upstream_unavailable, "Feedback is temporarily unavailable."
            ) from error

    def _write(self, run_id: UUID, trace_id: str, feedback: FeedbackRequest) -> None:
        comment = str(self._mask(data=feedback.comment))[:500] if feedback.comment else None
        self._client.api.scores.create(
            name="user_score",
            value=float(feedback.rating),
            id=f"feedback-{run_id}",
            trace_id=trace_id,
            comment=comment,
            data_type=ScoreDataType.NUMERIC,
        )
        if feedback.rating < 0:
            self._enqueue(trace_id)

    def _enqueue(self, trace_id: str) -> None:
        annotations = self._client.api.annotation_queues
        selected = next(
            (
                queue
                for queue in annotations.list_queues(limit=100).data
                if queue.name == _REVIEW_QUEUE
            ),
            None,
        )
        if selected is None:
            configs = self._client.api.score_configs
            score = next(
                (item for item in configs.get(limit=100).data if item.name == _REVIEW_SCORE), None
            )
            score = score or configs.create(
                name=_REVIEW_SCORE, data_type=ScoreConfigDataType.BOOLEAN
            )
            selected = annotations.create_queue(name=_REVIEW_QUEUE, score_config_ids=[score.id])
        page = 1
        while True:
            rows = annotations.list_queue_items(selected.id, page=page, limit=100).data
            if any(row.object_id == trace_id for row in rows):
                return
            if len(rows) < 100:
                break
            page += 1
        annotations.create_queue_item(
            selected.id, object_id=trace_id, object_type=AnnotationQueueObjectType.TRACE
        )
