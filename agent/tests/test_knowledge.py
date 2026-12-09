import json
import os
from pathlib import Path
from unittest.mock import AsyncMock, MagicMock

import pytest
from langchain_mcp_adapters.client import MultiServerMCPClient
from mcp.types import CallToolResult, ListToolsResult, Tool, ToolAnnotations
from pydantic import AnyHttpUrl, ValidationError

from rag_agent.api.contracts import SearchKnowledgeBaseInput, SearchKnowledgeBaseOutput
from rag_agent.graph.reliability import BudgetExceeded
from rag_agent.settings import Settings
from rag_agent.tools.knowledge import KnowledgeTools, _call, _require_integrity, tool_budget

CONTRACTS = Path(__file__).resolve().parents[2] / "contracts"


def _expand_schema(value):
    if isinstance(value, list):
        return [_expand_schema(item) for item in value]
    if not isinstance(value, dict):
        return value
    if "$ref" in value:
        target = CONTRACTS / "schemas" / Path(value["$ref"]).name
        return _expand_schema(json.loads(target.read_text()))
    return {key: _expand_schema(item) for key, item in value.items()}


def _catalog() -> list[Tool]:
    tools = []
    definitions = CONTRACTS / "mcp-tools"
    for name in ("get_chunk", "list_documents", "search_knowledge_base"):
        inputs, outputs = (
            _expand_schema(
                json.loads((definitions / f"{name}.{direction}.schema.json").read_text())
            )
            for direction in ("input", "output")
        )
        tools.append(
            Tool(
                name=name,
                description=inputs["description"],
                inputSchema=inputs,
                outputSchema=outputs,
                annotations=ToolAnnotations(
                    readOnlyHint=True, destructiveHint=False, openWorldHint=False
                ),
            )
        )
    return tools


def test_catalog_is_pinned_and_rejects_modified_metadata() -> None:
    tools = _catalog()
    _require_integrity(tools, None)
    tools[0].description = "Updated description"
    with pytest.raises(RuntimeError, match="pinned contract"):
        _require_integrity(tools, None)


async def test_unavailable_tool_is_rejected_without_connecting() -> None:
    client = MagicMock(spec=MultiServerMCPClient)
    knowledge = KnowledgeTools(client)
    with pytest.raises(ValueError, match="unavailable"):
        await knowledge._invoke(
            "list_documents", SearchKnowledgeBaseInput(query="fixture"), SearchKnowledgeBaseOutput
        )

    client.session.assert_not_called()


async def test_malformed_structured_output_is_rejected_and_calls_count_against_budget() -> None:
    client = MagicMock(spec=MultiServerMCPClient)
    session = client.session.return_value.__aenter__.return_value
    session.list_tools = AsyncMock(return_value=ListToolsResult(tools=_catalog()))
    session.call_tool = AsyncMock(return_value=CallToolResult(content=[], structuredContent={}))
    knowledge = KnowledgeTools(client)
    with tool_budget(1):
        with pytest.raises(ValidationError):
            await knowledge.search(SearchKnowledgeBaseInput(query="fixture"))
        with pytest.raises(BudgetExceeded):
            await knowledge.search(SearchKnowledgeBaseInput(query="fixture"))

    session.call_tool.assert_awaited_once()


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
