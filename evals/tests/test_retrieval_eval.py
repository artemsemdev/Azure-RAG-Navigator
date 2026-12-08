import pytest

from evals.retrieval_eval import retrieval_scores, reviewed_qrels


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


def test_reviewed_qrels_keep_graded_labels_and_grade_cited_sections() -> None:
    graded = {"legacy": [{"file": "a.md", "section": "One", "grade": 1}]}
    rows = [
        {"id": "legacy", "expected_sources": ["a.md"]},
        {
            "id": "new",
            "expected_sources": ["b.md"],
            "source_sections": [{"file": "b.md", "section": "Two"}] * 2,
        },
        {"id": "unanswerable", "expected_sources": []},
    ]
    assert reviewed_qrels(rows, graded) == {
        "legacy": graded["legacy"],
        "new": [{"file": "b.md", "section": "Two", "grade": 2}],
    }
    with pytest.raises(ValueError, match="no cited sections"):
        reviewed_qrels([{"id": "bare", "expected_sources": ["c.md"]}], {})
