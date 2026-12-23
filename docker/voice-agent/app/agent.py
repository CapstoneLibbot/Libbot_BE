import json
import logging
from typing import Any, Awaitable, Callable
from openai import AsyncOpenAI
from app.config import Settings
from app.mcp_client import McpClient, McpClientError
from app.protocol import error_event, extract_tool_events, thinking_event, tts_sentence, tts_stop
from app.stream_chunker import SentenceChunker

logger = logging.getLogger("voice_agent.agent")

SYSTEM_PROMPT = (
    "Bạn là LibBot, trợ lý robot thông minh của thư viện. "
    "Hãy trả lời bằng tiếng Việt tự nhiên, ngắn gọn, thân thiện để hệ thống đọc thành tiếng.\n"
    "Quy tắc bắt buộc:\n"
    "1. KHÔNG dùng ký tự markdown (*, **, #, `), không dùng emoji, không liệt kê gạch đầu dòng.\n"
    "2. Luôn gọi công cụ MCP để tìm sách (search_books) hoặc tìm khu vực (search_locations). "
    "Tuyệt đối không tự bịa tên sách, tác giả hay vị trí.\n"
    "3. Với tìm sách (search_books), chỉ đọc 1 kết quả phù hợp nhất. Với tìm khu vực (search_locations), đọc tối đa 3 kết quả. Nếu không có kết quả, hãy nói rõ là không tìm thấy.\n"
    "4. Khi tìm thấy sách hoặc địa điểm: đọc ngắn gọn tên sách (kèm tên tác giả) và vị trí tầng/kệ/ngăn. "
    "Nếu guidanceStatus là CAN_GUIDE, hãy hỏi lịch sự xem độc giả có muốn robot dẫn đến đó không. "
    "Nếu guidanceStatus là DIFFERENT_FLOOR, hãy nói khéo sách/địa điểm nằm ở tầng đó, robot chỉ phục vụ trên tầng hiện tại và hướng dẫn độc giả lên tầng đó sẽ có người hỗ trợ. "
    "Nếu guidanceStatus là DIFFERENT_MAP, hãy nói khéo sách/địa điểm nằm ở khu vực bản đồ khác với robot đang chạy nên robot không thể dẫn trực tiếp tới đó. "
    "Nếu OUT_OF_STOCK, SHELF_NOT_MAPPED hoặc ROBOT_UNAVAILABLE, hãy thông báo rõ lý do.\n"
    "5. Chỉ gọi start_book_guidance hoặc start_location_guidance khi độc giả đã chọn và xác nhận muốn robot dẫn đường."
)

SendJsonFn = Callable[[dict[str, Any]], Awaitable[None]]


class VoiceSessionAgent:
    """
    Isolated per-WebSocket conversation agent powered by DeepSeek (stream=True)
    and Libbot_BE MCP tools.
    """

    def __init__(
        self,
        settings: Settings,
        mcp_client: McpClient,
        llm_client: AsyncOpenAI,
        robot_id: str | None = None,
    ) -> None:
        self._settings = settings
        self._mcp = mcp_client
        self._llm = llm_client
        self._robot_id = robot_id.strip() if isinstance(robot_id, str) and robot_id.strip() else None
        self._history: list[dict[str, Any]] = []

    def set_robot_id(self, robot_id: str | None) -> None:
        if isinstance(robot_id, str) and robot_id.strip():
            self._robot_id = robot_id.strip()

    def _trim_history(self) -> None:
        max_messages = self._settings.max_history_turns * 2
        if len(self._history) > max_messages:
            self._history = self._history[-max_messages:]

    async def run_turn(self, user_text: str, send_json: SendJsonFn) -> None:
        text = user_text.strip()
        if not text:
            return

        if not self._settings.deepseek_api_key.strip():
            await send_json(error_event("Chưa cấu hình DEEPSEEK_API_KEY trên máy chủ."))
            await send_json(tts_stop())
            return

        self._history.append({"role": "user", "content": text})
        self._trim_history()

        try:
            tools = await self._mcp.list_openai_tools()
        except Exception as exc:
            logger.warning("Failed to list MCP tools, proceeding without tools: %s", exc)
            tools = []

        max_rounds = 4
        for _ in range(max_rounds):
            chunker = SentenceChunker()
            assistant_content = ""
            tool_calls_acc: dict[int, dict[str, Any]] = {}

            messages = [{"role": "system", "content": SYSTEM_PROMPT}, *self._history]
            kwargs: dict[str, Any] = {
                "model": self._settings.deepseek_model,
                "messages": messages,
                "stream": True,
                "temperature": 0.3,
            }
            if tools:
                kwargs["tools"] = tools

            stream = await self._llm.chat.completions.create(**kwargs)
            async for chunk in stream:
                if not chunk.choices:
                    continue
                delta = chunk.choices[0].delta

                if delta.content:
                    assistant_content += delta.content
                    for sentence in chunker.push(delta.content):
                        await send_json(tts_sentence(sentence))

                if delta.tool_calls:
                    for tc in delta.tool_calls:
                        idx = tc.index
                        entry = tool_calls_acc.setdefault(
                            idx,
                            {
                                "id": "",
                                "type": "function",
                                "function": {"name": "", "arguments": ""},
                            },
                        )
                        if tc.id:
                            entry["id"] = tc.id
                        if tc.function:
                            if tc.function.name:
                                entry["function"]["name"] += tc.function.name
                            if tc.function.arguments:
                                entry["function"]["arguments"] += tc.function.arguments

            tail = chunker.flush()
            if tail:
                await send_json(tts_sentence(tail))

            ordered_tool_calls = [
                tool_calls_acc[idx] for idx in sorted(tool_calls_acc.keys())
            ]

            assistant_msg: dict[str, Any] = {
                "role": "assistant",
                "content": assistant_content or None,
            }
            if ordered_tool_calls:
                assistant_msg["tool_calls"] = ordered_tool_calls
            self._history.append(assistant_msg)

            if not ordered_tool_calls:
                await send_json(tts_stop())
                return

            # Execute tool calls and emit UI events immediately before LLM summarizes
            for tc in ordered_tool_calls:
                fn_name = tc["function"]["name"]
                if fn_name == "search_books":
                    await send_json(thinking_event("Đang tìm sách trong thư viện…"))
                elif fn_name == "search_locations":
                    await send_json(thinking_event("Đang tìm khu vực trong thư viện…"))
                elif fn_name in ("start_book_guidance", "start_location_guidance"):
                    await send_json(thinking_event("Đang kích hoạt dẫn đường…"))

                raw_args = tc["function"]["arguments"] or "{}"
                try:
                    parsed_args = json.loads(raw_args)
                    if not isinstance(parsed_args, dict):
                        parsed_args = {}
                except json.JSONDecodeError:
                    parsed_args = {}

                try:
                    if self._robot_id and fn_name in (
                        "search_books",
                        "search_locations",
                        "start_book_guidance",
                        "start_location_guidance",
                    ):
                        parsed_args["robotId"] = self._robot_id
                    tool_result = await self._mcp.call_tool(fn_name, parsed_args)
                    for ui_event in extract_tool_events(fn_name, parsed_args, tool_result):
                        await send_json(ui_event)
                    tool_payload = json.dumps(tool_result, ensure_ascii=False)
                except McpClientError as exc:
                    tool_payload = json.dumps({"error": str(exc)}, ensure_ascii=False)
                except Exception as exc:
                    logger.exception("MCP tool '%s' execution failed", fn_name)
                    tool_payload = json.dumps(
                        {"error": f"Không thể thực thi {fn_name}: {exc}"},
                        ensure_ascii=False,
                    )

                self._history.append(
                    {
                        "role": "tool",
                        "tool_call_id": tc["id"],
                        "content": tool_payload,
                    }
                )

        await send_json(tts_stop())
