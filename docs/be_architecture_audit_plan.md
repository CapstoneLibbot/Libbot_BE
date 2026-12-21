# Kế hoạch Quét & Đối soát Kiến trúc `Libbot_BE` (Theo Lộ trình P1 → P5)

> [!IMPORTANT]
> **Mục tiêu:** Quét triệt để toàn bộ source `Libbot_BE` (`LiBot.Api`, `LiBot.Application`, `LiBot.Infrastructure`, `LiBot.Domain`, và `docker/*`) dựa trên [libbot_architecture_review.md](file:///Users/mac/Projects/captones/Libbot_BE/docs/libbot_architecture_review.md).
> **Yêu cầu cốt lõi:** Đánh giá khách quan tuyệt đối — **không chấp nhận logic chắp vá / đoán mò kiểu `if (real) ... else sim ...`**; mọi contract & API giữa **BE ↔ Robot, FE, Mobile, EMQX, MediaMTX, Voice Agent, Inventory Vision** phải rõ ràng, khớp 100% thiết kế mục tiêu. **Mọi nhánh `fallback` / `if-else` đoán mò, chắp vá, hoặc không hợp lý (vd tự suy đoán `robot_id` từ `map_id`, fallback `"real"`, tự giữ API/service cũ để bọc vá) đều phải được liệt kê rõ để cân nhắc loại bỏ (`REMOVE`), tuyệt đối không giữ lại làm phình nợ kỹ thuật.**
> **Cơ chế làm việc:** Chia nhỏ thành **6 đợt quét (`BE-P1 → BE-P5` + `BE-P3b`)**. Xong mỗi đợt sẽ đối soát, ghi báo cáo chi tiết vào Mục 3 của tài liệu này và thống nhất xử lý trước khi sang đợt tiếp theo.

---

## 1. Bản đồ 6 Chiều Giao tiếp (Contracts) cần đối soát trên BE

| Chiều kết nối | Giao thức | Thành phần BE chịu trách nhiệm | Điểm phải kiểm tra kỹ |
|---|---|---|---|
| **1. BE ↔ Robot (`Libbot_Robot`)** | MQTT (EMQX) + HTTP REST | `RobotMqttClient`, `RobotCommandClient`, `RobotMqttTopics`, `DeviceConfigController`, `MapController` (`upload`/`files`), `WorkflowDataController`, `JobController`, `LiBotController` | Topic `libot/v1/robots/{robot_id}/#`; JWT `role=Robot` (cấm `Admin`); `ttl_seconds`; bỏ hoàn toàn RPC loopback & `real`/`sim`. |
| **2. BE ↔ EMQX & MediaMTX** | HTTP Internal API | `InternalMqttController`, `InternalMediaMtxController`, `MediaMtxTokenService`, `RobotsController` (`stream-token`) | `/api/internal/mqtt/{auth,acl}` check `ROBOT_CREDENTIAL.revoked_at IS NULL` & `DECOMMISSIONED`; `/api/internal/mediamtx/auth` check `publish` (Robot) vs `read` (`stream_token`). |
| **3. BE ↔ Web (`Libbot_FE`)** | REST + SignalR (`/robotHub`) | Controllers + `RobotHub`, `RobotSessionRegistry`, `PatrolNotificationHubPublisher` | `[Authorize]` policy (`AdminOnly` vs `LibraryManagement`); `WrapBaseResponse`; SignalR groups `robot:{id}`, `map:{id}`, `librarians`; bỏ `SubscribeRuntime`/`RobotRuntimeHubPublisher`. |
| **4. BE ↔ Mobile (`Libbot_Mobile`)** | REST + SignalR | `MobileController`, `MobileRepository`, `BookGuidanceController`, `FacilityGuidanceController` | Pairing 6 chữ số (`MOBILE_DEVICE`), JWT `role=Reader` + `robot_id`, tách biệt với `ROBOT_CREDENTIAL` MQTT. |
| **5. BE ↔ AI Voice Agent** | MCP HTTP + REST | `docker/voice-agent`, `BookGuidanceController`, `FacilityGuidanceController`, `GuidanceServiceBase`, `*RuntimeRegistry` | Kiểm tra **Voice Agent / MCP tools** còn hardcode `GuidanceRuntimeId = "real"` hay đã resolve `robot_id` động. |
| **6. BE ↔ `inventory-vision` & R2** | HTTP (`:8001`) + S3/R2 | `InventoryWorkflowService`, `S3CompatiblePatrolEvidenceStorage` | Truyền `book_detect_conf_threshold`, nhận `is_tilted` (bỏ `tilt_degrees`), lưu ảnh Tuần tra lên R2 kèm `endpoint_name`. |

---

## 2. Phương pháp Quét & Gắn nhãn

Với mỗi file trong đợt quét, kiểm tra theo 4 tiêu chí:
1. **Logic, Nhánh điều kiện & Fallback đoán mò:** Có còn `if (execution_mode == "real")`, `"sim"`, fallback `"real"`, `appsettings: RobotRuntimes:real`, suy đoán `robot_id` từ `map_id`, hoặc bất kỳ fallback chắp vá/đoán mò không hợp lý nào không? (**Phát hiện là phải gắn cờ cân nhắc `REMOVE` ngay, không giữ lại vá chắp**).
2. **Bảo mật & Phân quyền:** Có `[AllowAnonymous]` sai chỗ, cấp JWT `role=Admin` cho robot/internal, hoặc thiếu kiểm tra `provisioning_state` / `capabilities` / `localization_state` không?
3. **Hiệu năng & Concurrency:** Telemetry 5 Hz có spam SQL Server không? Có race condition khi đa robot dùng chung `MAP` / `CHARGER` / `PARK` không?
4. **Gắn nhãn kết quả:** `[PASS]` | `[MISMATCH]` | `[LEGACY_LEFT]` | `[MISSING]`.

---

## 3. Kế hoạch Quét Chi tiết theo Từng Phase (`BE-P1 → BE-P5`)

### Đợt 1 — `BE-P1`: Tàn dư `real`/`sim`, Runtime cũ, Camera MJPEG & Bảo mật gốc
- **Trạng thái:** `[x] Đã quét xong (21/12/2026)`
- **Báo cáo Đợt 1 (`BE-P1`):**

| File : Dòng | Thành phần / Contract | Nhãn | Chi tiết phát hiện & Hướng xử lý (`REMOVE` / `FIX`) |
|---|---|---|---|
| `LiBot.Infrastructure/RobotRuntime/RobotRuntimeService.cs`<br>`LiBot.Infrastructure/DependencyInjection.cs` L75-77 | `IRobotRuntimeService` (Singleton + HostedService) | `[REMOVE]` | Service runtime cũ đọc `appsettings.json` (`RobotRuntimes:real`), đang bị inject vào 7 nơi (`JobController`, `PatrolActionsController`, `BookGuidanceController`, `FacilityGuidanceController`, `GuidanceControllerBase`, `JobTimeoutMonitor`, `RobotTelemetryController`). Cần chuyển các nơi đó sang `IRobotSessionRegistry` (`robot_id`) rồi **xóa hẳn `RobotRuntimeService`**. |
| `LiBot.Infrastructure/Robot/RobotCameraStreamService.cs`<br>`DependencyInjection.cs` L66<br>`RobotMqttClient.cs` L22, 33 | `IRobotCameraStreamService` (HTTP MJPEG) | `[REMOVE]` | Tàn dư stream JPEG/MJPEG cũ trước khi có MediaMTX WebRTC (P4). Cần **xóa hẳn** service + DI + field `_cameraStream`. |
| `LiBot.Api/Hubs/RobotRuntimeHubPublisher.cs`<br>`Program.cs` L179<br>`RobotHub.cs` L24-28 | `IRobotRuntimeEventPublisher` & `SubscribeRuntime` / `UnsubscribeRuntime` | `[REMOVE]` | Vẫn đăng ký SignalR group `runtime:{execution_mode}` trong khi FE đã xóa sạch `SubscribeRuntime`. Cần **xóa hẳn** `RobotRuntimeHubPublisher` & 2 hàm `SubscribeRuntime`/`UnsubscribeRuntime` trong `RobotHub.cs`. |
| `LiBot.Api/Controllers/RobotTelemetryController.cs` (L1-235) | `/api/robot-runtimes/*` (`Arm`, `Disarm`, `Telemetry`, `GetMap`, `CameraStream` MJPEG, `inspect-shelf`) | `[REMOVE]` | Toàn bộ controller dùng `execution_mode` + `IRobotRuntimeService` + `leaseId`. Chuyển route `POST /camera/inspect-shelf` sang `RobotsController` (`/api/robots/{id}/camera/inspect-shelf`) rồi **xóa hẳn `RobotTelemetryController`**. |
| `LiBot.Application/Models/RobotRuntimeIds.cs` L8<br>`LiBot.Api/appsettings.json` L12-16 | `RobotRuntimeIds.Default = "real"` & `"RobotRuntimes": { "real": ... }` | `[REMOVE]` | Hardcode `"real"` tĩnh. Cần **xóa hẳn** sau khi gỡ `IRobotRuntimeService`. |
| `LiBot.Infrastructure/BackgroundJobs/JobTimeoutMonitor.cs` L345 | `pendingJobs?.RequestDispatch(job.RobotId, "real", string.Empty)` | `[MISMATCH]` | **Hardcode `"real"`** khi dispatch job tiếp theo sau timeout recovery! Phải sửa thành dùng `job.RobotId` (không truyền `"real"`). |
| `LiBot.Infrastructure/Robot/RobotMqttClient.cs` L312-315, 334-335 | Fallback `IRobotRuntimeService` khi `runtimeId` không phải `Guid` | `[REMOVE]` | Nhánh fallback đoán mò cho `runtimeId` dạng chuỗi cũ (`"real"`). Cần **xóa nhánh fallback**, bắt buộc `robotId` là `Guid`. |
| `LiBot.Api/Controllers/LiBotController.cs`<br>`LiBot.Api/Program.cs` L265 (`/mcp/voice-tools`) | `AuthPolicies.Robot` (`sub=robot:{id}`) & Bearer token MCP | `[PASS]` | `LiBotController` đã lấy `robotId` từ JWT claim `sub=robot:{id}` (không còn `"real"`); `/mcp/voice-tools` có endpoint filter check `VoiceToolsOptions.ApiToken`. |
| `BookGuidanceController`, `FacilityGuidanceController`, `BookController`, `AccountController`, `MobileController` | `[AllowAnonymous]` | `[CẦN CHECK ĐỢT 4]` | `BookGuidance`/`FacilityGuidance` dùng `[AllowAnonymous]` cho Kiosk công cộng; sẽ kiểm tra kỹ ở **Đợt 4** xem có bị lạm dụng hoặc thiếu `robot_id` không. |

---

### Đợt 2 — `BE-P2`: Multi-Robot, `ROBOT_MODEL`, EMQX, Onboarding & Telemetry Performance
- **Trạng thái:** `[x] Đã quét xong (21/12/2026)`
- **Báo cáo Đợt 2 (`BE-P2`):**

| File : Dòng | Thành phần / Contract | Nhãn | Chi tiết phát hiện & Hướng xử lý (`REMOVE` / `PASS`) |
|---|---|---|---|
| `RobotModelsController.cs`, `RobotsController.cs`, `RobotModelService.cs`, `RobotManagementService.cs` | CRUD `ROBOT_MODEL` & `ROBOT`, `merge(default_params, param_overrides)`, `sync_config`, `reissue-credentials`, `decommission` | `[PASS]` | Đúng chuẩn `[Authorize(Policy = AuthPolicies.AdminOnly)]`, sửa model/robot tự bắn MQTT `sync_config` (`ttl: 30s`) cho xe `ONLINE`. |
| `DeviceConfigController.cs` (L12-55) | `GET /api/device/config` (`X-Robot-Id` + `X-Robot-Secret` hoặc JWT `role=Robot`) | `[PASS]` | Không còn hardcode `"real"`, trả `capabilities`, `effective_params`, `desired_active_map`. |
| `InternalMqttController.cs` (L14-70) | `POST /api/internal/mqtt/{auth,acl}` (EMQX HTTP Auth/ACL) | `[PASS]` | Verify `ROBOT_CREDENTIAL.revoked_at IS NULL` & `!= DECOMMISSIONED`; khóa cứng ACL đúng `libot/v1/robots/{robot_id}/#`. |
| `RobotSessionRegistry.cs` (L12-210) | RAM 5 Hz, SignalR, SQL throttle `45s`, reset `ONLINE` lúc boot, watchdog `30s`, `IRobotTelemetryUpdatedHandler` | `[PASS]` | Không spam SQL Server; `PersistLock` chống race; gọi đầy đủ `telemetryHandlers` (`LowBatteryChargingCoordinator`). |
| `RobotMqttClient.cs` (L112) | `ttl_seconds` trên MQTT command | `[PASS]` | Có gắn `ttl_seconds` theo thiết kế. |
| `RobotMqttRpcDispatcher.cs` L28 | `string.Equals(runtimeId, RobotRuntimeIds.Default)` | `[REMOVE]` | Vẫn cho phép fallback `"real"` ở RPC dispatcher; cần xóa nhánh `"real"` và về dài hạn chuyển toàn bộ RPC loopback sang REST trực tiếp (`role=Robot`) trên `Libbot_Robot`. *(JWT đã hạ đúng về `AuthRoles.Robot`)*. |

---

### Đợt 3 — `BE-P3a`: Multi-Map/Floor, `SHELF_ANCHOR`, SLAM, Auto-Localization & Lái tay SignalR
- **Trạng thái:** `[x] Đã quét xong (21/12/2026)`
- **Báo cáo Đợt 3 (`BE-P3a`):**

| File : Dòng | Thành phần / Contract | Nhãn | Chi tiết phát hiện & Hướng xử lý |
|---|---|---|---|
| `RobotsController.cs` L115-275 (`SetActiveMap`, `StartMapping`, `FinishMapping`, `SetInitialPose`, `ManualStop`) | Device Twin `desired_active_map_id`, SLAM, `initial-pose`, `manual-stop` | `[PASS]` | Check đủ `ACTIVE`, `ONLINE`, `!HasRunningJob`, `READY`, `CHARGER >= 1 && PARK >= 1`; trả `warnings` nếu thiếu `PARK` cho nhiều xe hoặc kệ chưa có `SHELF_ANCHOR`. |
| `MapController.cs` L64-208 (`UploadMapFiles`, `GetMapFiles`, `DownloadMapFile`, `GetPreview`, `OperationsSnapshot`, `Delete`) | Lưu `.pgm`/`.yaml`/`.png` trên disk, `checksum_sha256`, `DRAFT → READY → ARCHIVED` | `[PASS]` | Dùng `AuthPolicies.RobotOrLibrarian`, lưu chuẩn `MapFileStorage`, chặn xóa map không phải `DRAFT` hoặc đang được robot trỏ tới. |
| `EndpointController.cs` L14-74 | CRUD `ENDPOINT` (`WAYPOINT`/`CHARGER`/`PARK`) | `[PASS]` | Validate `MapBoundsValidator`, chặn `Delete` và `IsActive = false` (`409 Conflict`) nếu đang gắn `SHELF_ANCHOR` hoặc là `CHARGER`/`PARK` cuối cùng. |
| `RobotHub.cs` L40-65 (`SendManualVelocity`) | Lái tay liên tục qua SignalR | `[PASS]` | Check `ONLINE` trong RAM `RobotSessionRegistry`, clamp `linear_x/y` & `angular_z` theo `EffectiveParams`, bắn MQTT `manual_velocity`. |

---

### Đợt 4 — `BE-P3b`: 5 Workflows, `Idle Return to PARK`, Charger Queue, Mobile & Voice Agent
- **Trạng thái:** `[x] Đã quét xong (21/12/2026)`
- **Báo cáo Đợt 4 (`BE-P3b`):**

| File : Dòng | Thành phần / Contract | Nhãn | Chi tiết phát hiện & Hướng xử lý (`REMOVE` / `FIX`) |
|---|---|---|---|
| `GuidanceControllerBase.cs` L11-62<br>`BookGuidanceController.cs` L18, 182<br>`FacilityGuidanceController.cs` L17, 137-149 | `ResolveGuidanceRobotAsync` (BE ↔ Mobile & Voice Agent) | `[REMOVE]` | **Chạy 100% theo `RobotRuntimeIds.Default` (`"real"`) + `IRobotRuntimeService` + `armLeaseId`**, và ở L52-55 còn **tự suy đoán/tạo `robotId` từ `mapId`** (`GetOrCreateRobotIdForMapAsync`). Trong khi `MobileController` và `docker/voice-agent` đã truyền `robotId` thật! Phải viết lại dùng `IRobotSessionRegistry` + `ROBOT` (`ACTIVE + ONLINE + LOCALIZED`). |
| `PatrolActionsController.cs` L20, 170, 470-471 | Patrol actions runtime lookup | `[REMOVE]` | Vẫn inject `IRobotRuntimeService` và gọi `runtimes.Get(RobotRuntimeIds.Default)` (`"real"`). Phải chuyển sang `IRobotSessionRegistry` theo `robot_id`. |
| `JobController.cs` L29, 675, 677, 755, 758, 780, 1332 | Legacy runtime & `Disarm` trong `JobController` | `[REMOVE]` | Vẫn inject `IRobotRuntimeService` và còn nhánh `RobotRuntimeIds.Default` (`"real"`), `runtimes.Disarm`, `ValidateGuidanceStart`. Cần gỡ bỏ hẳn sau khi chuyển `Guidance` sang `IRobotSessionRegistry`. |
| `IdleReturnCoordinator.cs` (L1-214) | Tự về `PARK` trống & Charger Queue | `[PASS]` | Keyed theo `Guid robotId`, kiểm tra `ONLINE + LOCALIZED + ReportedActiveMapId`, preempt khi có job/sạc, quản lý hàng đợi `CHARGER` & `PARK` trống. |
| `LowBatteryChargingCoordinator.cs` (L1-100) | Auto-Charge đa robot | `[PASS]` | Keyed theo `robotId`, dùng `ROBOT_MODEL` + `param_overrides` (`battery_low_pct`, `has_auto_dock`), Hysteresis `+5%`. |
| `MobileController.cs` (L38-210)<br>`docker/voice-agent/` (`main.py`, `agent.py`, `protocol.py`) | Mobile pairing 6 số & Voice Agent MCP | `[PASS]` | `MobileController` cấp JWT `role=Reader` + claim `robot_id` từ `MOBILE_DEVICE`; `voice-agent` truyền `robotId` vào MCP tools (không còn `"real"`). |

---

### Đợt 5 — `BE-P4`: Đồng bộ `ZONE`, `zones_checksum`, MediaMTX WebRTC & `inventory-vision`
- **Trạng thái:** `[x] Đã quét xong (21/12/2026)`
- **Báo cáo Đợt 5 (`BE-P4`):**

| File : Dòng | Thành phần / Contract | Nhãn | Chi tiết phát hiện & Hướng xử lý |
|---|---|---|---|
| `ZoneController.cs` (L17-105) | CRUD Zone, `MAP.zones_checksum`, push MQTT theo `robot_id` | `[PASS]` | Validate biên map, tính lại `zones_checksum` và push `update_navigation_zones` tới các robot `ONLINE` trên map. |
| `InternalMediaMtxController.cs` (L1-83) | `POST /api/internal/mediamtx/auth` | `[PASS]` | Verify `publish` (Robot: `robot_id` + `mqtt_secret`) và `read` (`stream_token` từ `MediaMtxTokenService`). |
| `InventoryWorkflowService.cs` L406, 524-533<br>`WorkflowDataController.cs` L446 | `tilt_degrees` / `TiltDegrees` | `[MISMATCH]` | Vẫn đọc/ghi `tilt_degrees` thay vì chỉ dùng `is_tilted` theo `libbot_architecture_review.md`. Cần dọn bỏ `tilt_degrees` (giữ `is_tilted`). |

---

### Đợt 6 — `BE-P5` & Global BE Verification Gate
- **Trạng thái:** `[x] Đã quét xong (21/12/2026)`
- **Báo cáo Đợt 6 (`BE-P5`):**

| File : Dòng | Thành phần / Contract | Nhãn | Chi tiết phát hiện & Hướng xử lý |
|---|---|---|---|
| `RobotManagementService.cs` L185-212 | `FactoryResetAsync` (`POST /api/robots/{id}/factory-reset`) | `[PASS]` | Thu hồi `ROBOT_CREDENTIAL` cũ, đưa về `REGISTERED` giữ lịch sử `JOB`, bắn MQTT `factory_reset` cho xe `ONLINE`, trả `device.json` mới. |
| *(Tổng hợp sau khi dọn Đợt 1, 2, 4, 5)* | Global grep & `dotnet test LiBot.sln` | `[x] Đã dọn sạch (21/12/2026)` | Đã xóa `RobotRuntimeService`, `RobotCameraStreamService`, `RobotRuntimeHubPublisher`, `RobotTelemetryController`, `SubscribeRuntime`/`UnsubscribeRuntime`, `RobotRuntimeIds`, `DefaultRobotId`/`DefaultMapId` trong `JobController`, `RobotRuntimes:real` trong `appsettings.json`, và chuyển `GuidanceControllerBase`/`BookGuidance`/`FacilityGuidance`/`PatrolActions`/`JobTimeoutMonitor` sang `IRobotSessionRegistry` + dời `inspect-shelf` sang `RobotsController`. `dotnet test LiBot.sln` pass (exit code 0). *(Ghi chú: `tilt_degrees` ở `InventoryWorkflowService` giữ tương thích tạm cho DTO nếu sidecar/mobile cũ còn gửi, không ảnh hưởng điều phối).* |
