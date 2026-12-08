import pytest

from evals.metrics import aggregate, percentile, score_example

RUN = {
    "status": "answered",
    "durationMs": 100,
    "usage": {"inputTokens": 12, "outputTokens": 8},
}


def document(name: str, chunk: str, source: str) -> dict[str, str]:
    return {"fileName": name, "chunkId": chunk, "sourceId": source}


def test_score_separates_retrieval_coverage_citation_identity_and_precision() -> None:
    retrieved = [
        document("a.md", "chunk-1", "a"),
        document("a.md", "chunk-2", "a"),
        document("b.md", "chunk-1", "b"),
    ]
    result = RUN | {
        "retrievedChunks": retrieved,
        "citations": [retrieved[0], document("c.md", "chunk-1", "c")],
    }
    scores = score_example({"expected_sources": ["a.md", "b.md"]}, result, k=2)
    assert scores == {
        "source_recall_at_2": 0.5,
        "citation_validity": 0.0,
        "citation_precision": 0.5,
        "refusal_accuracy": None,
        "latency_ms": 100.0,
        "tokens_per_run": 20.0,
    }


def test_refusal_excludes_irrelevant_scores_and_requires_no_citations() -> None:
    abstained = RUN | {"status": "abstained", "retrievedChunks": [], "citations": []}
    scores = score_example({"expected_sources": []}, abstained)
    assert scores["refusal_accuracy"] == 1.0
    assert scores["source_recall_at_5"] is None
    assert scores["citation_validity"] is None
    with pytest.raises(ValueError, match="retrievedChunks"):
        score_example({"expected_sources": ["a.md"]}, RUN)


def test_aggregates_measure_quantiles_and_ignore_inapplicable_values() -> None:
    assert aggregate(
        [{"latency_ms": 20, "precision": None}, {"latency_ms": 80, "precision": 1}]
    ) == {
        "latency_ms": 50,
        "precision": 1,
        "latency_p50": 50,
        "latency_p95": 77,
    }
    assert percentile([30], 0.95) == 30
