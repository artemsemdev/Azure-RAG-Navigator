import os

import pytest
from pydantic import AnyHttpUrl

from rag_agent.api.contracts import SearchKnowledgeBaseInput
from rag_agent.settings import Settings
from rag_agent.tools.knowledge import KnowledgeTools, _call


def test_rejects_missing_tools() -> None:
    with pytest.raises(RuntimeError, match="missing required tools"):
        KnowledgeTools({})


async def test_retries_a_transient_timeout() -> None:
    attempts = 0

    async def operation() -> str:
        nonlocal attempts
        attempts += 1
        if attempts == 1:
            raise TimeoutError
        return "ok"

    assert await _call(operation, 1) == "ok"
    assert attempts == 2


async def test_offline_knowledge_returns_database_runbook() -> None:
    endpoint = os.environ.get("RAGNAV_TEST_KNOWLEDGE_ENDPOINT")
    if not endpoint:
        pytest.skip("Set RAGNAV_TEST_KNOWLEDGE_ENDPOINT to run against offline Knowledge.")

    knowledge = await KnowledgeTools.connect(
        Settings(ragnav_mode="offline", knowledge_endpoint=AnyHttpUrl(endpoint))
    )
    result = await knowledge.search(
        SearchKnowledgeBaseInput(query="How do we fail over the database?", top=5)
    )
    assert any(chunk.file_name == "runbook-database-failover.md" for chunk in result.results)
