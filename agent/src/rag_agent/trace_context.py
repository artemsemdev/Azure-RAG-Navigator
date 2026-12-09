from collections.abc import Iterator
from contextlib import contextmanager
from contextvars import ContextVar

import httpx
from opentelemetry.context import Context, get_current
from opentelemetry.trace.propagation.tracecontext import TraceContextTextMapPropagator

from rag_agent.caller_context import HEADER, caller_context

_ASPIRE_CONTEXT: ContextVar[Context | None] = ContextVar("aspire_trace_context", default=None)
_PROPAGATOR = TraceContextTextMapPropagator()


@contextmanager
def preserve_aspire_context() -> Iterator[None]:
    token = _ASPIRE_CONTEXT.set(get_current())
    try:
        yield
    finally:
        _ASPIRE_CONTEXT.reset(token)


async def inject_trace_context(request: httpx.Request) -> None:
    # Langfuse uses its own observation tree. Knowledge is a child of the Aspire span.
    carrier: dict[str, str] = {}
    _PROPAGATOR.inject(carrier, context=_ASPIRE_CONTEXT.get())
    request.headers.update(carrier)
    if signed := caller_context.get():
        request.headers[HEADER] = signed


def knowledge_http_client(
    headers: dict[str, str] | None = None,
    timeout: httpx.Timeout | None = None,
    auth: httpx.Auth | None = None,
) -> httpx.AsyncClient:
    return httpx.AsyncClient(
        headers=headers,
        timeout=timeout or httpx.Timeout(30, read=300),
        auth=auth,
        event_hooks={"request": [inject_trace_context]},
    )
