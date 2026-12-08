import httpx
from opentelemetry.trace import NonRecordingSpan, SpanContext, TraceFlags, use_span

from rag_agent.trace_context import knowledge_http_client, preserve_aspire_context


async def test_mcp_request_uses_aspire_parent_under_langfuse_observation() -> None:
    aspire = NonRecordingSpan(SpanContext(1, 2, False, TraceFlags(1)))
    langfuse = NonRecordingSpan(SpanContext(1, 3, False, TraceFlags(1)))
    request = httpx.Request("POST", "http://127.0.0.1/mcp")
    async with knowledge_http_client() as client:
        with use_span(aspire), preserve_aspire_context(), use_span(langfuse):
            for hook in client.event_hooks["request"]:
                await hook(request)
    assert (
        request.headers["traceparent"] == "00-00000000000000000000000000000001-0000000000000002-01"
    )
    assert "baggage" not in request.headers
