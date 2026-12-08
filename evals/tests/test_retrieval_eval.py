import pytest

from evals.retrieval_eval import retrieval_scores


def test_graded_relevance_is_counted_once_per_section() -> None:
    irrelevant = ("unrelated.md", "Irrelevant")
    first = ("runbook.md", "Procedure")
    second = ("postmortem.md", "Cause")
    ranking = [irrelevant, first, first, irrelevant, irrelevant, second]
    scores = retrieval_scores(ranking, {first: 1, second: 2})
    assert scores["recall_at_5"] == 0.5
    assert scores["recall_at_10"] == scores["recall_at_50"] == 1
    assert scores["precision_at_5"] == 0.2
    assert scores["mrr"] == 0.5
    assert 0 < scores["ndcg_at_10"] < 1
    assert retrieval_scores([second, first], {first: 1, second: 2})["ndcg_at_10"] == 1
    with pytest.raises(ValueError, match="at least one relevant"):
        retrieval_scores(ranking, {irrelevant: 0})
