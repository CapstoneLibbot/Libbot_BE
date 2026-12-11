from __future__ import annotations

import base64
import io
import time
from typing import Any, Dict

from fastapi import FastAPI, HTTPException
from PIL import Image, UnidentifiedImageError
from pydantic import BaseModel

from hardware.shelf_vision import _get_onnx_session, analyze_shelf_frame, draw_debug_overlay

app = FastAPI(title="LiBot Inventory Vision Sidecar", version="1.0.0")


class InspectFrameRequest(BaseModel):
    image_base64: str
    with_overlay: bool = False


@app.on_event("startup")
def warm_onnx() -> None:
    _get_onnx_session()


@app.get("/health")
def health() -> Dict[str, str]:
    session = _get_onnx_session()
    return {"status": "ok", "onnx": "loaded" if session is not None else "unavailable"}


@app.post("/inspect")
def inspect_frame(payload: InspectFrameRequest) -> Dict[str, Any]:
    started_at = time.monotonic()
    raw_b64 = payload.image_base64.strip()
    if "," in raw_b64 and raw_b64.startswith("data:"):
        raw_b64 = raw_b64.split(",", 1)[1]
    try:
        image_bytes = base64.b64decode(raw_b64, validate=True)
        with Image.open(io.BytesIO(image_bytes)) as img:
            frame = img.convert("RGB")
    except (ValueError, UnidentifiedImageError, OSError) as exc:
        raise HTTPException(status_code=400, detail=f"Invalid JPEG image payload: {exc}") from exc

    analysis = analyze_shelf_frame(frame)
    result: Dict[str, Any] = {
        "status": "ok",
        "tiers": analysis["tiers"],
        "books": analysis["books"],
        "summary": analysis["summary"],
        "inference_ms": int((time.monotonic() - started_at) * 1000),
    }
    if payload.with_overlay:
        overlay = draw_debug_overlay(frame, analysis)
        buf = io.BytesIO()
        overlay.save(buf, format="JPEG", quality=88)
        result["image_base64"] = base64.b64encode(buf.getvalue()).decode("ascii")
    return result
