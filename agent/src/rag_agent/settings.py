from typing import Literal

from pydantic import AnyHttpUrl, Field, SecretStr
from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    model_config = SettingsConfigDict(extra="ignore")

    ragnav_mode: Literal["local", "offline", "azure"] = "local"
    knowledge_endpoint: AnyHttpUrl | None = None
    knowledge_mcp_token: SecretStr | None = None
    knowledge_timeout_seconds: float = Field(default=10, gt=0, le=60)
    otel_exporter_otlp_endpoint: AnyHttpUrl | None = None
    otel_service_name: str = "rag-agent"
