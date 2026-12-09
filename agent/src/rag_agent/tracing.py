import hashlib
import hmac
import logging
import re
import subprocess
from collections.abc import Iterator
from contextlib import ExitStack, contextmanager, suppress
from typing import Any

from langfuse import Langfuse, propagate_attributes
from langfuse.langchain import CallbackHandler
from langfuse.types import MaskFunction, TraceContext
from opentelemetry.trace import get_current_span

from rag_agent.output_security import CANARY_PATTERN, SECRET_PATTERN
from rag_agent.settings import Settings

_LOG = logging.getLogger("rag_agent.tracing")
_CREDENTIAL = re.compile(SECRET_PATTERN + "|" + CANARY_PATTERN)
_PII = re.compile(r"[\w.+-]+@[\w.-]+\.[a-zA-Z]{2,}|(?<!\w)\+?\d(?:[ ().-]*\d){7,14}(?!\w)")
_PRIVATE_KEYS = frozenset(
    {"authorization", "cookies", "callercontext", "groups", "roles", "password", "apikey", "secret"}
)


def _hash(value: str, salt: str) -> str:
    return hmac.new(salt.encode(), value.encode(), hashlib.sha256).hexdigest()


def make_mask(salt: str, hide_payloads: bool = False) -> MaskFunction:
    def mask(*, data: Any, **_: Any) -> Any:
        if hide_payloads:
            return "[hidden]"
        if isinstance(data, str):
            value = _CREDENTIAL.sub("[redacted]", data)
            return _PII.sub(lambda match: f"[pii:{_hash(match[0], salt)[:16]}]", value)
        if isinstance(data, dict):
            return {
                key: "[redacted]"
                if re.sub(r"[^a-z]", "", str(key).lower()) in _PRIVATE_KEYS
                else mask(data=value)
                for key, value in data.items()
            }
        if isinstance(data, (list, tuple)):
            return [mask(data=value) for value in data]
        if data is None or isinstance(data, (bool, int, float)):
            return data
        # Never pass unknown objects to the SDK's automatic serialization.
        return "[hidden object]"

    return mask


class RunTracing:
    def __init__(self, client: Langfuse, settings: Settings, public_key: str, salt: str) -> None:
        self.client = client
        self.settings = settings
        self.public_key = public_key
        self.salt = salt
        self.git_sha = settings.git_sha
        if self.git_sha == "unknown":
            with suppress(OSError, subprocess.SubprocessError):
                self.git_sha = subprocess.check_output(
                    ["git", "rev-parse", "--verify", "HEAD"],
                    stderr=subprocess.DEVNULL,
                    text=True,
                    timeout=1,
                ).strip()

    @classmethod
    def configure(cls, settings: Settings) -> "RunTracing | None":
        if not settings.langfuse_tracing_enabled:
            return None
        if not all(
            (
                settings.langfuse_host,
                settings.langfuse_public_key,
                settings.langfuse_secret_key,
                settings.langfuse_mask_salt,
            )
        ):
            _LOG.warning(
                "Langfuse tracing is enabled without an endpoint, project keys or redaction salt"
            )
            return None
        assert settings.langfuse_host is not None
        assert (
            settings.langfuse_public_key
            and settings.langfuse_secret_key
            and settings.langfuse_mask_salt
        )
        if settings.ragnav_mode != "azure" and settings.langfuse_host.host not in {
            "127.0.0.1",
            "localhost",
            "[::1]",
        }:
            _LOG.warning("Local Langfuse tracing requires a loopback endpoint")
            return None
        endpoint = settings.langfuse_host
        if endpoint.username or endpoint.password or endpoint.query or endpoint.fragment:
            _LOG.warning("Langfuse endpoint must be a service URL without credentials")
            return None
        public_key = settings.langfuse_public_key.get_secret_value()
        salt = settings.langfuse_mask_salt.get_secret_value()
        try:
            client = Langfuse(
                base_url=str(endpoint).rstrip("/"),
                public_key=public_key,
                secret_key=settings.langfuse_secret_key.get_secret_value(),
                environment=settings.langfuse_environment,
                release=settings.git_sha,
                mask=make_mask(
                    salt, settings.langfuse_hide_payloads or settings.ragnav_mode == "azure"
                ),
                sample_rate=settings.langfuse_sample_rate,
                timeout=2,
            )
        except Exception:
            _LOG.warning("Langfuse tracing could not initialize")
            return None
        return cls(client, settings, public_key, salt)

    def record_security_verdicts(self, prompt_declined: bool, filtered_documents: int) -> None:
        try:
            self.client.update_current_span(
                metadata={
                    "security.prompt_declined": prompt_declined,
                    "security.filtered_chunks": filtered_documents,
                }
            )
        except Exception:
            _LOG.info("Could not record security verdicts in Langfuse")

    @contextmanager
    def observe(
        self, trace_id: str, thread_id: str, owner: str, route: str
    ) -> Iterator[CallbackHandler | None]:
        stack = ExitStack()
        callback = None
        try:
            parent = get_current_span().get_span_context()
            trace_context: TraceContext = {"trace_id": trace_id}
            if parent.is_valid:
                trace_context["parent_span_id"] = f"{parent.span_id:016x}"
            stack.enter_context(
                self.client.start_as_current_observation(
                    name="agent.run", trace_context=trace_context
                )
            )
            stack.enter_context(
                propagate_attributes(
                    user_id=_hash(owner, self.salt),
                    session_id=thread_id,
                    trace_name="agent.run",
                    metadata={
                        "environment": self.settings.langfuse_environment,
                        "app_version": self.settings.app_version,
                        "git_sha": self.git_sha,
                        "graph_version": "agentic-v1",
                        "route": route,
                        "mode": self.settings.ragnav_mode,
                    },
                    tags=[self.settings.ragnav_mode, route],
                )
            )
            callback = CallbackHandler(public_key=self.public_key)
        except Exception:
            _LOG.warning("Langfuse could not start a run observation")
        try:
            yield callback
        finally:
            try:
                stack.close()
            except Exception:
                _LOG.warning("Langfuse could not end a run observation")
