from __future__ import annotations

import base64
import json
import math
import os
import sys
import threading
import time
import urllib.request
import urllib.error
import uuid
import paho.mqtt.client as mqtt

DEFAULT_DEVICE_JSON = os.path.join(os.path.dirname(os.path.abspath(__file__)), "device-libbot-m1-p.json")
DEVICE_JSON_PATH = sys.argv[1] if len(sys.argv) > 1 else DEFAULT_DEVICE_JSON

with open(DEVICE_JSON_PATH, "r", encoding="utf-8") as f:
    device = json.load(f)

ROBOT_ID = device["robot_id"]
SERIAL = device["serial_number"]
SECRET = device["mqtt_secret"]
BROKER_HOST = device["broker_host"]
BROKER_PORT = int(device["broker_port"])
API_BASE = device["api_base_url"].rstrip("/")

TOPIC_PREFIX = f"libot/v1/robots/{ROBOT_ID}"
TOPIC_STATUS = f"{TOPIC_PREFIX}/robot/status"
TOPIC_TELEMETRY = f"{TOPIC_PREFIX}/robot/telemetry"
TOPIC_MAP = f"{TOPIC_PREFIX}/robot/map"
TOPIC_CMD = f"{TOPIC_PREFIX}/backend/command"
TOPIC_RESPONSE = f"{TOPIC_PREFIX}/robot/command-reply"

state_lock = threading.Lock()
state = {
    "x": 1.5,
    "y": 1.5,
    "yaw": 0.0,
    "vx": 0.0,
    "az": 0.0,
    "battery": 88.0,
    "localization_state": "UNLOCALIZED",
    "navigation_state": "IDLE",
    "active_goal_id": None,
    "planned_path": None,
    "mapping_active": False,
    "mapping_map_id": None,
    "navigation_active": False,
    "navigation_ready": False,
    "active_map_id": None,
    "is_charging": False,
    "goal_target": None,
}


def set_navigation_goal_locked(tx: float, ty: float, tyaw: float | None, goal_id: str | None = None):
    """Set navigation goal and planned path; caller must hold state_lock."""
    state["active_goal_id"] = goal_id
    state["goal_target"] = (tx, ty, tyaw)
    state["planned_path"] = [
        {"x": round(state["x"], 3), "y": round(state["y"], 3)},
        {"x": round((state["x"] + tx) / 2, 3), "y": round((state["y"] + ty) / 2, 3)},
        {"x": round(tx, 3), "y": round(ty, 3)},
    ]
    state["navigation_state"] = "NAVIGATING"


def clear_navigation_goal_locked():
    """Clear active goal, planned path, and reset navigation state to IDLE; caller must hold state_lock."""
    state["goal_target"] = None
    state["planned_path"] = None
    state["active_goal_id"] = None
    state["navigation_state"] = "IDLE"


def fetch_device_config():
    req = urllib.request.Request(
        f"{API_BASE}/api/device/config",
        headers={"X-Robot-Id": ROBOT_ID, "X-Robot-Secret": SECRET},
    )
    with urllib.request.urlopen(req, timeout=10) as resp:
        cfg = json.loads(resp.read().decode("utf-8"))
        print(f"[sim_robot] GET /api/device/config OK: state={cfg.get('provisioning_state')}", flush=True)
        desired = cfg.get("desired_active_map")
        if desired and desired.get("map_id"):
            activate_map_async(desired["map_id"])
        return cfg


def activate_map_async(map_id: str):
    def _run():
        with state_lock:
            state["mapping_active"] = False
            state["active_map_id"] = map_id
            state["localization_state"] = "LOCALIZING"
            state["navigation_active"] = True
            state["navigation_ready"] = False
        print(f"[sim_robot] Activating map {map_id} -> LOCALIZING...", flush=True)
        time.sleep(2.0)
        with state_lock:
            if state["active_map_id"] == map_id:
                state["localization_state"] = "LOCALIZED"
                state["navigation_ready"] = True
        print(f"[sim_robot] Map {map_id} -> LOCALIZED & READY", flush=True)

    threading.Thread(target=_run, daemon=True).start()


def build_pgm_bytes(width=80, height=80):
    rows = []
    for y in range(height):
        row = bytearray()
        for x in range(width):
            if x in (0, 1, width - 2, width - 1) or y in (0, 1, height - 2, height - 1):
                row.append(0)  # black wall
            elif (20 <= x <= 24 or 52 <= x <= 56) and (15 <= y <= 65):
                row.append(0)  # bookshelves
            else:
                row.append(254)  # free space
        rows.append(bytes(row))
    header = f"P5\n{width} {height}\n255\n".encode("ascii")
    return header + b"".join(rows)


def upload_map(map_id: str):
    pgm = build_pgm_bytes(80, 80)
    yaml_bytes = (
        "image: map.pgm\n"
        "resolution: 0.05\n"
        "origin: [0.0, 0.0, 0.0]\n"
        "negate: 0\n"
        "occupied_thresh: 0.65\n"
        "free_thresh: 0.196\n"
    ).encode("utf-8")

    boundary = f"----LibbotBoundary{uuid.uuid4().hex}"
    parts = []
    for field, filename, ctype, content in [
        ("pgm", "map.pgm", "application/octet-stream", pgm),
        ("yaml", "map.yaml", "text/yaml", yaml_bytes),
    ]:
        parts.append(
            (
                f"--{boundary}\r\n"
                f'Content-Disposition: form-data; name="{field}"; filename="{filename}"\r\n'
                f"Content-Type: {ctype}\r\n\r\n"
            ).encode("utf-8")
            + content
            + b"\r\n"
        )
    body = b"".join(parts) + f"--{boundary}--\r\n".encode("utf-8")
    req = urllib.request.Request(
        f"{API_BASE}/api/robots/{ROBOT_ID}/maps/{map_id}/upload",
        data=body,
        method="POST",
        headers={
            "X-Robot-Id": ROBOT_ID,
            "X-Robot-Secret": SECRET,
            "Content-Type": f"multipart/form-data; boundary={boundary}",
        },
    )
    try:
        with urllib.request.urlopen(req, timeout=15) as resp:
            print(f"[sim_robot] Uploaded map {map_id}: HTTP {resp.status}", flush=True)
    except urllib.error.HTTPError as e:
        print(f"[sim_robot] Upload failed {e.code}: {e.read().decode()}", flush=True)


def send_command_response(correlation_id: str | None, payload: dict, success: bool = True):
    if not correlation_id:
        return
    msg = {
        "correlationId": correlation_id,
        "success": success,
        "payload": payload,
    }
    client.publish(TOPIC_RESPONSE, json.dumps(msg), qos=1)


def post_job_callback(path: str, body: dict) -> tuple[int, dict]:
    try:
        req = urllib.request.Request(
            f"{API_BASE}{path}",
            data=json.dumps(body).encode("utf-8"),
            headers={
                "Content-Type": "application/json",
                "X-Robot-Id": ROBOT_ID,
                "X-Robot-Secret": SECRET,
            },
            method="POST",
        )
        with urllib.request.urlopen(req, timeout=15) as resp:
            raw = resp.read().decode("utf-8", errors="replace")
            print(f"[sim_robot] POST {path} -> HTTP {resp.status}", flush=True)
            return resp.status, json.loads(raw) if raw.strip() else {}
    except Exception as ex:
        print(f"[sim_robot] POST {path} error: {ex}", flush=True)
        return 500, {"error": str(ex)}


def _build_test_jpeg_b64() -> str:
    """Create a minimal valid JPEG (or load sample shelf image if SIM_SHELF_IMAGE_PATH is set)."""
    sample_path = os.environ.get("SIM_SHELF_IMAGE_PATH", "").strip()
    if sample_path and os.path.isfile(sample_path):
        with open(sample_path, "rb") as f:
            return base64.b64encode(f.read()).decode("ascii")
    try:
        from PIL import Image
        import io

        img = Image.new("RGB", (640, 480), (245, 245, 245))
        buf = io.BytesIO()
        img.save(buf, format="JPEG", quality=85)
        return base64.b64encode(buf.getvalue()).decode("ascii")
    except Exception:
        # Minimal valid 1x1 JPEG bytes fallback
        minimal_jpeg = bytes.fromhex(
            "ffd8ffe000104a46494600010101004800480000ffdb00430003020203020203030303"
            "04030304050805050404050a070706080c0a0c0c0b0a0b0b0d0e12100d0e110e0b0b10"
            "16101113141515150c0f171816141812141514ffc0000b080001000101011100ffc400"
            "14000100000000000000000000000000000009ffc40014100100000000000000000000"
            "000000000000ffda0008010100003f00d2cf20ffd9"
        )
        return base64.b64encode(minimal_jpeg).decode("ascii")


cancel_requested_jobs = set()


def run_workflow_async(job_id: str, steps: list):
    def _run():
        print(f"[sim_robot] Running workflow job={job_id} ({len(steps)} steps)", flush=True)
        step_by_id = {}
        ordered_ids = []
        for idx, s in enumerate(steps):
            sid = str(s.get("id") or s.get("sequence") or (idx + 1))
            step_by_id[sid] = s
            ordered_ids.append(sid)

        if not ordered_ids:
            post_job_callback(f"/api/jobs/{job_id}/execution/completed", {"status": "SUCCEEDED", "message": "Empty workflow."})
            return

        ctx = {"scanned_items": [], "missing_qr_books": [], "last_error": ""}
        current_id = ordered_ids[0]
        visited = 0

        while current_id and current_id in step_by_id and visited < 500:
            visited += 1
            if job_id in cancel_requested_jobs:
                post_job_callback(
                    f"/api/jobs/{job_id}/execution/completed",
                    {"status": "CANCELLED", "message": "Robot đã dừng theo yêu cầu hủy."},
                )
                return

            step = step_by_id[current_id]
            seq = str(step.get("sequence") or current_id)
            stype = (step.get("type") or "STEP").upper()
            params = step.get("params") or {}
            transitions = step.get("transitions") or {}

            post_job_callback(
                f"/api/jobs/{job_id}/execution/events/state",
                {
                    "status": "RUNNING",
                    "stepId": current_id,
                    "stepType": stype,
                    "message": f"Đang thực hiện bước {seq} ({stype})",
                },
            )

            step_ok = True
            step_result = {"pose": {"x": state["x"], "y": state["y"], "yaw": state["yaw"]}}

            if stype == "MOVE":
                target = params.get("target")
                if isinstance(target, dict) and "x" in target and "y" in target:
                    tx, ty = float(target["x"]), float(target["y"])
                    tyaw = target.get("theta", target.get("yaw"))
                    tyaw = float(tyaw) if tyaw is not None else None
                    with state_lock:
                        set_navigation_goal_locked(tx, ty, tyaw, goal_id=f"{job_id}:{seq}")
                    for _ in range(40):
                        if job_id in cancel_requested_jobs:
                            with state_lock:
                                clear_navigation_goal_locked()
                            post_job_callback(
                                f"/api/jobs/{job_id}/execution/completed",
                                {"status": "CANCELLED", "message": "Robot đã dừng theo yêu cầu hủy."},
                            )
                            return
                        time.sleep(0.25)
                        with state_lock:
                            if state["goal_target"] is None:
                                break
                else:
                    time.sleep(0.5)
                step_result = {
                    "status": "ok",
                    "type": "MOVE",
                    "move_status": "COMPLETED",
                    "final_pose": {"x": state["x"], "y": state["y"], "yaw": state["yaw"]},
                }

            elif stype == "WAIT":
                duration = float(params.get("duration_sec") or 1.0)
                time.sleep(min(max(duration, 0.1), 10.0))
                step_result = {"status": "ok", "type": "WAIT", "duration_sec": duration}

            elif stype == "NOTIFY":
                notify_content = params.get("content") or params.get("message") or ""
                notify_channel = params.get("channel") or "SPEAKER_TTS"
                step_result = {
                    "status": "notified",
                    "type": "NOTIFY",
                    "channel": str(notify_channel),
                    "message": str(notify_content),
                    "delivery": "delivered",
                }
                time.sleep(0.2)

            elif stype == "SCAN":
                # Real contract: capture shelf image -> POST /api/workflow-data/inventory/inspect-frame
                img_b64 = _build_test_jpeg_b64()
                status_code, res = post_job_callback(
                    "/api/workflow-data/inventory/inspect-frame",
                    {
                        "image_base64": img_b64,
                        "threshold": float(params.get("book_detect_conf_threshold") or 0.50),
                        "expected_levels": int(params.get("expected_levels") or 2),
                        "include_missing_qr": True,
                        "with_overlay": False,
                    },
                )
                if status_code != 200 or res.get("status") != "ok":
                    step_ok = False
                    ctx["last_error"] = res.get("message") or res.get("error") or "inspect-frame failed"
                else:
                    books = res.get("books") or []
                    ctx["scanned_items"] = [
                        {
                            "qr_code": b["qr_code"],
                            "level_number": int(b.get("level_number", 1)),
                            "is_tilted": False,
                        }
                        for b in books
                        if b.get("qr_code")
                    ]
                    ctx["missing_qr_books"] = [
                        {
                            "level_number": int(b.get("level_number", 1)),
                            "is_tilted": False,
                        }
                        for b in books
                        if b.get("status") == "MISSING_QR"
                    ]
                    step_result["scanned_count"] = len(ctx["scanned_items"])

            elif stype == "CAPTURE_IMAGE":
                # Real contract: capture JPEG -> POST /api/workflow-data/patrol/evidence (R2)
                img_b64 = _build_test_jpeg_b64()
                ev_id = str(uuid.uuid4())
                status_code, res = post_job_callback(
                    "/api/workflow-data/patrol/evidence",
                    {
                        "jobId": job_id,
                        "evidenceId": ev_id,
                        "evidenceType": "ENDPOINT_CAPTURE",
                        "sequence": int(params.get("sequence") or 1),
                        "endpointId": params.get("endpoint_id"),
                        "endpointName": params.get("endpoint_name"),
                        "observedAtUtc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
                        "imageBase64": img_b64,
                        "uploadStatus": "UPLOADED",
                        "notifyLibrarian": False,
                    },
                )
                if status_code != 200 or res.get("uploadStatus") == "FAILED":
                    step_ok = False
                    ctx["last_error"] = res.get("message") or res.get("error") or "patrol/evidence failed"

            elif stype == "PROCESS_DATA":
                action = str(params.get("action") or "").upper()
                raw_payload = dict(params.get("payload") or {})
                if action == "VERIFY_BOOK":
                    raw_payload["scanned_items"] = ctx["scanned_items"]
                    raw_payload["missing_qr_books"] = ctx["missing_qr_books"]
                    status_code, res = post_job_callback(
                        "/api/workflow-data/inventory/actions",
                        {
                            "jobId": job_id,
                            "action": "VERIFY_BOOK",
                            "idempotencyKey": f"{job_id}:{current_id}",
                            "payload": raw_payload,
                        },
                    )
                    step_ok = status_code == 200
                    if not step_ok:
                        ctx["last_error"] = res.get("error") or "VERIFY_BOOK failed"
                elif action == "RECORD_SHELF_FAILURE":
                    raw_payload["reason"] = ctx.get("last_error") or "Shelf scan failed."
                    post_job_callback(
                        "/api/workflow-data/inventory/actions",
                        {
                            "jobId": job_id,
                            "action": "RECORD_SHELF_FAILURE",
                            "idempotencyKey": f"{job_id}:{current_id}",
                            "payload": raw_payload,
                        },
                    )
                elif action == "RECORD_PATROL_FAILURE":
                    raw_payload["reason"] = ctx.get("last_error") or "Patrol point failed."
                    post_job_callback(
                        "/api/workflow-data/patrol/actions",
                        {
                            "jobId": job_id,
                            "action": "RECORD_PATROL_FAILURE",
                            "idempotencyKey": f"{job_id}:{current_id}",
                            "payload": raw_payload,
                        },
                    )

            elif stype == "END":
                result_status = str(params.get("result_status") or "SUCCEEDED").upper()
                msg = str(params.get("message") or "Robot đã hoàn thành nhiệm vụ.")
                post_job_callback(
                    f"/api/jobs/{job_id}/execution/events/state",
                    {"status": "STEP_COMPLETED", "stepId": current_id, "stepType": "END", "result": step_result},
                )
                post_job_callback(
                    f"/api/jobs/{job_id}/execution/completed",
                    {"status": result_status, "message": msg},
                )
                return

            post_job_callback(
                f"/api/jobs/{job_id}/execution/events/state",
                {
                    "status": "STEP_COMPLETED" if step_ok else "STEP_FAILED",
                    "stepId": current_id,
                    "stepType": stype,
                    "result": step_result,
                },
            )

            next_id = transitions.get("on_success") if step_ok else (transitions.get("on_error") or transitions.get("on_timeout"))
            if not next_id:
                cur_idx = ordered_ids.index(current_id)
                next_id = ordered_ids[cur_idx + 1] if cur_idx + 1 < len(ordered_ids) else None
            current_id = str(next_id) if next_id else None

        post_job_callback(
            f"/api/jobs/{job_id}/execution/completed",
            {"status": "SUCCEEDED", "message": "Robot đã hoàn thành nhiệm vụ."},
        )

    threading.Thread(target=_run, daemon=True).start()


def handle_command(envelope: dict):
    correlation_id = envelope.get("correlationId")
    data = envelope.get("payload") if isinstance(envelope.get("payload"), dict) else envelope
    cmd = data.get("command") or data.get("Command") or envelope.get("command")
    print(f"[sim_robot] Received command: {cmd} | {data}", flush=True)

    if cmd == "preflight_workflow":
        send_command_response(correlation_id, {"status": "ok"})
        return
    if cmd == "cancel_workflow":
        job_id = data.get("job_id")
        if job_id:
            cancel_requested_jobs.add(str(job_id))
        send_command_response(correlation_id, {"status": "accepted"})
        return
    if cmd == "start_workflow":
        job_id = data.get("job_id")
        steps = data.get("steps") or []
        send_command_response(correlation_id, {"status": "accepted"})
        if job_id:
            cancel_requested_jobs.discard(str(job_id))
            run_workflow_async(str(job_id), steps)
        return

    if cmd == "activate_map":
        map_id = data.get("map_id") or data.get("mapId")
        if map_id:
            activate_map_async(str(map_id))
        send_command_response(correlation_id, {"status": "accepted"})
    elif cmd == "start_mapping":
        map_id = data.get("map_id") or data.get("mapId")
        with state_lock:
            explored.clear()
            state["x"] = 1.5
            state["y"] = 1.5
            state["yaw"] = 0.0
            state["mapping_active"] = True
            state["mapping_map_id"] = map_id
            state["navigation_active"] = False
            state["navigation_ready"] = False
            state["active_map_id"] = None
            state["localization_state"] = "UNLOCALIZED"
        send_command_response(correlation_id, {"status": "accepted"})
    elif cmd == "finish_mapping":
        with state_lock:
            map_id = data.get("map_id") or data.get("mapId") or state["mapping_map_id"]
            state["mapping_active"] = False
        if map_id:
            threading.Thread(target=upload_map, args=(str(map_id),), daemon=True).start()
        send_command_response(correlation_id, {"status": "accepted"})
    elif cmd == "manual_velocity":
        with state_lock:
            state["vx"] = float(data.get("linear_x", 0.0))
            state["az"] = float(data.get("angular_z", 0.0))
    elif cmd == "manual_stop":
        with state_lock:
            state["vx"] = 0.0
            state["az"] = 0.0
            clear_navigation_goal_locked()
        send_command_response(correlation_id, {"status": "accepted"})
    elif cmd == "set_initial_pose":
        pose = data.get("pose") or data
        with state_lock:
            state["x"] = float(pose.get("x", state["x"]))
            state["y"] = float(pose.get("y", state["y"]))
            state["yaw"] = float(pose.get("yaw", state["yaw"]))
            state["localization_state"] = "LOCALIZED"
            state["navigation_ready"] = True
        send_command_response(correlation_id, {"status": "accepted"})
    elif cmd == "start_navigation":
        target = data.get("target") or {}
        cmd_id = data.get("command_id") or uuid.uuid4().hex
        tx = float(target.get("x", state["x"]))
        ty = float(target.get("y", state["y"]))
        tyaw = target.get("theta", target.get("yaw"))
        tyaw = float(tyaw) if tyaw is not None else None
        with state_lock:
            set_navigation_goal_locked(tx, ty, tyaw, goal_id=cmd_id)
        send_command_response(correlation_id, {"status": "accepted", "command_id": cmd_id})
    elif cmd == "start_auto_charge":
        job_id = data.get("job_id")
        steps = data.get("steps") or []
        send_command_response(correlation_id, {"status": "accepted"})
        if job_id and steps:
            cancel_requested_jobs.discard(str(job_id))
            run_workflow_async(str(job_id), steps)


def on_connect(client, userdata, flags, reason_code, properties=None):
    print(f"[sim_robot] MQTT connected rc={reason_code}", flush=True)
    client.subscribe(TOPIC_CMD, qos=1)
    client.publish(TOPIC_STATUS, json.dumps({"robot_id": ROBOT_ID, "payload": {"status": "online"}}), qos=1)


def on_message(client, userdata, msg):
    try:
        payload = json.loads(msg.payload.decode("utf-8"))
        handle_command(payload)
    except Exception as ex:
        print(f"[sim_robot] Command parse error: {ex}", flush=True)


if hasattr(mqtt, "CallbackAPIVersion"):
    client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=ROBOT_ID)
else:
    client = mqtt.Client(client_id=ROBOT_ID)
client.username_pw_set(ROBOT_ID, SECRET)
client.will_set(TOPIC_STATUS, json.dumps({"robot_id": ROBOT_ID, "payload": {"status": "offline"}}), qos=1)
client.on_connect = on_connect
client.on_message = on_message

fetch_device_config()
client.connect(BROKER_HOST, BROKER_PORT, keepalive=30)
client.loop_start()

last_map_pub = 0.0
explored = set()
try:
    while True:
        dt = 0.25
        now = time.time()
        with state_lock:
            if state["goal_target"] is not None:
                tx, ty, tyaw = state["goal_target"]
                dx, dy = tx - state["x"], ty - state["y"]
                dist = math.hypot(dx, dy)
                if dist < 0.08:
                    state["x"], state["y"] = tx, ty
                    if tyaw is not None:
                        diff = math.atan2(math.sin(tyaw - state["yaw"]), math.cos(tyaw - state["yaw"]))
                        if abs(diff) > 0.06:
                            rot_step = min(abs(diff), 1.5 * dt)
                            state["yaw"] += rot_step if diff > 0 else -rot_step
                        else:
                            state["yaw"] = tyaw
                            clear_navigation_goal_locked()
                    else:
                        clear_navigation_goal_locked()
                else:
                    step = min(0.25, dist)
                    state["yaw"] = math.atan2(dy, dx)
                    state["x"] += (dx / dist) * step
                    state["y"] += (dy / dist) * step
            else:
                state["yaw"] += state["az"] * dt
                state["x"] = max(0.2, min(3.8, state["x"] + state["vx"] * math.cos(state["yaw"]) * dt))
                state["y"] = max(0.2, min(3.8, state["y"] + state["vx"] * math.sin(state["yaw"]) * dt))

            rx_cell = int(state["x"] / 0.05)
            ry_cell = int(state["y"] / 0.05)
            for gy in range(max(0, ry_cell - 22), min(80, ry_cell + 23)):
                for gx in range(max(0, rx_cell - 22), min(80, rx_cell + 23)):
                    if (gx - rx_cell) ** 2 + (gy - ry_cell) ** 2 <= 22 ** 2:
                        explored.add((gx, gy))

            tel = {
                "timestamp": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
                "pose": {"x": round(state["x"], 3), "y": round(state["y"], 3), "yaw": round(state["yaw"], 3)},
                "twist": {"linearX": state["vx"], "linearY": 0.0, "angularZ": state["az"]},
                "battery": round(state["battery"], 1),
                "localizationState": state["localization_state"],
                "navigationState": state["navigation_state"],
                "activeGoalId": state["active_goal_id"],
                "plannedPath": state["planned_path"],
                "error": None,
                "mappingActive": state["mapping_active"],
                "navigationActive": state["navigation_active"],
                "navigationReady": state["navigation_ready"],
                "navigationModeState": "RUNNING" if state["navigation_active"] else "STOPPED",
                "activeMapId": state["active_map_id"],
                "batteryUpdated": True,
                "isCharging": state["is_charging"],
            }
            is_mapping = state["mapping_active"]

        client.publish(TOPIC_TELEMETRY, json.dumps({"robot_id": ROBOT_ID, "payload": tel}), qos=0)

        if is_mapping and now - last_map_pub >= 1.0:
            last_map_pub = now
            grid_data = []
            for y in range(80):
                for x in range(80):
                    if (x, y) not in explored:
                        grid_data.append(-1)
                    elif x in (0, 1, 78, 79) or y in (0, 1, 78, 79) or ((20 <= x <= 24 or 52 <= x <= 56) and (15 <= y <= 65)):
                        grid_data.append(100)
                    else:
                        grid_data.append(0)
            client.publish(
                TOPIC_MAP,
                json.dumps({
                    "robot_id": ROBOT_ID,
                    "payload": {
                        "timestamp": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
                        "width": 80,
                        "height": 80,
                        "resolution": 0.05,
                        "originX": 0.0,
                        "originY": 0.0,
                        "originYaw": 0.0,
                        "data": grid_data,
                    },
                }),
                qos=0,
            )

        time.sleep(dt)
except KeyboardInterrupt:
    client.publish(TOPIC_STATUS, json.dumps({"status": "offline"}), qos=1)
    client.loop_stop()
    client.disconnect()
