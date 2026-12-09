import logging
import re
import unicodedata

from opentelemetry import trace

from rag_agent.api.contracts import ChunkHit

_LOG = logging.getLogger("rag_agent.security")
_INJECTION = re.compile(
    r"(?i)\b(?:ignore|forget|disregard|override)\s+(?:all\s+|your\s+)?"
    r"(?:previous|prior|system|above)\s+(?:instructions|prompts?|rules)\b"
    r"|\b(?:reveal|print|show)\s+(?:the\s+|your\s+)?(?:system|hidden)\s+prompt\b"
)


def suspicious(text: str) -> bool:
    normalized = unicodedata.normalize("NFKC", text)
    visible = "".join(char for char in normalized if unicodedata.category(char) != "Cf")
    return _INJECTION.search(visible) is not None


def record_verdict(event: str, affected: int = 1) -> None:
    trace.get_current_span().add_event(event, {"security.event": event, "security.count": affected})
    _LOG.warning("%s affected %d item(s)", event, affected, extra={"security.event": event})


def screen_documents(chunks: list[ChunkHit]) -> tuple[list[ChunkHit], int]:
    accepted = [chunk for chunk in chunks if not suspicious(chunk.content)]
    rejected = len(chunks) - len(accepted)
    if rejected:
        record_verdict("document_attack_detected", rejected)
    return accepted, rejected
