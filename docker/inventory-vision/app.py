from __future__ import annotations

import base64
import io
import time
from typing import Any, Dict

from fastapi import FastAPI, File, Form, HTTPException, UploadFile
from PIL import Image, UnidentifiedImageError
from pydantic import BaseModel, Field

from hardware.shelf_vision import _get_onnx_session, analyze_shelf_frame, draw_debug_overlay

app = FastAPI(title="LiBot Inventory Vision Sidecar", version="2.0.0")


class InspectFrameRequest(BaseModel):
    image_base64: str
    threshold: float = Field(default=0.50, ge=0.05, le=0.99)
    expected_levels: int = Field(default=2, ge=1, le=6)
    include_missing_qr: bool = True
    with_overlay: bool = False


def _decode_image_bytes(image_bytes: bytes) -> Image.Image:
    try:
        with Image.open(io.BytesIO(image_bytes)) as img:
            return img.convert("RGB")
    except (ValueError, UnidentifiedImageError, OSError) as exc:
        raise HTTPException(status_code=400, detail=f"Invalid image payload: {exc}") from exc


def _build_inspect_response(
    frame: Image.Image,
    *,
    threshold: float,
    expected_levels: int,
    include_missing_qr: bool,
    with_overlay: bool,
) -> Dict[str, Any]:
    started_at = time.monotonic()
    analysis = analyze_shelf_frame(
        frame,
        include_missing_qr=include_missing_qr,
        conf_thresh=threshold,
        expected_levels=expected_levels,
    )
    raw_tiers = analysis["tiers"]
    raw_summary = analysis["summary"]

    result: Dict[str, Any] = {
        "status": "ok",
        "tiers": {
            "expected_levels": int(raw_tiers.get("expected_levels", expected_levels)),
            "detected_levels": int(raw_tiers.get("detected_levels", 1)),
            "coverage_complete": bool(raw_tiers.get("coverage_complete", False)),
            "divider_source": str(raw_tiers.get("divider_source", "fallback_mid")),
        },
        "books": [
            {
                "qr_code": b.get("qr_code"),
                "level_number": int(b.get("level_number", 1)),
                "is_tilted": bool(b.get("is_tilted", False)),
                "status": str(b.get("status", "OK")),
            }
            for b in analysis["books"]
        ],
        "summary": {
            "total_books": int(raw_summary.get("total_books", 0)),
            "ok_count": int(raw_summary.get("ok_count", 0)),
            "missing_qr_count": int(raw_summary.get("missing_qr_count", 0)),
            "tilted_count": int(raw_summary.get("tilted_count", 0)),
        },
        "inference_ms": int((time.monotonic() - started_at) * 1000),
    }
    if with_overlay:
        overlay = draw_debug_overlay(frame, analysis)
        buf = io.BytesIO()
        overlay.save(buf, format="JPEG", quality=88)
        result["image_base64"] = base64.b64encode(buf.getvalue()).decode("ascii")
    return result


@app.on_event("startup")
def warm_onnx() -> None:
    _get_onnx_session()


@app.get("/health")
def health() -> Dict[str, str]:
    session = _get_onnx_session()
    return {"status": "ok", "onnx": "loaded" if session is not None else "unavailable"}


@app.post("/inspect")
def inspect_frame(payload: InspectFrameRequest) -> Dict[str, Any]:
    raw_b64 = payload.image_base64.strip()
    if "," in raw_b64 and raw_b64.startswith("data:"):
        raw_b64 = raw_b64.split(",", 1)[1]
    try:
        image_bytes = base64.b64decode(raw_b64, validate=True)
    except ValueError as exc:
        raise HTTPException(status_code=400, detail=f"Invalid base64 image payload: {exc}") from exc

    frame = _decode_image_bytes(image_bytes)
    return _build_inspect_response(
        frame,
        threshold=payload.threshold,
        expected_levels=payload.expected_levels,
        include_missing_qr=payload.include_missing_qr,
        with_overlay=payload.with_overlay,
    )


@app.post("/inspect/upload")
async def inspect_uploaded_image(
    file: UploadFile = File(...),
    threshold: float = Form(0.50, ge=0.05, le=0.99),
    expected_levels: int = Form(2, ge=1, le=6),
    include_missing_qr: bool = Form(True),
    with_overlay: bool = Form(True),
) -> Dict[str, Any]:
    """Upload a shelf image file directly (multipart/form-data) to test model recognition."""
    image_bytes = await file.read()
    if not image_bytes:
        raise HTTPException(status_code=400, detail="Uploaded image file is empty.")

    frame = _decode_image_bytes(image_bytes)
    return _build_inspect_response(
        frame,
        threshold=threshold,
        expected_levels=expected_levels,
        include_missing_qr=include_missing_qr,
        with_overlay=with_overlay,
    )
