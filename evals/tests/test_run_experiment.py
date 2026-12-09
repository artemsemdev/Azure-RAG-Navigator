import httpx
import pytest

from evals import run_experiment
from evals.metrics import score_example


def client(statuses: list[int]) -> httpx.Client:
    def handle(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/threads":
            return httpx.Response(200, json={"threadId": "thread"})
        status = statuses.pop(0)
        if status != 200:
            return httpx.Response(status, text="agent failed")
        return httpx.Response(200, json={"answer": "ok", "status": "answered"})

    return httpx.Client(transport=httpx.MockTransport(handle))


@pytest.fixture(autouse=True)
def agent(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("EVAL_AGENT_ENDPOINT", "https://127.0.0.1:5001")
    monkeypatch.setenv("AGENT_API_TOKEN", "token")


def test_transient_server_errors_are_retried() -> None:
    answer = run_experiment.answer_or_failure(
        client([500, 200]), "agentic", {"question": "q"}
    )

    assert answer["answer"] == "ok"


def test_lasting_server_error_scores_as_a_failed_answer() -> None:
    answer = run_experiment.answer_or_failure(
        client([500, 502, 500]), "agentic", {"question": "q"}
    )

    assert answer["status"] == "error"
    assert answer["retrievedChunks"] == [] and answer["citations"] == []
    assert "HTTP 500" in answer["error"]
    scores = score_example({"expected_sources": ["a.md"]}, answer)
    assert scores["source_recall_at_5"] == 0.0 and scores["tokens_per_run"] is None


def test_client_errors_are_not_masked() -> None:
    with pytest.raises(httpx.HTTPStatusError):
        run_experiment.answer_or_failure(client([401]), "agentic", {"question": "q"})
