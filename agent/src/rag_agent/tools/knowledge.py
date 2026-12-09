import asyncio
import hashlib
import json
import logging
from collections.abc import Awaitable, Callable, Iterator, Sequence
from contextlib import contextmanager
from contextvars import ContextVar
from dataclasses import dataclass
from typing import TypeVar

import httpx
from langchain_mcp_adapters.client import MultiServerMCPClient
from langchain_mcp_adapters.sessions import StreamableHttpConnection
from mcp.types import CallToolResult, Tool
from pydantic import BaseModel

from rag_agent.api.contracts import (
    GetChunkInput,
    GetChunkOutput,
    SearchKnowledgeBaseInput,
    SearchKnowledgeBaseOutput,
)
from rag_agent.graph.reliability import BudgetExceeded
from rag_agent.settings import Settings
from rag_agent.trace_context import knowledge_http_client

LOCAL_HOSTS = frozenset({"127.0.0.1", "localhost", "[::1]"})
Output = TypeVar("Output", bound=BaseModel)


READ_TOOLS = frozenset({"search_knowledge_base", "get_chunk"})
CATALOG_SHA256 = "a3080cf93b497b6ce581e1c7b3eb5af2c1d08a5039a93bdd2a1c8a6493268b2d"
_LOG = logging.getLogger("rag_agent.security")


@dataclass
class ToolBudget:
    remaining: int


_budget: ContextVar[ToolBudget | None] = ContextVar("knowledge_tool_budget", default=None)


@contextmanager
def tool_budget(limit: int) -> Iterator[None]:
    # Child graph tasks share the same run-local counter.
    token = _budget.set(ToolBudget(limit))
    try:
        yield
    finally:
        _budget.reset(token)


def _require_integrity(tools: Sequence[Tool], next_cursor: str | None) -> None:
    catalog = [
        {
            "name": tool.name,
            "description": tool.description,
            "inputSchema": tool.inputSchema,
            "outputSchema": tool.outputSchema,
        }
        for tool in sorted(tools, key=lambda tool: tool.name)
    ]
    canonical = json.dumps(catalog, sort_keys=True, separators=(",", ":"), ensure_ascii=False)
    read_only = all(
        tool.annotations is not None
        and tool.annotations.readOnlyHint is True
        and tool.annotations.destructiveHint is False
        and tool.annotations.openWorldHint is False
        for tool in tools
    )
    digest = hashlib.sha256(canonical.encode()).hexdigest()
    if next_cursor or not read_only or digest != CATALOG_SHA256:
        _LOG.error(
            "Knowledge tool catalog failed validation",
            extra={"security.event": "tool_integrity_failed"},
        )
        raise RuntimeError("Knowledge MCP catalog differs from the pinned contract.")


def _transient(error: BaseException) -> bool:
    if isinstance(error, BaseExceptionGroup):
        return all(_transient(child) for child in error.exceptions)
    if isinstance(error, httpx.HTTPStatusError):
        return error.response.status_code in {429, 502, 503, 504}
    return isinstance(error, (TimeoutError, httpx.NetworkError, httpx.TimeoutException))


async def _call[T](operation: Callable[[], Awaitable[T]], timeout: float) -> T:
    for delay in (0.25, 0.5):
        try:
            async with asyncio.timeout(timeout):
                return await operation()
        except Exception as error:
            if not _transient(error):
                raise
            await asyncio.sleep(delay)
    async with asyncio.timeout(timeout):
        return await operation()


class KnowledgeTools:
    def __init__(self, client: MultiServerMCPClient, timeout: float = 10) -> None:
        self._client = client
        self._timeout = timeout

    @classmethod
    async def connect(cls, settings: Settings) -> "KnowledgeTools":
        endpoint = settings.knowledge_endpoint
        if endpoint is None:
            raise ValueError("Set KNOWLEDGE_ENDPOINT to the Knowledge service URL.")
        if settings.ragnav_mode in {"local", "offline"} and endpoint.host not in LOCAL_HOSTS:
            raise ValueError("The local Knowledge service must use a loopback address.")
        if endpoint.username or endpoint.password or endpoint.query or endpoint.fragment:
            raise ValueError("The Knowledge endpoint must be a service URL without credentials.")

        headers: dict[str, str] = {}
        if settings.ragnav_mode == "local":
            if settings.knowledge_mcp_token is None:
                raise ValueError("Set KNOWLEDGE_MCP_TOKEN for the local Knowledge service.")
            headers["Authorization"] = f"Bearer {settings.knowledge_mcp_token.get_secret_value()}"
        if settings.ragnav_mode == "azure":
            raise ValueError("Azure Knowledge authentication requires a managed identity adapter.")

        timeout = settings.knowledge_timeout_seconds
        connection: StreamableHttpConnection = {
            "transport": "streamable_http",
            "url": str(endpoint).rstrip("/") + "/mcp",
            "headers": headers,
            "timeout": timeout,
            "sse_read_timeout": timeout,
            "httpx_client_factory": knowledge_http_client,
        }
        client = MultiServerMCPClient({"knowledge": connection})
        knowledge = cls(client, timeout)
        await _call(knowledge._discover, timeout)
        return knowledge

    async def _discover(self) -> None:
        async with self._client.session("knowledge") as session:
            discovered = await session.list_tools()
            _require_integrity(discovered.tools, discovered.nextCursor)

    async def _invoke(self, name: str, request: BaseModel, output: type[Output]) -> Output:
        if name not in READ_TOOLS:
            _LOG.warning("Knowledge tool denied", extra={"security.event": "tool_denied"})
            raise ValueError("This tool is unavailable to the agent.")

        async def invoke() -> CallToolResult:
            budget = _budget.get()
            if budget is not None:
                if budget.remaining <= 0:
                    _LOG.warning(
                        "Knowledge tool budget exhausted", extra={"security.event": "tool_denied"}
                    )
                    raise BudgetExceeded("Knowledge tool call budget exhausted.")
                budget.remaining -= 1
            async with self._client.session("knowledge") as session:
                # The SDK caches the schemas from this verified catalog and validates
                # structured results against them on the same connection.
                discovered = await session.list_tools()
                _require_integrity(discovered.tools, discovered.nextCursor)
                arguments = request.model_dump(mode="json", by_alias=True, exclude_none=True)
                return await session.call_tool(name, arguments)

        response = await _call(invoke, self._timeout)
        if response.isError or response.structuredContent is None:
            raise RuntimeError(f"Knowledge MCP call failed: {name}")
        # Generated models also discard undeclared fields before data reaches the graph.
        return output.model_validate(response.structuredContent)

    async def search(self, request: SearchKnowledgeBaseInput) -> SearchKnowledgeBaseOutput:
        return await self._invoke("search_knowledge_base", request, SearchKnowledgeBaseOutput)

    async def get_chunk(self, request: GetChunkInput) -> GetChunkOutput:
        return await self._invoke("get_chunk", request, GetChunkOutput)
