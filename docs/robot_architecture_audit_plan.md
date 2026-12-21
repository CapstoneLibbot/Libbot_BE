# Plan Quét & Chuẩn hóa Toàn diện Source `Libbot_Robot`

> [!NOTE]
> Tài liệu lập kế hoạch rà soát, đối chiếu và chuẩn hóa toàn bộ source `Libbot_Robot` theo kiến trúc chuẩn tại [libbot_architecture_review.md](file:///Users/mac/Projects/captones/Libbot_BE/docs/libbot_architecture_review.md) và luồng E2E tại [libbot_robot_e2e_flow.pdf](file:///Users/mac/Projects/captones/Libbot_BE/docs/libbot_robot_e2e_flow.pdf).
> **Nguyên tắc thực hiện:** Quét từng Phase nhỏ, đối chiếu 1-1 với `Libbot_BE` (`LiBot.Api` / `LiBot.Infrastructure`) và `tools/sim-robot`; mọi `if/else` đoán mò, fallback `real`/`sim`, hoặc RPC loopback cũ đều phải ghi nhận rõ để loại bỏ triệt để.

---

## Tổng quan Đánh giá Sơ bộ (Hiện trạng `origin/fix/robot`)

- **Điểm tốt:** Team đã gỡ bỏ phần lớn hạ tầng Gazebo/simulation, bỏ `roboflow_patrol.py`, bỏ đẩy ảnh camera qua MQTT, bỏ `__return_to_wait_point` cứng, và đã chuyển sang `device.json` (`robot_id`, `mqtt_secret`) + `MediaMTX` RTSP.
- **Các nhóm vấn đề chính cần quét & xử lý dứt điểm:**
  1. **Xung đột State Machine:** `_start_mapping()` và `_manual_velocity()` trong `runtime_gateway.py` vẫn chặn cứng nếu `_navigation_process` (Nav2) đang chạy (`"Stop Nav2 before ..."`), gây kẹt luồng khi đang ở map cũ muốn quét map mới hoặc lái tay trên `/operations`.
  2. **Thiếu Auth trên HTTP trực tiếp:** `inventory_detection.py` (và cần kiểm tra thêm `process_data.py`) đang `POST /api/workflow-data/inventory/evidence` bằng `urllib` **không có header xác thực Robot**, dễ bị `401 Unauthorized` từ BE (`[Authorize(Policy = AuthPolicies.RobotOrLibrarian)]`).
  3. **Tàn dư context cũ (`real` / `sim` & `robot/rpc-request`):** `workflow_engine.py`, `steps/scan.py`, `steps/process_data.py`, `inventory_detection.py`, `mqtt_transport.py` vẫn còn hardcode `execution_mode = "real"`, rẽ nhánh `if execution_mode == "sim"`, và đi vòng qua MQTT RPC `robot/rpc-request`.
  4. **Chất lượng code & kích thước file:** `runtime_gateway.py` (~3.040 dòng) và `workflow_engine.py` (~1.165 dòng) đang ôm quá nhiều trách nhiệm; cần kiểm tra kỹ lỗi nuốt exception, thread safety, và các file config ROS2 thừa (như `ros_gz_bridge.yaml`).

---

## Lộ trình Quét & Chuẩn hóa (6 Phase)

| Phase | Phạm vi & File trọng tâm | Mục tiêu kiểm tra & chuẩn hóa |
|---|---|---|
| **P1** | **Setup, Provisioning, Device Config & Kết nối (EMQX / MediaMTX)**<br/>`main.py`, `core/hotspot_setup.py`, `core/device_config.py`, `core/mqtt_transport.py`, camera RTSP trong `runtime_gateway.py` | - Kiểm tra luồng AP `LIBBOT-SETUP` (`192.168.4.1`), nạp `device.json`, kết nối Wi-Fi, `factory_reset`.<br/>- Đối soát `GET /api/device/config` và `sync_config`: nhận đủ 9 `EffectiveParams` + `capabilities` + `desired_active_map`.<br/>- Kiểm tra MQTT auth (`username=robot_id`, `password=mqtt_secret`), LWT `offline`, và loại bỏ `execution_mode` khỏi `robot/status` / `mqtt_transport`.<br/>- Kiểm tra luồng RTSP đẩy lên `MediaMTX` (đúng credential, tự restart khi đứt, không chạm MQTT). |
| **P2** | **State Machine bản đồ: SLAM, Activate Map, Auto-Localization & Zones**<br/>`runtime_gateway.py` (phần map, Nav2 lifecycle, AMCL, zones, telemetry) | - Chuẩn hóa state machine giữa 3 chế độ: `IDLE/STOPPED` ↔ `MAPPING (SLAM)` ↔ `NAVIGATION (Nav2)`.<br/>- Sửa xung đột `_start_mapping()` khi Nav2 đang chạy (chủ động dừng Nav2, clear `_active_map_id`, đặt `UNLOCALIZED`).<br/>- Đối soát `_activate_map()`: tải & cache `.pgm`/`.yaml` theo `checksum_sha256`, phát `MAP_LOAD_FAILED` nếu lỗi, chạy Auto-Localization 4 lớp (`last_pose` → `CHARGER` → 360° → `UNLOCALIZED`).<br/>- Kiểm tra `_update_navigation_zones()` & `_replan_active_navigation_goal()` khi CRUD `KEEP_OUT` / `SPEED_LIMIT`.<br/>- Đối soát từng field telemetry gửi lên BE (`localizationState`, `mappingActive`, `navigationActive`, `navigationReady`, `activeMapId`, `isCharging`, `battery`). |
| **P3** | **Di chuyển, Lái tay & ROS2 / STM32 Hardware Layer**<br/>`runtime_gateway.py` (`_manual_velocity`, `_navigate_to_pose`), `hardware/navigation.py`, `hardware/motion_safety.py`, `hardware/shelf_motion.py`, `ros2_ws/src/libbot_stm32/*`, `ros2_ws/src/libot_bringup/*` | - Kiểm tra `_manual_velocity()` khi Nav2 đang chạy ở `/operations`, fallback `max_wheel_speed_mm_s`, kinematics 4 bánh Mecanum, dead-man switch `0.3–0.5s`, và STM32 ACK (`0.15s`).<br/>- Kiểm tra `MoveStep` & `NavigationController` (`NORMAL` / `SLOW_GUIDE` / `PATROL`, `WAIT_RESUME` / `REROUTE`).<br/>- Rà soát `ros2_ws/src/libot_bringup`: lọc bỏ file thừa từ Gazebo/sim (vd `ros_gz_bridge.yaml`) và kiểm tra param `nav2.yaml` / `mapper_params_online_async.yaml` khớp với `footprint_radius`, `max_linear_speed`. |
| **P4** | **Workflow Engine & 5 Nhiệm vụ chuẩn**<br/>`core/workflow_engine.py`, `core/context.py`, `steps/*` (`move.py`, `scan.py`, `process_data.py`, `notify.py`, `wait.py`, `camera.py`, `inventory_*.py`, `evaluate.py`, `display.py`, `end.py`) | - Loại bỏ triệt để toàn bộ nhánh `execution_mode == "sim" / "real"` và fallback đoán mò trong `workflow_engine.py`, `scan.py`, `process_data.py`.<br/>- Chuẩn hóa **HTTP REST Client dùng chung** có gắn Robot Auth (`X-Robot-Id`, `X-Robot-Secret`) cho mọi step gọi BE (`/api/workflow-data/*`, `/api/book-guidance/*`), thay thế dần `mqtt_transport.request_http` (`robot/rpc-request`).<br/>- Đối soát đủ 5 luồng nghiệp vụ với BE: **Dẫn đường (`BOOK_GUIDANCE`)**, **Kiểm kê (`BOOKSHELF_INVENTORY`)**, **Tuần tra (`PATROL`)**, **Sạc pin (`ROBOT_RETURN_AND_CHARGING`)**, **Đỗ chờ (`PARK`)**.<br/>- Kiểm tra kiểm soát `capabilities` (`has_camera`, `has_speaker`, `has_auto_dock`), `book_detect_conf_threshold`, `shelf_clearance_m`, `CAPTURE_IMAGE` kèm `endpoint_name`, và `job.execution.state` / `completed`. |
| **P5** | **Peripherals & AI Sidecar (IMX500, Barcode, QR, LiDAR, Speaker, UI)**<br/>`hardware/imx500_*.py`, `inventory_detection.py`, `patrol_*.py`, `shelf_*.py`, `barcode_scanner.py`, `qr_code_reader.py`, `speaker.py`, `ui_controller.py` | - Sửa lỗi thiếu Auth header ở `inventory_detection.py` (`inventory/evidence`) và `patrol_evidence.py`.<br/>- Gỡ bỏ hardcode `"execution_mode": "real"` trong payload.<br/>- Kiểm tra xử lý lỗi, timeout, đóng socket/thread sạch sẽ khi `stop()` hoặc `cancel_workflow`, không nuốt exception âm thầm. |
| **P6** | **Kiểm tra Chất lượng Code, Đối soát Contract 3 chiều & Checklist Test Xe thật**<br/>Toàn bộ `Libbot_Robot` đối chiếu với `Libbot_BE` | - Đánh giá chất lượng code (tách module gọn nếu cần, loại bỏ code chết, chuẩn hóa error codes).<br/>- Lập bảng đối soát Contract cuối cùng (**MQTT Topics + Commands + Telemetry + REST APIs**).<br/>- Chạy test unit/integration có sẵn (`pytest`) và checklist nghiệm thu E2E trên robot thật. |

---

## Nhật ký Đối soát & Phát hiện (Cập nhật dần sau mỗi Phase)

### P1 — Setup, Provisioning, Device Config & Kết nối (EMQX / MediaMTX)
- **File đã kiểm tra:** `main.py`, `core/hotspot_setup.py`, `core/device_config.py`, `core/mqtt_transport.py`, `runtime_gateway.py` (`_start_camera_stream`, `_stop_camera_stream`), đối chiếu `RobotManagementModels.cs`.
- **Những điểm đã khớp chuẩn:**
  - `hotspot_setup.py` & `device_config.py`: AP `LIBBOT-SETUP` (`192.168.4.1/24`), khóa `/api/provision` sau khi nạp `device.json`, bảo vệ PIN, ghi file atomic (`0600`), cache `device_config_cache.json`, xóa sạch state khi `factory_reset`.
  - `GET /api/device/config` khớp JSON key snake_case (`effective_params`, `desired_active_map`, `map_id`, `checksum_sha256`, `zones_checksum`, `download_url`).
  - `_start_camera_stream`: check `capabilities.has_camera`, đẩy H.264 RTSP lên `MediaMTX` với credential `robot_id:mqtt_secret`.
- **Phát hiện cần xử lý ở P1:**
  1. **[P1-BUG] Kiểm tra `ttl_seconds` bị vô hiệu trong `mqtt_transport.py` (L253–257):** Hiện chỉ check `float(ttl_seconds) <= 0` nên lệnh có `ttl_seconds = 1` (như `manual_velocity`) hoặc `30` **không bao giờ hết hạn**, kể cả khi bị kẹt queue hàng chục giây. Cần tính theo `sentAtUtc + ttl_seconds < now` (hoặc `expiresAtUtc < now`).
  2. **[P1-CONTRACT] `main.py` (`apply_device_config`, L34–55) mới áp 6/9 `effective_params`:** Chưa áp `footprint_radius` (cần cho Nav2/costmap nếu đồng bộ) và `battery_low_pct` / `idle_return_park_sec` (hoặc ghi nhận rõ BE giữ vai trò điều phối 2 tham số sau).
  3. **[P1-LEGACY] `mqtt_transport.py` còn giữ `self.execution_mode = self.robot_id` và bảng RPC cũ:** Vẫn gửi `"execution_mode": self.execution_mode` trong `robot/status` (L221) và `robot/command-reply` (L285, L301), đồng thời giữ `_LEGACY_POST_RPC_OPERATIONS` / `_LEGACY_SEARCH_RPC_OPERATIONS` / `request_http` (L121–186) và `media_access_token` (`media.upload-token`, L107–120).
  4. **[P1-OBS]`rtsp_url` trong `_start_camera_stream` (L558):** `f"rtsp://{robot_id}:{mqtt_secret}@..."` chưa URL-encode `mqtt_secret` (nếu secret có ký tự đặc biệt như `/`, `+`, `@` sẽ làm hỏng URL RTSP); nên bọc `urllib.parse.quote(mqtt_secret, safe="")`.

### P2 — State Machine bản đồ: SLAM, Activate Map, Auto-Localization & Zones
- **File đã kiểm tra:** `runtime_gateway.py` (`_start_mapping`, `_start_autonomous_mapping`, `_finish_mapping`, `_activate_map`, `_run_auto_localization`, `_start_navigation_mode`, `_update_navigation_zones`, `_replan_active_navigation_goal`, telemetry loop), `mapping.launch.py`, `navigation.launch.py`.
- **Những điểm đã khớp chuẩn:**
  - `_activate_map()`: cache file theo `maps/{map_id}/{checksum_sha256}/`, thay `image: map.pgm`, phát `MAP_LOAD_FAILED` khi lỗi, chủ động tắt `_mapping_process` / `_navigation_process` cũ, chạy Auto-Localization 4 lớp (`last_pose` → `CHARGER` → 360° global localization → fallback `UNLOCALIZED`).
  - `_update_navigation_zones()`: dựng mask `KEEP_OUT` / `SPEED_LIMIT`, rollback nếu lỗi nạp mask, và gọi `_replan_active_navigation_goal()` replan ngay nếu robot đang di chuyển tới goal.
  - `mapping.launch.py` dùng `use_hardware:=false` hợp lý khi `robot_control.launch.py` đã quản lý phần cứng (`/dev/rplidar`, `/dev/serial0`).
- **Phát hiện cần xử lý ở P2:**
  1. **[P2-BUG] `_start_mapping()` & `_start_autonomous_mapping()` (L725–726, L759–760) chặn cứng nếu Nav2 đang chạy:** Trả lỗi `"Stop Nav2 before starting SLAM mapping."` thay vì tự dừng `_navigation_process` rồi mới bật `mapping.launch.py` (không khớp `libbot_robot_e2e_flow.pdf` và `sim_robot.py`).
  2. **[P2-BUG] Chưa clear `_active_map_id` và `_navigation_map_id` khi vào `_start_mapping()` (L732–737):** Telemetry trong lúc quét map mới vẫn có thể báo `activeMapId` của map cũ.
  3. **[P2-BUG] `_activate_map()` khi `same_map == True` (L892–902):** Return sớm nên không cập nhật `self._active_map_endpoints = endpoints` khi danh sách `CHARGER`/`PARK` của map vừa được chỉnh sửa trên UI.
  4. **[P2-QUALITY] `_persist_last_pose_if_needed()` (L815–816):** Nuốt `except Exception: pass` âm thầm; nên log warning khi không ghi được `last_pose.json`.

### P3 — Di chuyển, Lái tay & ROS2 / STM32 Hardware Layer
- **File đã kiểm tra:** `runtime_gateway.py` (`_manual_velocity`, `_manual_watchdog`, STM32 ACK), `hardware/navigation.py`, `hardware/motion_safety.py`, `steps/move.py`, `config/settings.json`, `ros2_ws/src/libot_bringup/*`, `docker/compose.yaml`.
- **Những điểm đã khớp chuẩn:**
  - `NavigationController` gọi `/navigate_to_pose` (`use_sim_time=False`), quản lý timeout & cancel ổn định.
  - STM32 ACK (`_wait_for_stm32_velocity_ack`), dead-man switch (`_manual_watchdog` 0.3s), kinematics 4 bánh Mecanum và `MotionSafetyController` đều rõ ràng.
  - `docker/compose.yaml` đã tắt `foxglove_bridge` khi chạy production (`start_foxglove_bridge:=false`).
- **Phát hiện cần xử lý ở P3:**
  1. **[P3-BUG] `_manual_velocity()` (`runtime_gateway.py` L597–598) chặn cứng khi Nav2 đang chạy:** `"Stop Nav2 before manual control."` → Gây lỗi khi bấm lái tay trên màn Vận hành (`/operations`) lúc xe đang chạy Nav2.
  2. **[P3-CONTRACT] Hardcode clamp vận tốc trong `_manual_velocity()` (L619–621) & `max_wheel_speed_mm_s`:** Đang clamp cứng `0.7` m/s và `0.5` rad/s thay vì dùng `self.max_linear_speed` / `self.max_angular_speed` từ `EffectiveParams`; đồng thời cần commit fallback `max_wheel_speed_mm_s` (local diff hiện tại).
  3. **[P3-CONFIG] Lệch chỗ đọc `shelf_clearance_m`:** `main.py` gán `runtime_gateway.shelf_clearance_m`, nhưng `MoveStep` / `ShelfMotionController` lại đọc `settings["hardware"]["inventory_scan"]["shelf_clearance_m"]` — cần đồng bộ từ `effective_params` xuống cấu hình `inventory_scan` của `WorkflowEngine`.
  4. **[P3-CLEANUP] File thừa từ Gazebo:** `ros2_ws/src/libot_bringup/config/ros_gz_bridge.yaml` không còn được tham chiếu, nên xóa bỏ.

### P4 — Workflow Engine & 5 Nhiệm vụ chuẩn
- **File đã kiểm tra:** `core/workflow_engine.py` (`_preflight`, `_start_workflow`, `book_detect_conf_threshold`), `steps/process_data.py`, `steps/notify.py`, `steps/camera.py`, `steps/scan.py`.
- **Những điểm đã khớp chuẩn:**
  - `workflow_engine.py` đã truyền `book_detect_conf_threshold` từ `runtime_gateway` xuống cấu hình scan (`L1116–1123`).
  - `CaptureImageStep` đã truyền `endpoint_id` và `endpoint_name` khi gọi `PatrolEvidenceUploader`.
- **Phát hiện cần xử lý ở P4:**
  1. **[P4-CRASH] `NameError` trong `CaptureImageStep.execute()` (`steps/camera.py` L125):** Truyền biến `execution_mode` vào `PatrolEvidenceUploader(...)` nhưng biến này đã bị xóa khỏi hàm `execute()` → chạy bước `CAPTURE_IMAGE` sẽ bị `NameError` ngay lập tức!
  2. **[P4-BUG] `_preflight()` (`workflow_engine.py` L688–743) thiếu check `localization_state == "LOCALIZED"` và `capabilities`:**
     - Chưa chặn job khi `runtime_gateway.localization_state != "LOCALIZED"`.
     - Chưa đọc `capabilities` (`has_camera`, `has_speaker`): nếu model không có loa vẫn bắt lỗi thiếu `espeak`/speaker.
     - Vẫn hardcode `execution_mode = "real"` và nhánh `else: checks["sensors"] = "simulated"`.
  3. **[P4-BUG] `NotifyStep` (`steps/notify.py` L25–34) chưa bỏ qua `SPEAKER_TTS` khi `capabilities.has_speaker == False`:** Theo spec phải tự skip (`delivery="skipped"`), hiện tại vẫn gọi loa và trả `status: "error"` làm fail step.
  4. **[P4-AUTH / LEGACY] `ProcessDataStep._json_request` (`steps/process_data.py` L348–364):** Vẫn ưu tiên đi vòng qua `mqtt_transport.request_http` (`robot/rpc-request`), còn nhánh HTTP trực tiếp lại **thiếu header `X-Robot-Id` / `X-Robot-Secret`** (sẽ bị `401` nếu tắt RPC).
  5. **[P4-LEGACY] `steps/scan.py` (L96–151, L322–422, L759–795):** Vẫn còn rẽ nhánh `if execution_mode == "sim"` và gắn `"execution_mode": "real"`.

### P5 — Peripherals & AI Sidecar (IMX500, Patrol, Inventory, Speaker)
- **File đã kiểm tra:** `hardware/patrol_evidence.py`, `hardware/patrol_obstacle_monitor.py`, `hardware/inventory_detection.py`, `hardware/imx500_client.py`, `hardware/speaker.py`.
- **Những điểm đã khớp chuẩn:**
  - `imx500_client.py`: tách client TCP dùng chung gọn gàng, có connect timeout và read deadline rõ ràng.
  - `speaker.py`: gọi `espeak-ng`/`espeak` có timeout và volume clamp `0–200`.
  - `patrol_evidence.py` & `inventory_detection.py`: đã gắn `Authorization: Bearer {media_access_token()}` khi upload ảnh qua HTTP (`inventory/evidence`, `patrol/evidence`), không bị `401` khi `mqtt_transport` hoạt động.
- **Phát hiện cần xử lý ở P5:**
  1. **[P5-LEGACY] Phụ thuộc MQTT RPC `media.upload-token` (`mqtt_transport.py` L107–120):** `PatrolEvidenceUploader` và `InventoryDetectionReporter` phải xin JWT qua MQTT RPC `media.upload-token` thay vì dùng thẳng Robot Auth (`X-Robot-Id` / `X-Robot-Secret`) hoặc token REST chuẩn.
  2. **[P5-LEGACY] Payload còn gắn `"execution_mode": "real"`:** `inventory_detection.py` (L93, L129), `patrol_evidence.py` (L53), `patrol_obstacle_monitor.py` (L27) vẫn truyền `execution_mode`.
  3. **[P5-QUALITY] `PatrolObstacleMonitor.stop()` (`L67`):** `self._thread.join()` không có timeout; nên đặt timeout hợp lý để tránh treo shutdown nếu `get_patrol_obstacle_state` hoặc HTTP upload đang kẹt.

---

### P6 — Tổng hợp Thứ tự Sửa code & Đối soát Contract cuối cùng

#### 1. Thứ tự sửa code đề xuất (từ lỗi gây chết luồng → chuẩn hóa kiến trúc)

| Nhóm ưu tiên | Hạng mục sửa cụ thể | File ảnh hưởng |
|---|---|---|
| **Batch 1 — Fix lỗi chạy thực tế (Bắt buộc trước khi test xe)** | 1. Fix `NameError: execution_mode` trong `CaptureImageStep.execute()`.<br/>2. Sửa `_start_mapping()` & `_start_autonomous_mapping()` chủ động dừng `_navigation_process` + clear `_active_map_id`/`_navigation_map_id` thay vì chặn `"Stop Nav2 before ..."`.<br/>3. Xử lý `_manual_velocity()` khi Nav2 đang chạy ở `/operations` + commit fallback `max_wheel_speed_mm_s` + lấy clamp từ `self.max_linear_speed`/`self.max_angular_speed`.<br/>4. Sửa check `ttl_seconds` trong `mqtt_transport.py` theo `sentAtUtc + ttl_seconds < now`.<br/>5. URL-encode `mqtt_secret` trong `rtsp_url` (`_start_camera_stream`). | `steps/camera.py`, `runtime_gateway.py`, `core/mqtt_transport.py` |
| **Batch 2 — Chuẩn hóa State & Capabilities theo Doc** | 1. Bổ sung check `localization_state == "LOCALIZED"` và `capabilities` (`has_camera`, `has_speaker`) vào `_preflight()`.<br/>2. Cập nhật `NotifyStep` tự skip `SPEAKER_TTS` (`delivery="skipped"`) khi `has_speaker == False`.<br/>3. Đồng bộ `shelf_clearance_m` từ `effective_params` xuống cấu hình `inventory_scan` của `WorkflowEngine`.<br/>4. Cập nhật `_active_map_endpoints = endpoints` khi `_activate_map()` hit `same_map == True`. | `core/workflow_engine.py`, `steps/notify.py`, `main.py`, `runtime_gateway.py` |
| **Batch 3 — Dọn Legacy (`real`/`sim`, `robot/rpc-request`) & Chất lượng code** | 1. Xóa toàn bộ nhánh `execution_mode == "sim"/"real"` và field `"execution_mode"` thừa.<br/>2. Tạo helper HTTP client dùng chung gắn `X-Robot-Id` / `X-Robot-Secret` cho `ProcessDataStep` & evidence uploaders; bỏ phụ thuộc `mqtt_transport.request_http` (`robot/rpc-request`) và `media.upload-token`.<br/>3. Log warning ở `_persist_last_pose_if_needed()`, thêm timeout cho `PatrolObstacleMonitor.stop()`, xóa `ros_gz_bridge.yaml`. | `core/mqtt_transport.py`, `core/workflow_engine.py`, `steps/process_data.py`, `steps/scan.py`, `hardware/patrol_*.py`, `hardware/inventory_detection.py`, `ros2_ws/src/libot_bringup/config/ros_gz_bridge.yaml` |

#### 2. Checklist nghiệm thu sau khi sửa
- Chạy unit tests hiện có (`pytest` trên `Libbot_Robot` và `ros2_ws/src/libbot_stm32/test`).
- Test E2E trên robot thật:
  1. Setup `LIBBOT-SETUP` → nạp `device.json` → `GET /api/device/config` → lên `ACTIVE` + `ONLINE`.
  2. Đang chạy Nav2 map A → bấm **Bắt đầu quét** map mới → Nav2 tự dừng, SLAM chạy, `activeMapId = null`, lưu map → lên `READY`.
  3. Gán map mới (`activate_map`) → Auto-Localization 4 lớp (hoặc chấm `InitialPose`) → `LOCALIZED` + `NavigationReady = true`.
  4. Bật Camera WebRTC (`MediaMTX`), lái tay `/operations`, thêm/sửa `Zone` khi robot đang chạy (tự replan).
  5. Chạy đủ 5 luồng nhiệm vụ (**Dẫn đường**, **Kiểm kê**, **Tuần tra** có `CAPTURE_IMAGE`, **Sạc pin**, **Idle Return to `PARK`**) không lỗi `NameError`, `401`, hay kẹt state.

---

### P7 — Đánh giá Khách quan & Kế hoạch Dọn sạch Logic cũ 100% (`Zero-Legacy Cleanup Plan`)

#### 1. Đánh giá khách quan hiện trạng `Libbot_Robot/robot_app`
- **Vấn đề thực tế:** Mặc dù luồng vận hành chính (`device.json`, MQTT `robot_id`, `activate_map`, `start_mapping`, `MediaMTX`) đã chạy theo kiến trúc mới, phần tầng `workflow` / `steps` / `hardware` vẫn bị **trộn lẫn giữa logic cũ và mới** (~65 dòng còn dính `execution_mode`, `"sim"`, `"real"`, `simulation_shelf_items`), gây khó đọc và dễ phát sinh lỗi ngầm (như vụ `NameError: execution_mode` ở `camera.py` vừa gặp).
- **Phân loại mức độ an toàn khi dọn:**
  - **Nhóm A — Dọn NGAY 100%, không ảnh hưởng BE/xe thật:** Toàn bộ `execution_mode`, `"sim"`, `"real"`, `simulation_shelf_items`, `"simulated"` (vì BE đã chạy migration `RemoveExecutionMode` và `sim` đã bị xóa khỏi repo).
  - **Nhóm B — Dọn có điều kiện (cần khớp BE trước):** `mqtt_transport.request_http` (`robot/rpc-request`) và `media.upload-token`. Hiện tại BE vẫn giữ `RobotMqttRpcDispatcher` và các route `/api/workflow-data/*` đang dùng `[Authorize(Policy = AuthPolicies.RobotOrLibrarian)]` (JWT) chứ chưa mở auth bằng header `X-Robot-Id`/`X-Robot-Secret`. Nếu xóa `request_http` / `media_access_token` ngay khi BE chưa mở auth cho robot trên các route này thì Job Kiểm kê/Tuần tra/Dẫn đường sẽ bị `401`.

#### 2. Kế hoạch dọn sạch chi tiết theo từng bước

| Bước | Phạm vi file | Công việc cụ thể | Tiêu chí xong (`Done`) |
|---|---|---|---|
| **C1 — Gỡ `execution_mode` khỏi lớp Hardware & Evidence** | `hardware/patrol_evidence.py`, `hardware/patrol_obstacle_monitor.py`, `hardware/inventory_detection.py` | - Xóa tham số `execution_mode` khỏi `__init__` của `PatrolEvidenceUploader` & `PatrolObstacleMonitor`.<br/>- Xóa field `"execution_mode"` khỏi mọi JSON payload gửi lên `patrol/evidence`, `inventory/visual-checks`, `inventory/evidence`. | Không còn bất kỳ chữ `execution_mode` / `"real"` nào trong `robot_app/hardware/`. |
| **C2 — Gỡ sạch nhánh `sim`/`real` khỏi các Steps** | `steps/scan.py`, `steps/process_data.py`, `steps/inventory_actions.py`, `steps/move.py`, `steps/camera.py` | - **`steps/scan.py`:** Xóa toàn bộ nhánh `if execution_mode == "sim"`, `simulation_shelf_items`, `"source": "simulated"`, và field `"execution_mode"`.<br/>- **`steps/process_data.py` & `steps/inventory_actions.py`:** Xóa tham số `execution_mode` khỏi mọi hàm `_op_*` / `execute` và bỏ `"execution_mode"` khỏi payload.<br/>- **`steps/move.py` & `steps/camera.py`:** Bỏ điều kiện `execution_mode == "real"` và bỏ truyền `execution_mode` vào `PatrolObstacleMonitor` / `PatrolEvidenceUploader`. | Không còn `execution_mode`, `"sim"`, `"real"`, `simulation` trong `robot_app/steps/`. |
| **C3 — Dọn `core/` (`mqtt_transport.py` & `workflow_engine.py`)** | `core/mqtt_transport.py`, `core/workflow_engine.py` | - **`mqtt_transport.py`:** Bỏ tham số `execution_mode` trong `__init__`, bỏ `self.execution_mode`, bỏ `"execution_mode"` khỏi `robot/status` và `robot/command-reply`.<br/>- **`workflow_engine.py`:** Bỏ `_execution_mode`, bỏ `"execution_mode"` khỏi `executions`, `runtime_context`, và `job.execution.state`. | `grep -rnE "execution_mode\|\"sim\"\|\"real\"\|simulated" robot_app/` trả về **0 kết quả**. |
| **C4 — Kiểm thử & Đồng bộ lại Unit Test** | `tests/` | - Sửa các mock test bị lệch chữ ký hàm (như `test_patrol_obstacle_monitor.py`, `test_workflow_execution.py`, `test_flow_1.py`, `test_scan_wait.py`).<br/>- Đảm bảo `pytest tests` xanh 100%. | Toàn bộ suite `pytest tests` pass 100% không fail. |
| **C5 — Chuẩn hóa REST trực tiếp (sau khi BE mở Robot Auth)** | `LiBot.Api` + `core/mqtt_transport.py`, `steps/process_data.py` | - BE cho phép xác thực `X-Robot-Id` + `X-Robot-Secret` (hoặc Robot JWT từ `/api/device/token`) trên `/api/workflow-data/*` và `/api/book-guidance/*`.<br/>- Robot thay `mqtt_transport.request_http` & `media.upload-token` bằng 1 HTTP client chuẩn gắn Robot Auth, rồi xóa hẳn `robot/rpc-request` ở cả BE và Robot. | Không còn `robot/rpc-request` trong toàn hệ thống. |
