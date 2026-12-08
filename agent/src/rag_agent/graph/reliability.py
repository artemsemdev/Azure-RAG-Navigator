from typing import cast

import httpx
from langgraph.types import RetryPolicy  # pyright: ignore[reportMissingTypeStubs]
from ollama import ResponseError
from openai import APIConnectionError, APIStatusError

from rag_agent.graph.state import AgentState

TRANSIENT_STATUS = frozenset({429, 500, 502, 503, 504})


class BudgetExceeded(RuntimeError):
    pass


def retryable(error: Exception) -> bool:
    if isinstance(error, ExceptionGroup):
        group = cast(ExceptionGroup[Exception], error)
        return all(retryable(item) for item in group.exceptions)
    if isinstance(error, httpx.HTTPStatusError):
        return error.response.status_code in TRANSIENT_STATUS
    if isinstance(error, (APIStatusError, ResponseError)):
        return error.status_code in TRANSIENT_STATUS
    return isinstance(error, (TimeoutError, httpx.TransportError, APIConnectionError))


def retry_policy() -> RetryPolicy:
    return RetryPolicy(initial_interval=0.25, max_interval=1, max_attempts=2, retry_on=retryable)


def budget_exhausted(state: AgentState) -> bool:
    usage = state.get("usage")
    if usage is None:
        return False

    cost = (
        usage.input_tokens * state.get("input_usd_per_million", 0)
        + usage.output_tokens * state.get("output_usd_per_million", 0)
    ) / 1_000_000
    return usage.input_tokens + usage.output_tokens >= state.get(
        "token_budget", 15000
    ) or cost >= state.get("cost_budget_usd", 0.10)
