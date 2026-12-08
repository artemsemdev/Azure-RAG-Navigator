import asyncio
from collections.abc import Awaitable, Callable, Mapping
from typing import TypeVar
from uuid import uuid4

import httpx
from langchain_core.messages import ToolMessage
from langchain_core.tools import BaseTool
from langchain_mcp_adapters.client import MultiServerMCPClient
from langchain_mcp_adapters.sessions import StreamableHttpConnection
from pydantic import BaseModel

from rag_agent.api.contracts import (
    GetChunkInput,
    GetChunkOutput,
    ListDocumentsInput,
    ListDocumentsOutput,
    SearchKnowledgeBaseInput,
    SearchKnowledgeBaseOutput,
)
from rag_agent.settings import Settings
from rag_agent.trace_context import knowledge_http_client

REQUIRED_TOOLS = frozenset({"search_knowledge_base", "get_chunk", "list_documents"})
LOCAL_HOSTS = frozenset({"127.0.0.1", "localhost", "[::1]"})
Output = TypeVar("Output", bound=BaseModel)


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
    def __init__(self, tools: Mapping[str, BaseTool], timeout: float = 10) -> None:
        missing = REQUIRED_TOOLS.difference(tools)
        if missing:
            raise RuntimeError(
                f"Knowledge MCP is missing required tools: {', '.join(sorted(missing))}"
            )
        self._tools = {name: tools[name] for name in REQUIRED_TOOLS}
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
        tools = await _call(lambda: client.get_tools(server_name="knowledge"), timeout)
        return cls({tool.name: tool for tool in tools}, timeout)

    async def _invoke(self, name: str, request: BaseModel, output: type[Output]) -> Output:
        async def invoke() -> object:
            return await self._tools[name].ainvoke(
                {
                    "type": "tool_call",
                    "id": uuid4().hex,
                    "name": name,
                    "args": request.model_dump(mode="json", by_alias=True, exclude_none=True),
                }
            )

        response = await _call(invoke, self._timeout)
        if not isinstance(response, ToolMessage) or response.status != "success":
            raise RuntimeError(f"Knowledge MCP call failed: {name}")
        artifact = response.artifact
        if not isinstance(artifact, dict) or "structured_content" not in artifact:
            raise RuntimeError(f"Knowledge MCP response is missing structured content: {name}")
        return output.model_validate(artifact["structured_content"])

    async def search(self, request: SearchKnowledgeBaseInput) -> SearchKnowledgeBaseOutput:
        return await self._invoke("search_knowledge_base", request, SearchKnowledgeBaseOutput)

    async def get_chunk(self, request: GetChunkInput) -> GetChunkOutput:
        return await self._invoke("get_chunk", request, GetChunkOutput)

    async def list_documents(self, request: ListDocumentsInput) -> ListDocumentsOutput:
        return await self._invoke("list_documents", request, ListDocumentsOutput)
