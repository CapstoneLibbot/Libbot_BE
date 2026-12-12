#!/usr/bin/env python3
"""Mock LiBot Robot over MQTT for local/staging Backend testing.

Protocol-compatible with:
  - Libbot_BE: RobotMqttClient.cs, RobotMqttTopics.cs, RobotMqttRpcDispatcher.cs
  - Libbot_Robot: robot_app/core/mqtt_transport.py, runtime_gateway.py, workflow_engine.py

Usage examples:
  python3 scripts/mock_robot_mqtt.py --runtime real --password <pwd>
  python3 scripts/mock_robot_mqtt.py --runtime sim --no-tls --port 1883
"""

from __future__ import annotations

import argparse
import io
import json
import math
import os
import platform
import shutil
import ssl
import subprocess
import sys
import threading
import time
import uuid
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional

import paho.mqtt.client as mqtt

ROOT_TOPIC = "libot/v1"
STEP_TYPES = ["DISPLAY", "END", "EVALUATE", "MOVE", "NOTIFY", "PROCESS_DATA", "SCAN", "WAIT"]


def utc_now_iso(offset_sec: float = 0.0) -> str:
    return datetime.fromtimestamp(time.time() + offset_sec, timezone.utc).isoformat()


def bool_env(name: str, default: bool) -> bool:
    val = os.getenv(name)
    if val is None:
        return default
    return val.strip().lower() in {"1", "true", "yes", "on"}


class MockRobotMqtt:
    """Simulates a physical ('real') or Gazebo ('sim') LiBot runtime over MQTT."""

    def __init__(
        self,
        execution_mode: str,
        host: str,
        port: int,
        username: str,
        password: str,
        use_tls: bool,
        ca_cert: str,
        telemetry_hz: float,
        initial_battery: float,
        map_id: Optional[str] = None,
        step_mode: bool = False,
        use_webcam: bool = False,
        always_stream_camera: bool = False,
    ) -> None:
        self.execution_mode = execution_mode.strip().lower()
        if self.execution_mode not in {"real", "sim"}:
            raise ValueError("execution_mode must be 'real' or 'sim'.")

        self.host = host
        self.port = port
        self.username = username
        self.password = password
        self.use_tls = use_tls
        self.ca_cert = ca_cert
        self.telemetry_hz = max(1.0, min(telemetry_hz, 10.0))

        self._lock = threading.RLock()
        self._ready = threading.Event()
        self._stop_event = threading.Event()

        # Robot state (matches RobotTelemetryRequest & RobotRuntimeGateway)
        self.pose: Dict[str, float] = {"x": 0.0, "y": 0.0, "yaw": 0.0}
        self.twist: Dict[str, float] = {"linearX": 0.0, "linearY": 0.0, "angularZ": 0.0}
        self.battery: float = float(initial_battery)
        self._force_battery_report = True
        self._last_battery_report = 0.0
        self.localization_state = "LOCALIZED"
        self.navigation_mode_state = "READY"
        self.navigation_state = "IDLE"
        self.navigation_ready = True
        self.navigation_active = True
        self.mapping_active = False
        self.autonomous_mapping_state = "IDLE"
        self.autonomous_mapping_message: Optional[str] = None
        self.active_goal_id: Optional[str] = None
        self.active_map_id: Optional[str] = map_id
        self.planned_path: List[Dict[str, float]] = []
        self.error: Optional[str] = None
        self.simulation_speed = 1

        # Workflow / command tracking
        self._completed_commands: Dict[str, Dict[str, Any]] = {}
        self._inflight_commands: set[str] = set()
        self._pending_rpc: Dict[str, Dict[str, Any]] = {}
        self._executions: Dict[str, Dict[str, Any]] = {}
        self._nav_cancel_event = threading.Event()
        self._camera_stop_event: Optional[threading.Event] = None
        self.step_mode = step_mode
        self.use_webcam = use_webcam
        self.always_stream_camera = always_stream_camera

        client_id = os.getenv("LIBOT_MQTT_CLIENT_ID", f"libot-{self.execution_mode}-mock")
        self._client = mqtt.Client(
            callback_api_version=mqtt.CallbackAPIVersion.VERSION2,
            client_id=client_id,
            protocol=mqtt.MQTTv311,
            clean_session=True,
        )
        if self.username:
            self._client.username_pw_set(self.username, self.password)
        if self.use_tls:
            self._client.tls_set(
                ca_certs=self.ca_cert or None,
                cert_reqs=ssl.CERT_REQUIRED,
                tls_version=ssl.PROTOCOL_TLS_CLIENT,
            )
        self._client.will_set(
            self._topic("robot/status"),
            payload=json.dumps({"status": "offline", "execution_mode": self.execution_mode}),
            qos=1,
            retain=True,
        )
        self._client.on_connect = self._on_connect
        self._client.on_disconnect = self._on_disconnect
        self._client.on_message = self._on_message

    # ------------------------------------------------------------------
    # Lifecycle
    # ------------------------------------------------------------------

    def start(self) -> None:
        self._log(f"Connecting to {self.host}:{self.port} (tls={self.use_tls}, runtime={self.execution_mode}, user={self.username or '<anon>'})...")
        self._client.connect_async(self.host, self.port, keepalive=30)
        self._client.loop_start()
        threading.Thread(target=self._telemetry_loop, daemon=True).start()

    def stop(self) -> None:
        self._stop_event.set()
        self._nav_cancel_event.set()
        try:
            if self._client.is_connected():
                self._publish_json(
                    self._topic("robot/status"),
                    {"status": "offline", "execution_mode": self.execution_mode},
                    qos=1,
                    retain=True,
                )
                self._client.disconnect()
        finally:
            self._client.loop_stop()
        self._log("Disconnected cleanly.")

    # ------------------------------------------------------------------
    # MQTT Callbacks
    # ------------------------------------------------------------------

    def _on_connect(self, client: mqtt.Client, userdata: Any, flags: Any, reason_code: Any, properties: Any) -> None:
        if reason_code.is_failure:
            self._log(f"MQTT connect failed: {reason_code}")
            return
        client.subscribe(self._topic("backend/command"), qos=1)
        client.subscribe(self._topic("backend/rpc-reply"), qos=1)
        self._ready.set()
        self._publish_json(
            self._topic("robot/status"),
            {"status": "online", "execution_mode": self.execution_mode},
            qos=1,
            retain=True,
        )
        self._log("Connected & subscribed to backend/command + backend/rpc-reply.")
        if self.active_map_id is None:
            threading.Thread(target=self._sync_latest_map_id, daemon=True).start()
        if self.always_stream_camera:
            self.start_camera_stream(fps=8)

    def _sync_latest_map_id(self) -> None:
        try:
            res = self.send_rpc("maps.latest", {}, timeout=5.0)
            if isinstance(res, dict) and res.get("id"):
                with self._lock:
                    if self.active_map_id is None:
                        self.active_map_id = str(res["id"])
                self._log(f"Synced activeMapId from backend: {self.active_map_id}")
        except Exception as exc:
            self._log(f"Could not auto-sync activeMapId: {exc}")
        self.publish_sample_map()

    def _on_disconnect(self, client: mqtt.Client, userdata: Any, disconnect_flags: Any, reason_code: Any, properties: Any) -> None:
        self._ready.clear()
        if not self._stop_event.is_set():
            self._log(f"MQTT disconnected ({reason_code}); paho will auto-reconnect.")

    def _on_message(self, client: mqtt.Client, userdata: Any, message: mqtt.MQTTMessage) -> None:
        try:
            envelope = json.loads(message.payload.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError):
            return
        if envelope.get("execution_mode") != self.execution_mode:
            return

        if message.topic == self._topic("backend/rpc-reply"):
            corr = str(envelope.get("correlationId") or "")
            with self._lock:
                pending = self._pending_rpc.get(corr)
            if pending is not None:
                pending["reply"] = envelope
                pending["event"].set()
        elif message.topic == self._topic("backend/command"):
            threading.Thread(target=self._handle_command_envelope, args=(envelope,), daemon=True).start()

    # ------------------------------------------------------------------
    # Command Handling (backend/command -> robot/command-reply)
    # ------------------------------------------------------------------

    def _handle_command_envelope(self, envelope: Dict[str, Any]) -> None:
        corr = str(envelope.get("correlationId") or envelope.get("messageId") or "")
        if not corr:
            return
        with self._lock:
            cached = self._completed_commands.get(corr)
            if cached is not None:
                self._publish_json(self._topic("robot/command-reply"), dict(cached), qos=1)
                return
            if corr in self._inflight_commands:
                return
            self._inflight_commands.add(corr)

        try:
            expires = envelope.get("expiresAtUtc")
            if expires and datetime.fromisoformat(str(expires).replace("Z", "+00:00")) < datetime.now(timezone.utc):
                result: Dict[str, Any] = {"status": "error", "message": "Command expired before execution."}
            else:
                payload = envelope.get("payload")
                result = self._dispatch_command(payload)

            succeeded = isinstance(result, dict) and str(result.get("status", "")).lower() in {"ok", "accepted"}
            reply = {
                "messageId": uuid.uuid4().hex,
                "correlationId": corr,
                "execution_mode": self.execution_mode,
                "operation": envelope.get("operation", "command"),
                "sentAtUtc": utc_now_iso(),
                "success": succeeded,
                "payload": result if succeeded else None,
                "error": None if succeeded else str((result or {}).get("message", "Robot command failed.")),
            }
            with self._lock:
                self._completed_commands[corr] = reply
                if len(self._completed_commands) > 256:
                    self._completed_commands.pop(next(iter(self._completed_commands)))
            self._publish_json(self._topic("robot/command-reply"), reply, qos=1)
        except Exception as exc:
            self._publish_json(
                self._topic("robot/command-reply"),
                {
                    "messageId": uuid.uuid4().hex,
                    "correlationId": corr,
                    "execution_mode": self.execution_mode,
                    "operation": envelope.get("operation", "command"),
                    "sentAtUtc": utc_now_iso(),
                    "success": False,
                    "error": str(exc),
                },
                qos=1,
            )
        finally:
            with self._lock:
                self._inflight_commands.discard(corr)

    def _dispatch_command(self, payload: Any) -> Dict[str, Any]:
        if not isinstance(payload, dict):
            return {"status": "error", "message": "Command payload must be a JSON object."}

        cmd = str(payload.get("command", payload.get("action", ""))).lower()
        self._log(f"<- CMD '{cmd}': {json.dumps(payload, ensure_ascii=False)[:220]}")

        if cmd in {"ping", "health"}:
            return {"status": "ok", "message": "libot mock robot is running", "step_types": STEP_TYPES}

        if cmd == "preflight_workflow":
            return {"status": "ok", "ready": True, "execution_mode": self.execution_mode, "battery": self.battery}

        if cmd == "get_simulation_speed":
            if self.execution_mode != "sim":
                return {"status": "error", "message": "Simulation speed is available only for the SIM runtime."}
            return {"status": "ok", "multiplier": self.simulation_speed}

        if cmd == "set_simulation_speed":
            if self.execution_mode != "sim":
                return {"status": "error", "message": "Simulation speed is available only for the SIM runtime."}
            self.simulation_speed = int(payload.get("multiplier", 1))
            return {"status": "ok", "multiplier": self.simulation_speed}

        if cmd == "set_initial_pose":
            pose = payload.get("pose") or {}
            with self._lock:
                self.pose = {
                    "x": float(pose.get("x", 0.0)),
                    "y": float(pose.get("y", 0.0)),
                    "yaw": float(pose.get("yaw", 0.0)),
                }
                self.localization_state = "LOCALIZED"
            return {"status": "accepted", "pose": dict(self.pose)}

        if cmd == "start_navigation_mode":
            with self._lock:
                self.mapping_active = False
                self.navigation_active = True
                self.navigation_ready = True
                self.navigation_mode_state = "READY"
                self.active_map_id = str(payload.get("map_id") or "").strip() or self.active_map_id
            return {"status": "accepted", "navigation_active": True, "navigation_ready": True}

        if cmd == "start_navigation":
            return self._handle_start_navigation(payload)

        if cmd == "cancel_navigation":
            self._nav_cancel_event.set()
            with self._lock:
                self.navigation_state = "IDLE"
                self.active_goal_id = None
                self.planned_path = []
                self.twist = {"linearX": 0.0, "linearY": 0.0, "angularZ": 0.0}
            return {"status": "accepted"}

        if cmd == "manual_velocity":
            with self._lock:
                self.twist = {
                    "linearX": float(payload.get("linear_x", payload.get("linearX", 0.0))),
                    "linearY": float(payload.get("linear_y", payload.get("linearY", 0.0))),
                    "angularZ": float(payload.get("angular_z", payload.get("angularZ", 0.0))),
                }
                self.pose["x"] += self.twist["linearX"] * 0.2
                self.pose["y"] += self.twist["linearY"] * 0.2
                self.pose["yaw"] += self.twist["angularZ"] * 0.2
            return {"status": "accepted"}

        if cmd == "manual_stop":
            with self._lock:
                self.twist = {"linearX": 0.0, "linearY": 0.0, "angularZ": 0.0}
            return {"status": "accepted", "navigation_active": self.navigation_active, "navigation_restarted": False}

        if cmd in {"start_mapping", "start_autonomous_mapping"}:
            with self._lock:
                self.navigation_active = False
                self.navigation_ready = False
                self.navigation_mode_state = "STOPPED"
                self.mapping_active = True
                self.autonomous_mapping_state = "EXPLORING" if cmd == "start_autonomous_mapping" else "IDLE"
                self.autonomous_mapping_message = "Mock mapping started."
            self.publish_sample_map()
            return {"status": "accepted"}

        if cmd in {"stop_mapping", "stop_autonomous_mapping"}:
            with self._lock:
                self.mapping_active = False
                self.autonomous_mapping_state = "STOPPED"
                self.autonomous_mapping_message = "Mock mapping stopped."
            return {"status": "accepted"}

        if cmd == "save_map":
            stem = str(payload.get("file_stem") or f"mock_map_{int(time.time())}")
            self.publish_sample_map()
            return {"status": "ok", "file_stem": stem, "map_path": f"/ros2_ws/maps/{stem}.yaml"}

        if cmd in {"start_workflow", "start_auto_charge", "run_workflow"}:
            return self._handle_start_workflow(payload, is_auto_charge=(cmd == "start_auto_charge"))

        if cmd == "cancel_workflow":
            job_id = str(payload.get("job_id") or "")
            with self._lock:
                ex = self._executions.get(job_id)
                if not ex:
                    return {"status": "error", "message": "Workflow execution was not found."}
                ex["cancelled"] = True
            self._nav_cancel_event.set()
            return {"status": "accepted", "job_id": job_id}

        if cmd in {"submit_workflow_input", "workflow_input", "confirm_step", "submit_event"}:
            job_id = str(payload.get("job_id") or "")
            with self._lock:
                ex = self._executions.get(job_id)
                if not ex:
                    return {"status": "error", "message": f"Execution {job_id or '<missing>'} was not found."}
                if ex.get("wait_event"):
                    ex["wait_payload"] = payload
                    ex["wait_event"].set()
            return {"status": "ok", "job_id": job_id}

        if cmd == "get_execution":
            job_id = str(payload.get("job_id") or "")
            with self._lock:
                ex = self._executions.get(job_id)
                if not ex:
                    return {"status": "error", "message": f"Execution {job_id or '<missing>'} was not found."}
                snapshot = {
                    "status": ex.get("status", "running"),
                    "job_id": ex.get("job_id"),
                    "execution_mode": self.execution_mode,
                    "currentStep": ex.get("current_step"),
                    "stepRunId": ex.get("current_step_run_id"),
                    "currentStepName": ex.get("current_step_name"),
                    "currentStepType": ex.get("current_step_type"),
                    "expectedEventType": None,
                    "allowedValues": [],
                    "expectedBookId": ex.get("book_id"),
                    "result": ex.get("last_result"),
                    "last_result": ex.get("last_result"),
                    "last_error": ex.get("last_error"),
                    "error": ex.get("last_error"),
                }
            return {"status": "ok", "job_id": job_id, "execution": snapshot}

        if cmd == "start_camera_stream":
            fps = max(1, min(int(payload.get("fps", 8)), 15))
            self.start_camera_stream(fps=fps)
            return {"status": "accepted", "streaming": True, "fps": fps}

        if cmd == "stop_camera_stream":
            if not self.always_stream_camera:
                self.stop_camera_stream()
            return {"status": "accepted", "streaming": self.always_stream_camera}

        return {"status": "error", "message": f"Unsupported mock command '{cmd}'."}

    # ------------------------------------------------------------------
    # Simulated Navigation & Workflow Execution
    # ------------------------------------------------------------------

    def _handle_start_navigation(self, payload: Dict[str, Any]) -> Dict[str, Any]:
        target = payload.get("target") or payload.get("pose") or {}
        tx = float(target.get("x", 1.0))
        ty = float(target.get("y", 1.0))
        tyaw = float(target.get("yaw", target.get("theta", 0.0)))
        goal_id = str(payload.get("command_id") or uuid.uuid4().hex)

        self._nav_cancel_event.clear()
        with self._lock:
            self.active_goal_id = goal_id
            self.navigation_state = "NAVIGATING"
            self.planned_path = [
                {"x": self.pose["x"], "y": self.pose["y"]},
                {"x": (self.pose["x"] + tx) / 2.0, "y": (self.pose["y"] + ty) / 2.0},
                {"x": tx, "y": ty},
            ]

        def _nav_worker() -> None:
            steps = 8
            sx, sy = self.pose["x"], self.pose["y"]
            for i in range(1, steps + 1):
                if self._nav_cancel_event.is_set() or self._stop_event.is_set():
                    return
                with self._lock:
                    self.pose["x"] = sx + (tx - sx) * (i / steps)
                    self.pose["y"] = sy + (ty - sy) * (i / steps)
                    self.pose["yaw"] = tyaw
                    self.twist = {"linearX": 0.25, "linearY": 0.0, "angularZ": 0.0}
                time.sleep(0.25)
            with self._lock:
                self.twist = {"linearX": 0.0, "linearY": 0.0, "angularZ": 0.0}
                self.navigation_state = "SUCCEEDED"
                self.planned_path = []
                self.active_goal_id = None

        threading.Thread(target=_nav_worker, daemon=True).start()
        return {"status": "accepted", "command_id": goal_id}

    @staticmethod
    def _step_identifier(step: Dict[str, Any], index: int) -> str:
        raw = step.get("sequence") if step.get("sequence") is not None else step.get("id")
        return str(raw) if raw is not None and str(raw).strip() else f"step-{index + 1}"

    @staticmethod
    def _next_step_id(step_def: Dict[str, Any], step_result: Dict[str, Any], succeeded: bool) -> Any:
        transitions = step_def.get("transitions") or {}
        if not isinstance(transitions, dict):
            transitions = {}
        merged = {**step_def, **transitions}
        step_type = str(step_def.get("type", "")).upper()

        if step_type == "EVALUATE":
            if step_result.get("status") == "error":
                return merged.get("on_error")
            if step_result.get("result"):
                return merged.get("on_true", merged.get("on_true_step"))
            return merged.get("on_false", merged.get("on_false_step"))
        if step_type == "WAIT":
            status = step_result.get("status")
            if status == "event":
                return merged.get("on_event", merged.get("on_success"))
            if status == "timeout":
                return merged.get("on_timeout", merged.get("on_timeout_step"))
            if status == "cancelled":
                return merged.get("on_cancel", merged.get("on_cancel_step"))
        if succeeded:
            return merged.get("on_success")
        if step_result.get("status") == "timeout":
            return merged.get("on_timeout", merged.get("on_timeout_step", merged.get("on_error")))
        return merged.get("on_error")

    def _validate_workflow_steps(self, steps: List[Any], workflow_type: str) -> Optional[str]:
        if workflow_type in {"SEARCH_AND_GUIDE_TO_BOOK", "SEARCH_AND_GUIDE_TO_FACILITY"}:
            for idx, step in enumerate(steps):
                if not isinstance(step, dict) or not str(step.get("sequence") or "").strip():
                    return f"Guidance step at index {idx} requires a non-empty string 'sequence'."
                if "id" in step:
                    return f"Guidance step '{step.get('sequence')}' must not contain 'id'."
        known_ids = set()
        for idx, step in enumerate(steps):
            if not isinstance(step, dict):
                return f"Step at index {idx} must be a JSON object."
            sid = self._step_identifier(step, idx)
            if sid in known_ids:
                return f"Duplicate step identifier '{sid}'."
            known_ids.add(sid)
        for idx, step in enumerate(steps):
            transitions = step.get("transitions")
            if transitions is None:
                continue
            if not isinstance(transitions, dict):
                return f"Step '{self._step_identifier(step, idx)}' transitions must be an object."
            for key, target in transitions.items():
                if " " in str(key):
                    return f"Step '{self._step_identifier(step, idx)}' has invalid transition key '{key}'."
                if target is not None and str(target) not in known_ids:
                    return f"Step '{self._step_identifier(step, idx)}' transition '{key}' points to unknown step '{target}'."
        return None

    def _execute_mock_step(self, job_id: str, step: Dict[str, Any]) -> Dict[str, Any]:
        step_type = str(step.get("type", "UNKNOWN")).upper()
        params = step.get("params") if isinstance(step.get("params"), dict) else step

        if step_type == "MOVE":
            target = params.get("target") or {}
            with self._lock:
                self.navigation_state = "NAVIGATING"
                sx, sy, syaw = self.pose["x"], self.pose["y"], self.pose["yaw"]
                if isinstance(target, dict) and "x" in target and "y" in target:
                    tx = float(target["x"])
                    ty = float(target["y"])
                    tyaw = float(target.get("yaw", target.get("theta", syaw)))
                    self.planned_path = [
                        {"x": sx, "y": sy},
                        {"x": (sx + tx) / 2.0, "y": (sy + ty) / 2.0},
                        {"x": tx, "y": ty},
                    ]
                else:
                    tx, ty, tyaw = sx, sy, syaw
            nav_ticks = 6
            for tick in range(1, nav_ticks + 1):
                with self._lock:
                    if self._executions.get(job_id, {}).get("cancelled") or self._stop_event.is_set():
                        self.navigation_state = "IDLE"
                        self.planned_path = []
                        return {"status": "cancelled", "type": "MOVE", "move_status": "CANCELLED"}
                    self.pose["x"] = sx + (tx - sx) * (tick / nav_ticks)
                    self.pose["y"] = sy + (ty - sy) * (tick / nav_ticks)
                    self.pose["yaw"] = tyaw
                time.sleep(0.15)
            with self._lock:
                self.navigation_state = "IDLE"
                self.planned_path = []
                final_pose = dict(self.pose)
            return {
                "status": "ok",
                "type": "MOVE",
                "move_status": "COMPLETED",
                "final_pose": final_pose,
            }

        if step_type == "NOTIFY":
            channel = params.get("channel", "LOG")
            message = params.get("content", params.get("message", "Notification"))
            delivery = "simulated" if self.execution_mode == "sim" else "delivered"
            time.sleep(0.25)
            return {
                "status": "notified",
                "type": "NOTIFY",
                "channel": channel,
                "event_type": params.get("event_type"),
                "message": message,
                "payload": params.get("payload"),
                "delivery": delivery,
            }

        if step_type == "END":
            workflow_status = str(params.get("result_status", params.get("status", "SUCCEEDED"))).upper()
            return {
                "status": "ended" if workflow_status == "SUCCEEDED" else "failed",
                "type": "END",
                "workflow_status": workflow_status,
                "message": params.get("message"),
                "final_output": params.get("output", {}),
            }

        if step_type == "WAIT":
            ev = threading.Event()
            with self._lock:
                self._executions[job_id]["wait_event"] = ev
                self._executions[job_id]["wait_payload"] = None
            woken = ev.wait(timeout=float(min(params.get("timeout_sec", 1.5), 2.0)))
            with self._lock:
                wait_payload = self._executions[job_id].get("wait_payload")
                self._executions[job_id]["wait_event"] = None
            return {
                "status": "event" if woken else "timeout",
                "type": "WAIT",
                "data": wait_payload,
            }

        time.sleep(0.4)
        return {"status": "ok", "type": step_type}

    def _handle_start_workflow(self, payload: Dict[str, Any], is_auto_charge: bool = False) -> Dict[str, Any]:
        steps = payload.get("steps")
        if not isinstance(steps, list):
            return {"status": "error", "message": "start_workflow requires a steps array."}

        job_id = str(payload.get("job_id") or "")
        if not job_id:
            return {"status": "error", "message": "job_id is required."}
        initial_ctx = payload.get("initial_context") or {}
        workflow_type = str(initial_ctx.get("workflow_type") or "").upper()
        validation_error = self._validate_workflow_steps(steps, workflow_type)
        if validation_error is not None:
            return {"status": "error", "message": validation_error}

        indexed = {self._step_identifier(step, idx): (idx, step) for idx, step in enumerate(steps)}

        with self._lock:
            self._executions[job_id] = {
                "job_id": job_id,
                "book_id": initial_ctx.get("book_id"),
                "status": "accepted",
                "current_step": None,
                "current_step_run_id": None,
                "current_step_name": None,
                "current_step_type": None,
                "last_result": None,
                "last_error": None,
                "cancelled": False,
                "wait_event": None,
                "wait_payload": None,
                "step_event": threading.Event(),
                "auto_override": False,
            }

        def _wf_worker() -> None:
            self._emit_job_state(job_id, "ACCEPTED", initial_ctx.get("book_id"))
            time.sleep(0.2)
            final_status = "SUCCEEDED"
            error_msg = None
            index = 0
            visited = 0
            maximum_steps = max(len(steps) * 4, 1)

            while 0 <= index < len(steps) and visited < maximum_steps:
                with self._lock:
                    if self._executions[job_id]["cancelled"]:
                        final_status = "CANCELLED"
                        break
                step = steps[index]
                step_type = str(step.get("type", "UNKNOWN")).upper()
                step_id = self._step_identifier(step, index)
                step_name = step.get("name") or step_id
                step_run_id = uuid.uuid4().hex

                self._log(f"  [Workflow {job_id[:8]}] Step {step_id} ({step_type})")
                with self._lock:
                    ex_state = self._executions[job_id]
                    ex_state["status"] = "running"
                    ex_state["current_step"] = step_id
                    ex_state["current_step_run_id"] = step_run_id
                    ex_state["current_step_name"] = step_name
                    ex_state["current_step_type"] = step_type
                self._emit_job_state(
                    job_id,
                    "RUNNING",
                    initial_ctx.get("book_id"),
                    step_id=step_id,
                    step_run_id=step_run_id,
                    step_name=step_name,
                    step_type=step_type,
                )

                with self._lock:
                    ex_state = self._executions[job_id]
                    pause_here = self.step_mode and not ex_state["auto_override"]
                    step_ev = ex_state["step_event"]
                    step_ev.clear()
                if pause_here:
                    self._log(f"  [Paused] Step {step_id} ({step_type}). Type 'n' for next step or 'auto' to finish.")
                    while not step_ev.wait(timeout=0.5):
                        with self._lock:
                            if ex_state["cancelled"] or self._stop_event.is_set():
                                break
                    with self._lock:
                        if ex_state["cancelled"]:
                            final_status = "CANCELLED"
                            break

                step_result = self._execute_mock_step(job_id, step)
                visited += 1
                if step_result.get("status") == "cancelled":
                    final_status = "CANCELLED"
                    break

                succeeded = step_result.get("status") not in {"error", "failed", "timeout"}
                if step_type == "END":
                    succeeded = step_result.get("workflow_status") == "SUCCEEDED"
                step_error = None if succeeded else str(step_result.get("message") or step_result.get("error") or f"Step {step_name} failed.")

                with self._lock:
                    ex_state = self._executions[job_id]
                    ex_state["last_result"] = step_result
                    ex_state["last_error"] = step_error

                self._emit_job_state(
                    job_id,
                    "STEP_COMPLETED" if succeeded else "STEP_FAILED",
                    initial_ctx.get("book_id"),
                    step_id=step_id,
                    step_run_id=step_run_id,
                    step_name=step_name,
                    step_type=step_type,
                    result=step_result,
                    error=step_error,
                )

                if step_type == "END":
                    if step_result.get("workflow_status") != "SUCCEEDED":
                        final_status = "FAILED"
                        error_msg = step_result.get("message") or "Workflow ended with a failure status."
                    break

                next_id = self._next_step_id(step, step_result, succeeded)
                if next_id is not None:
                    target = indexed.get(str(next_id))
                    if target is None:
                        final_status = "FAILED"
                        error_msg = f"Unknown target step: {next_id}"
                        break
                    index = target[0]
                    continue

                if not succeeded:
                    final_status = "FAILED"
                    error_msg = step_error
                    break
                index += 1

            if is_auto_charge and final_status == "SUCCEEDED":
                self.set_battery(100.0)

            with self._lock:
                self._executions[job_id]["status"] = (
                    "completed" if final_status == "SUCCEEDED"
                    else "cancelled" if final_status == "CANCELLED"
                    else "error"
                )
            self._emit_job_completed(job_id, final_status, error_msg)
            self._log(f"  [Workflow {job_id[:8]}] Finished -> {final_status}")

        threading.Thread(target=_wf_worker, daemon=True).start()
        return {"status": "accepted", "job_id": job_id}

    def advance_step(self, auto_finish: bool = False) -> bool:
        with self._lock:
            for ex in reversed(list(self._executions.values())):
                if not ex["cancelled"]:
                    if auto_finish:
                        ex["auto_override"] = True
                    ex["step_event"].set()
                    return True
        return False

    def _emit_job_state(
        self,
        job_id: Any,
        status: str,
        book_id: Any = None,
        step_id: Optional[str] = None,
        step_run_id: Optional[str] = None,
        step_name: Optional[str] = None,
        step_type: Optional[str] = None,
        result: Optional[Dict[str, Any]] = None,
        error: Optional[str] = None,
    ) -> None:
        if not job_id:
            return
        body = {
            "jobId": job_id,
            "execution_mode": self.execution_mode,
            "status": status,
            "stepId": step_id,
            "stepRunId": step_run_id,
            "stepName": step_name,
            "stepType": step_type,
            "expectedEventType": None,
            "allowedValues": [],
            "expectedBookId": book_id,
            "result": result,
            "error": error,
        }
        try:
            self.send_rpc("job.execution.state", body, topic_suffix="robot/event", timeout=5.0)
        except Exception as exc:
            self._log(f"job.execution.state warning: {exc}")

    def _emit_job_completed(self, job_id: Any, status: str, message: Optional[str]) -> None:
        if not job_id:
            return
        body = {
            "jobId": job_id,
            "status": status,
            "message": message,
        }
        try:
            self.send_rpc("job.execution.completed", body, topic_suffix="robot/event", timeout=8.0)
        except Exception as exc:
            self._log(f"job.execution.completed warning: {exc}")

    # ------------------------------------------------------------------
    # Telemetry, Map & RPC helpers
    # ------------------------------------------------------------------

    def _telemetry_loop(self) -> None:
        interval = 1.0 / self.telemetry_hz
        while not self._stop_event.is_set():
            if self._ready.is_set():
                now = time.monotonic()
                with self._lock:
                    report_battery = self._force_battery_report or (now - self._last_battery_report >= 60.0)
                    payload: Dict[str, Any] = {
                        "timestamp": utc_now_iso(),
                        "pose": dict(self.pose),
                        "twist": dict(self.twist),
                        "batteryUpdated": report_battery,
                        "localizationState": self.localization_state,
                        "navigationState": self.navigation_state,
                        "activeGoalId": self.active_goal_id,
                        "plannedPath": list(self.planned_path),
                        "error": self.error,
                        "mappingActive": self.mapping_active,
                        "navigationActive": self.navigation_active,
                        "autonomousMappingState": self.autonomous_mapping_state,
                        "autonomousMappingMessage": self.autonomous_mapping_message,
                        "navigationReady": self.navigation_ready,
                        "navigationModeState": self.navigation_mode_state,
                        "activeMapId": self.active_map_id,
                    }
                    if report_battery:
                        payload["battery"] = round(self.battery, 1)
                        self._force_battery_report = False
                        self._last_battery_report = now
                self._publish_json(self._topic("robot/telemetry"), self._envelope("telemetry", payload), qos=0)
            time.sleep(interval)

    def start_camera_stream(self, fps: int = 8) -> None:
        if self._camera_stop_event is not None and not self._camera_stop_event.is_set():
            return
        self._camera_stop_event = threading.Event()
        target = self._webcam_stream_loop if self.use_webcam else self._camera_stream_loop
        threading.Thread(
            target=target,
            args=(self._camera_stop_event, fps),
            daemon=True,
        ).start()
        self._log(f"Camera stream started (mode={'webcam' if self.use_webcam else 'mock'}, fps={fps}).")

    def stop_camera_stream(self) -> None:
        if self._camera_stop_event is not None and not self._camera_stop_event.is_set():
            self._camera_stop_event.set()
            self._log("Camera stream stopped.")

    def _webcam_stream_loop(self, stop_ev: threading.Event, fps: int) -> None:
        ffmpeg = shutil.which("ffmpeg")
        if not ffmpeg:
            self._log("ffmpeg not found; falling back to mock camera.")
            self._camera_stream_loop(stop_ev, fps)
            return
        if platform.system() == "Darwin":
            cmd = [ffmpeg, "-f", "avfoundation", "-framerate", "30", "-video_size", "640x480", "-i", "0", "-vf", f"fps={fps}", "-f", "mjpeg", "-q:v", "6", "-"]
        else:
            cmd = [ffmpeg, "-f", "v4l2", "-video_size", "640x480", "-i", "/dev/video0", "-vf", f"fps={fps}", "-f", "mjpeg", "-q:v", "6", "-"]

        proc = None
        frames = 0
        try:
            proc = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            buf = bytearray()
            assert proc.stdout is not None
            while not stop_ev.is_set() and not self._stop_event.is_set():
                chunk = proc.stdout.read(4096)
                if not chunk:
                    err = proc.stderr.read().decode("utf-8", errors="ignore").strip() if proc.stderr else ""
                    if err:
                        self._log(f"ffmpeg exited: {err.splitlines()[-1]}")
                    break
                buf.extend(chunk)
                while True:
                    soi = buf.find(b"\xff\xd8")
                    if soi == -1:
                        buf.clear()
                        break
                    eoi = buf.find(b"\xff\xd9", soi + 2)
                    if eoi == -1:
                        if soi > 0:
                            del buf[:soi]
                        break
                    jpeg = bytes(buf[soi : eoi + 2])
                    del buf[: eoi + 2]
                    if self._ready.is_set():
                        self._client.publish(self._topic("robot/camera"), jpeg, qos=0, retain=False)
                        frames += 1
                        if frames == 1:
                            self._log(f"Webcam streaming live ({len(jpeg)} bytes/frame).")
            if frames == 0 and not stop_ev.is_set():
                self._log("Webcam produced 0 frames; falling back to mock camera.")
                self._camera_stream_loop(stop_ev, fps)
        except Exception as exc:
            self._log(f"Webcam error ({exc}); falling back to mock camera.")
            self._camera_stream_loop(stop_ev, fps)
        finally:
            if proc is not None and proc.poll() is None:
                proc.terminate()

    def _camera_stream_loop(self, stop_ev: threading.Event, fps: int) -> None:
        from PIL import Image, ImageDraw
        interval = 1.0 / fps
        frame_no = 0
        while not stop_ev.is_set() and not self._stop_event.is_set():
            if self._ready.is_set():
                frame_no += 1
                img = Image.new("RGB", (640, 360), (16, 42, 76))
                d = ImageDraw.Draw(img)
                d.rectangle([16, 16, 624, 344], outline=(81, 163, 233), width=3)
                d.text((32, 36), f"LiBot Mock Camera [{self.execution_mode}]", fill=(255, 255, 255))
                d.text((32, 72), f"Frame #{frame_no}  |  {datetime.now().strftime('%H:%M:%S.%f')[:-3]}", fill=(160, 215, 255))
                with self._lock:
                    d.text((32, 108), f"Pose: x={self.pose['x']:.2f}, y={self.pose['y']:.2f}, yaw={self.pose['yaw']:.2f}", fill=(200, 240, 200))
                    d.text((32, 144), f"Battery: {self.battery:.1f}%  |  Nav: {self.navigation_state}", fill=(255, 230, 150))
                # Moving live indicator bar
                bx = 32 + ((frame_no * 18) % 540)
                d.rectangle([32, 290, 608, 306], outline=(81, 163, 233), width=1)
                d.rectangle([bx, 292, bx + 36, 304], fill=(80, 230, 160))
                buf = io.BytesIO()
                img.save(buf, format="JPEG", quality=65)
                self._client.publish(self._topic("robot/camera"), buf.getvalue(), qos=0, retain=False)
            stop_ev.wait(interval)

    def set_battery(self, level: float) -> None:
        with self._lock:
            self.battery = max(0.0, min(100.0, float(level)))
            self._force_battery_report = True
        self._log(f"Battery set to {self.battery:.1f}% (will report on next telemetry tick).")

    def publish_sample_map(self) -> None:
        width, height = 20, 20
        cells = [0] * (width * height)
        for i in range(width):
            cells[i] = 100
            cells[(height - 1) * width + i] = 100
            cells[i * width] = 100
            cells[i * width + (width - 1)] = 100
        grid = {
            "width": width,
            "height": height,
            "resolution": 0.25,
            "origin": {"x": -2.5, "y": -2.5, "yaw": 0.0},
            "data": cells,
        }
        self._publish_json(self._topic("robot/map"), self._envelope("map", grid), qos=1)
        self._log("Published 20x20 sample OccupancyGrid to robot/map.")

    def send_rpc(
        self,
        operation: str,
        payload: Dict[str, Any],
        topic_suffix: str = "robot/rpc-request",
        timeout: float = 10.0,
    ) -> Any:
        if not self._ready.wait(max(0.5, timeout)):
            raise TimeoutError("MQTT broker not connected.")
        corr = uuid.uuid4().hex
        wait_box: Dict[str, Any] = {"event": threading.Event()}
        with self._lock:
            self._pending_rpc[corr] = wait_box
        env = self._envelope(operation, payload)
        env["correlationId"] = corr
        env["expiresAtUtc"] = utc_now_iso(offset_sec=timeout)
        try:
            self._publish_json(self._topic(topic_suffix), env, qos=1)
            if not wait_box["event"].wait(timeout):
                raise TimeoutError(f"MQTT RPC '{operation}' timed out.")
            reply = wait_box.get("reply", {})
            if not reply.get("success", False):
                raise RuntimeError(reply.get("error") or f"RPC '{operation}' failed.")
            return reply.get("payload")
        finally:
            with self._lock:
                self._pending_rpc.pop(corr, None)

    def _envelope(self, operation: str, payload: Dict[str, Any]) -> Dict[str, Any]:
        return {
            "messageId": uuid.uuid4().hex,
            "execution_mode": self.execution_mode,
            "operation": operation,
            "sentAtUtc": utc_now_iso(),
            "payload": payload,
        }

    def _publish_json(self, topic: str, data: Dict[str, Any], qos: int = 1, retain: bool = False) -> None:
        if not self._client.is_connected():
            return
        self._client.publish(topic, json.dumps(data, separators=(",", ":"), ensure_ascii=False), qos=qos, retain=retain)

    def _topic(self, suffix: str) -> str:
        return f"{ROOT_TOPIC}/{self.execution_mode}/{suffix}"

    def _log(self, msg: str) -> None:
        ts = datetime.now().strftime("%H:%M:%S")
        print(f"[{ts}][{self.execution_mode}] {msg}", flush=True)


def run_interactive_cli(robot: MockRobotMqtt) -> None:
    print(
        "\nInteractive commands: help | status | n (next step) | auto | step on|off | cam on|off | battery <0-100> | pose <x> <y> [yaw] | map | rpc <op> [json] | quit\n",
        flush=True,
    )
    for raw in sys.stdin:
        line = raw.strip()
        if not line:
            continue
        parts = line.split(maxsplit=2)
        cmd = parts[0].lower()
        try:
            if cmd in {"quit", "exit"}:
                break
            elif cmd == "help":
                print("  status | n (next step) | auto | step on|off | cam on|off | battery <0-100> | pose <x> <y> [yaw] | map | rpc <op> [json] | quit", flush=True)
            elif cmd == "cam" and len(parts) >= 2:
                if parts[1].lower() in {"on", "1", "true", "start"}:
                    robot.always_stream_camera = True
                    robot.start_camera_stream(fps=8)
                else:
                    robot.always_stream_camera = False
                    robot.stop_camera_stream()
            elif cmd in {"n", "next"}:
                if not robot.advance_step(auto_finish=False):
                    print("  No active workflow waiting for next step.", flush=True)
            elif cmd == "auto":
                if not robot.advance_step(auto_finish=True):
                    print("  No active workflow.", flush=True)
            elif cmd == "step" and len(parts) >= 2:
                robot.step_mode = parts[1].lower() in {"on", "1", "true"}
                print(f"  step_mode={robot.step_mode}", flush=True)
            elif cmd == "status":
                print(
                    f"  pose={robot.pose} battery={robot.battery}% nav={robot.navigation_state} "
                    f"loc={robot.localization_state} map_active={robot.mapping_active}",
                    flush=True,
                )
            elif cmd == "battery" and len(parts) >= 2:
                robot.set_battery(float(parts[1]))
            elif cmd == "pose" and len(parts) >= 2:
                nums = line.split()[1:]
                x = float(nums[0])
                y = float(nums[1]) if len(nums) > 1 else 0.0
                yaw = float(nums[2]) if len(nums) > 2 else 0.0
                with robot._lock:
                    robot.pose = {"x": x, "y": y, "yaw": yaw}
                print(f"  pose updated -> {robot.pose}", flush=True)
            elif cmd == "map":
                robot.publish_sample_map()
            elif cmd == "rpc" and len(parts) >= 2:
                op = parts[1]
                body = json.loads(parts[2]) if len(parts) == 3 else {}
                res = robot.send_rpc(op, body)
                print(f"  RPC '{op}' -> {json.dumps(res, ensure_ascii=False)[:400]}", flush=True)
            else:
                print("  Unknown command. Type 'help'.", flush=True)
        except Exception as exc:
            print(f"  Error: {exc}", flush=True)


def load_dotenv_file(path: Path) -> Dict[str, str]:
    values: Dict[str, str] = {}
    if not path.exists():
        return values
    for raw in path.read_text(encoding="utf-8").splitlines():
        s = raw.strip()
        if not s or s.startswith("#") or "=" not in s:
            continue
        k, v = s.split("=", 1)
        values[k.strip()] = v.strip().strip('"').strip("'")
    return values


def main() -> None:
    repo_dir = Path(__file__).resolve().parent.parent
    default_env = repo_dir / "docker" / ".env"

    parser = argparse.ArgumentParser(description="Mock LiBot Robot MQTT client for BE testing.")
    parser.add_argument("--target", choices=["local", "vm"], default="local", help="Preset target: local (127.0.0.1) or vm (20.239.60.50).")
    parser.add_argument("--env-file", default=str(default_env), help="Path to .env file for auto-loading MQTT credentials.")
    parser.add_argument("--runtime", default=os.getenv("LIBOT_EXECUTION_MODE", "real"), choices=["real", "sim"])
    parser.add_argument("--host", default=None, help="MQTT broker host (overrides --target).")
    parser.add_argument("--port", type=int, default=int(os.getenv("LIBOT_MQTT_PORT", "8883")))
    parser.add_argument("--username", default=None)
    parser.add_argument("--password", default=None)
    parser.add_argument("--ca-cert", default=None, help="Path to CA cert (auto-selected by --target).")
    parser.add_argument("--no-tls", action="store_true", help="Disable TLS (overrides LIBOT_MQTT_TLS).")
    parser.add_argument("--rate", type=float, default=2.0, help="Telemetry publish rate in Hz (1-10).")
    parser.add_argument("--battery", type=float, default=85.0, help="Initial battery percentage.")
    parser.add_argument("--map-id", default=None, help="Initial activeMapId (auto-fetched from maps.latest if omitted).")
    parser.add_argument("--step", action="store_true", help="Pause at each workflow step; type 'n' to advance.")
    parser.add_argument("--camera", action="store_true", help="Start camera streaming immediately on connect.")
    parser.add_argument("--webcam", action="store_true", help="Stream real Mac/Linux webcam via ffmpeg instead of mock canvas.")
    args = parser.parse_args()

    dotenv = load_dotenv_file(Path(args.env_file))
    runtime = args.runtime.strip().lower()

    if args.target == "vm":
        default_host = dotenv.get("MOCK_VM_HOST") or "20.239.60.50"
        default_ca = repo_dir / ".mqtt" / "certs" / "vm-ca.crt"
    else:
        default_host = os.getenv("LIBOT_MQTT_HOST") or "127.0.0.1"
        default_ca = repo_dir / ".mqtt" / "certs" / "ca.crt"

    host = args.host or default_host
    ca_cert = args.ca_cert or os.getenv("LIBOT_MQTT_CA_CERT") or (str(default_ca) if default_ca.exists() else "")
    use_tls = False if args.no_tls else bool_env("LIBOT_MQTT_TLS", True)

    env_user_key = "MQTT_REAL_USERNAME" if runtime == "real" else "MQTT_SIM_USERNAME"
    env_pass_key = "MQTT_REAL_PASSWORD" if runtime == "real" else "MQTT_SIM_PASSWORD"
    username = args.username or os.getenv("LIBOT_MQTT_USERNAME") or dotenv.get(env_user_key) or runtime
    password = args.password if args.password is not None else (os.getenv("LIBOT_MQTT_PASSWORD") or dotenv.get(env_pass_key, ""))

    robot = MockRobotMqtt(
        execution_mode=runtime,
        host=host,
        port=args.port,
        username=username,
        password=password,
        use_tls=use_tls,
        ca_cert=ca_cert,
        telemetry_hz=args.rate,
        initial_battery=args.battery,
        map_id=args.map_id,
        step_mode=args.step,
        use_webcam=args.webcam,
        always_stream_camera=args.camera,
    )
    robot.start()
    try:
        if sys.stdin.isatty():
            run_interactive_cli(robot)
        else:
            while True:
                time.sleep(1.0)
    except KeyboardInterrupt:
        pass
    finally:
        robot.stop()


if __name__ == "__main__":
    main()
