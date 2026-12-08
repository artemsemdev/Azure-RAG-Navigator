import pytest

from evals.ablation import bootstrap_delta


def test_bootstrap_uses_paired_examples_and_reproducible_resampling() -> None:
    baseline = {"a": 0.0, "b": 0.0, "c": 1.0}
    candidate = {"c": 1.0, "b": 1.0, "a": 1.0}
    interval = bootstrap_delta(baseline, candidate)
    assert interval["delta"] == 2 / 3
    assert interval["ci_lower"] <= interval["delta"] <= interval["ci_upper"]
    assert interval == bootstrap_delta(baseline, candidate)
    with pytest.raises(ValueError, match="matching"):
        bootstrap_delta(baseline, {"a": 0, "b": 0, "different": 1})
