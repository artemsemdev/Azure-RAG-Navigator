import pytest

from evals.ablation import RETRIEVAL_METRICS, bootstrap_delta, retrieval_scorecard


def test_bootstrap_uses_paired_examples_and_reproducible_resampling() -> None:
    baseline = {"a": 0.0, "b": 0.0, "c": 1.0}
    candidate = {"c": 1.0, "b": 1.0, "a": 1.0}
    interval = bootstrap_delta(baseline, candidate)
    assert interval["delta"] == 2 / 3
    assert interval["ci_lower"] <= interval["delta"] <= interval["ci_upper"]
    assert interval == bootstrap_delta(baseline, candidate)
    with pytest.raises(ValueError, match="matching"):
        bootstrap_delta(baseline, {"a": 0, "b": 0, "different": 1})


def test_retrieval_scorecard_pairs_each_metric_with_current() -> None:
    def report(ndcg: list[float]) -> dict:
        return {
            "index_version": "v",
            "metrics": {"ndcg_at_10": sum(ndcg) / len(ndcg)},
            "results": [
                {"id": f"q{index}", "scores": dict.fromkeys(RETRIEVAL_METRICS, value)}
                for index, value in enumerate(ndcg)
            ],
        }

    rows = retrieval_scorecard(
        {"current": report([0.2, 0.4, 0.6]), "binary": report([0.3, 0.5, 0.7])}
    )
    assert rows["current"]["paired"]["ndcg_at_10"]["delta"] == 0
    delta = rows["binary"]["paired"]["mrr"]
    assert delta["delta"] == pytest.approx(0.1)
    assert delta["ci_lower"] == pytest.approx(0.1)
