from collections.abc import Iterable, Iterator
from dataclasses import dataclass
from itertools import repeat
from typing import Literal

from azure.identity import DefaultAzureCredential, get_bearer_token_provider
from langchain_core.language_models import BaseChatModel
from langchain_core.language_models.fake_chat_models import GenericFakeChatModel
from langchain_core.messages import AIMessage
from langchain_ollama import ChatOllama
from langchain_openai import AzureChatOpenAI

from rag_agent.offline import OfflineChatModel
from rag_agent.settings import Settings

Tier = Literal["reasoning", "fast"]
AZURE_OPENAI_SCOPE = "https://cognitiveservices.azure.com/.default"
LOCAL_HOSTS = frozenset({"127.0.0.1", "localhost", "[::1]"})


@dataclass(frozen=True)
class ModelTiers:
    reasoning: BaseChatModel
    fast: BaseChatModel


def scripted_model(tier: Tier, replies: Iterable[AIMessage | str]) -> GenericFakeChatModel:
    return GenericFakeChatModel(
        messages=iter(replies), tags=[f"tier={tier}"], metadata={"tier": tier}
    )


def _offline_fast_replies() -> Iterator[str]:
    return repeat('{"intent":"knowledge_question","relevant":true,"reason":"offline fixture"}')


def create_models(settings: Settings) -> ModelTiers:
    if settings.ragnav_mode == "offline":
        return ModelTiers(
            reasoning=OfflineChatModel(
                messages=repeat("Offline demo response."),
                tags=["tier=reasoning"],
                metadata={"tier": "reasoning"},
            ),
            fast=OfflineChatModel(
                messages=_offline_fast_replies(), tags=["tier=fast"], metadata={"tier": "fast"}
            ),
        )

    if settings.ragnav_mode == "local":
        endpoint = settings.ollama_endpoint
        if endpoint.host not in LOCAL_HOSTS or any(
            (endpoint.username, endpoint.password, endpoint.query, endpoint.fragment)
        ):
            raise ValueError("OLLAMA_ENDPOINT must be an HTTP(S) loopback URL.")

        def local(tier: Tier, model: str, tokens: int) -> ChatOllama:
            return ChatOllama(
                base_url=str(endpoint),
                model=model,
                temperature=settings.model_temperature,
                num_predict=tokens,
                num_ctx=settings.model_context_window,
                reasoning=False if model == "qwen3" or model.startswith("qwen3:") else None,
                tags=[f"tier={tier}"],
                metadata={"tier": tier},
            )

        return ModelTiers(
            reasoning=local(
                "reasoning", settings.model_chat_reasoning, settings.model_reasoning_max_tokens
            ),
            fast=local("fast", settings.model_chat_fast, settings.model_fast_max_tokens),
        )

    endpoint = settings.azure_openai_endpoint
    reasoning_deployment = settings.azure_openai_reasoning_deployment
    fast_deployment = settings.azure_openai_fast_deployment
    if not endpoint or not reasoning_deployment or not fast_deployment:
        raise ValueError("The Azure model profile requires an endpoint and both deployments.")
    provider = get_bearer_token_provider(DefaultAzureCredential(), AZURE_OPENAI_SCOPE)

    def azure(tier: Tier, deployment: str, tokens: int) -> AzureChatOpenAI:
        return AzureChatOpenAI(
            azure_endpoint=str(endpoint),
            azure_deployment=deployment,
            api_version="2024-10-21",
            azure_ad_token_provider=provider,
            temperature=settings.model_temperature,
            max_completion_tokens=tokens,
            max_retries=0,
            tags=[f"tier={tier}"],
            metadata={"tier": tier},
        )

    return ModelTiers(
        reasoning=azure("reasoning", reasoning_deployment, settings.model_reasoning_max_tokens),
        fast=azure("fast", fast_deployment, settings.model_fast_max_tokens),
    )
