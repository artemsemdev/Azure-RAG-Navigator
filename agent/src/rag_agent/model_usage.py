import logging
from contextvars import ContextVar
from dataclasses import dataclass

from langchain_core.messages import AIMessage

_LOG = logging.getLogger("rag_agent.model_usage")


@dataclass
class ObservedModelUsage:
    log_model_timings: bool = False
    input_tokens: int = 0
    output_tokens: int = 0
    unreported_calls: int = 0

    def observe(self, message: object, tier: object = None, schema: str = "") -> None:
        counts = message.usage_metadata if isinstance(message, AIMessage) else None
        if counts is not None:
            self.input_tokens += counts["input_tokens"]
            self.output_tokens += counts["output_tokens"]
            self.unreported_calls -= 1
        if self.log_model_timings and isinstance(message, AIMessage):
            durations = [
                message.response_metadata.get(key)
                for key in (
                    "total_duration",
                    "load_duration",
                    "prompt_eval_duration",
                    "eval_duration",
                )
            ]
            total, load, prompt, generate = durations
            if all(isinstance(value, int) for value in durations):
                _LOG.info(
                    "ollama.timing tier=%s schema=%s total_ns=%s load_ns=%s "
                    "prompt_ns=%s generate_ns=%s",
                    tier,
                    schema,
                    total,
                    load,
                    prompt,
                    generate,
                )


model_usage: ContextVar[ObservedModelUsage | None] = ContextVar("model_usage", default=None)
