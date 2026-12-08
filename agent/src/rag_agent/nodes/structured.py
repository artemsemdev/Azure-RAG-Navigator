from dataclasses import dataclass

from langchain_core.language_models import BaseChatModel
from langchain_core.language_models.fake_chat_models import GenericFakeChatModel
from langchain_core.messages import AIMessage, BaseMessage
from pydantic import BaseModel

from rag_agent.api.contracts import Usage
from rag_agent.offline import OfflineChatModel


@dataclass(frozen=True)
class ModelResult[T: BaseModel]:
    value: T
    usage: Usage


def tally(*usages: Usage | None) -> Usage:
    rows = [usage for usage in usages if usage is not None]
    return Usage(
        input_tokens=sum(usage.input_tokens for usage in rows),
        output_tokens=sum(usage.output_tokens for usage in rows),
        cached_input_tokens=sum(usage.cached_input_tokens or 0 for usage in rows),
        model_calls=sum(usage.model_calls for usage in rows),
        tool_calls=sum(usage.tool_calls or 0 for usage in rows),
    )


async def ask[T: BaseModel](
    model: BaseChatModel, schema: type[T], messages: list[BaseMessage]
) -> ModelResult[T]:
    if isinstance(model, OfflineChatModel):
        return ModelResult(
            model.structured_reply(schema, messages),
            Usage(input_tokens=0, output_tokens=0, model_calls=0),
        )
    if isinstance(model, GenericFakeChatModel):
        message = await model.ainvoke(messages)
        value = schema.model_validate_json(message.text)
    else:
        response = await model.with_structured_output(schema, include_raw=True).ainvoke(messages)
        if not isinstance(response, dict) or response.get("parsed") is None:
            raise ValueError(f"The model could not produce {schema.__name__}.")
        value = schema.model_validate(response["parsed"])
        message = response.get("raw")
    counts = message.usage_metadata if isinstance(message, AIMessage) else None
    return ModelResult(
        value,
        Usage(
            input_tokens=counts["input_tokens"] if counts else 0,
            output_tokens=counts["output_tokens"] if counts else 0,
            cached_input_tokens=(
                counts.get("input_token_details", {}).get("cache_read", 0) if counts else 0
            ),
            model_calls=1,
        ),
    )
