from typing import Literal

from pydantic import AnyHttpUrl, SecretStr
from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    model_config = SettingsConfigDict(extra="ignore")

    ragnav_mode: Literal["local", "offline", "azure"] = "local"
    knowledge_endpoint: AnyHttpUrl | None = None
    knowledge_mcp_token: SecretStr | None = None
    otel_exporter_otlp_endpoint: AnyHttpUrl | None = None
    otel_service_name: str = "rag-agent"
