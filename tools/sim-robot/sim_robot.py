from __future__ import annotations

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


def post_job_callback(path: str, body: dict):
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
        with urllib.request.urlopen(req, timeout=10) as resp:
            print(f"[sim_robot] POST {path} -> HTTP {resp.status}", flush=True)
    except Exception as ex:
        print(f"[sim_robot] POST {path} error: {ex}", flush=True)


cancel_requested_jobs = set()


def run_workflow_async(job_id: str, steps: list):
    def _run():
        print(f"[sim_robot] Running workflow job={job_id} ({len(steps)} steps)", flush=True)
        for idx, step in enumerate(steps):
            if job_id in cancel_requested_jobs:
                post_job_callback(
                    f"/api/jobs/{job_id}/execution/completed",
                    {"status": "CANCELLED", "message": "Robot đã dừng theo yêu cầu hủy."},
                )
                return
            seq = step.get("sequence") or str(idx + 1)
            stype = (step.get("type") or "STEP").upper()
            params = step.get("params") or {}
            post_job_callback(
                f"/api/jobs/{job_id}/execution/events/state",
                {
                    "status": "RUNNING",
                    "stepId": str(seq),
                    "stepType": stype,
                    "message": f"Đang thực hiện bước {seq} ({stype})",
                },
            )
            target = params.get("target")
            if isinstance(target, dict) and "x" in target and "y" in target:
                tx, ty = float(target["x"]), float(target["y"])
                tyaw = target.get("theta", target.get("yaw"))
                tyaw = float(tyaw) if tyaw is not None else None
                with state_lock:
                    state["goal_target"] = (tx, ty, tyaw)
                    state["navigation_state"] = "NAVIGATING"
                for _ in range(40):
                    if job_id in cancel_requested_jobs:
                        with state_lock:
                            state["goal_target"] = None
                            state["planned_path"] = None
                            state["navigation_state"] = "IDLE"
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
                time.sleep(0.8)

            step_result = {"pose": {"x": state["x"], "y": state["y"], "yaw": state["yaw"]}}
            if stype == "NOTIFY":
                notify_content = params.get("content") or params.get("message")
                notify_channel = params.get("channel") or "SPEAKER_TTS"
                if notify_content:
                    step_result["message"] = str(notify_content)
                    step_result["channel"] = str(notify_channel)

            post_job_callback(
                f"/api/jobs/{job_id}/execution/events/state",
                {
                    "status": "STEP_COMPLETED",
                    "stepId": str(seq),
                    "stepType": stype,
                    "result": step_result,
                },
            )
            if stype == "END":
                break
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
    elif cmd == "finish_mapping":
        with state_lock:
            map_id = data.get("map_id") or data.get("mapId") or state["mapping_map_id"]
            state["mapping_active"] = False
        if map_id:
            threading.Thread(target=upload_map, args=(str(map_id),), daemon=True).start()
    elif cmd == "manual_velocity":
        with state_lock:
            state["vx"] = float(data.get("linear_x", 0.0))
            state["az"] = float(data.get("angular_z", 0.0))
    elif cmd == "manual_stop":
        with state_lock:
            state["vx"] = 0.0
            state["az"] = 0.0
            state["goal_target"] = None
            state["planned_path"] = None
            state["active_goal_id"] = None
            state["navigation_state"] = "IDLE"
    elif cmd == "set_initial_pose":
        pose = data.get("pose") or data
        with state_lock:
            state["x"] = float(pose.get("x", state["x"]))
            state["y"] = float(pose.get("y", state["y"]))
            state["yaw"] = float(pose.get("yaw", state["yaw"]))
            state["localization_state"] = "LOCALIZED"
            state["navigation_ready"] = True
    elif cmd == "start_navigation":
        target = data.get("target") or {}
        cmd_id = data.get("command_id") or uuid.uuid4().hex
        tx = float(target.get("x", state["x"]))
        ty = float(target.get("y", state["y"]))
        tyaw = target.get("theta", target.get("yaw"))
        tyaw = float(tyaw) if tyaw is not None else None
        with state_lock:
            state["active_goal_id"] = cmd_id
            state["goal_target"] = (tx, ty, tyaw)
            state["planned_path"] = [
                {"x": state["x"], "y": state["y"]},
                {"x": (state["x"] + tx) / 2, "y": (state["y"] + ty) / 2},
                {"x": tx, "y": ty},
            ]
            state["navigation_state"] = "NAVIGATING"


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
                            state["goal_target"] = None
                            state["planned_path"] = None
                            state["active_goal_id"] = None
                            state["navigation_state"] = "IDLE"
                    else:
                        state["goal_target"] = None
                        state["planned_path"] = None
                        state["active_goal_id"] = None
                        state["navigation_state"] = "IDLE"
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
