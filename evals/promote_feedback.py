"""Turn reviewed negative feedback into candidate evaluation examples.

A reviewer approves a negative-feedback trace in the `rag-navigator-negative-feedback`
queue by setting `feedback_reviewed` to true, and writes the expected answer in the
score comment. This script exports those traces as pending candidates. The candidates
then follow the same review and publication path as synthetic examples
(`evals.generate_testset --queue-existing`, `--record-review`, `--promote`).
"""

import argparse
import hashlib
import json
import os
from pathlib import Path
from typing import Any

from langfuse import Langfuse

from evals.judge import require_loopback

QUEUE = "rag-navigator-negative-feedback"
APPROVAL = "feedback_reviewed"
FIELDS = "core,basic,io"


def client() -> Langfuse:
    return Langfuse(
        base_url=require_loopback(os.environ["LANGFUSE_HOST"]),
        public_key=os.environ["LANGFUSE_PUBLIC_KEY"],
        secret_key=os.environ["LANGFUSE_SECRET_KEY"],
        tracing_enabled=False,
    )


def completed_traces(langfuse: Langfuse) -> list[tuple[str, str]]:
    """Return (trace id, reviewer comment) for approved, completed queue items."""
    queues = langfuse.api.annotation_queues
    selected = next(
        (item for item in queues.list_queues(limit=100).data if item.name == QUEUE),
        None,
    )
    if selected is None:
        return []
    approved = []
    page = 1
    while True:
        items = queues.list_queue_items(selected.id, page=page, limit=100).data
        for item in items:
            if item.status != "COMPLETED":
                continue
            scores = langfuse.api.scores_v3.get_many_v3(
                trace_id=item.object_id,
                queue_id=selected.id,
                name=APPROVAL,
                fields="details",
                limit=1,
            ).data
            if scores and scores[0].value == 1 and (scores[0].comment or "").strip():
                approved.append((item.object_id, scores[0].comment.strip()))
        if len(items) < 100:
            break
        page += 1
    return approved


ROLES = {"human": "user", "ai": "assistant"}


def parsed_inputs(observations: list[Any]) -> list[dict[str, Any]]:
    """Return observation inputs in start order. Langfuse v4 serialises them as JSON."""
    inputs = []
    for observation in sorted(observations, key=lambda item: item.start_time):
        data = observation.input
        if isinstance(data, str):
            try:
                data = json.loads(data)
            except ValueError:
                continue
        if isinstance(data, dict):
            inputs.append(data)
    return inputs


def candidate(trace_id: str, observations: list[Any], answer: str) -> dict[str, Any]:
    inputs = [
        data
        for data in parsed_inputs(observations)
        if isinstance(data.get("question"), str)
    ]
    if not inputs:
        raise ValueError("The trace has no graph input with a question")
    # The graph input holds the question; the first node sees earlier turns from
    # the thread checkpoint as LangChain messages.
    messages = next(
        (data["messages"] for data in inputs if isinstance(data.get("messages"), list)),
        [],
    )
    history = [
        {"role": ROLES[message["type"]], "content": message["content"]}
        for message in messages
        if isinstance(message, dict)
        and message.get("type") in ROLES
        and isinstance(message.get("content"), str)
    ]
    return {
        "id": f"feedback-{hashlib.sha256(trace_id.encode()).hexdigest()[:16]}",
        "question": inputs[0]["question"],
        "reference_answer": answer,
        "slice": "follow-up" if history else "factoid",
        "split": "dev",
        "expected_sources": [],
        "source_chunk_ids": [],
        "review_status": "pending",
        "generation": {"method": "negative-feedback", "trace_id": trace_id},
        **({"history": history} if history else {}),
    }


def export(output: Path) -> int:
    langfuse = client()
    rows = []
    for trace_id, answer in completed_traces(langfuse):
        observations = langfuse.api.observations.get_many(
            trace_id=trace_id, fields=FIELDS, limit=100
        ).data
        rows.append(candidate(trace_id, observations, answer))
    output.parent.mkdir(exist_ok=True, parents=True)
    output.write_text(
        "".join(json.dumps(row, ensure_ascii=False) + "\n" for row in rows),
        encoding="utf-8",
    )
    return len(rows)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    print(f"Exported {export(args.output)} reviewed feedback candidates")


if __name__ == "__main__":
    main()
