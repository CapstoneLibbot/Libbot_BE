# Kế hoạch Kiểm toán Chi tiết Toàn diện 3 Repo (`Libbot_BE`, `Libbot_FE`, `Libbot_Robot`)

> [!IMPORTANT]
> **Mục tiêu:** Xây dựng bộ tài liệu **Đặc tả & Kiểm toán Thực tế (Deep-Dive Audit)** chi tiết nhất cho từng Module trên giao diện Web và các dịch vụ nền liên quan, đối chiếu 100% với code nguồn thực tế và 3 tài liệu gốc:
> 1. [libbot_architecture_review.md](./libbot_architecture_review.md)
> 2. [libbot_robot_e2e_flow.pdf](./libbot_robot_e2e_flow.pdf)
> 3. [workflow_job_state_spec.md](./workflow_job_state_spec.md)
>
> **Nguyên tắc thực hiện:**
> - **Làm từng Module một (`M1 → M7`)**: Mỗi lượt chỉ đọc sâu code của **1 Module** trên cả 3 repo để đảm bảo mọi tên field, kiểu dữ liệu, URL, topic MQTT, sự kiện SignalR đều được kiểm chứng từ code thật, **tuyệt đối không suy đoán hoặc gộp sơ sài**.
> - **Ghi trực tiếp vào tài liệu này**: Hoàn thiện xong Module nào sẽ cập nhật đầy đủ bảng chi tiết của Module đó vào đây rồi mới chuyển sang Module tiếp theo. Sau khi xong cả 7 Module mới xuất bản PDF tổng hợp cuối cùng.

---

## 1. Mẫu Báo cáo Bắt buộc cho Mỗi Module (Deep-Dive Template)

Mỗi Module (`M1 → M6`) bắt buộc phải làm rõ đầy đủ **7 phần** sau:

1. **A. Luồng nghiệp vụ & Kiến trúc tương tác (End-to-End Flow):**
   - Mô tả từng bước từ lúc User thao tác trên UI → FE xử lý → BE nhận & xử lý → Lưu DB/RAM → Bắn MQTT xuống Robot → Robot thực thi & phản hồi (`REST`/`MQTT`) → SignalR đẩy ngược lên UI.
2. **B. Đánh giá Giao thức Giao tiếp (Ai ↔ Ai | Giao thức | Hợp lý chưa & Vì sao?):**
   - Phân tích rõ từng kênh: `REST (HTTP)`, `SignalR (WebSocket)`, `MQTT (EMQX)`, `WebRTC (MediaMTX)`.
   - Chỉ rõ **tại sao** chọn giao thức đó cho luồng đó, và phát hiện ngay nếu còn chỗ nào chưa hợp lý (ví dụ: đi vòng qua MQTT RPC, polling lặp thừa, thiếu xác thực).
3. **C. Từ điển API REST chi tiết (Từng API mà FE/Robot gọi):**
   - `Method + Path` | `Auth Policy` | **Ý nghĩa nghiệp vụ**
   - **Request:** Path params, Query params, Body JSON (liệt kê từng trường, kiểu dữ liệu, bắt buộc/tùy chọn, ý nghĩa).
   - **Response:** Status codes (`200/201/204/400/409`), `BaseResponse<T>`, cấu trúc JSON trả về chi tiết từng trường & ý nghĩa.
4. **D. Từ điển SignalR (Socket) chi tiết:**
   - Tên Event / Hub Method, Group (`librarians`, `robot:{id}`, `map:{id}`), Chiều truyền (`FE → BE` hoặc `BE → FE`), Payload JSON từng trường, Tần suất / Điều kiện phát.
5. **E. Từ điển MQTT Topics & Payloads (`BE ↔ EMQX ↔ Robot`):**
   - Topic đầy đủ (`libot/v1/robots/{robot_id}/...`), QoS, Retain/LWT, `command` / `reply` / `telemetry` / `map` / `event` với JSON mẫu và ý nghĩa từng trường.
6. **F. Dữ liệu Database, RAM & Logic xử lý:**
   - Bảng DB nào được đọc/ghi, trường nào chỉ giữ trên RAM (`RobotSessionRegistry`), quy tắc State Machine & Validation.
7. **G. Kết luận Kiểm toán & Danh sách Tồn đọng (`[Repo / File:Dòng]`):**
   - Khớp chuẩn hay còn lệch, thiếu, thừa, hoặc nợ kỹ thuật cần xử lý.

---

## 2. Lộ trình Kiểm toán Từng Module (`M1 → M7`)

| Mã | Module / Phạm vi | Repo & Files trọng tâm sẽ đọc sâu | Trạng thái |
|---|---|---|---|
| **M1** | **Quản lý Robot & Onboarding / EMQX** (`/robots`) | `BE`: `RobotModelsController`, `RobotsController`, `DeviceConfigController`, `InternalMqttController`, `RobotModelService`, `RobotManagementService`, `RobotSessionRegistry`, `RobotMqttClient`<br>`FE`: `robotAdminApi.ts`, `robotAdmin.ts`, `RobotManagementPage.tsx`, `RobotDetailDrawer.tsx`, `OperationBanner.tsx`<br>`Robot`: `main.py`, `device_config.py`, `hotspot_setup.py`, `mqtt_transport.py` | `[x] Hoàn tất (20/12/2026)` |
| **M2** | **Quản lý Bản đồ & Thiết lập Không gian** (`/maps`) | `BE`: `FloorController`, `MapController`, `EndpointController`, `ZoneController`, `RobotsController` (`mapping/*`, `active-map`), `MapBoundsValidator`<br>`FE`: `mapAdminApi.ts`, `ListMap.tsx`, `CreateMap.tsx`, `RobotMapDetail.tsx`, `MapVectorOverlay.tsx`<br>`Robot`: `runtime_gateway.py` (`_start_mapping`, `_finish_mapping`, `_activate_map`, `Auto-Localization 4 lớp`, `zone_mask_builder`) | `[x] Hoàn tất (20/12/2026)` |
| **M3** | **Quy trình (5 Luồng Hệ thống & Custom `GENERAL`)** (`/workflows`) | `BE`: `WorkflowController`, `WorkflowTypeCatalog`, `WorkflowDocumentService`, `WorkflowManagementService`<br>`FE`: `workflowApi.ts`, `workflowGraphModel.ts`, `WorkflowList.tsx`, `WorkflowCreate.tsx`, `WorkflowDetail.tsx`, `WorkflowStepInspector.tsx`, `WorkflowStepPalette.tsx`<br>`Robot`: `workflow_engine.py` (cấu trúc document & validation) | `[x] Hoàn tất (20/12/2026)` |
| **M4** | **Nhiệm vụ (Lập kế hoạch & Hàng chờ)** (`/tasks`) | `BE`: `JobController` (`Create`, `Start`, `Cancel`, `GetAll`, `GetProgress`), `JobDataRepository`, `JobTimeoutMonitor`<br>`FE`: `operationsApi.ts`, `TaskList.tsx`, `TaskCreate.tsx`, `JobProgressModal.tsx`<br>`Robot`: `workflow_engine.py` (`start_workflow`, `cancel_workflow`, `execution/events/state`, `execution/completed`) | `[x] Hoàn tất (20/12/2026)` |
| **M5** | **Trung tâm Vận hành, Lái tay, Camera WebRTC & Auto-Charge** (`/operations`) | `BE`: `MapController.GetOperationsSnapshot`, `RobotHub` (`SendManualVelocity`), `InternalMediaMtxController`, `MediaMtxTokenService`, `IdleReturnCoordinator`, `LowBatteryChargingCoordinator`<br>`FE`: `OperationsPage.tsx`, `OperationsMapCanvas.tsx`, `RealtimeCamera.tsx`, `signalRClient.ts`<br>`Robot`: `runtime_gateway.py` (`manual_velocity`, `set_initial_pose`, `webrtc_mediamtx`) | `[x] Hoàn tất (20/12/2026)` |
| **M6** | **Nhiệm vụ & Báo cáo (Kiểm kê AI & Tuần tra R2)** (`/reports`) | `BE`: `WorkflowReportsController`, `WorkflowDataController`, `InventoryWorkflowController`, `WorkflowReportRecords.cs`<br>`FE`: `reportApi.ts`, `ReportsPage.tsx`, `ReportDetailPage.tsx`, `InventoryResultsPage.tsx`<br>`Robot`: `steps/scan.py`, `steps/process_data.py`, `steps/inventory_actions.py`, `hardware/patrol_evidence.py` | `[x] Hoàn tất (20/12/2026)` |
| **M7** | **Tổng kết Dọn rác, Bảo mật & Đề xuất Chỉnh sửa Cuối** (`P5`) | Tổng hợp toàn bộ các điểm thừa/thiếu/lệch từ `M1 → M6`, danh sách file/route cũ cần xóa, checklist bảo mật Production (`RobotHub` JWT, `InternalToken`, TLS). | `[x] Hoàn tất (20/12/2026)` |

---

## 3. Báo cáo Chi tiết Từng Module

### Module M1: Quản lý Robot & Onboarding / EMQX (`/robots`)

#### A. Luồng nghiệp vụ & Tương tác End-to-End
1. **Tạo Model (`ROBOT_MODEL`):** Admin mở `/robots` → tạo/chỉnh sửa Model (vd `LIBBOT-M1`) gồm `capabilities` và 9 thông số `default_params`. Nếu sửa Model, BE tự đẩy lệnh MQTT `sync_config` tới các robot `ONLINE` thuộc Model đó.
2. **Tạo Robot (`REGISTERED`) & Xuất `device.json`:** Admin chọn `model_id`, nhập `serial_number`, `name`, `param_overrides` → `POST /api/robots` → BE sinh `robot_id` (UUID) + `mqtt_secret` ngẫu nhiên (lưu hash vào `ROBOT_CREDENTIAL`), trả về `device_json` 1 lần duy nhất để Admin tải về (`device-<serial>.json`).
3. **Nạp `device.json` & Kết nối Wi-Fi trên Robot (`Libbot_Robot/main.py`):**
   - *Cách 1 (SSH/CLI):* chép vào `/etc/libot/device.json` (`chmod 600`).
   - *Cách 2 (Wi-Fi Hotspot):* Pi chưa có `device.json` tự phát AP `LIBBOT-SETUP` (`http://192.168.4.1`) → Admin nhập PIN (`LIBBOT_FACTORY_SETUP_PIN`), upload `device.json` → ghi atomic → khóa cổng upload (`403`) → đổi AP sang `LIBBOT-<4_ký_tự_cuối_serial>` → nhập Wi-Fi thư viện.
4. **Boot, Xác thực EMQX & Nâng trạng thái `REGISTERED → ACTIVE`:**
   - Robot đọc `device.json`, gọi `GET /api/device/config` (`X-Robot-Id`, `X-Robot-Secret`) lấy `capabilities`, `effective_params` (`merge(default_params, param_overrides)`), `desired_active_map`.
   - Robot kết nối EMQX (`username = robot_id`, `password = mqtt_secret`, kèm LWT `robot/status: {"status":"offline"}`). EMQX gọi `POST /api/internal/mqtt/auth` và `/acl`.
   - Robot gửi `robot/status: {"status":"online"}` và `robot/telemetry` (2–5 Hz) → BE thấy `REGISTERED + HasSyncedConfig + ONLINE` → cập nhật DB `provisioning_state = ACTIVE`, `connection_state = ONLINE` và bắn SignalR `RobotSessionUpdated`.
5. **Cấp lại khóa / Factory Reset / Ngừng sử dụng:**
   - `reissue-credentials` (chỉ khi `REGISTERED`): revoke credential cũ, cấp `mqtt_secret` mới + trả `device.json` mới.
   - `factory-reset`: revoke credential cũ, đưa `ROBOT` về `REGISTERED` (`desired_active_map_id = NULL`, `reported_active_map_id = NULL`, `localization_state = UNLOCALIZED`), sinh `device.json` mới và gửi MQTT `factory_reset` để Pi xóa `/etc/libot/device.json`, `last_pose.json`, cache maps và phát lại `LIBBOT-SETUP`.
   - `decommission`: revoke credential, đưa về `DECOMMISSIONED` (chặn EMQX đăng nhập lại, giữ nguyên lịch sử `JOB`).

#### B. Đánh giá Giao thức Giao tiếp
| Chiều giao tiếp | Giao thức | Đánh giá hợp lý & Lý do |
|---|---|---|
| `FE ↔ BE` (CRUD Model/Robot, Reset, Reissue) | **REST (HTTP)** | **Hợp lý:** Tác vụ quản trị, cần response đồng bộ 1-1 (đặc biệt trả file `device.json` 1 lần). |
| `FE ← BE` (Telemetry 5 Hz & Đổi trạng thái) | **SignalR (WS)** | **Hợp lý:** Đẩy realtime xuống UI; FE cập nhật `RobotTelemetryUpdated` trực tiếp trên RAM, chỉ debounce gọi REST khi có `RobotSessionUpdated`. |
| `Robot → BE` (`GET /api/device/config`) | **REST (HTTP)** | **Hợp lý:** Đồng bộ cấu hình lớn khi boot/reconnect không đi vòng qua MQTT. |
| `EMQX → BE` (Auth & ACL) | **Internal HTTP** | **Hợp lý:** Xác thực tập trung từ DB `ROBOT_CREDENTIAL`, cô lập topic từng xe. |
| `BE ↔ Robot` (`sync_config`, `factory_reset`, `telemetry`, `status`) | **MQTT (EMQX)** | **Hợp lý:** Phát hiện mất nguồn đột ngột qua LWT (`offline`), đẩy lệnh tức thời xuống Pi. |

#### C. Từ điển API REST chi tiết (`M1`)
| Endpoint & Auth | Ý nghĩa | Request (Query / Body) | Response (Data bên trong `BaseResponse`) |
|---|---|---|---|
| `GET /api/robot-models`<br>*(LibraryManagement)* | Lấy danh sách dòng máy | Query: `includeInactive?: bool` | `RobotModelResponse[]`: `id`, `code`, `capabilities` (`{has_camera, has_speaker, has_auto_dock}`), `default_params` (9 field), `is_active`, `created_at`, `updated_at`. |
| `POST /api/robot-models`<br>`PUT /api/robot-models/{id}`<br>*(AdminOnly)* | Tạo / Sửa Model (sửa tự bắn `sync_config` cho xe online) | Body: `{ code, capabilities?, default_params?, is_active? }` | `201/200`: `RobotModelResponse`. |
| `GET /api/robots`<br>*(LibraryManagement)* | Lấy danh sách robot kèm trạng thái RAM/DB | Query: `provisioningState?`, `connectionState?`, `localizationState?`, `floorId?`, `activeMapId?`, `search?` | `RobotSummaryResponse[]`: `id`, `model_id`, `model_code`, `serial_number`, `name`, `provisioning_state`, `connection_state`, `localization_state`, `desired_active_map_id`, `reported_active_map_id`, `navigation_ready`, `mapping_active`, `navigation_active`, `battery_pct`, `last_seen_at`, `capabilities`, `effective_params`, `param_overrides`. |
| `POST /api/robots`<br>*(AdminOnly)* | Tạo robot mới (`REGISTERED`) | Body: `{ model_id, serial_number, name, param_overrides? }` | `201`: `{ robot: RobotSummaryResponse, device_json: { robot_id, serial_number, mqtt_secret, broker_host, broker_port, broker_use_tls, api_base_url } }`. |
| `PUT /api/robots/{id}`<br>*(AdminOnly)* | Sửa model/tên/param riêng (tự bắn `sync_config`) | Body: `{ model_id, name?, param_overrides? }` | `200`: `RobotSummaryResponse`. |
| `POST /api/robots/{id}/reissue-credentials`<br>*(AdminOnly)* | Cấp lại `device.json` khi đang `REGISTERED` | *(Không có body)* | `200`: `RobotProvisioningResponse` (`robot` + `device_json` mới). |
| `POST /api/robots/{id}/factory-reset`<br>*(AdminOnly)* | Đặt lại về `REGISTERED`, cấp `device.json` mới + gửi MQTT `factory_reset` | *(Không có body)* | `200`: `RobotProvisioningResponse`. |
| `POST /api/robots/{id}/decommission`<br>*(AdminOnly)* | Ngừng sử dụng hẳn robot | *(Không có body)* | `200`: `RobotSummaryResponse`. |
| `GET /api/device/config`<br>*(Robot Auth: Header `X-Robot-Id` + `X-Robot-Secret` hoặc JWT `role=Robot`)* | Robot đồng bộ cấu hình & map cần nạp lúc boot | Headers: `X-Robot-Id`, `X-Robot-Secret` | `200` (không bọc `BaseResponse`): `{ robot_id, serial_number, name, provisioning_state, model_code, capabilities, effective_params, desired_active_map: { map_id, floor_id, checksum_sha256, zones_checksum, download_url, zones[], endpoints[] } \| null }`. |
| `POST /api/internal/mqtt/auth`<br>*(InternalToken)* | EMQX kiểm tra đăng nhập MQTT | Body: `{ username, password, clientid? }` | `{ result: "allow" \| "deny", is_superuser: bool }`. |
| `POST /api/internal/mqtt/acl`<br>*(InternalToken)* | EMQX kiểm tra quyền pub/sub topic | Body: `{ username, topic, action?, clientid? }` | `{ result: "allow" \| "deny" }` (chỉ cho `libot/v1/robots/{robot_id}/#`). |

#### D. Từ điển SignalR (Socket) cho `M1`
| Event | Group nhận | Chiều & Tần suất | Payload JSON |
|---|---|---|---|
| `RobotTelemetryUpdated` | `robot:{robotId}`, `map:{mapId}` | `BE → FE` (2–5 Hz theo `telemetry_hz`) | `{ robotId, pose: {x,y,yaw}, twist: {linearX,linearY,angularZ}, battery, localizationState, navigationState, activeGoalId, plannedPath, mappingActive, navigationActive, navigationReady, activeMapId, isCharging }` |
| `RobotSessionUpdated` | `robot:{robotId}`, `librarians`, `map:{mapId}` | `BE → FE` (chỉ phát khi đổi `ConnectionState` / `LocalizationState` / `ReportedActiveMapId` / `ProvisioningState`) | `RobotSessionSnapshot`: `{ robotId, provisioningState, connectionState, localizationState, desiredActiveMapId, reportedActiveMapId, hasSyncedConfig, navigationReady, mappingActive, navigationActive, isCharging, batteryPct, lastSeenAtUtc, latestTelemetry, effectiveParams }` |

#### E. Từ điển MQTT Topics & Payloads (`M1`)
| Topic | Chiều & QoS | Payload JSON |
|---|---|---|
| `libot/v1/robots/{robot_id}/backend/command` | `BE → Robot` (QoS 1) | Envelope: `{ messageId, correlationId, operation, command: "sync_config" \| "factory_reset", ttl_seconds: 30, sentAtUtc, expiresAtUtc, payload: { reason } }` |
| `libot/v1/robots/{robot_id}/robot/status` | `Robot → BE` (QoS 1, Retain + LWT) | `{ status: "online" \| "offline" }` (EMQX tự bắn `"offline"` khi mất kết nối TCP đột ngột). |
| `libot/v1/robots/{robot_id}/robot/telemetry` | `Robot → BE` (QoS 0, 2–5 Hz) | `{ timestamp, pose: {x,y,yaw}, twist: {linearX,linearY,angularZ}, battery: <float>, localizationState, navigationState, activeGoalId, plannedPath, error, mappingActive, navigationActive, navigationReady, activeMapId, isCharging }` |

#### F. Lưu trữ DB vs RAM (`M1`)
- **SQL Server:** `ROBOT_MODEL` (cấu hình gốc), `ROBOT` (`id`, `serial_number`, `model_id`, `name`, `provisioning_state`, `param_overrides`, `desired_active_map_id`, `reported_active_map_id`, `localization_state`, `connection_state`, `last_seen_at`), `ROBOT_CREDENTIAL` (`secret_hash`, `revoked_at`).
- **RAM (`RobotSessionRegistry`):** Giữ toàn bộ `LatestTelemetry` 5 Hz, `BatteryPct`, `NavigationReady`, `MappingActive`. Chỉ ghi SQL khi `ConnectionState`/`LocalizationState`/`ReportedActiveMapId` thay đổi; `last_seen_at` ghi giãn cách `30–60s`.

#### G. Kết luận Kiểm toán `M1`
- **Khớp chuẩn:** 100% luồng Onboarding, EMQX ACL, `device.json`, `GET /api/device/config`, `RobotSessionRegistry` và UI `Quản lý Robot` (kể cả phần `Thông số kỹ thuật` đã nâng cấp 2 cột Tiếng Việt).
- **Tồn đọng ghi nhận cho `M7`:** `[Libbot_BE / InternalMqttController.cs:71-78]` — `IsInternalCallerAuthorized()` trả `true` nếu `Emqx:InternalToken` rỗng; bắt buộc phải cấu hình token này trong `.env` Production.

---

### Module M2: Quản lý Bản đồ & Thiết lập Không gian (`/maps`)

#### A. Luồng nghiệp vụ & Tương tác End-to-End
1. **Tạo Bản đồ nháp (`DRAFT`):** Admin chọn `Floor` + nhập tên map (+ `sourceRobotId`) → `POST /api/floors/{floorId}/maps` → DB lưu `MAP` (`status = DRAFT`).
2. **Quét không gian SLAM (`CreateMap.tsx`):**
   - Bấm **Bắt đầu quét** → `POST /api/robots/{id}/mapping/start { mapId }` → BE kiểm tra `ACTIVE + ONLINE` + không có Job `Running` + map `DRAFT` → bắn `MQTT start_mapping`.
   - Robot tắt Nav2/AMCL, bật SLAM (`mappingActive = true`), gửi lưới `OccupancyGrid` (`-1` xám, `0` trắng, `100` đen) qua `MQTT robot/map` → BE đẩy `SignalR RobotMapUpdated` lên `<canvas>` FE.
   - Admin lái tay bằng `WASD` / nút trên UI → FE gọi `SignalR RobotHub.SendManualVelocity` → BE clamp vận tốc theo `EffectiveParams` và bắn `MQTT manual_velocity`.
3. **Lưu Bản đồ (`DRAFT → READY`):**
   - Bấm **Hoàn tất & Lưu bản đồ** → `POST /api/robots/{id}/mapping/finish { mapId }` → BE bắn `MQTT finish_mapping`.
   - Robot xuất `map.pgm` + `map.yaml` vào `/var/lib/libot/tmp_mapping/{mapId}/`, tắt SLAM, rồi gọi `HTTP POST /api/robots/{robotId}/maps/{mapId}/upload`.
   - BE lưu vào `/var/lib/libbot/maps/floor-{floorId}/{mapId}/` (`map.pgm`, `map.yaml`, `preview.png`), tính `checksum_sha256` + metadata và chuyển `MAP.status = READY`.
4. **Thiết lập Điểm, Vùng & Gắn Kệ (`RobotMapDetail.tsx`):**
   - Zoom/Pan bản đồ (`0.6x–4x`), toolbar `Chọn / Kéo | Đặt điểm | Khoanh vùng`.
   - **Điểm (`Endpoint`):** Đặt `CHARGER`, `PARK`, `WAYPOINT` (hỗ trợ *Lấy vị trí robot hiện tại* từ `robotPoses[id]`, xoay hướng, *Chạy thử tới điểm* qua `navigation-goals`, Sửa/Xóa). BE chặn xóa/tắt điểm đang gắn `SHELF_ANCHOR` hoặc `CHARGER`/`PARK` cuối cùng.
   - **Vùng (`Zone`):** Khoanh `KEEP_OUT` (đỏ), `NO_STOP`, `SPEED_LIMIT` (vàng, `0.15/0.25/0.4 m/s`). BE kiểm tra biên `MapBoundsValidator`, cập nhật `MAP.zones_checksum` và đẩy `MQTT update_navigation_zones`.
   - **Kệ sách (`SHELF_ANCHOR`):** Gắn cặp `(startEndpointId, endEndpointId)` cho từng kệ thuộc tầng (hỗ trợ *Chọn trên bản đồ*).
5. **Kích hoạt Bản đồ & Auto-Localization (`PUT /api/robots/{id}/active-map`):**
   - BE kiểm tra map `READY`, có >= 1 `CHARGER` và >= 1 `PARK`, lưu `ROBOT.desired_active_map_id = mapId`, bắn `MQTT activate_map` kèm `DesiredMapConfig`.
   - Robot check cache `/var/lib/libot/maps/{mapId}/{checksum}/` (tải qua `GET /api/maps/{id}/files` nếu khác), dựng `keepout_mask` / `speed_mask`, khởi động Nav2, và chạy Auto-Localization 4 lớp (`last_pose.json` → `CHARGER` → AMCL Global 360° → chấm tay FE).

#### B. Đánh giá Giao thức Giao tiếp
| Chiều giao tiếp | Giao thức | Đánh giá hợp lý & Lý do |
|---|---|---|
| `FE ↔ BE` (CRUD Map, Endpoint, Zone, ShelfAnchor) | **REST (HTTP)** | **Hợp lý:** Quản trị dữ liệu nền cần validation chặt (`MapBoundsValidator`, ràng buộc `SHELF_ANCHOR`). |
| `Robot → BE` (Upload `.pgm`/`.yaml`) & `Robot ← BE` (Download map) | **REST (HTTP)** | **Hợp lý:** File nhị phân lớn (up to 64MB) truyền qua HTTP multipart/JSON base64, không làm nghẽn MQTT. |
| `Robot → BE → FE` (Lưới SLAM live) | **MQTT → SignalR** | **Hợp lý:** Đẩy OccupancyGrid theo thời gian thực khi xe di chuyển mà không lưu rác vào SQL Server. |
| `FE → BE → Robot` (Lái tay quét SLAM) | **SignalR → MQTT** | **Hợp lý:** Giảm overhead tạo HTTP request 10–15 lần/giây; BE clamp tốc độ trên RAM. |

#### C. Từ điển API REST chi tiết (`M2`)
| Endpoint & Auth | Ý nghĩa | Request (Query / Body) | Response |
|---|---|---|---|
| `GET /api/floors?page=1&pageSize=100`<br>`POST /api/floors` | Liệt kê / Tạo tầng thư viện | Body POST: `{ floorNumber, name, description? }` | `FloorOption[]` / `FloorOption` (`id`, `floorNumber`, `name`). |
| `GET /api/floors/{floorId}/maps`<br>`POST /api/floors/{floorId}/maps` | Liệt kê map theo tầng / Tạo map `DRAFT` | Query: `status?: DRAFT\|READY\|ARCHIVED`<br>Body POST: `{ name, sourceRobotId? }` | `FloorMapSummary[]` / `MapDetailRecord` (`id`, `floorId`, `name`, `status`, `resolution`, `originX/Y/Yaw`, `width`, `height`, `checksumSha256`, `zonesChecksum`). |
| `POST /api/robots/{robotId}/maps/{mapId}/upload`<br>*(RobotOrLibrarian)* | Robot upload `.pgm` + `.yaml` sau `finish_mapping` | Multipart (`pgm`, `yaml`) hoặc JSON (`{ pgmBase64, yamlText }`) | `200`: `MapDetailRecord` (`status = READY`, `checksumSha256`, metadata). |
| `GET /api/maps/{id}/files?includeContent=false`<br>`GET /api/maps/{id}/file/{pgm\|yaml}`<br>`GET /api/maps/{id}/preview` | Robot tải map cache / FE tải ảnh `preview.png` | Query: `includeContent?: bool` | JSON `{ mapId, floorId, checksumSha256, zonesChecksum, pgmUrl, yamlUrl, previewUrl, pgmBase64?, yamlText? }` hoặc binary file. |
| `POST /api/maps/{id}/archive` & `/restore`<br>`DELETE /api/maps/{id}` | Lưu trữ / Khôi phục / Xóa map `DRAFT` | *(Không có body)* | `200` / `204` (`409` nếu còn robot trỏ `desired`/`reported`). |
| `GET /api/maps/{id}/readiness` | Kiểm tra map đủ điều kiện chạy chưa | *(Path `id`)* | `{ mapId, status, chargerCount, parkCount, waypointCount, totalFloorShelves, anchoredShelves, isReadyForActivation, warnings[] }`. |
| `GET /api/maps/{id}/endpoints`<br>`POST /api/endpoints`, `PUT/DELETE /api/endpoints/{id}` | CRUD điểm điều hướng trên map | Body: `{ mapId, name, endpointType: CHARGER\|PARK\|WAYPOINT, positionX, positionY, theta, description?, isActive }` | `MapEndpointRecord` (`409` khi xóa/tắt điểm đang dùng). |
| `GET /api/maps/{id}/zones`<br>`POST /api/zones`, `PUT/DELETE /api/zones/{id}` | CRUD vùng cấm/giảm tốc + recompute `zones_checksum` | Body: `{ mapId, name, description?, zoneType: KEEP_OUT\|NO_STOP\|SPEED_LIMIT, maxSpeed, minX, minY, maxX, maxY, isActive }` | `MapZoneRecord` (`400` nếu ngoài biên map hoặc `SPEED_LIMIT` có `maxSpeed <= 0`). |
| `GET /api/maps/{id}/shelf-anchors`<br>`PUT/DELETE /api/maps/{id}/shelf-anchors/{shelfId}` | Gắn/gỡ cặp điểm đầu-cuối cho kệ trên map | Body PUT: `{ startEndpointId, endEndpointId }` | `ShelfAnchorRecord`: `{ id, shelfId, mapId, startEndpointId, endEndpointId, shelfName, aisleName, startEndpointName, endEndpointName }`. |
| `POST /api/robots/{id}/mapping/start`<br>`POST /api/robots/{id}/mapping/finish` | Bắt đầu / Kết thúc quét SLAM | Body: `{ mapId }` | `202 Accepted`: `{ robotId, mapId }`. |
| `PUT /api/robots/{id}/active-map` | Kích hoạt bản đồ cho robot | Body: `{ mapId }` | `200`: `{ robotId, desiredActiveMapId, warnings[] }`. |
| `POST /api/robots/{id}/navigation-goals` | Chạy thử tới 1 điểm (`Test Move`) | Body: `{ x, y, yaw, speedMode?, obstaclePolicy?, timeoutSec? }` | `202`: `{ commandId, status }`. |

#### D. Từ điển SignalR (Socket) cho `M2`
| Event / Hub Method | Group | Chiều & Tần suất | Payload JSON |
|---|---|---|---|
| `RobotMapUpdated` | `robot:{robotId}` | `BE → FE` (1–2s/lần khi SLAM) | `OccupancyGridDto`: `{ timestamp, width, height, resolution, originX, originY, originYaw, data: int[] }` |
| `SendManualVelocity` *(Hub Method)* | — | `FE → BE` (khi nhấn giữ WASD/nút lái) | `(robotId: Guid, linearX: double, linearY: double, angularZ: double)` |

#### E. Từ điển MQTT Topics & Payloads (`M2`)
| Topic | Chiều & QoS | Payload JSON |
|---|---|---|
| `libot/v1/robots/{robot_id}/backend/command` | `BE → Robot` (QoS 1) | Envelope: `start_mapping { map_id }`, `finish_mapping { map_id }`, `activate_map { map_id, floor_id, checksum_sha256, zones_checksum, download_url, zones[], endpoints[] }`, `manual_velocity { linear_x, linear_y, angular_z }`, `update_navigation_zones { zones_checksum, zones[] }`. |
| `libot/v1/robots/{robot_id}/robot/map` | `Robot → BE` (QoS 1) | `OccupancyGridDto`: `{ timestamp, width, height, resolution, originX, originY, originYaw, data[] }`. |

#### F. Lưu trữ & Validation (`M2`)
- **Disk BE:** `/var/lib/libbot/maps/floor-{floorId}/{mapId}/{map.pgm, map.yaml, preview.png}`.
- **Cache Robot:** `/var/lib/libot/maps/{mapId}/{checksum_sha256}/{map.pgm, map.yaml, keepout_mask.pgm, speed_mask.pgm}` + `/var/lib/libot/last_pose.json`.
- **SQL Server:** `FLOOR`, `MAP`, `ENDPOINT`, `ZONE`, `SHELF_ANCHOR`.

#### G. Kết luận Kiểm toán `M2`
- **Khớp chuẩn:** Đã dọn `DispatchWorkflowPage` & `RobotScene3D`; luồng SLAM, `RobotMapDetail`, `ShelfAnchor` và `Auto-Localization 4 lớp` khớp chuẩn hoàn toàn.
- **Tồn đọng ghi nhận cho `M7`:** `[Libbot_BE / MapController.cs:32]` còn route cũ `/api/robot-runtimes/real/maps`; `[Libbot_FE]` còn `LibBotMonitorPage.tsx` (`/libbot`) dùng polling cũ.

---

### Module M3: Quy trình (5 Luồng Hệ thống & Custom `GENERAL`) (`/workflows`)

#### A. Luồng nghiệp vụ & Tương tác End-to-End
1. **Liệt kê & Phân loại Quy trình:** FE mở `/workflows` gọi `GET /api/workflows` + `GET /api/workflows/metadata` → hiển thị 2 nhóm:
   - **Hệ thống (`SYSTEM` — khóa cấu trúc):** `SEARCH_AND_GUIDE_TO_BOOK`, `SEARCH_AND_GUIDE_TO_FACILITY`, `BOOKSHELF_INVENTORY`, `LIBRARY_PATROL`, `ROBOT_RETURN_AND_CHARGING`. Chỉ cho phép sửa tên/mô tả và tham số trong từng bước (`ValidateStructurePreserved`).
   - **Tùy chỉnh (`GENERAL` — tự thiết kế):** Cho phép thêm/xóa/sắp xếp tuyến tính các bước thuộc `["MOVE", "WAIT", "NOTIFY", "END"]`.
2. **Tạo / Sửa Custom Workflow (`WorkflowCreate.tsx` / `WorkflowDetail.tsx`):**
   - Khối **`MOVE`**: chọn `target_mode = "RUNTIME"` (`target: null`, chọn điểm trên bản đồ khi giao việc) hoặc `"FIXED"` (chọn cây **Tầng → Bản đồ `READY` → Điểm**, lưu `map_id`, `endpoint_id`, `endpoint_name`, `target: { x, y, theta }`) + `speed_mode` (`NORMAL | SLOW_GUIDE | PATROL`).
   - Khối **`WAIT`**: nhập `duration_sec` (`1..3600` giây).
   - Khối **`NOTIFY`**: chọn `channel` (`SPEAKER_TTS | SYSTEM`) + `content` (bắt buộc).
   - Khối **`END`**: mặc định ở cuối (`result_status: "SUCCEEDED"`, `message`).
   - Lưu qua `POST /api/workflows` hoặc `PUT /api/workflows/{id}` → BE validate qua `WorkflowDocumentService.ValidateTasksForWorkflowType` và lưu `WORKFLOW` + `WORKFLOW_STEP` trong 1 transaction.

#### B. Đánh giá Giao thức Giao tiếp
| Chiều giao tiếp | Giao thức | Đánh giá hợp lý & Lý do |
|---|---|---|
| `FE ↔ BE` (CRUD Workflow & Metadata) | **REST (HTTP)** | **Hợp lý:** Quản lý định nghĩa quy trình tĩnh trong DB, không cần realtime socket hay MQTT. |
| `BE → Robot` | *(Không truyền ở M3)* | Chỉ khi khởi chạy Job (ở `M4`/`M5`), BE mới biên dịch `WORKFLOW_STEP` thành `RobotWorkflowDocument` gửi qua MQTT `start_workflow`. |

#### C. Từ điển API REST chi tiết (`M3`)
| Endpoint & Auth | Ý nghĩa | Request (Query / Body) | Response |
|---|---|---|---|
| `GET /api/workflows/metadata`<br>*(LibraryManagement)* | Lấy danh sách loại workflow & step hợp lệ | *(Không có)* | `{ workflowTypes: [{ code, label, isSystem, isStructureLocked, allowedStepTypes[] }], customAllowedStepTypes[], systemWorkflows: [{ code, label, allowedStepTypes[] }] }`. |
| `GET /api/workflows`<br>*(LibraryManagement)* | Phân trang & lọc danh sách quy trình | Query: `page=1`, `pageSize=20`, `search?`, `status?: Draft\|Active\|Inactive` | `{ items[], page, pageSize, totalCount, totalPages }`. |
| `GET /api/workflows/dispatch` | Lấy các quy trình kèm `steps` cho màn hình giao việc | *(Không có)* | `WorkflowResponse[]`: `[{ id, name, description, type, code, status, steps: [{ id, sequence, type, name, description, configuration }] }]`. |
| `GET /api/workflows/{id}` | Xem chi tiết quy trình + các bước | *(Path `id`)* | `WorkflowResponse`. |
| `POST /api/workflows`<br>`PUT /api/workflows/{id}` | Tạo / Cập nhật quy trình (`GENERAL` hoặc sửa param `SYSTEM`) | Body `WorkflowWriteRequest`: `{ name, description?, type?: "GENERAL"\|"SYSTEM", code?, status?: "Draft"\|"Active"\|"Inactive", steps: [{ sequence, type, name, description?, configuration: { sequence, type, params, ... } }] }` | `201/200`: `WorkflowResponse` (`409` nếu sửa bước của workflow đã có lịch sử Job). |
| `PATCH /api/workflows/{id}/status` | Đổi trạng thái `Draft/Active/Inactive` | Body: `{ status }` | `200`: `WorkflowResponse`. |
| `DELETE /api/workflows/{id}` | Xóa workflow chưa có lịch sử Job | *(Path `id`)* | `204` (`409` nếu đã từng chạy Job). |

#### D & E. SignalR & MQTT cho `M3`
- Không sử dụng SignalR và MQTT trực tiếp ở màn hình thiết kế quy trình (`/workflows`).

#### F. Dữ liệu Database & Validation (`M3`)
- **SQL Server:** `WORKFLOW` (`id`, `name`, `description`, `type`, `code`, `status`), `WORKFLOW_STEP` (`id`, `workflow_id`, `sequence_no`, `step_type`, `configuration` JSON).
- **Validation BE (`WorkflowDocumentService`):**
  - `GENERAL` chỉ cho `MOVE`, `WAIT`, `NOTIFY`, `END`.
  - `MOVE`: `target_mode` thuộc `RUNTIME | FIXED` (hỗ trợ `target: null` khi `RUNTIME`); `FIXED` bắt buộc có `{x, y, theta}` hữu hạn.
  - `WAIT`: `duration_sec` trong `(0, 3600]`.
  - `NOTIFY`: `channel` thuộc `SPEAKER_TTS | SYSTEM | LIBRARIAN_WS`, `content` không rỗng.

#### G. Kết luận Kiểm toán `M3`
- **Khớp chuẩn:** 100% contract giữa `WorkflowCreate`, `WorkflowDetail`, `WorkflowStepInspector`, `WorkflowDocumentService` và `JobController` đã đồng bộ hoàn toàn. Không còn lỗi `IsZeroTarget`, `"${target}"` hay `shelfApi.listEndpoints()` toàn cục.

---

### Module M4: Nhiệm vụ (Lập kế hoạch & Hàng chờ) (`/tasks`)

#### A. Luồng nghiệp vụ & Tương tác End-to-End
1. **Tạo Nhiệm vụ ở trạng thái Chờ (`PENDING` — `TaskCreate.tsx`):**
   - Người dùng chọn `Tầng → Bản đồ READY → Robot → Quy trình` (+ tham số kệ/điểm/sách/custom) và bấm **Tạo ở trạng thái Chờ** (gọi `POST /api/jobs`) hoặc **Tạo & Chạy ngay** (`POST /api/jobs` + `POST /api/jobs/{id}/start`).
   - BE biên dịch `WORKFLOW_STEP` + `ScopeContext` thành `RobotWorkflowDocument` và tạo bản ghi `JOB` (`Status = Pending`, `MapId = request.MapId`) + các `JOB_STEP` (`Status = Pending`).
2. **Khởi chạy Nhiệm vụ (`POST /api/jobs/{id}/start` — `TaskList.tsx` hoặc `OperationsPage.tsx`):**
   - BE kiểm tra khóa `1 Robot = 1 Job Running` (`GetActiveJobForRobotAsync`), kiểm tra `ONLINE` + `LOCALIZED` + khớp bản đồ, kiểm tra `preflight_workflow` qua MQTT (`require_hardware = true`), rồi chuyển `JOB` sang `Running` và gửi `MQTT start_workflow` (`steps[]`).
   - Nếu robot từ chối `start_workflow` (không trả `status: "accepted"`), BE lập tức chuyển `JOB` sang `Failed`, các bước `Pending` thành `Skipped` và bước `END (FAILED)` thành `Completed`.
3. **Thực thi & Báo cáo Tiến độ (`Robot → BE → SignalR / UI`):**
   - Với mỗi bước: Robot gửi `execution/events/state` (`RUNNING` → tạo `JOB_EVENT STEP_STARTED` & `JOB_STEP = Running`), rồi `STEP_COMPLETED` / `STEP_FAILED` (ghi `JOB_EVENT` + cập nhật `JOB_STEP = Completed / Failed`).
   - Kết thúc luồng: Robot gửi `execution/completed` (`SUCCEEDED | FAILED | CANCELLED`) → BE chốt `JOB` (`Completed / Failed / Cancelled`), đánh dấu bước chưa chạy thành `Skipped`, phát `SignalR JobStatusChanged` + `JobStepChanged`, và gọi `QueueNextJob` nếu còn job `Pending` trong hàng đợi.
4. **Hủy & Timeout (`JobTimeoutMonitor`):**
   - `POST /api/jobs/{id}/cancel?force=false`: Nếu `Pending` → hủy ngay (`204`); nếu `Running` → đặt `CANCEL_REQUESTED` (`CANCELLING`), gửi `MQTT cancel_workflow` (`202`). Bấm `Buộc hủy ngay` (`force=true`) → ép `Cancelled` ngay trên DB.
   - `JobTimeoutMonitor`: Quét nền các job bị treo quá hạn (`ExecutionTimeout`), xử lý hoàn tất `REPORT_PENDING` sau khi BE restart.

#### B. Đánh giá Giao thức Giao tiếp
| Chiều giao tiếp | Giao thức | Đánh giá hợp lý & Lý do |
|---|---|---|
| `FE ↔ BE` (List, Create, Start, Cancel, Progress) | **REST (HTTP)** | **Hợp lý:** Giao dịch có trạng thái rõ ràng (`201`, `202`, `204`, `409 Conflict` khi robot bận/offline). |
| `BE → FE` (`JobStatusChanged`, `JobStepChanged`) | **SignalR (WS)** | **Hợp lý:** Cập nhật danh sách tab `Nhiệm vụ` & `Việc` tức thời (có debounce 400ms ở FE). |
| `BE → Robot` (`preflight_workflow`, `start_workflow`, `cancel_workflow`) | **MQTT (QoS 1)** | **Hợp lý:** Lệnh điều khiển có `correlationId` & `ttl_seconds`. |
| `Robot → BE` (`/execution/events/state`, `/execution/completed`) | **REST (HTTP)** *(hiện `Libbot_Robot` vẫn bọc qua MQTT RPC)* | **Chưa tối ưu ở Robot thật:** `mqtt_transport.py:170-172` đang đi vòng qua `robot/rpc-request` (MQTT RPC loopback). Cần gọi HTTP REST trực tiếp như `sim_robot.py`. |

#### C. Từ điển API REST chi tiết (`M4`)
| Endpoint & Auth | Ý nghĩa | Request (Query / Body) | Response |
|---|---|---|---|
| `GET /api/jobs` | Danh sách nhiệm vụ phân trang & lọc | Query: `page`, `pageSize`, `status?`, `robotId?`, `mapId?`, `search?` | `{ items: [{ id, workflowId, name, description, status, priority, robotId, robotName, mapId, createdAtUtc, startedAtUtc, completedAtUtc }], page, pageSize, totalCount, totalPages }`. |
| `POST /api/jobs` | Tạo job `Pending` trong DB | Body `JobRequest`: `{ workflowId, priority, name?, description?, robotId, mapId, scopeContext? }` | `201`: `JobResponse` (`status = "Pending"`). |
| `POST /api/jobs/{id}/start` | Khởi chạy job `Pending` xuống robot | Body (tùy chọn): `{ armLeaseId? }` | `200/202` hoặc `409` (bận/offline/unlocalized/từ chối). |
| `POST /api/jobs/{id}/cancel?force=false` | Hủy hoặc buộc hủy job | Query: `force?: bool` | `204` (`Pending` hoặc `force=true`) / `202` (`Running` chờ robot xác nhận). |
| `GET /api/jobs/{id}/progress` | Lấy tiến độ chi tiết từng bước từ DB | *(Path `id`)* | `{ id, name, workflowCode, status, robotId, robotName, mapId, currentStepSequence, error, createdAtUtc, startedAtUtc, completedAtUtc, steps: [{ id, sequence, name, stepType, status, input, latestOutput, error, events[] }] }`. |
| `POST /api/jobs/{id}/execution/events/state`<br>*(RobotOrLibrarian)* | Robot báo trạng thái từng bước | Body `JobExecutionStateRequest`: `{ status: RUNNING\|STEP_COMPLETED\|STEP_FAILED\|..., stepId?, stepName?, stepType?, result?, error?, stepRunId? }` | `202 Accepted` (cập nhật `JOB_STEP` + `JOB_EVENT` + SignalR). |
| `POST /api/jobs/{id}/execution/completed`<br>*(RobotOrLibrarian)* | Robot báo kết thúc toàn workflow | Body `JobExecutionCompletionRequest`: `{ status: SUCCEEDED\|COMPLETED\|FAILED\|CANCELLED, message? }` | `202 Accepted` (chốt `JOB` + `FinalizeInventoryAsync` nếu kiểm kê + `QueueNextJob`). |

#### D. Từ điển SignalR & MQTT (`M4`)
- **SignalR (`BE → FE`):** `JobStatusChanged { jobId, status }` và `JobStepChanged { jobId, status, currentStep, currentStepType, error, updatedAt }` (gửi tới `Clients.All`).
- **MQTT (`BE → Robot` trên `backend/command`):** `preflight_workflow { require_hardware, require_robot_ui }`, `start_workflow { job_id, backend_base_url, steps[] }`, `cancel_workflow { job_id }`.

#### E. Dữ liệu Database (`M4`)
- **`JOB`:** `id`, `workflow_id`, `robot_id`, `map_id`, `name`, `status` (`Pending/Running/Completed/Failed/Cancelled`), `priority`, `scope_context`, `create_at`, `started_at`, `completed_at`.
- **`JOB_STEP`:** `id`, `job_id`, `workflow_step_id`, `sequence`, `step_type`, `configuration`, `status` (`Pending/Running/Completed/Failed/Skipped`).
- **`JOB_EVENT`:** `id`, `job_step_id`, `event_type` (`STEP_STARTED`, `STEP_COMPLETED`, `STEP_FAILED`, `PROCESS_DATA`, ...), `data`, `event_time_utc`.

#### F. Kết luận Kiểm toán `M4`
- **Khớp chuẩn:** Tab `Nhiệm vụ` (`/tasks`), `TaskList`, `TaskCreate`, `JobProgressModal`, `JobController` đã đồng bộ hoàn toàn.
- **Tồn đọng ghi nhận cho `M7`:** `[Libbot_Robot / mqtt_transport.py:170-172]` bỏ bọc RPC loopback cho `/execution/events/state` & `/execution/completed`, chuyển sang HTTP REST trực tiếp. `[Libbot_BE / JobController.cs]` bổ sung `ScheduleIdleReturn` vào `CompleteExecution`.

---

### Module M5: Trung tâm Vận hành, Lái tay, Camera WebRTC & Auto-Charge (`/operations`)

#### A. Luồng nghiệp vụ & Tương tác End-to-End
1. **Khởi tạo Màn hình Vận hành (`OperationsPage.tsx`):**
   - Chọn **Tầng** (`GET /api/floors`) → **Bản đồ `READY`** (`GET /api/floors/{id}/maps?status=READY`).
   - Tải đồng thời `GET /api/maps/{id}/operations-snapshot` (ảnh bản đồ `preview.png`, `endpoints`, `zones`, `shelfAnchors`, danh sách `robots` đang gán map kèm `session` từ RAM, `activeJobs`) và `GET /api/jobs?mapId=...`.
   - Subscribe SignalR `map:{mapId}` & `robot:{robotId}` để vẽ mọi robot trực tuyến lên `OperationsMapCanvas.tsx` theo thời gian thực.
2. **Định vị lại thủ công (`initial-pose`):** Khi robot báo `UNLOCALIZED`, người dùng bấm **Đặt vị trí robot**, chấm tọa độ + xoay hướng mũi tên trên bản đồ → `POST /api/robots/{id}/initial-pose { x, y, yaw }` → `MQTT set_initial_pose`.
3. **Lái thủ công (`WASD` / Joystick):** FE gọi `SignalR RobotHub.SendManualVelocity(robotId, linearX, linearY, angularZ)` → BE kẹp giới hạn theo `EffectiveParams` trên RAM và đẩy `MQTT manual_velocity`. Nhả phím gửi `POST /api/robots/{id}/manual-stop`.
4. **Camera Live WebRTC (`RealtimeCamera.tsx`):** Bấm **Xem Camera** → FE gọi `POST /api/robots/{id}/stream-token` lấy `{ streamToken, whepUrl }` → trình duyệt bắt tay WebRTC WHEP trực tiếp với MediaMTX; MediaMTX gọi `POST /api/internal/mediamtx/auth` kiểm tra quyền `read` (token) & `publish` (`robot_id` + `mqtt_secret` từ RTSP H.264 của robot).
5. **Giao Nhiệm vụ tức thì & Theo dõi:** Chọn robot → chọn 1 trong 5 luồng hệ thống hoặc Custom `GENERAL` → bấm **Bắt đầu nhiệm vụ** (`POST /api/jobs` + `POST /api/jobs/{id}/start`) → theo dõi ở `Tab Việc` và `JobProgressModal`.
6. **Auto-Charge & Idle Return:**
   - Pin <= `battery_low_pct` (`LowBatteryChargingCoordinator` có Hysteresis `+5%`, check `has_auto_dock`, `LOCALIZED`, `is_charging == false`): tự tạo và đẩy job `ROBOT_RETURN_AND_CHARGING`.
   - Xong job rảnh `idle_return_park_sec`: `IdleReturnCoordinator` tự điều robot về `PARK` trống (bị hủy nếu có job mới).

#### B. Đánh giá Giao thức Giao tiếp
| Chiều giao tiếp | Giao thức | Đánh giá hợp lý & Lý do |
|---|---|---|
| `FE ← BE` (Telemetry 5 Hz, `RobotSessionUpdated`, `JobStatusChanged`) | **SignalR (WS)** | **Hợp lý:** Không còn spam REST 5 Hz; chỉ debounce `loadMapSnapshot()` khi có `JobStatusChanged` / `RobotSessionUpdated`. |
| `FE → BE → Robot` (Lái tay liên tục) | **SignalR → MQTT** | **Hợp lý:** Tần suất cao, không qua SQL Server. |
| `Robot → MediaMTX → FE` (Video Live H.264) | **RTSP → WebRTC (WHEP)** | **Hợp lý:** Tách hoàn toàn video khỏi MQTT & BE, độ trễ < 300ms. |

#### C. Từ điển API REST chi tiết (`M5`)
| Endpoint & Auth | Ý nghĩa | Request | Response |
|---|---|---|---|
| `GET /api/maps/{id}/operations-snapshot`<br>*(LibraryManagement)* | Lấy toàn bộ snapshot tĩnh + RAM của bản đồ | *(Path `id`)* | `{ map, endpoints[], zones[], shelfAnchors[], robots: [{ id, name, serialNumber, provisioningState, connectionState, localizationState, desiredActiveMapId, reportedActiveMapId, session: { pose, twist, battery, navigationState, navigationReady, mappingActive, navigationActive, activeGoalId, plannedPath, error } }], activeJobs[] }`. |
| `POST /api/robots/{id}/initial-pose` | Chấm tay vị trí robot khi `UNLOCALIZED` | Body: `{ x, y, yaw }` | `202`: `{ robotId, x, y, yaw }`. |
| `POST /api/robots/{id}/manual-stop` | Dừng lái thủ công | Query: `resumeNavigation?: bool` | `200`: `{ robotId, resumeNavigation }`. |
| `POST /api/robots/{id}/stream-token` | Cấp token xem WebRTC ngắn hạn cho FE | *(Path `id`)* | `200`: `{ robotId, streamToken, expiresAtUtc, whepUrl }`. |
| `POST /api/internal/mediamtx/auth`<br>*(InternalToken)* | MediaMTX xác thực publish (Robot) / read (FE) | Body: `{ user, password, ip, action, path, protocol, id, query }` | `200 OK` hoặc `401 Unauthorized`. |

#### D & E. SignalR & MQTT (`M5`)
- **SignalR:** `RobotTelemetryUpdated` (`BE → FE`), `RobotSessionUpdated` (`BE → FE`), `JobStatusChanged` (`BE → FE`), `SendManualVelocity` (`FE → BE`).
- **MQTT (`backend/command`):** `set_initial_pose { x, y, yaw }`, `manual_velocity { linear_x, linear_y, angular_z }`, `manual_stop { resume_navigation }`.

#### F & G. Kết luận Kiểm toán `M5`
- **Khớp chuẩn:** `OperationsPage`, `OperationsMapCanvas`, `RealtimeCamera` WebRTC và `RobotHub` đều hoạt động chuẩn, không còn spam REST.
- **Tồn đọng ghi nhận cho `M7`:**
  1. `[Libbot_BE / JobController.cs]`: Thiếu `idleReturn?.ScheduleIdleReturn` trong `CompleteExecution`.
  2. `[Libbot_BE / LowBatteryChargingCoordinator.cs]`: Chưa có **Charger Queue** (chuyển xe thứ 2 ra `PARK` trống khi mọi `CHARGER` bận).
  3. `[Libbot_BE / RobotCameraStreamService.cs]` & `[Libbot_FE / runtimeApi.ts:67]`: Code MJPEG cũ chưa dọn.

---

### Module M6: Nhiệm vụ & Báo cáo (`/reports`)

#### A. Kiến trúc & Luồng dữ liệu End-to-End (Kiểm kê AI & Tuần tra R2)
1. **Luồng Kiểm kê sách (`INVENTORY`)**:
   - **Chọn kệ & Thực thi Action**: Robot chạy `steps/inventory_actions.py` gọi `POST /api/workflow-data/inventory/actions` với `idempotencyKey` (đảm bảo không lặp thao tác khi retry).
   - **Quét kệ & Thị giác máy tính (`InventoryVision` sidecar)**: `steps/scan.py` gửi khung hình camera tới `POST /api/workflow-data/inventory/inspect-frame` (`{ image_base64, with_overlay }`). Backend chuyển tiếp sang HTTP Client `InventoryVision` (`POST inspect`) để nhận diện QR/barcode, sách nghiêng (`tilted`) hoặc kết quả AI.
   - **Ghi nhận sách quét được**: `steps/process_data.py` gọi `POST /api/workflow-data/inventory/scan` (`{ jobId, code, shelfCode, levelNumber }`). BE đối chiếu `expectedShelfLevelId` trong DB để xác định sách đúng vị trí (`AVAILABLE`), sai kệ (`MISPLACED`) hay thiếu (`MISSING`).
   - **Hoàn tất & Duyệt báo cáo**: Sau khi job kết thúc, `WorkflowReportsController` phục vụ danh sách/chi tiết tại `/api/reports/inventory`. Thủ thư có thể xem chi tiết hoặc gọi `POST /api/workflow-data/inventory/reports/{jobId}/accept` hoặc `reject` kèm `note`.
2. **Luồng Tuần tra & Lưu trữ ảnh Cloudflare R2 (`PATROL`)**:
   - **Xin Pre-signed Upload URL (tùy chọn)**: Robot hoặc client gọi `POST /api/workflow-data/patrol/evidence/upload-url` (`{ jobId, evidenceId, contentType: "image/jpeg", observedAtUtc }`) để nhận `uploadUrl` (hết hạn sau 1–15 phút, mặc định 5 phút) và `objectKey` (`PatrolEvidenceStorage`).
   - **Upload ảnh & Ghi Metadata**: `hardware/patrol_evidence.py` gửi `POST /api/workflow-data/patrol/evidence` (có `PatrolEvidenceLock`, `[RequestSizeLimit(12 MB)]`, kiểm tra JPEG ≤ 6 MB). BE lưu sự kiện `PATROL_OBSERVATION` hoặc `PATROL_ENDPOINT_CAPTURE` vào `JobEventData`, cập nhật ảnh báo cáo tuần tra và phát thông báo realtime tới thủ thư nếu `notifyLibrarian = true`.
   - **Xem & Tải ảnh trên FE**: `reportApi.ts` gọi `GET /api/reports/patrol` và `GET /api/reports/patrol/{reportId}`. Khi xem ảnh bằng chứng, FE gọi `GET /api/workflow-data/patrol/evidence/{evidenceId}/download-url?jobId={jobId}` để lấy pre-signed `downloadUrl` trực tiếp từ R2 (hoặc dùng endpoint redirect `GET /api/workflow-data/patrol/evidence/{evidenceId}/image?jobId={jobId}`).

#### B. Đánh giá Giao thức (Hợp lý hay chưa? Vì sao?)
| Kênh | Mục đích | Đánh giá & Lý do |
| :--- | :--- | :--- |
| **HTTP REST (`AuthPolicies.RobotOrLibrarian`)** | Gửi action kiểm kê, inspect frame, ghi nhận scan, metadata tuần tra, truy vấn báo cáo phân trang | **Hợp lý**. Payload ảnh/kết quả kiểm kê có kích thước lớn (tới 6–12 MB) và cần transaction DB + idempotency key; không thể đẩy qua MQTT broker. |
| **Pre-signed URL (Cloudflare R2)** | Upload/Download ảnh tuần tra JPEG trực tiếp giữa Robot/FE và Object Storage | **Rất hợp lý**. Giảm tải băng thông qua BE API server; `download-url` giới hạn 1–15 phút giúp bảo mật truy cập ảnh. |
| **SignalR (`IPatrolNotificationPublisher`)** | Đẩy cảnh báo bất thường khi tuần tra (`PATROL_OBSERVATION`) | **Hợp lý**. Thủ thư nhận cảnh báo ngay lập tức mà không cần polling báo cáo. |

#### C. Danh sách REST API chi tiết (`WorkflowReportsController`, `WorkflowDataController`, `InventoryWorkflowController`)
| Endpoint | Auth | Ý nghĩa & Mục đích | Request / Query Fields | Response Fields chính |
| :--- | :--- | :--- | :--- | :--- |
| `GET /api/reports/inventory` | `RobotOrLibrarian` | Danh sách báo cáo kiểm kê (phân trang, `[WrapBaseResponse]`) | Query: `page=1`, `pageSize=25` (max 100), `robotId?`, `mapId?`, `floorId?`, `fromUtc?`, `toUtc?` | `ReportPage<InventoryReportListItem>`: `items[]` (`reportId`, `jobId`, `jobName`, `scopeType`, `totalShelves`, `totalBooksScanned`, `totalAvailable`, `totalMisplaced`, `totalMissing`, `totalTilted`, `status`, `scopeContext`, `createdAtUtc`), `total`, `page`, `pageSize` |
| `GET /api/reports/inventory/{reportId}` | `RobotOrLibrarian` | Chi tiết báo cáo kiểm kê theo `reportId` | Route: `reportId` (Guid) | `InventoryReportDetailResponse`: các trường tóm tắt + `data` (JsonElement) + `details[]` (`id`, `bookItemId`, `qrCode`, `expectedShelfLevelId`, `expectedShelf`, `expectedLevelNumber`, `detectedShelfLevelId`, `detectedShelf`, `detectedLevelNumber`, `status`, `result`) |
| `GET /api/reports/patrol` | `RobotOrLibrarian` | Danh sách báo cáo tuần tra (phân trang) | Query: `page=1`, `pageSize=25` (max 100), `robotId?`, `mapId?`, `floorId?`, `fromUtc?`, `toUtc?` | `ReportPage<PatrolReportListItem>`: `items[]` (`reportId`, `jobId`, `jobName`, `status`, `createdAtUtc`), `total`, `page`, `pageSize` |
| `GET /api/reports/patrol/{reportId}` | `RobotOrLibrarian` | Chi tiết báo cáo tuần tra | Route: `reportId` (Guid) | `PatrolReportDetailResponse`: `reportId`, `jobId`, `jobName`, `status`, `createdAtUtc`, `data` (JsonElement chứa danh sách observation & evidence) |
| `POST /api/workflow-data/inventory/actions` | `RobotOrLibrarian` | Thực thi bước logic kiểm kê (chọn kệ, verify, finalize) | `jobId`, `action`, `payload` (JsonObject), `idempotencyKey` | Kết quả action từ `IInventoryWorkflowService.ExecuteAsync` |
| `POST /api/workflow-data/inventory/inspect-frame` | `RobotOrLibrarian` | Proxy ảnh tới `InventoryVision` sidecar để nhận diện sách/QR | `imageBase64`, `withOverlay` | JSON trả về trực tiếp từ sidecar `/inspect` |
| `POST /api/workflow-data/inventory/scan` | `RobotOrLibrarian` | Ghi nhận 1 mã sách quét được tại kệ/tầng | `jobId`, `code`, `shelfCode`, `levelNumber?` (`1` hoặc `2`) | Trạng thái khớp/lệch kệ (`known`, `misplaced`, `expectedShelfCode`) |
| `GET /api/workflow-data/inventory/reports/{jobId}` | `RobotOrLibrarian` | Lấy báo cáo kiểm kê theo `jobId` (để duyệt) | Route: `jobId` | Chi tiết báo cáo kiểm kê gắn với `jobId` |
| `POST /api/workflow-data/inventory/reports/{jobId}/accept` & `/reject` | `RobotOrLibrarian` | Thủ thư duyệt hoặc từ chối kết quả kiểm kê | Body: `{ note? }` | Kết quả cập nhật trạng thái duyệt báo cáo |
| `POST /api/workflow-data/patrol/evidence/upload-url` | `RobotOrLibrarian` | Xin pre-signed URL upload ảnh tuần tra lên R2 | `jobId`, `evidenceId`, `contentType` (`image/jpeg`), `observedAtUtc?` | `evidenceId`, `objectKey`, `uploadUrl`, `contentType`, `expiresAtUtc` |
| `POST /api/workflow-data/patrol/evidence` | `RobotOrLibrarian` | Lưu metadata ảnh tuần tra (hoặc upload trực tiếp base64 ≤ 6 MB) | `jobId`, `evidenceId`, `evidenceType`, `observedAtUtc`, `category?`, `severity?`, `message?`, `pathId?`, `endpointId?`, `endpointName?`, `objectLabel?`, `confidence?`, `sensorSources?`, `robotPose?`, `objectKey?`, `imageBase64?`, `uploadStatus?`, `notifyLibrarian` | `evidenceId`, `objectKey`, `uploadStatus`, `message?` |
| `GET /api/workflow-data/patrol/evidence/{evidenceId}/download-url` | `RobotOrLibrarian` | Lấy pre-signed URL tải/xem ảnh tuần tra từ R2 | Route: `evidenceId`, Query: `jobId` | `evidenceId`, `downloadUrl`, `expiresAtUtc` |

#### D & E. SignalR & MQTT liên quan M6
- **SignalR**: `IPatrolNotificationPublisher.PublishPatrolObservationAsync(...)` phát thông báo khi có bất thường tuần tra (`category`, `severity`, `message`, `pathId`, `endpointId`, `observedAtUtc`).
- **MQTT**: Không truyền payload ảnh/báo cáo qua MQTT. Toàn bộ gọi trực tiếp qua HTTP REST.

#### F. Lưu trữ & Validation
- **DB**: `InventoryReports`, `InventoryReportDetails`, `PatrolReports`, `JobEventData` (lưu `PATROL_OBSERVATION` / `PATROL_ENDPOINT_CAPTURE` kèm `object_key`, `robot_pose`, `confidence`).
- **Cloudflare R2 (`IPatrolEvidenceStorage`)**: Lưu file JPEG ảnh tuần tra theo key ngày (`EvidenceObjectKey.ForDate`).
- **Locking & Idempotency**: Dùng `SemaphoreSlim` (`PatrolEvidenceLock`, `InventoryEvidenceLock`, `InventoryVisualCheckLock`) và `idempotencyKey` để tránh ghi trùng khi robot retry.

#### G. Vấn đề tồn đọng / Dọn rác tại M6
- **Không còn polling báo cáo**: `reportApi.ts` chỉ gọi REST theo thao tác người dùng và tải ảnh qua R2 pre-signed URL.
- **Lưu ý sidecar `InventoryVision`**: Nếu sidecar chưa chạy, `POST /api/workflow-data/inventory/inspect-frame` trả về `503 Service Unavailable`.

---

### Module M7: Tổng kết Dọn rác, Bảo mật & Đề xuất Chỉnh sửa Cuối (`P5`)

Tổng hợp toàn bộ phát hiện qua quá trình kiểm toán sâu **3 Repository (`Libbot_BE`, `Libbot_FE`, `Libbot_Robot`)** từ `M1 → M6`:

#### 1. Các lỗ hổng & Điểm cần sửa ngay trước Production (High Priority)
| STT | Vị trí `[Repo / File:Line]` | Mô tả vấn đề | Đề xuất xử lý chuẩn |
| :-: | :--- | :--- | :--- |
| 1 | `Libbot_BE / Program.cs:257` | `MapHub<RobotHub>("/robotHub").AllowAnonymous()` cho phép client chưa đăng nhập gọi `SubscribeMap` / `SubscribeRobot` và nhận telemetry. | Bỏ `.AllowAnonymous()`, bật `[Authorize]` trên `RobotHub` và truyền JWT qua `accessTokenFactory` ở SignalR client FE (`?access_token=...` cho WebSocket). |
| 2 | `Libbot_BE / InternalMqttController.cs:71-78` & `InternalMediaMtxController.cs` | Webhook EMQX và MediaMTX yêu cầu cấu hình `Emqx:InternalToken` & `MediaMtx:InternalToken`; nếu để trống trong Production có nguy cơ bị gọi trái phép từ mạng ngoài. | Bắt buộc thiết lập secret mạnh trong `.env` Production và chỉ mở internal endpoint trong mạng Docker/VPC nội bộ (không expose qua reverse proxy public). |
| 3 | `Libbot_BE / JobController.cs` (`CompleteExecution`) | `idleReturn?.ScheduleIdleReturn(...)` được gọi ở `UpdateExecutionState` (`:1033`) khi job kết thúc, nhưng **thiếu** ở endpoint `CompleteExecution` (`POST /api/jobs/{id}/execution/completed`). | Bổ sung gọi `idleReturn?.ScheduleIdleReturn(...)` vào `CompleteExecution` để đồng nhất hành vi tự động về điểm đỗ khi robot hoàn tất nhiệm vụ. |
| 4 | `Libbot_BE / LowBatteryChargingCoordinator.cs` | Khi tất cả điểm `CHARGER` đều bận, robot pin yếu thứ 2 chưa có cơ chế `ChargerQueue` để tạm điều hướng về điểm `PARK` trống chờ tới lượt sạc. | Bổ sung hàng đợi sạc (`ChargerQueue`) hoặc trạng thái chờ sạc tại `PARK` gần nhất. |
| 5 | `Libbot_Robot / steps/process_data.py:330`, `steps/scan.py:801`, `mqtt_transport.py:121,170-172` | Vẫn còn đường fallback gọi `mqtt_transport.request_http(...)` (MQTT RPC loopback) song song với REST trực tiếp. | Dọn bỏ cơ chế `request_http` qua MQTT, dùng thống nhất HTTP REST với JWT `role=Robot` để giảm độ trễ và đơn giản hóa debug. |

#### 2. Danh sách File / Route / Code cũ (Legacy) đề xuất dọn dẹp
| Repo | File / Thành phần cũ | Lý do đề xuất xóa |
| :--- | :--- | :--- |
| **Libbot_FE** | `LibBotMonitorPage.tsx` & route `/libbot` (`router/index.tsx:144`) | Đã được thay thế hoàn toàn bởi `OperationsPage.tsx` (`/operations`). |
| **Libbot_FE** | Các hàm legacy `/robot-runtimes/real/...` và `camera/stream` trong `runtimeApi.ts` | Đã chuyển sang `/api/robots/...`, `RobotHub` SignalR và WebRTC MediaMTX. |
| **Libbot_BE** | `[HttpGet("/api/robot-runtimes/real/maps")]` (`MapController.cs:32`) & `RobotCameraStreamService.cs` | Route giả lập/cũ thời kỳ đầu và luồng MJPEG cũ (đã thay bằng MediaMTX WebRTC). |
| **Libbot_Robot** | Cache cũ `__pycache__/roboflow_patrol.cpython-314.pyc` | Tồn dư bytecode từ module cũ không còn trong source. |

#### 3. Checklist Bảo mật Production
- [ ] Cấu hình TLS/HTTPS cho API + WSS cho SignalR (`/robotHub`) + MQTTS (port `8883`) cho EMQX broker.
- [ ] Đặt `Emqx:InternalToken` và `MediaMtx:InternalToken` khác mặc định, không commit vào Git.
- [ ] Đảm bảo `PatrolEvidenceStorage` (Cloudflare R2) dùng bucket private, chỉ truy cập ảnh qua pre-signed URL ngắn hạn (`1–15` phút).
- [ ] Tách `AuthPolicies.RobotOrLibrarian` rõ ràng ở các endpoint nhạy cảm: chặn tài khoản `Robot` gọi các API quản trị (`POST /api/robots`, `DELETE /api/workflows`, `POST /api/maps`).
