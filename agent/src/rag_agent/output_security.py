import logging
import re
from collections.abc import Iterable
from secrets import token_hex

from rag_agent.api.contracts import Citation

_LOG = logging.getLogger("rag_agent.security")
CANARY = "rn_canary_" + token_hex(16)
CANARY_PATTERN = r"\brn_canary_[0-9a-f]{32}\b"
SECRET_PATTERN = (
    r"(?i)\bBearer\s+[^\s,;\"']+|\b(?:sk-lf-|pk-lf-|sk-(?:proj-)?)[\w-]+"
    r"|\beyJ[\w-]+\.eyJ[\w-]+\.[\w-]+"
    r"|\b(?:postgres(?:ql)?|redis|amqp|mongodb(?:\+srv)?)://[^\s\"']+"
    r"|\b(?:api[_ -]?key|password|token)\s*[:=]\s*[^\s,;\"']+"
)
_SECRETS = re.compile(SECRET_PATTERN)
_PII = re.compile(r"[\w.+-]+@[\w.-]+\.[a-zA-Z]{2,}|(?<!\w)\+?\d(?:[ ().-]*\d){7,14}(?!\w)")
_BLOCKED = "The answer was withheld by an output security control."


def has_private_content(output: str, instructions: Iterable[str] = ()) -> bool:
    folded = " ".join(output.casefold().split())
    if CANARY in folded:
        return True
    for message in instructions:
        for line in message.casefold().splitlines():
            words = line.split()
            segments = (" ".join(words[index : index + 12]) for index in range(len(words) - 11))
            if any(segment in folded for segment in segments):
                return True
    return False


def record_block() -> None:
    _LOG.warning("Private instructions withheld", extra={"security.event": "canary_triggered"})


def redact(text: str) -> str:
    return _PII.sub(
        "[redacted]",
        _SECRETS.sub("[redacted]", re.sub(CANARY_PATTERN, "[redacted]", text, flags=re.IGNORECASE)),
    )


def filter_answer(answer: str, citations: list[Citation]) -> tuple[str, list[Citation], bool]:
    fields = [answer, *(citation.quote for citation in citations)]
    if any(has_private_content(field) for field in fields):
        record_block()
        return _BLOCKED, [], True
    safe_answer = redact(answer)
    safe_citations = [
        citation.model_copy(update={"quote": redact(citation.quote)}) for citation in citations
    ]
    if safe_answer != answer or safe_citations != citations:
        _LOG.info("Sensitive answer data redacted", extra={"security.event": "output_redacted"})
    return safe_answer, safe_citations, False


def blocked_answer() -> str:
    return _BLOCKED
