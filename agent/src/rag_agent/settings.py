from typing import Literal

from pydantic import AliasChoices, AnyHttpUrl, Field, SecretStr
from pydantic_settings import BaseSettings, SettingsConfigDict

from rag_agent.api.contracts import Expand


class Settings(BaseSettings):
    model_config = SettingsConfigDict(extra="ignore")

    ragnav_mode: Literal["local", "offline", "azure"] = "local"
    knowledge_endpoint: AnyHttpUrl | None = None
    knowledge_mcp_token: SecretStr | None = None
    knowledge_timeout_seconds: float = Field(default=10, gt=0, le=60)
    otel_exporter_otlp_endpoint: AnyHttpUrl | None = None
    otel_service_name: str = "rag-agent"
    app_version: str = "0.1.0"
    git_sha: str = "unknown"
    langfuse_host: AnyHttpUrl | None = None
    langfuse_public_key: SecretStr | None = None
    langfuse_secret_key: SecretStr | None = None
    langfuse_mask_salt: SecretStr | None = None
    langfuse_tracing_enabled: bool = False
    langfuse_environment: str = "local"
    langfuse_online_sample_rate: float = Field(default=0.1, ge=0, le=1)
    langfuse_sample_rate: float = Field(default=1, ge=0, le=1)
    langfuse_hide_payloads: bool = False
    langfuse_prompt_label: str = "production"
    langfuse_prompt_version: int | None = Field(default=None, ge=1)
    ollama_endpoint: AnyHttpUrl = AnyHttpUrl("http://127.0.0.1:11434")
    model_chat_reasoning: str = "qwen3:8b"
    model_chat_fast: str = "qwen3:4b"
    model_temperature: float = Field(default=0.2, ge=0, le=2)
    model_reasoning_max_tokens: int = Field(default=1200, gt=0, le=16384)
    model_fast_max_tokens: int = Field(default=300, gt=0, le=4096)
    azure_openai_endpoint: AnyHttpUrl | None = None
    azure_openai_reasoning_deployment: str | None = None
    azure_openai_fast_deployment: str | None = None
    checkpoints_connection: SecretStr | None = Field(
        default=None,
        validation_alias=AliasChoices("CHECKPOINTS_DSN", "ConnectionStrings__checkpoints"),
    )
    agent_api_token: SecretStr | None = None
    agent_debug: bool = False
    agent_node_timeout_seconds: float = Field(default=40, gt=0, le=180)
    agent_run_timeout_seconds: float = Field(default=90, gt=0, le=300)
    agent_token_budget: int = Field(default=15000, gt=0, le=200000)
    agent_cost_budget_usd: float = Field(default=0.10, gt=0, le=10)
    agent_input_usd_per_million: float = Field(default=0, ge=0)
    agent_output_usd_per_million: float = Field(default=0, ge=0)
    agent_query_planning: bool = True
    agent_query_paraphrase: bool = False
    agent_query_hyde: bool = False
    agent_query_top_k: int = Field(default=5, ge=1, le=20)
    agent_context_engineering: bool = True
    agent_context_budget: int = Field(default=16000, ge=500, le=100000)
    agent_context_per_source: int = Field(default=2, ge=1, le=10)
    agent_context_expand: Expand = Expand.parent
    agent_context_compress: bool = False
