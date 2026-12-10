from typing import Literal

from pydantic import AliasChoices, AnyHttpUrl, Field, SecretStr, model_validator
from pydantic_settings import BaseSettings, SettingsConfigDict

from rag_agent.api.contracts import Expand


class Settings(BaseSettings):
    model_config = SettingsConfigDict(extra="ignore")

    ragnav_mode: Literal["local", "offline", "azure"] = "local"
    agent_demo_threads: bool = False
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
    agent_log_model_timings: bool = False
    model_temperature: float = Field(default=0.2, ge=0, le=2)
    model_reasoning_max_tokens: int = Field(default=1200, gt=0, le=16384)
    model_fast_max_tokens: int = Field(default=300, gt=0, le=4096)
    # Ollama sizes the KV cache from num_ctx. Without it, recent Ollama versions pick
    # a window from available memory: 262,144 tokens on a 64 GB Mac, which is about
    # 42 GB for qwen3:4b. Keep room for the packed context plus the answer.
    model_context_window: int = Field(default=20480, ge=2048, le=262144)
    azure_openai_endpoint: AnyHttpUrl | None = None
    azure_openai_reasoning_deployment: str | None = None
    azure_openai_fast_deployment: str | None = None
    checkpoints_connection: SecretStr | None = Field(
        default=None,
        validation_alias=AliasChoices("CHECKPOINTS_DSN", "ConnectionStrings__checkpoints"),
    )
    agent_api_token: SecretStr | None = None
    caller_context_public_key: str | None = None
    agent_bff_token: SecretStr | None = None
    agent_debug: bool = False
    agent_local_max_active_runs: int = Field(default=1, ge=1, le=100)
    agent_node_timeout_seconds: float = Field(default=40, gt=0, le=180)
    agent_run_timeout_seconds: float = Field(default=90, gt=0, le=300)
    agent_tool_call_budget: int = Field(default=32, ge=1, le=100)
    agent_max_turns: int = Field(default=100, gt=0, le=500)
    agent_daily_tokens: int = Field(default=150000, gt=0, le=1000000000)
    agent_hourly_cost_usd: float = Field(default=5, gt=0, le=100000)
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

    @model_validator(mode="after")
    def _context_fits_window(self) -> "Settings":
        needed = self.agent_context_budget + self.model_reasoning_max_tokens
        if self.ragnav_mode == "local" and needed > self.model_context_window:
            raise ValueError(
                "MODEL_CONTEXT_WINDOW must hold AGENT_CONTEXT_BUDGET plus "
                "MODEL_REASONING_MAX_TOKENS."
            )
        return self
