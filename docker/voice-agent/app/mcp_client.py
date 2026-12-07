import asyncio
import json
import logging
from typing import Any
import httpx
from app.config import Settings

logger = logging.getLogger("voice_agent.mcp")

ALLOWED_TOOLS = frozenset(
    {
        "search_books",
        "start_book_guidance",
        "search_locations",
        "start_location_guidance",
    }
)


class McpClientError(Exception):
    pass


class McpClient:
    """
    Persistent HTTP JSON-RPC 2.0 client for Libbot_BE /mcp/voice-tools.
    Supports both application/json and text/event-stream (Streamable HTTP) responses.
    """

    def __init__(self, settings: Settings) -> None:
        self._settings = settings
        self._http = httpx.AsyncClient(
            timeout=httpx.Timeout(settings.mcp_timeout_seconds, connect=5.0),
            limits=httpx.Limits(max_connections=20, max_keepalive_connections=10),
        )
        self._session_id: str | None = None
        self._initialized = False
        self._init_lock = asyncio.Lock()
        self._cached_tools: list[dict[str, Any]] | None = None
        self._req_seq = 0

    def _next_id(self) -> int:
        self._req_seq += 1
        return self._req_seq

    def _headers(self) -> dict[str, str]:
        headers = {
            "Content-Type": "application/json",
            "Accept": "application/json, text/event-stream",
        }
        token = self._settings.libbot_voice_tools_token.strip()
        if token:
            headers["Authorization"] = f"Bearer {token}"
        if self._session_id:
            headers["Mcp-Session-Id"] = self._session_id
        return headers

    async def _post_rpc(
        self,
        method: str,
        params: dict[str, Any] | None = None,
        is_notification: bool = False,
    ) -> dict[str, Any]:
        payload: dict[str, Any] = {
            "jsonrpc": "2.0",
            "method": method,
        }
        if not is_notification:
            payload["id"] = self._next_id()
        if params is not None:
            payload["params"] = params

        response = await self._http.post(
            self._settings.libbot_be_mcp_url,
            headers=self._headers(),
            json=payload,
        )

        if response.status_code == 401:
            raise McpClientError("MCP authentication failed (401).")

        session_header = response.headers.get("mcp-session-id")
        if session_header:
            self._session_id = session_header

        response.raise_for_status()
        if is_notification or response.status_code == 202 or not response.content:
            return {}

        content_type = response.headers.get("content-type", "").lower()
        if "text/event-stream" in content_type:
            return self._parse_sse_json(response.text)

        return response.json()

    @staticmethod
    def _parse_sse_json(body: str) -> dict[str, Any]:
        last_payload: dict[str, Any] = {}
        for line in body.splitlines():
            if line.startswith("data:"):
                raw = line[5:].strip()
                if not raw or raw == "[DONE]":
                    continue
                try:
                    parsed = json.loads(raw)
                    if isinstance(parsed, dict):
                        last_payload = parsed
                except json.JSONDecodeError:
                    continue
        return last_payload

    async def ensure_initialized(self) -> None:
        if self._initialized:
            return
        async with self._init_lock:
            if self._initialized:
                return
            await self._post_rpc(
                "initialize",
                {
                    "protocolVersion": "2024-11-05",
                    "capabilities": {},
                    "clientInfo": {"name": "libot-voice-agent", "version": "1.0.0"},
                },
            )
            await self._post_rpc("notifications/initialized", is_notification=True)
            self._initialized = True
            logger.info("MCP session initialized against %s", self._settings.libbot_be_mcp_url)

    def _reset_session(self) -> None:
        self._initialized = False
        self._session_id = None
        self._cached_tools = None

    async def warmup(self) -> None:
        try:
            await self.list_openai_tools()
        except Exception as exc:
            logger.warning("MCP warmup failed: %s", exc)

    async def list_openai_tools(self) -> list[dict[str, Any]]:
        if self._cached_tools is not None:
            return self._cached_tools

        await self.ensure_initialized()
        try:
            rpc_resp = await self._post_rpc("tools/list", {})
        except httpx.HTTPStatusError as exc:
            if exc.response.status_code in (400, 404):
                self._reset_session()
                await self.ensure_initialized()
                rpc_resp = await self._post_rpc("tools/list", {})
            else:
                raise

        tools_raw = (rpc_resp.get("result") or {}).get("tools") or []
        openai_tools: list[dict[str, Any]] = []
        for tool in tools_raw:
            name = tool.get("name")
            if name not in ALLOWED_TOOLS:
                continue
            openai_tools.append(
                {
                    "type": "function",
                    "function": {
                        "name": name,
                        "description": tool.get("description") or "",
                        "parameters": tool.get("inputSchema")
                        or {"type": "object", "properties": {}},
                    },
                }
            )
        self._cached_tools = openai_tools
        return openai_tools

    async def call_tool(self, name: str, arguments: dict[str, Any]) -> dict[str, Any]:
        if name not in ALLOWED_TOOLS:
            raise McpClientError(f"Tool '{name}' is not in the voice allowlist.")

        await self.ensure_initialized()
        try:
            rpc_resp = await self._post_rpc(
                "tools/call",
                {"name": name, "arguments": arguments},
            )
        except httpx.HTTPStatusError as exc:
            if exc.response.status_code in (400, 404):
                self._reset_session()
                await self.ensure_initialized()
                rpc_resp = await self._post_rpc(
                    "tools/call",
                    {"name": name, "arguments": arguments},
                )
            else:
                raise

        if "error" in rpc_resp:
            err_msg = (rpc_resp["error"] or {}).get("message", "MCP tool call error")
            raise McpClientError(err_msg)

        result = rpc_resp.get("result") or {}
        structured = result.get("structuredContent")
        if isinstance(structured, dict):
            return structured

        content = result.get("content")
        if isinstance(content, list):
            for part in content:
                if isinstance(part, dict) and part.get("type") == "text":
                    text_val = part.get("text", "")
                    try:
                        parsed = json.loads(text_val)
                        if isinstance(parsed, dict):
                            return parsed
                    except json.JSONDecodeError:
                        return {"rawText": text_val}
        return result if isinstance(result, dict) else {}

    @property
    def is_ready(self) -> bool:
        return self._initialized

    async def close(self) -> None:
        await self._http.aclose()
