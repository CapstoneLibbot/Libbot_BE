from functools import lru_cache
from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    model_config = SettingsConfigDict(env_file=".env", extra="ignore")

    voice_ws_port: int = 8000
    deepseek_api_key: str = ""
    deepseek_base_url: str = "https://api.deepseek.com"
    deepseek_model: str = "deepseek-chat"
    libbot_be_mcp_url: str = "http://host.docker.internal:5205/mcp/voice-tools"
    libbot_voice_tools_token: str = ""
    mcp_timeout_seconds: float = 10.0
    max_history_turns: int = 12


@lru_cache
def get_settings() -> Settings:
    return Settings()
