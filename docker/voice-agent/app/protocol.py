from typing import Any


def hello_ack(session_id: str) -> dict[str, Any]:
    return {
        "type": "hello",
        "transport": "websocket",
        "session_id": session_id,
    }


def tts_sentence(text: str) -> dict[str, Any]:
    return {
        "type": "tts",
        "state": "sentence_start",
        "text": text,
    }


def tts_stop() -> dict[str, Any]:
    return {
        "type": "tts",
        "state": "stop",
    }


def error_event(message: str) -> dict[str, Any]:
    return {
        "type": "error",
        "message": message,
    }


def thinking_event(detail: str) -> dict[str, Any]:
    return {
        "type": "thinking",
        "detail": detail,
    }


def _safe_str(value: Any, default: str = "") -> str:
    return value.strip() if isinstance(value, str) else default


def _safe_int(value: Any, default: int = 0) -> int:
    try:
        parsed = int(value)
        return max(0, parsed)
    except (TypeError, ValueError):
        return default


def extract_tool_events(
    tool_name: str,
    arguments: dict[str, Any],
    result: dict[str, Any],
) -> list[dict[str, Any]]:
    """
    Converts an MCP tool result into presentation-safe WebSocket events
    expected by VoiceAudioModule.kt (`tool_result`, `guidance_started`).
    """
    events: list[dict[str, Any]] = []

    if tool_name == "search_books":
        raw_books = result.get("books")
        if not isinstance(raw_books, list):
            raw_books = result.get("items") if isinstance(result.get("items"), list) else []
        books: list[dict[str, Any]] = []
        for item in raw_books[:3]:
            if not isinstance(item, dict):
                continue
            book_id = _safe_str(item.get("bookId") or item.get("id"))
            title = _safe_str(item.get("title"))
            if not book_id or not title:
                continue
            books.append(
                {
                    "bookId": book_id,
                    "title": title,
                    "author": _safe_str(item.get("author")),
                    "canGuide": bool(item.get("canGuide", False)),
                }
            )
        events.append(
            {
                "type": "tool_result",
                "tool": "search_books",
                "query": _safe_str(result.get("query") or arguments.get("query")),
                "totalMatches": _safe_int(result.get("totalMatches"), len(books)),
                "books": books,
            }
        )
        return events

    if tool_name == "search_locations":
        raw_locations = result.get("locations")
        if not isinstance(raw_locations, list):
            raw_locations = result.get("items") if isinstance(result.get("items"), list) else []
        locations: list[dict[str, Any]] = []
        for item in raw_locations[:3]:
            if not isinstance(item, dict):
                continue
            endpoint_id = _safe_str(item.get("endpointId") or item.get("id"))
            name = _safe_str(item.get("name"))
            if not endpoint_id or not name:
                continue
            locations.append(
                {
                    "endpointId": endpoint_id,
                    "name": name,
                    "canGuide": bool(item.get("canGuide", False)),
                }
            )
        events.append(
            {
                "type": "tool_result",
                "tool": "search_locations",
                "query": _safe_str(result.get("query") or arguments.get("query")),
                "totalMatches": _safe_int(result.get("totalMatches"), len(locations)),
                "locations": locations,
            }
        )
        return events

    if tool_name in ("start_book_guidance", "start_location_guidance"):
        default_kind = (
            "BOOK_GUIDANCE" if tool_name == "start_book_guidance" else "LOCATION_GUIDANCE"
        )
        job_id = _safe_str(result.get("jobId"))
        execution_id = _safe_str(result.get("executionId"))
        guidance_kind = _safe_str(result.get("guidanceKind"), default_kind)
        start_status = _safe_str(result.get("startStatus"))
        if not start_status and job_id:
            error_code = _safe_str(result.get("errorCode"))
            start_status = "ACCEPTED" if not error_code else "FAILED"
        destination_id = _safe_str(result.get("destinationId"))
        destination_name = _safe_str(
            result.get("destinationName") or result.get("title") or result.get("name")
        )
        runtime_id = _safe_str(result.get("runtimeId"))

        if (
            job_id
            and execution_id
            and destination_id
            and destination_name
            and runtime_id
            and guidance_kind in ("BOOK_GUIDANCE", "LOCATION_GUIDANCE")
            and start_status in ("ACCEPTED", "FAILED")
        ):
            events.append(
                {
                    "type": "guidance_started",
                    "jobId": job_id,
                    "executionId": execution_id,
                    "guidanceKind": guidance_kind,
                    "startStatus": start_status,
                    "destinationId": destination_id,
                    "destinationName": destination_name,
                    "runtimeId": runtime_id,
                }
            )
        return events

    return events
