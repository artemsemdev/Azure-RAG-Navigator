import json
import logging

from opentelemetry import trace
from opentelemetry.sdk.trace import TracerProvider

from rag_agent.main import JsonFormatter


def test_security_log_carries_the_event_name_and_current_trace() -> None:
    provider = TracerProvider()
    with provider.get_tracer(__name__).start_as_current_span("fixture") as span:
        record = logging.LogRecord(
            "fixture", logging.WARNING, __file__, 1, "Fixture event", (), None
        )
        setattr(record, "security.event", "tool_denied")
        payload = json.loads(JsonFormatter().format(record))
        assert payload["security.event"] == "tool_denied"
        assert payload["trace_id"] == f"{span.get_span_context().trace_id:032x}"
        assert trace.get_current_span() is span
    provider.shutdown()
