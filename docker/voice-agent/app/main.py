import asyncio
from contextlib import asynccontextmanager
import json
import logging
import uuid
from fastapi import FastAPI, WebSocket, WebSocketDisconnect
from openai import AsyncOpenAI
from app.agent import VoiceSessionAgent
from app.config import get_settings
from app.mcp_client import McpClient
from app.protocol import error_event, hello_ack, tts_stop

logging.basicConfig(
    level=logging.INFO,
    format="%(asctime)s [%(levelname)s] %(name)s: %(message)s",
)
logger = logging.getLogger("voice_agent.main")


@asynccontextmanager
async def lifespan(app: FastAPI):
    settings = get_settings()
    mcp_client = McpClient(settings)
    llm_client = AsyncOpenAI(
        api_key=settings.deepseek_api_key or "missing-key",
        base_url=settings.deepseek_base_url,
    )
    app.state.settings = settings
    app.state.mcp_client = mcp_client
    app.state.llm_client = llm_client

    # Warm up MCP connection on startup without blocking boot
    asyncio.create_task(mcp_client.warmup())
    try:
        yield
    finally:
        await mcp_client.close()


app = FastAPI(title="LiBot Voice Agent", version="1.0.0", lifespan=lifespan)


@app.get("/health")
async def health() -> dict[str, object]:
    settings = app.state.settings
    mcp_client: McpClient = app.state.mcp_client
    return {
        "status": "ok",
        "model": settings.deepseek_model,
        "mcp_ready": mcp_client.is_ready,
    }


@app.websocket("/ws/voice")
async def voice_websocket(websocket: WebSocket) -> None:
    await websocket.accept()
    session_id = uuid.uuid4().hex[:12]
    device_id = websocket.headers.get("device-id", "unknown")
    initial_robot_id = websocket.query_params.get("robot_id") or websocket.headers.get("robot-id")
    logger.info("WebSocket connected session=%s device=%s robot=%s", session_id, device_id, initial_robot_id)

    agent = VoiceSessionAgent(
        settings=app.state.settings,
        mcp_client=app.state.mcp_client,
        llm_client=app.state.llm_client,
        robot_id=initial_robot_id,
    )
    send_lock = asyncio.Lock()
    active_task: asyncio.Task | None = None

    async def send_json_safe(payload: dict) -> None:
        async with send_lock:
            await websocket.send_json(payload)

    async def cancel_active_task() -> None:
        nonlocal active_task
        if active_task and not active_task.done():
            active_task.cancel()
            try:
                await active_task
            except asyncio.CancelledError:
                pass
        active_task = None

    async def run_turn_guarded(user_text: str) -> None:
        try:
            await agent.run_turn(user_text, send_json_safe)
        except asyncio.CancelledError:
            logger.info("Turn cancelled session=%s", session_id)
            raise
        except Exception as exc:
            logger.exception("Unhandled error during turn session=%s", session_id)
            try:
                await send_json_safe(error_event(f"Lỗi xử lý trợ lý ảo: {exc}"))
                await send_json_safe(tts_stop())
            except Exception:
                pass

    try:
        while True:
            raw_message = await websocket.receive_text()
            try:
                message = json.loads(raw_message)
            except json.JSONDecodeError:
                continue

            msg_type = message.get("type")
            if msg_type == "hello":
                hello_robot_id = message.get("robot_id")
                if isinstance(hello_robot_id, str) and hello_robot_id.strip():
                    agent.set_robot_id(hello_robot_id.strip())
                await send_json_safe(hello_ack(session_id))
                asyncio.create_task(app.state.mcp_client.warmup())
            elif msg_type == "listen" and message.get("state") == "detect":
                transcript = (message.get("text") or "").strip()
                if transcript:
                    await cancel_active_task()
                    active_task = asyncio.create_task(run_turn_guarded(transcript))
            elif msg_type == "abort":
                await cancel_active_task()
    except WebSocketDisconnect:
        logger.info("WebSocket disconnected session=%s", session_id)
    finally:
        await cancel_active_task()
