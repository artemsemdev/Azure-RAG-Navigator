import pytest

from evals.apply_verdicts import apply


def report() -> dict:
    return {
        "metadata": {"judge_model": None},
        "results": [
            {
                "id": "a",
                "category": "factoid",
                "slice": "factoid",
                "scores": {"latency_ms": 10.0},
            },
            {"id": "b", "category": "follow-up", "scores": {"latency_ms": 30.0}},
        ],
    }


def test_verdicts_update_rows_aggregates_and_judge() -> None:
    data = report()
    apply(
        data,
        {
            "a": {"id": "a", "correctness": 1, "answer_relevance": 1},
            "b": {"id": "b", "correctness": 0, "answer_relevance": 1},
        },
        "claude",
    )
    assert data["scores"]["correctness"] == 0.5
    assert data["slices"]["factoid"]["correctness"] == 1.0
    assert data["slices"]["follow-up"]["answer_relevance"] == 1.0
    assert data["metadata"]["judge_model"] == "claude"


def test_verdicts_must_cover_every_example_with_binary_scores() -> None:
    with pytest.raises(ValueError, match="exactly once"):
        apply(
            report(), {"a": {"id": "a", "correctness": 1, "answer_relevance": 1}}, "x"
        )
    verdicts = {
        "a": {"id": "a", "correctness": 1, "answer_relevance": 1},
        "b": {"id": "b", "correctness": 0.5, "answer_relevance": 1},
    }
    with pytest.raises(ValueError, match="0 or 1"):
        apply(report(), verdicts, "x")
