from unittest.mock import patch

import pytest
from langchain_ollama import ChatOllama
from pydantic import AnyHttpUrl, ValidationError

from rag_agent.models import create_models
from rag_agent.settings import Settings


async def test_offline_tiers_are_deterministic() -> None:
    tiers = create_models(Settings(ragnav_mode="offline"))
    for _ in range(2):
        assert (
            await tiers.reasoning.ainvoke("answer the question")
        ).text == "Offline demo response."
        assert '"relevant":true' in (await tiers.fast.ainvoke("grade this document")).text
    assert tiers.fast.metadata is not None
    assert tiers.fast.metadata["tier"] == "fast"
    assert tiers.reasoning.tags == ["tier=reasoning"]


def test_azure_models_use_managed_identity() -> None:
    with (
        patch("rag_agent.models.DefaultAzureCredential") as credential,
        patch("rag_agent.models.get_bearer_token_provider") as bearer,
        patch("rag_agent.models.AzureChatOpenAI") as factory,
    ):
        create_models(
            Settings(
                ragnav_mode="azure",
                azure_openai_endpoint=AnyHttpUrl("https://example.openai.azure.com"),
                azure_openai_reasoning_deployment="reasoning",
                azure_openai_fast_deployment="fast",
            )
        )

    bearer.assert_called_once_with(
        credential.return_value, "https://cognitiveservices.azure.com/.default"
    )
    assert [call.kwargs["azure_deployment"] for call in factory.call_args_list] == [
        "reasoning",
        "fast",
    ]
    assert all(
        call.kwargs["azure_ad_token_provider"] == bearer.return_value
        for call in factory.call_args_list
    )


def test_local_models_pin_the_context_window() -> None:
    tiers = create_models(Settings(ragnav_mode="local", model_context_window=24576))
    for tier in (tiers.reasoning, tiers.fast):
        assert isinstance(tier, ChatOllama)
        assert tier.num_ctx == 24576
    with pytest.raises(ValidationError, match="MODEL_CONTEXT_WINDOW"):
        Settings(ragnav_mode="local", agent_context_budget=20000)
