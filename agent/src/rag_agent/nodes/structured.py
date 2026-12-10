from dataclasses import dataclass

from langchain_core.language_models import BaseChatModel
from langchain_core.language_models.fake_chat_models import GenericFakeChatModel
from langchain_core.messages import AIMessage, BaseMessage
from langchain_core.runnables import RunnableConfig
from pydantic import BaseModel

from rag_agent.api.contracts import ModelTierUsage, TierUsage, Usage
from rag_agent.model_usage import model_usage
from rag_agent.offline import OfflineChatModel


@dataclass(frozen=True)
class ModelResult[T: BaseModel]:
    value: T
    usage: Usage


def tally(*usages: Usage | None) -> Usage:
    rows = [usage for usage in usages if usage is not None]
    tiers = [usage.tiers for usage in rows if usage.tiers is not None]
    by_tier = (
        TierUsage(
            fast=_combine([tier.fast for tier in tiers if tier.fast is not None]),
            reasoning=_combine([tier.reasoning for tier in tiers if tier.reasoning is not None]),
        )
        if tiers
        else None
    )
    return Usage(
        tiers=by_tier,
        input_tokens=sum(usage.input_tokens for usage in rows),
        output_tokens=sum(usage.output_tokens for usage in rows),
        cached_input_tokens=sum(usage.cached_input_tokens or 0 for usage in rows),
        model_calls=sum(usage.model_calls for usage in rows),
        tool_calls=sum(usage.tool_calls or 0 for usage in rows),
    )


def _combine(rows: list[ModelTierUsage]) -> ModelTierUsage | None:
    if not rows:
        return None
    return ModelTierUsage(
        input_tokens=sum(row.input_tokens for row in rows),
        output_tokens=sum(row.output_tokens for row in rows),
        model_calls=sum(row.model_calls for row in rows),
    )


async def ask[T: BaseModel](
    model: BaseChatModel,
    schema: type[T],
    messages: list[BaseMessage],
    *,
    config: RunnableConfig | None = None,
) -> ModelResult[T]:
    if isinstance(model, OfflineChatModel):
        return ModelResult(
            model.structured_reply(schema, messages),
            Usage(input_tokens=0, output_tokens=0, model_calls=0),
        )
    tier = (model.metadata or {}).get("tier")
    observed = model_usage.get()
    if observed is not None:
        observed.unreported_calls += 1
    if isinstance(model, GenericFakeChatModel):
        message = await model.ainvoke(messages, config=config)
        if observed is not None:
            observed.observe(message, tier, schema.__name__)
        value = schema.model_validate_json(message.text)
    else:
        response = await model.with_structured_output(schema, include_raw=True).ainvoke(
            messages, config=config
        )
        message = response.get("raw") if isinstance(response, dict) else None
        if observed is not None:
            observed.observe(message, tier, schema.__name__)
        if not isinstance(response, dict) or response.get("parsed") is None:
            raise ValueError(f"The model could not produce {schema.__name__}.")
        value = schema.model_validate(response["parsed"])
    counts = message.usage_metadata if isinstance(message, AIMessage) else None
    input_count = counts["input_tokens"] if counts else 0
    output_count = counts["output_tokens"] if counts else 0
    tier_counts = ModelTierUsage(
        input_tokens=input_count, output_tokens=output_count, model_calls=1
    )
    tiers = (
        TierUsage(reasoning=tier_counts)
        if tier == "reasoning"
        else TierUsage(fast=tier_counts)
        if tier == "fast"
        else None
    )
    return ModelResult(
        value,
        Usage(
            tiers=tiers,
            input_tokens=input_count,
            output_tokens=output_count,
            cached_input_tokens=(
                counts.get("input_token_details", {}).get("cache_read", 0) if counts else 0
            ),
            model_calls=1,
        ),
    )
