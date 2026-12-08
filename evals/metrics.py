"""Deterministic per-example scores and experiment aggregates."""

import math
from collections import defaultdict
from collections.abc import Iterable, Mapping, Sequence
from statistics import mean
from typing import Any


def _rate(numerator: int, denominator: int) -> float | None:
    return numerator / denominator if denominator else None


def score_example(
    example: Mapping[str, Any], result: Mapping[str, Any], *, k: int = 5
) -> dict[str, float | None]:
    if k < 1:
        raise ValueError("Recall k must be positive")
    if "retrievedChunks" not in result:
        raise ValueError(
            "Evaluation requires an authorized response with retrievedChunks"
        )
    expected = set(example["expected_sources"])
    retrieved = result["retrievedChunks"]
    citations = result["citations"]
    retrieved_keys = {(chunk["sourceId"], chunk["chunkId"]) for chunk in retrieved}
    retrieved_files = {chunk["fileName"] for chunk in retrieved[:k]}
    cited_files = {citation["fileName"] for citation in citations}
    abstained = result["status"] == "abstained"
    citation_validity = (
        float(
            all(
                (citation["sourceId"], citation["chunkId"]) in retrieved_keys
                for citation in citations
            )
        )
        if citations
        else 0.0
        if expected and not abstained
        else None
    )
    usage = result.get("usage")
    return {
        f"source_recall_at_{k}": _rate(len(expected & retrieved_files), len(expected)),
        "citation_validity": citation_validity,
        "citation_precision": _rate(len(expected & cited_files), len(cited_files)),
        "refusal_accuracy": float(abstained and not citations)
        if not expected
        else None,
        "latency_ms": float(result["durationMs"]),
        "tokens_per_run": float(usage["inputTokens"] + usage["outputTokens"])
        if usage is not None
        else None,
    }


def percentile(values: Sequence[float], rank: float) -> float:
    if not values or not 0 <= rank <= 1:
        raise ValueError("Percentile requires observations and a rank in [0, 1]")
    ordered = sorted(values)
    offset = (len(ordered) - 1) * rank
    lower, upper = math.floor(offset), math.ceil(offset)
    return ordered[lower] + (ordered[upper] - ordered[lower]) * (offset - lower)


def aggregate(rows: Iterable[Mapping[str, float | None]]) -> dict[str, float]:
    values: defaultdict[str, list[float]] = defaultdict(list)
    for row in rows:
        for name, value in row.items():
            if value is not None:
                values[name].append(value)
    result = {name: mean(scores) for name, scores in sorted(values.items())}
    if latencies := values.get("latency_ms"):
        result["latency_p50"] = percentile(latencies, 0.5)
        result["latency_p95"] = percentile(latencies, 0.95)
    return result
