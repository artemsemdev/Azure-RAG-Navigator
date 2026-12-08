from time import perf_counter
from unittest.mock import AsyncMock, patch

from fastapi.testclient import TestClient
from pydantic import AnyHttpUrl, SecretStr

from rag_agent.main import create_app
from rag_agent.settings import Settings
from rag_agent.tracing import make_mask


def test_langfuse_mask_redacts_credentials_and_hashes_contact_details() -> None:
    mask = make_mask("test-salt")
    email = "person@example.com"
    phone = "+1 (212) 555-0123"
    masked = mask(
        data={
            "query": f"{email} {phone} Bearer abc123 sk-lf-synthetic key",
            "chunks": [
                "postgresql://test:demo@localhost/db",
                "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJkZW1vIn0.signature",
            ],
            "caller_context": {"roles": ["administrator"]},
        }
    )
    assert masked["query"].count("[pii:") == 2
    assert masked["query"] == mask(data=f"{email} {phone} Bearer abc123 sk-lf-synthetic key")
    assert masked["chunks"] == ["[redacted]", "[redacted]"]
    assert masked["caller_context"] == "[redacted]"
    assert all(
        value not in repr(masked)
        for value in (email, phone, "abc123", "synthetic", "administrator")
    )
    assert make_mask("test-salt", hide_payloads=True)(data={"answer": "test"}) == "[hidden]"


def test_unreachable_langfuse_does_not_delay_or_fail_a_run() -> None:
    settings = Settings(
        ragnav_mode="offline",
        knowledge_endpoint=AnyHttpUrl("http://127.0.0.1:1"),
        langfuse_host=AnyHttpUrl("http://127.0.0.1:1"),
        langfuse_public_key=SecretStr("pk-lf-unreachable-fixture"),
        langfuse_secret_key=SecretStr("sk-lf-unreachable-fixture"),
        langfuse_mask_salt=SecretStr("mask-fixture"),
        langfuse_tracing_enabled=True,
    )
    with (
        patch("rag_agent.main.KnowledgeTools.connect", new=AsyncMock()),
        TestClient(create_app(settings), client=("127.0.0.1", 5001)) as client,
    ):
        thread = client.post("/v1/threads").json()["threadId"]
        started = perf_counter()
        response = client.post(f"/v1/threads/{thread}/runs", json={"question": "Hello"})
        assert perf_counter() - started < 2
        assert response.status_code == 200
        assert response.json()["route"] == "chitchat"
        assert len(response.json()["traceId"]) == 32
