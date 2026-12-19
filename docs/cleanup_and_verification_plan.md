# Kế hoạch Dọn sạch & Đối soát Chuẩn hóa 3 Repo (`fix/robot`)

> [!IMPORTANT]
> **Mục tiêu:** Dọn sạch toàn bộ tàn dư `"real"`, `arm/disarm`, `'WAIT'`, camera JPEG qua MQTT, và các test cũ không còn khớp kiến trúc trong [libbot_architecture_review.md](file:///Users/mac/Projects/captones/Libbot_BE/docs/libbot_architecture_review.md).
> **Nguyên tắc thực thi (Làm tới đâu đối soát chắc tới đó):** Chỉ chuyển sang Bước tiếp theo khi **Cổng đối soát (Verification Gate)** của Bước hiện tại đạt 100% pass.

---

## Bước 1: Dọn sạch `Libbot_BE`

### 1.1 Danh sách hạng mục cần làm
- **[x] 1.1.1 Xóa tàn dư `"real"` trong điều phối lệnh & pin yếu:**
  - `src/LiBot.Api/Controllers/LiBotController.cs` (L45): Đã bỏ `robotCommands.SendAsync("real", ...)`, lấy `robotId` từ JWT claim `sub=robot:{id}`.
  - `src/LiBot.Api/Services/LowBatteryChargingCoordinator.cs`: Đã xóa toàn bộ nhánh fallback `"real"`, `runtimes.Get("real")` (trước đó còn bug chặn nhầm robot UUID khi `"real"` không online và gửi `start_workflow` vào `"real"`), chỉ dùng `robotId` (`Guid`) và truyền `mapId` vào `new Job(...)`.
- **[x] 1.1.2 Làm sạch MQTT client & bỏ hẳn Camera JPEG qua MQTT:**
  - `src/LiBot.Infrastructure/Robot/RobotMqttClient.cs`:
    - Đã bỏ lệnh `SubscribeAsync` trùng lặp (`libot/v1/+/robot/#`), chỉ giữ `libot/v1/robots/+/robot/#`.
    - Đã bỏ nhánh `PublishFrame` xử lý `robot/camera` JPEG/MJPEG cũ.
- **[x] 1.1.3 Rà soát `[AllowAnonymous]` còn lại:**
  - `FacilityGuidanceController` & `BookGuidanceController` hiện giữ `[AllowAnonymous]` trên các route tìm kiếm Kiosk công cộng (đã có `[Authorize(Policy = AuthPolicies.LibraryRead)]` ở cấp Controller); các route nhạy cảm (`Job`, `Map`, `Endpoint`, `WorkflowData`, `RobotTelemetry`) đều đã bỏ `[AllowAnonymous]`.

### 1.2 Cổng đối soát Bước 1 (Bắt buộc pass trước khi sang Bước 2)
- [x] Grep kiểm tra không còn `"real"` trong `LiBot.Api/Services/LowBatteryChargingCoordinator.cs` và `LiBotController.cs` → **No real found**.
- [x] Grep kiểm tra không còn `PublishFrame` trong `RobotMqttClient.cs` → **No PublishFrame found**.
- [x] Chạy `dotnet test LiBot.sln --verbosity minimal` → **0 lỗi, 100% pass**.

---

## Bước 2: Dọn sạch `Libbot_FE`

### 2.1 Danh sách hạng mục cần làm
- **[x] 2.1.1 Chuẩn hóa trang Quét bản đồ (`src/pages/maps/CreateMap.tsx`):**
  - Đã bỏ `RUNTIME_ID = 'real'`, `armRuntime`, `disarmRuntime`, `leaseId`, `saveRobotMap`, `startNavigationMode`.
  - Đã chuyển sang chọn **Tầng (`FLOOR`)** + chọn **Robot (`ACTIVE + ONLINE`)**, tạo `MAP` (`DRAFT`) qua `POST /api/floors/{floorId}/maps`, `robotAdminApi.startMapping`/`finishMapping`, vẽ SLAM `<canvas>` & lái tay qua SignalR (`SendManualVelocity`).
- **[x] 2.1.2 Dọn sạch `src/features/operations/OperationsPage.tsx` & `types.ts`:**
  - `src/features/operations/types.ts` (L1): Đã đổi `DispatchRuntimeId = string`.
  - `src/features/operations/OperationsPage.tsx`: Đã bỏ fallback `(selectedRobotId || 'real')`, bỏ điều kiện lọc `'real'`.
- **[x] 2.1.3 Dọn Camera MJPEG cũ & nhãn `'WAIT'`:**
  - `src/features/maps/components/RealtimeCamera.tsx`: Đã bỏ fallback `getCameraStreamUrl` / MJPEG reader, chỉ dùng WebRTC (`WHEP` + `issueStreamToken`).
  - `src/features/maps/components/OperationsMap2D.tsx` (L204): Đã đổi sang `['CHARGER', 'PARK']`.

### 2.2 Cổng đối soát Bước 2 (Bắt buộc pass trước khi sang Bước 3)
- [x] Grep kiểm tra không còn `'real'`, `armRuntime`, `disarmRuntime`, `leaseId`, `'WAIT POINT'` trong `src/features/operations/`, `src/features/maps/components/` và `src/pages/maps/CreateMap.tsx` → **All clean**.
- [x] Chạy `npm run build` (`tsc && vite build`) → **0 lỗi TypeScript, build pass**, không còn chunk `RobotScene3D`.

---

## Bước 3: Dọn sạch `Libbot_Robot` & Khôi phục bộ Test

### 3.1 Danh sách hạng mục cần làm
- **[x] 3.1.1 Bỏ hẳn Camera JPEG qua MQTT & fallback `'real'/'sim'`:**
  - `robot_app/core/mqtt_transport.py`:
    - Đã bỏ fallback `execution_mode in {"real", "sim"}`, bắt buộc khởi tạo bằng `device_identity` (`robot_id`, `mqtt_secret`), đổi `_envelope` sang `"robot_id"` và bỏ `"execution_mode"` khỏi `_status_payload`.
    - Đã xóa `publish_camera_frame` (`robot/camera`).
  - `robot_app/main.py`: Đã bỏ `"real"` khi khởi tạo `RobotMqttTransport(runtime_settings, device_identity=identity)`.
- **[x] 3.1.2 Dọn & cập nhật bộ test `tests/`:**
  - Đã xóa `test_sim_time_configuration.py` và 2 test `"sim"` cũ trong `test_runtime_gateway_auto_navigation.py`.
  - Đã viết lại `test_mqtt_execution_mode.py` sang `MqttTransportIdentityTests` (kiểm tra `device_identity`, topic `libot/v1/robots/{robot_id}/...`, từ chối khởi tạo thiếu `device_identity`).
  - *(Ghi chú: `test_nav2_stability.py` vẫn giữ thông số Nav2 YAML/sonar cũ, cần cập nhật riêng khi chốt tuning Nav2 trên Pi; các test cần `pytest` chạy khi cài `pytest` trên môi trường Pi/CI).*

### 3.2 Cổng đối soát Bước 3 (Bắt buộc pass trước khi sang Bước 4)
- [x] Grep kiểm tra không còn `publish_camera_frame` hoặc `robot/camera` trong `robot_app/*.py` → **All clean**.
- [x] Chạy `PYTHONPATH=.:robot_app python3 -m unittest tests/test_hotspot_setup.py tests/test_mqtt_execution_mode.py tests/test_runtime_gateway_auto_navigation.py -q` → **Ran 6 tests — OK (0 fail, 0 error)**.

---

## Bước 4: Đối soát End-to-End (E2E) trên Môi trường Local

Chạy đồng bộ `EMQX` + `Libbot_BE` (`http://127.0.0.1:5205`) + `MediaMTX` + `Libbot_FE` (`http://127.0.0.1:5173`) + `Libbot_Robot`:

1. **[ ] Onboarding (`REGISTERED → ACTIVE`):**
   - Admin tạo `ROBOT_MODEL` → tạo `ROBOT` → tải `device.json` → nạp vào robot (Cách 1 hoặc `LIBBOT-SETUP` Cách 2) → Robot nối EMQX + `GET /api/device/config` + `robot/telemetry` → Web nhảy `ACTIVE` + `ONLINE`.
2. **[ ] Tạo & Quản lý Map (`DRAFT → READY`):**
   - Tạo Map `DRAFT` → `start_mapping` (tắt Nav2, bật SLAM, vẽ `<canvas>`) → `finish_mapping` (lưu tạm `tmp_mapping`, upload HTTP, tính `checksum_sha256`, sinh `preview.png`) → `READY`.
   - Gắn `CHARGER`, `PARK`, `WAYPOINT`, `ZONE`, `SHELF_ANCHOR` + kiểm tra chặn xóa `Endpoint` đang gắn kệ.
3. **[ ] Vận hành `/operations` & Chạy Job:**
   - Trang Quản lý Robot gán `active-map` → Robot tải cache + chạy Auto-Localization 4 lớp → `LOCALIZED`.
   - Trên `/operations`: chọn Tầng → Map `READY` → thấy robot trên map → click chọn robot đồng bộ 2 chiều Map ↔ List → lái tay 6 hướng Mecanum qua SignalR + xem WebRTC `< 300ms` → giao 1 Job + mở Pop-up xem timeline từng bước → xong Job đợi `idle_return_park_sec` thấy tự về `PARK` trống.

---

## Bước 5: Chốt Review & Push
- [ ] Kiểm tra lại `git status` & `git diff` ở cả 3 repo (không lẫn file tạm / `__pycache__`).
- [ ] Commit theo từng repo trên nhánh `fix/robot` và thông báo team review trước khi merge vào `main`.
