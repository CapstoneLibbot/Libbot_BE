# Kế hoạch Quét, Đối soát API & Realtime Signal trên `Libbot_FE` (Theo Lộ trình P1 → P5)

> [!IMPORTANT]
> **Tài liệu này là kế hoạch thực thi & sổ tay báo cáo đối soát (Audit Log)** cho toàn bộ giao tiếp giữa **`Libbot_FE`** với **`Libbot_BE`**, **SignalR Hub**, và **MediaMTX (WebRTC)** trong quá trình refactor theo:
> - [libbot_architecture_review.md](file:///Users/mac/Projects/captones/Libbot_BE/docs/libbot_architecture_review.md) (Single Source of Truth)
> - [libbot_robot_e2e_flow.pdf](file:///Users/mac/Projects/captones/Libbot_BE/docs/libbot_robot_e2e_flow.pdf) (Luồng E2E 8 bước)
> - [cleanup_and_verification_plan.md](file:///Users/mac/Projects/captones/Libbot_BE/docs/cleanup_and_verification_plan.md)
>
> **Nguyên tắc làm việc:** Quét từng kết nối nhỏ nhất (REST HTTP, SignalR `invoke`/`on`, WebRTC WHEP, polling/timer). **Cứ mỗi Phase (`P1 → P5`), tiến hành đối soát thực tế code `Libbot_FE` ↔ `Libbot_BE` và cập nhật báo cáo trực tiếp vào Mục 4 của tài liệu này.**

---

## 1. Phạm vi các Module FE cần quét

Bám sát cấu trúc Sidebar và Router hiện tại của `Libbot_FE`:

| Mã Module | Tên trên UI / Vai trò | Route chính | Thư mục / File trọng tâm cần quét |
|---|---|---|---|
| **M0** | **Shared Transport, Auth & Global Listeners** | *(Toàn app)* | `src/services/http/client.ts`, `authTokens.ts`, `unwrapBaseResponse.ts`, `error.ts`, `src/features/maps/services/signalRClient.ts`, `src/features/maps/components/RealtimeCamera.tsx`, `src/components/layout/OperationBanner.tsx`, `src/components/notifications/LibrarianPatrolAlert.tsx` |
| **M1** | **Trung tâm vận hành** | `/operations` *(và kiểm tra tàn dư `/dispatch`)* | `src/features/operations/OperationsPage.tsx`, `operationsApi.ts`, `api.ts`, `types.ts`, `utils.ts`, `components/OperationsMapCanvas.tsx`, `components/JobProgressModal.tsx`, `components/DispatchBookPicker.tsx`, `src/features/maps/components/OperationsMap2D.tsx`, `src/features/maps/components/MapVectorOverlay.tsx` |
| **M2** | **Nhiệm vụ & Báo cáo** | `/reports`, `/reports/:reportType/:reportId`, `/inventory`, `/inventory-results` | `src/pages/reports/ReportsPage.tsx`, `ReportDetailPage.tsx`, `src/pages/inventory/InventoryPage.tsx`, `InventoryResultsPage.tsx`, `src/lib/reportApi.ts`, `src/lib/inventoryApi.ts`, `src/features/inventory/api/inventoryApi.ts`, `endpoints.ts`, `types/inventory.ts` |
| **M3** | **Quản lý Robot** | `/robots` | `src/pages/robots/RobotManagementPage.tsx`, `src/features/robots/api/robotAdminApi.ts`, `types/robotAdmin.ts`, `components/CreateRobotModal.tsx`, `OnboardingWizardModal.tsx`, `RobotDetailDrawer.tsx`, `RobotMobilePairingCard.tsx`, `RobotModelsTab.tsx` |
| **M4** | **Quản lý Bản đồ** | `/maps`, `/maps/create`, `/maps/:id`, `/maps/robot/:id` | `src/pages/maps/ListMap.tsx`, `CreateMap.tsx`, `RobotMapDetail.tsx`, `MapDetail.tsx`, `src/features/maps/api/mapAdminApi.ts`, `runtimeApi.ts`, `types/runtime.ts`, `components/LiveOccupancyMap.tsx`, `utils/occupancyGrid.ts`, `utils/coordinates.ts` |
| **M5** | **Quy trình** | `/workflows`, `/workflows/create`, `/workflows/:id` | `src/pages/workflows/WorkflowList.tsx`, `WorkflowDetail.tsx`, `WorkflowCreate.tsx`, `src/lib/workflowApi.ts`, `src/features/workflows/WorkflowStateGraph.tsx`, `WorkflowStepInspector.tsx`, `MapPointPickerModal.tsx`, `EndpointCombobox.tsx`, `src/types/workflow.ts` |
| **M6** | **Nhiệm vụ** | `/tasks`, `/tasks/create` | `src/pages/tasks/TaskList.tsx`, `TaskCreate.tsx`, `src/components/tasks/LiveJobList.tsx`, `LiveJobDetail.tsx`, `src/lib/jobApi.ts`, `src/types/job.ts` |
| *(Tham chiếu)* | **Dữ liệu nền liên quan** | `/floors`, `/shelves`, `/aisles`, `/book` | `src/features/floors/api/floorApi.ts`, `src/features/shelves/api/shelfApi.ts`, `src/lib/shelfApi.ts` *(chỉ quét phần liên kết `FLOOR → MAP`, `SHELF → SHELF_ANCHOR`, `book-guidance`)* |

---

## 2. Phương pháp Quét Chi tiết (Deep-Scan Methodology)

Với **mỗi module (`M0 → M6`)**, quá trình quét phải đi qua đúng 4 bước và bóc tách đến cấp **từng field JSON**:

### Bước 1: Lập danh sách mọi điểm kết nối (Connection Inventory)
Tìm toàn bộ lời gọi mạng và realtime trong module:
- **HTTP/REST:** `requestJson`, `httpClient`, `fetch`, `axios`, download blob/file, upload multipart.
- **SignalR (FE → BE):** mọi lệnh `signalRClient.invoke(...)` / `subscribe*` / `unsubscribe*` / `sendManualVelocity`.
- **SignalR (BE → FE):** mọi `signalRClient.subscribe('<EventName>', ...)` và nơi cập nhật state tương ứng.
- **WebRTC / Media:** mọi `RTCPeerConnection`, `WHEP` SDP offer/answer, xin `stream-token`, hoặc tàn dư MJPEG.
- **Timers / Polling:** mọi `setInterval`, `setTimeout`, `refetchInterval` (để phát hiện polling thừa khi đã có SignalR).

### Bước 2: Bóc tách Payload Gửi & Nhận từng kết nối
Ghi đầy đủ 6 thông tin cho mỗi kết nối:
1. **Định danh & Vị trí code:** `File:Line` trong `Libbot_FE` ↔ `Controller/Hub` tương ứng trong `Libbot_BE`.
2. **Giao thức & Endpoint/Event:** `GET / POST / PUT / DELETE /api/...` hoặc `SignalR Hub /robotHub` (`Invoke` / `On`) hoặc `WHEP POST`.
3. **Auth & Guard:** Token/Header (`Authorization: Bearer ...`), Role (`Admin` / `Librarian`), điều kiện UI/BE trước khi gọi (vd `ACTIVE + ONLINE + LOCALIZED`).
4. **Dữ liệu Gửi (Request / Invoke Args):** Query params, Route params, Body JSON từng trường (`field: type`, bắt buộc/nullable).
5. **Dữ liệu Nhận (Response / Event Payload):** Cấu trúc JSON trả về (có bọc `BaseResponse<T>` hay raw), từng trường dữ liệu nhận và cách FE map/hiển thị.
6. **Xử lý lỗi & Edge-case:** HTTP `400/401/403/404/409`, mất kết nối SignalR (`onreconnected`), timeout, unmount cleanup (`unsubscribe`).

### Bước 3: Đối soát với Kiến trúc mục tiêu & Gắn nhãn trạng thái
Mỗi API / Signal được gắn 1 trong 4 nhãn:
- **`[PASS]`**: Đúng endpoint, đúng payload gửi/nhận, đúng quyền và luồng theo `libbot_architecture_review.md`.
- **`[MISMATCH]`**: Đang gọi nhưng lệch tên trường, lệch kiểu dữ liệu, thiếu tham số mới (vd thiếu `mapId`, `zones_checksum`), hoặc sai điều kiện guard.
- **`[LEGACY_LEFT]`**: Tàn dư kiến trúc cũ chưa dọn (vd `'real'`, `arm/disarm`, `leaseId`, `SubscribeRuntime`, `MJPEG`, `tilt_degrees`, `/dispatch`, polling thừa).
- **`[MISSING]`**: Kiến trúc/E2E flow yêu cầu nhưng FE chưa gọi hoặc chưa xử lý event/field đó.

### Bước 4: Đề xuất sửa & Chốt Cổng đối soát (Verification Gate)
- Mọi `[MISMATCH]`, `[LEGACY_LEFT]`, `[MISSING]` đều phải ghi rõ **File:Dòng** ở cả `Libbot_FE` và `Libbot_BE`, kèm hướng sửa cụ thể.
- Sau khi sửa xong, chạy `npm run build` (`tsc && vite build`), chạy test liên quan, và cập nhật lại bảng đối soát thành `[PASS]`.

---

## 3. Checklist Chi tiết các Kết nối cần soi ở Từng Module

### M0 — Shared Transport, Auth & Global Listeners
- **HTTP Client (`src/services/http/client.ts`, `unwrapBaseResponse.ts`, `authTokens.ts`):**
  - Base URL, cơ chế gắn `Bearer` token, refresh token khi `401`, unwrap `BaseResponse<T>` (`success`, `data`, `message`, `errors`), xử lý blob/binary (tải `device.json`, ảnh preview map).
- **SignalR Client (`src/features/maps/services/signalRClient.ts`):**
  - URL kết nối (`/robotHub` / `VITE_SIGNALR_URL`), `accessTokenFactory` (`getSignalRAccessToken`).
  - Các hàm `invoke`: `SubscribeRobot(robotId)`, `UnsubscribeRobot(robotId)`, `SubscribeMap(mapId)`, `UnsubscribeMap(mapId)`, `SendManualVelocity(robotId, linearX, linearY, angularZ)`, `SubscribeLibrarian()`, `UnsubscribeLibrarian()`, và **kiểm tra tàn dư `SubscribeRuntime` / `UnsubscribeRuntime`**.
  - Các event lắng nghe (`on`): `RobotTelemetryUpdated`, `RobotSessionUpdated`, `RobotMapUpdated`, `JobStatusChanged`, `JobStepChanged`, `AutoChargeStarted`, `LibrarianNotification`, `MobileDeviceStatusChanged`.
  - Cơ chế `onreconnected()` re-subscribe lại đầy đủ các group đang giữ.
- **Camera WebRTC (`src/features/maps/components/RealtimeCamera.tsx`):**
  - Gọi `POST /api/robots/{id}/stream-token` → nhận `{ robotId, streamToken, expiresAtUtc, whepUrl }`.
  - Gửi SDP Offer `POST whepUrl` (`Content-Type: application/sdp`, `Authorization: Bearer <streamToken>`) → nhận SDP Answer, gán `videoRef.current.srcObject`.
  - Đóng `RTCPeerConnection` sạch khi unmount / đổi robot; kiểm tra không còn fallback MJPEG.
- **Global Banner & Alert (`OperationBanner.tsx`, `LibrarianPatrolAlert.tsx`):**
  - Subscribe `SubscribeLibrarian`, lắng nghe `RobotTelemetryUpdated`, `RobotSessionUpdated`, `LibrarianNotification` — kiểm tra payload `robotId`, `robotName`, `connectionState`, `localizationState`, `battery`, cảnh báo tuần tra/pin yếu.

### M1 — Trung tâm vận hành (`/operations`)
- **REST APIs (`operationsApi.ts`, `api.ts`):**
  - Lấy danh sách Tầng (`GET /api/floors`), Map `READY` của tầng (`GET /api/floors/{floorId}/maps`), Snapshot vận hành (`GET /api/maps/{mapId}/operations-snapshot`), ảnh preview map (`GET /api/maps/{mapId}/preview` hoặc URL từ snapshot).
  - Giao Job 5 luồng + Custom workflow (`POST /api/jobs` hoặc endpoint dispatch tương ứng: Dẫn đến sách, Dẫn đến khu vực, Kiểm kê, Tuần tra, Về điểm sạc) — soi kỹ `robotId`, `mapId`, `workflowId`, `scopeContext`.
  - Điều khiển tức thời trên trang vận hành: `setInitialPose` (`POST /api/robots/{id}/initial-pose` hoặc MQTT command), `startNavigation` / `cancelNavigation`, `manualStop`, `cancelJob` (`POST /api/jobs/{id}/cancel`), `returnToCharger` / `returnToPark`.
  - Tra cứu sách/kệ khi giao Job dẫn đường hoặc kiểm kê (`DispatchBookPicker.tsx`).
- **SignalR Realtime (`OperationsPage.tsx`, `OperationsMapCanvas.tsx`, `JobProgressModal.tsx`):**
  - `subscribeMap(selectedMapId)` + `subscribeRobot(selectedRobotId)`.
  - Nhận `RobotTelemetryUpdated`: `robotId`, `pose (x,y,yaw)`, `twist`, `battery`, `isCharging`, `localizationState`, `navigationState`, `activeGoalId`, `plannedPath`, `mappingActive`, `navigationActive`, `reportedActiveMapId`, `waitingChargerAtParkEndpointId`, `error`.
  - Nhận `RobotSessionUpdated`, `JobStatusChanged`, `JobStepChanged`, `AutoChargeStarted`.
  - Gửi `SendManualVelocity(selectedRobotId, lx, 0, az)` ở tần suất ~10–15 Hz + gửi `(0, 0, 0)` khi nhả phím/blur để khớp Dead-man switch `0.3–0.5s`.
- **Kiểm tra rác:** Xác nhận không còn `/dispatch`, `DispatchWorkflowPage.tsx`, `RobotScene3D.tsx`, `occupancyGridToMapMetadata`, `setInterval` polling thừa.

### M2 — Nhiệm vụ & Báo cáo (`/reports`, `/inventory`, `/inventory-results`)
- **REST APIs (`reportApi.ts`, `inventoryApi.ts`, `features/inventory/api/inventoryApi.ts`):**
  - Danh sách & chi tiết Job/Report (`GET /api/reports/...`, `GET /api/reports/patrol/...`, `GET /api/reports/inventory/...`).
  - **Báo cáo Tuần tra (`PatrolReport`):** Kiểm tra `PatrolReportStatus`, `endpointId`, `endpointName`, ảnh evidence từ R2, ghi chú/duyệt báo cáo.
  - **Báo cáo Kiểm kê (`InventoryReport`):** Kiểm tra cấu trúc **Kệ → Tầng** (Đủ `X/Y`, Thiếu, Sai vị trí, Có sách nghiêng `is_tilted`), QR code đã giải mã, ảnh evidence, **xác nhận đã bỏ `tilt_degrees`**.
- **SignalR:** Cập nhật danh sách báo cáo khi có `JobStatusChanged` (`Completed`/`Failed`) hoặc `LibrarianNotification`.

### M3 — Quản lý Robot (`/robots`)
- **REST APIs (`robotAdminApi.ts`):**
  - **Model Robot (`ROBOT_MODEL`):** `GET /api/robot-models`, `POST /api/robot-models`, `PUT /api/robot-models/{id}`, `DELETE /api/robot-models/{id}` — soi đủ `code`, `capabilities` (`has_camera`, `has_speaker`, `has_auto_dock`), 9 trường `default_params`, `is_active`.
  - **Robot (`ROBOT`):** `GET /api/robots`, `GET /api/robots/{id}`, `POST /api/robots` (tạo mới → trả về `device.json` 1 lần), `PUT /api/robots/{id}` (sửa `name`, `model_id`, `param_overrides` → trigger BE gửi `sync_config`), `DELETE /api/robots/{id}` hoặc Decommission.
  - **Credential & Vòng đời:** `POST /api/robots/{id}/reissue-credentials` (trả `device.json` mới), `POST /api/robots/{id}/factory-reset` (P5), `PUT /api/robots/{id}/active-map` (gửi `{ mapId }` → nhận cảnh báo nếu thiếu `PARK` cho nhiều robot).
  - **Mobile Pairing (`MOBILE_DEVICE`):** Tạo mã ghép nối 6 chữ số (TTL 5 phút), liệt kê thiết bị đã pair, thu hồi thiết bị (`revoke`) — kiểm tra tách biệt hoàn toàn với `ROBOT_CREDENTIAL`.
- **SignalR (`RobotManagementPage.tsx`, `RobotMobilePairingCard.tsx`):**
  - `subscribeRobot(id)`, nhận `RobotTelemetryUpdated`, `RobotSessionUpdated`, `MobileDeviceStatusChanged`.

### M4 — Quản lý Bản đồ (`/maps`, `/maps/create`, `/maps/:id`)
- **REST APIs (`mapAdminApi.ts`, `runtimeApi.ts`):**
  - **CRUD Map theo Floor:** `GET /api/floors/{floorId}/maps`, `POST /api/floors/{floorId}/maps` (tạo `DRAFT`), `PUT /api/maps/{id}/archive`, `PUT /api/maps/{id}/restore`, `DELETE /api/maps/{id}` (chỉ khi `DRAFT`).
  - **SLAM Mapping (`CreateMap.tsx`):** `POST /api/robots/{id}/mapping/start` (`{ mapId }`), `POST /api/robots/{id}/mapping/finish` (`{ mapId }`).
  - **Endpoints (`WAYPOINT` | `CHARGER` | `PARK`):** `GET/POST/PUT/DELETE /api/maps/{mapId}/endpoints`, xử lý lỗi `409 Conflict` khi xóa/tắt endpoint đang gắn `SHELF_ANCHOR` hoặc `CHARGER`/`PARK` cuối cùng; nút *Lấy tọa độ hiện tại của Robot* & *Chạy thử tới điểm*.
  - **Zones (`KEEP_OUT` | `NO_STOP` | `SPEED_LIMIT`):** `GET/POST/PUT/DELETE /api/maps/{mapId}/zones`, kiểm tra `zones_checksum` / `max_speed`.
  - **Shelf Anchors (`SHELF_ANCHOR`):** `GET/POST/PUT/DELETE /api/maps/{mapId}/shelf-anchors` (ghim `shelf_id`, `start_endpoint_id`, `end_endpoint_id`).
  - **Kiểm tra `runtimeApi.ts`:** Rà xem còn endpoint cũ (`/api/robot-runtimes/...`, `arm/disarm`, `saveRobotMap`) đang được gọi ở đâu không.
- **SignalR (`CreateMap.tsx`, `RobotMapDetail.tsx`):**
  - `CreateMap.tsx`: `subscribeRobot(selectedRobotId)`, nhận `RobotMapUpdated` (OccupancyGrid live `width`, `height`, `resolution`, `origin`, `data`) + `RobotTelemetryUpdated` (`mappingActive`, `pose`), gửi `SendManualVelocity`.
  - `RobotMapDetail.tsx`: `subscribeMap(mapId)`, nhận `RobotTelemetryUpdated`.

### M5 — Quy trình (`/workflows`)
- **REST APIs (`workflowApi.ts`):**
  - `GET /api/workflows`, `GET /api/workflows/{id}`, `POST /api/workflows`, `PUT /api/workflows/{id}`, `DELETE /api/workflows/{id}`.
  - Kiểm tra cấu trúc `WORKFLOW_STEP` (`PROCESS_DATA`, `EVALUATE`, `MOVE`, `SCAN`, `CAPTURE_IMAGE`, `NOTIFY`, `END`), `ScopeContext`, và cách `MapPointPickerModal.tsx` / `EndpointCombobox.tsx` lấy `Endpoint` theo `mapId` (hoặc `SHELF_ANCHOR`).

### M6 — Nhiệm vụ (`/tasks`)
- **REST APIs (`jobApi.ts`):**
  - `GET /api/jobs` (phân trang, lọc theo `robotId`, `mapId`, `status`), `GET /api/jobs/{id}`, `POST /api/jobs`, `POST /api/jobs/{id}/cancel`, `GET /api/jobs/{id}/steps` hoặc execution events.
- **SignalR (`TaskList.tsx`, `LiveJobDetail.tsx`):**
  - Lắng nghe `JobStatusChanged`, `JobStepChanged` để cập nhật realtime trạng thái `Pending → Running → Completed / Failed / Cancelled`.

---

## 4. Lộ trình Đối soát & Báo cáo theo Từng Phase (`P1 → P5`)

> [!NOTE]
> Phần này sẽ được **cập nhật trực tiếp sau mỗi Phase**. Mỗi kết nối được đối soát sẽ ghi vào bảng báo cáo với đầy đủ: `Module | Loại | Endpoint / Event | Gửi (Request/Args) | Nhận (Response/Payload) | Trạng thái | Ghi chú`.

### 4.1 Phase 1 (P1): Xóa Sim/Gazebo & Bỏ `ExecutionMode`
- **Trạng thái Phase:** `[x] Đã hoàn thành code cơ bản` | **Trạng thái Đối soát API/Signal:** `[x] Đã quét xong (21/12/2026)`
- **Kết quả kiểm tra P1:**
  - `executionMode` / `useSimTime` / `'sim'`: **0 kết quả** trong `Libbot_FE/src/`.
  - `/dispatch` / `DispatchWorkflowPage` / `RobotScene3D`: **0 kết quả** trong `Libbot_FE/src/` (đã dọn sạch trước kế hoạch).
  - **Tàn dư `'real'` / `runtimeApi` vẫn còn sót ở ngoài phạm vi `/operations`:** cần dọn ở P2/P3b (chi tiết ở bảng P2 bên dưới).

---

### 4.2 Phase 2 (P2): Multi-Robot, `ROBOT_MODEL`, EMQX & Onboarding `Cách 1`
- **Trạng thái Phase:** `[x] Đã quét & đối soát xong (21/12/2026)`
- **Cổng đối soát (Done Gate) P2:**
  - [x] **100% API trong M3 (`robotAdminApi.ts`) khớp DTO** với `RobotModelsController.cs` & `RobotsController.cs` trên `Libbot_BE`.
  - [x] **M1 (`/operations` -> `OperationsPage.tsx` & `operationsApi.ts`) & `OperationBanner.tsx`** đã chuyển sang `robotId`, không còn `'real'`, `armRuntime`, `disarmRuntime`, `leaseId`.
  - [ ] **Còn tàn dư `[LEGACY_LEFT]` cần dọn dẹp:** `signalRClient.ts` (`SubscribeRuntime`/`UnsubscribeRuntime`), `runtimeApi.ts` (`armRuntime`, `disarmRuntime`, `robot-battery-configs`, `robot-runtimes/real/map`, `runtimeId = 'real'`), `features/operations/api.ts` (dead code `startJob` dùng `armLeaseId`), `LiveJobDetail.tsx` (`const runtimeId = 'real'`), `InventoryPage.tsx`/`InventoryResultsPage.tsx`/`lib/inventoryApi.ts`/`features/inventory/types/inventory.ts` (`InventoryRuntime = 'real'`), `ShelfCameraTest.tsx` (`'real'`), `JobProgressModal.tsx` (L112 `setInterval` 2000ms polling song song với SignalR).

- **Bảng Báo cáo Chi tiết P2 (M0 + M1-P2 + M3):**

| Module | Loại | Endpoint / SignalR Event | Dữ liệu Gửi (Request / Args) | Dữ liệu Nhận (Response / Payload) | Trạng thái | Ghi chú / Sai lệch |
|---|---|---|---|---|---|---|
| **M0** (`client.ts`) | HTTP Client | `axios` (`baseURL: '/api'` dev / `ENV.API_BASE_URL` prod) | Auto strip `/api/` prefix; gắn `Bearer` JWT qua `attachAuthInterceptors` | Auto unwrap `BaseResponse<T>` (`success`/`Success`, `data`/`Data`, `message`/`Message`); raw blob giữ nguyên | `[PASS]` | Chuẩn hóa tốt cả camelCase & PascalCase |
| **M0** (`signalRClient.ts`) | SignalR Hub | `HubConnection` (`/robotHub` / `VITE_SIGNALR_URL`) | `accessTokenFactory: () => getSignalRAccessToken()` (auto refresh nếu 401) | Kết nối persistent + `withAutomaticReconnect()` | `[PASS]` | Khớp `RobotHub.cs` (`[Authorize]`) |
| **M0** (`signalRClient.ts` L121-150) | SignalR Invoke | `SubscribeRobot`, `UnsubscribeRobot`, `SubscribeMap`, `UnsubscribeMap`, `SubscribeLibrarian`, `UnsubscribeLibrarian` | `robotId: string` (`Guid`), `mapId: string` (`Guid`), không args cho Librarian | Join/Leave group `robot:{robotId}`, `map:{mapId}`, `librarians` trên `RobotHub.cs` | `[PASS]` | Auto re-subscribe trong `onreconnected()` |
| **M0** (`signalRClient.ts` L77, 102, 162-177) | SignalR Invoke | `SubscribeRuntime`, `UnsubscribeRuntime` | — | — | `[PASS]` | Đã xóa khỏi `signalRClient.ts` (21/12/2026) |
| **M0** (`OperationBanner.tsx`) | REST + SignalR | `GET /api/robots?provisioningState=ACTIVE`; `SubscribeLibrarian`; `RobotTelemetryUpdated`, `RobotSessionUpdated` | Query `provisioningState=ACTIVE`; SignalR `robotId` | `RobotSummaryRecord[]`; telemetry `{ robotId, battery/batteryPct, localizationState }`; session debounce 800ms | `[PASS]` | Không còn hardcode `'real'` |
| **M0** (`LibrarianPatrolAlert.tsx`) | SignalR + REST | `LibrarianNotification`; `GET /api/workflow-data/patrol/evidence/{evidenceId}/download-url?jobId=...` | `evidenceId`, `jobId` | `{ type, message, jobId, evidenceId, endpointName, category }`; `{ downloadUrl }` | `[PASS]` | Đã sửa link trỏ tới `/reports/patrol/${alert.reportId}` (hoặc `/reports`) (21/12/2026) |
| **M3** (`robotAdminApi.ts` L37-50) | REST | `GET /api/robot-models`, `POST /api/robot-models`, `PUT /api/robot-models/{id}` | Query `includeInactive`; Body `RobotModelUpsertPayload`: `{ code, capabilities: {has_camera, has_speaker, has_auto_dock}, default_params: {9 fields}, is_active? }` | `RobotModelResponse` (`id, code, capabilities, default_params, is_active, created_at, updated_at`) | `[PASS]` | Khớp 100% `RobotModelsController.cs` & `RobotManagementModels.cs` |
| **M3** (`robotAdminApi.ts` L52-68) | REST | `GET /api/robots` | Query optional: `provisioningState`, `connectionState`, `localizationState`, `floorId`, `activeMapId`, `search` | `RobotSummaryRecord[]` (snake_case fields: `model_id`, `serial_number`, `provisioning_state`, `connection_state`, `localization_state`, `desired_active_map_id`, `reported_active_map_id`, `capabilities`, `effective_params`, `param_overrides`) | `[PASS]` | Khớp 100% `RobotsController.GetAll` |
| **M3** (`robotAdminApi.ts` L107-128) | REST | `POST /api/robots`, `PUT /api/robots/{id}` | Create: `{ model_id, serial_number, name, param_overrides? }`; Update: `{ model_id, name?, param_overrides? }` | Create: `{ robot: RobotSummaryRecord, device_json: DeviceJsonPayload }`; Update: `RobotSummaryRecord` | `[PASS]` | `device_json` xuất 1 lần qua `downloadDeviceJsonFile()`; Update trigger MQTT `sync_config` |
| **M3** (`robotAdminApi.ts` L130-143) | REST | `POST /api/robots/{id}/reissue-credentials`, `POST /api/robots/{id}/decommission` | Route `id: Guid` | `RobotProvisioningResult` / `RobotSummaryRecord` | `[PASS]` | Khớp `RobotsController.cs` |
| **M3** (`robotAdminApi.ts` L175-194) | REST | `GET /api/robots/{id}/mobile-device`, `POST /api/robots/{id}/mobile-pairing-code`, `DELETE /api/robots/{id}/mobile-device` | Route `id: Guid` | `{ isPaired, deviceId, deviceName, pairedAtUtc }`; `{ pairingCode, expiresAtUtc, robotId }`; `204` | `[PASS]` | Khớp `MobileController.cs`, tách biệt `ROBOT_CREDENTIAL` |
| **M3** (`RobotManagementPage.tsx` L119-160) | SignalR On | `RobotTelemetryUpdated`, `RobotSessionUpdated` (qua `SubscribeRobot`) | `robotId` | Telemetry `{ robotId, battery/batteryPct, localizationState, activeMapId/reportedActiveMapId }` | `[PASS]` | Khớp `RobotSessionRegistry.PublishTelemetrySignalRAsync` |
| **M1** (`OperationsPage.tsx` L175-230) | SignalR On | `SubscribeMap(mapId)` + `SubscribeRobot(robotId)` → `RobotTelemetryUpdated`, `RobotSessionUpdated` | `mapId`, `robotId` | `RobotTelemetryUpdated` (`robotId, pose, battery, localizationState, navigationState, plannedPath, ...`) | `[PASS]` | Không còn `'real'`; chú ý kiểm tra thêm `activeMapId`, `isCharging`, `navigationReady` ở P3a |
| **M1** (`JobProgressModal.tsx` L112) | Polling | `setInterval(loadProgress, 2000)` gọi `GET /api/jobs/{jobId}/progress` | `jobId` | `JobProgressResponse` | `[LEGACY_LEFT]` | Đang poll 2s khi job active; nên chuyển sang chỉ refresh khi nhận `JobStepChanged` / `JobStatusChanged` (SignalR) |
| **M4/Legacy** (`runtimeApi.ts`) | REST | `/robot-runtimes`, `/robot-battery-configs`, `/robot-runtimes/real/map`, `/robot-runtimes/{id}/arm` | `runtimeId = 'real'`, `armLeaseId` | `RobotRuntime[]`, `RobotBatteryConfig`, `leaseId` | `[LEGACY_LEFT]` | Tàn dư P1/P2 (đã bỏ `CONFIG_BATTERY_ROBOT` & `arm/disarm`); chỉ còn `inspectRobotShelf` & `apiClient` đang bị file khác import |
| **M1/Legacy** (`features/operations/api.ts`) | REST | `startJob` (`armLeaseId`), `createJob`, `resetStuckJobs`, `submitJobEvent` | `armLeaseId` | `Job`, `JobExecution` | `[LEGACY_LEFT]` | Dead code (chỉ `apiErrorMessage` đang được `Workflow*.tsx` import); nên chuyển `apiErrorMessage` và xóa file |
| **M2/M6/Cam** (`LiveJobDetail.tsx`, `InventoryPage.tsx`, `InventoryResultsPage.tsx`, `ShelfCameraTest.tsx`) | State/REST | `const runtimeId = 'real'`, `InventoryRuntime = 'real'` | `'real'` | Legacy runtime calls | `[LEGACY_LEFT]` | Cần chuyển sang chọn `robotId` động (hoặc dọn ở P3b) |

---

### 4.3 Phase 3a (P3a): Multi-Map/Floor, `SHELF_ANCHOR`, SLAM/Lái tay SignalR & Auto-Localization
- **Trạng thái Phase:** `[x] Đã quét & đối soát xong (21/12/2026)`
- **Cổng đối soát (Done Gate) P3a:**
  - [x] Mọi API `FLOOR → MAP`, `ENDPOINT`, `SHELF_ANCHOR`, `active-map`, `operations-snapshot` trong `mapAdminApi.ts` & `operationsApi.ts` khớp 100% với `FloorController.cs`, `MapController.cs`, `EndpointController.cs`, `RobotsController.cs`.
  - [x] `RobotMapUpdated` (SLAM `<canvas>`) & `SendManualVelocity` (SignalR) khớp payload BE/Robot.
  - [x] Sạch hoàn toàn `/dispatch`, `DispatchWorkflowPage.tsx`, `RobotScene3D.tsx`.
  - [ ] **Lưu ý nhỏ cần kiểm tra thực tế:** Nút D-pad giữ-để-chạy trong `OperationsMapCanvas.tsx` (L171 `driveBurst` chỉ gửi 1 lần mỗi click; với Dead-man switch `0.3–0.5s` trên Robot cần giữ `onPointerDown` lặp ~10 Hz nếu muốn chạy liên tục bằng chuột/cảm ứng).

- **Bảng Báo cáo Chi tiết P3a (M4 + M1-P3a + M3 `active-map`):**

| Module | Loại | Endpoint / SignalR Event | Dữ liệu Gửi (Request / Args) | Dữ liệu Nhận (Response / Payload) | Trạng thái | Ghi chú / Sai lệch |
|---|---|---|---|---|---|---|
| **M4** (`mapAdminApi.ts` L63-74) | REST | `GET /api/floors`, `GET /api/floors/{floorId}/maps` | Query `status?: DRAFT \| READY \| ARCHIVED` | `FloorOption[]`, `FloorMapSummary[]` | `[PASS]` | Khớp `FloorController.cs` (L82) |
| **M4** (`mapAdminApi.ts` L76-123) | REST | `POST /api/floors/{floorId}/maps`, `GET /api/maps/{id}`, `readiness`, `archive`, `restore`, `DELETE /api/maps/{id}` | Create: `{ name, sourceRobotId? }` | `MapDetailRecord` (`resolution`, `originX/Y/Yaw`, `width`, `height`, `checksumSha256`, `zonesChecksum`), `MapReadinessSummary` | `[PASS]` | Khớp `FloorController.cs` & `MapController.cs` |
| **M4** (`mapAdminApi.ts` L82-104) | REST | `GET /api/maps/{id}/endpoints`, `POST/PUT/DELETE /api/endpoints` | `MapEndpointRecord` (`mapId, name, endpointType: CHARGER\|PARK\|WAYPOINT, positionX, positionY, theta, isActive`) | `MapEndpointRecord` / `409 Conflict` nếu đang gắn `SHELF_ANCHOR` hoặc `CHARGER`/`PARK` cuối | `[PASS]` | Khớp `MapController.cs` & `EndpointController.cs` |
| **M4** (`mapAdminApi.ts` L87-118) | REST | `GET /api/maps/{id}/shelf-anchors`, `PUT/DELETE /api/maps/{mapId}/shelf-anchors/{shelfId}` | `{ startEndpointId, endEndpointId }` | `ShelfAnchorRecord[]` | `[PASS]` | Khớp `MapController.cs` (L271-305) |
| **M4** (`CreateMap.tsx` L78-156) | REST + SignalR | `POST /api/robots/{id}/mapping/start`, `finish`; `SubscribeRobot(robotId)` → `RobotMapUpdated`, `RobotTelemetryUpdated`; `SendManualVelocity` | `{ mapId }`; SignalR `SendManualVelocity(robotId, lx, 0, az)` | `RobotMapUpdated` (`width, height, resolution, origin/originX/Y/Yaw, data[]`); `RobotTelemetryUpdated` (`pose`) | `[PASS]` | Vẽ SLAM `<canvas>` đúng tọa độ lật trục Y (`height - 1 - y`) |
| **M4** (`RobotMapDetail.tsx` L183-199) | REST + SignalR | `GET /api/maps/{id}/preview`; `SubscribeMap(mapId)` → `RobotTelemetryUpdated` | `mapId` | Blob PNG preview; `RobotTelemetryUpdated` (`robotId, pose`) | `[PASS]` | Có check va chạm tường theo `footprint_radius` (`0.3m`) |
| **M3** (`robotAdminApi.ts` L145-153) | REST | `PUT /api/robots/{id}/active-map` | `{ mapId }` | `{ robotId, desiredActiveMapId, warnings: string[] }` | `[PASS]` | Khớp `RobotsController.SetActiveMap` |
| **M1** (`operationsApi.ts` L152-162) | REST | `GET /api/maps/{mapId}/operations-snapshot`, `GET /api/maps/{mapId}/preview` | `mapId` | `OperationsSnapshot` (`map, endpoints, zones, shelfAnchors, robots[], activeJobs[]`) | `[PASS]` | Khớp 100% `MapController.GetOperationsSnapshot` (L314-365) |
| **M1** (`operationsApi.ts` L241-246) | REST | `POST /api/robots/{robotId}/initial-pose`, `POST /api/robots/{robotId}/manual-stop` | `{ x, y, yaw }`; `{}` | `200 OK` | `[PASS]` | Khớp `RobotsController.cs` (L236, L255) |
| **M1** (`OperationsPage.tsx` L175-256) | SignalR | `SubscribeMap(mapId)` + `SubscribeRobot(robotId)` → `RobotTelemetryUpdated`, `RobotSessionUpdated`, `JobStatusChanged`; `SendManualVelocity` | `mapId`, `robotId`, `(lx, 0, az)` | Cập nhật `pose`, `battery`, `localizationState`, `navigationState`, `plannedPath`, `navigationReady`, `isCharging` | `[PASS]` | Đã bổ sung giữ lặp 10 Hz (`startHoldDrive`/`stopHoldDrive`) cho D-pad chuột/chạm trong `OperationsMapCanvas.tsx` (21/12/2026) |

---

### 4.4 Phase 3b (P3b): 5 Workflows chuẩn, `Idle Return to PARK`, REST Migration & Báo cáo FE
- **Trạng thái Phase:** `[x] Đã quét & đối soát xong (21/12/2026)`
- **Cổng đối soát (Done Gate) P3b:**
  - [x] `operationsApi.ts` (`createJob`, `startJob`, `cancelJob`, `getJobProgress`, `listOperationalWorkflows`, `listDispatchBooks`) gửi đúng `robotId`, `mapId`, `workflowId`, `scopeContext`.
  - [x] `reportApi.ts` (`InventoryReportListItem`, `InventoryReportDetail`, `PatrolReportDetail`) đã bỏ `tilt_degrees`, dùng `totalTilted` & `endpoint_name`.
  - [ ] **Tàn dư cần dọn:** `src/lib/inventoryApi.ts` L78 vẫn còn `tilt_degrees?: number`; `src/lib/jobApi.ts` L21, L86-87 vẫn còn `runtimeId`, `execution_mode`; `src/lib/workflowApi.ts` L1 vẫn import `apiClient` từ `runtimeApi.ts`.

- **Bảng Báo cáo Chi tiết P3b (M1-Job + M2 + M5 + M6):**

| Module | Loại | Endpoint / SignalR Event | Dữ liệu Gửi (Request / Args) | Dữ liệu Nhận (Response / Payload) | Trạng thái | Ghi chú / Sai lệch |
|---|---|---|---|---|---|---|
| **M1** (`operationsApi.ts` L165-239) | REST | `GET /api/workflows/dispatch`, `POST /api/jobs`, `POST /api/jobs/{id}/start`, `cancel`, `GET /api/jobs/{id}/progress`, `GET /api/book-guidance/dispatch-books` | `CreateJob`: `{ workflowId, priority, name, robotId, mapId, scopeContext? }`; `listDispatchBooks`: `mapId, search, page, pageSize` | `OperationalWorkflow[]`, `{ id }`, `JobProgressResponse` (`steps[]` + `events[]`), `DispatchBooksPageResponse` (`isReadyOnMap`) | `[PASS]` | Khớp `JobController.cs`, `WorkflowController.cs`, `BookGuidanceController.cs` |
| **M2** (`reportApi.ts` L15-100) | REST | `GET /api/reports/inventory/...`, `GET /api/reports/patrol/...` | Filter: `robotId, mapId, floorId, fromUtc, toUtc` | `InventoryReportListItem` (`totalShelves, totalBooksScanned, totalAvailable, totalMisplaced, totalMissing, totalTilted`); `PatrolReportDetail` (`images[].endpoint_name`, `object_key`, `evidence_id`) | `[PASS]` | Đã bỏ `tilt_degrees` ở `reportApi.ts` |
| **M2** (`lib/inventoryApi.ts` L78) | Type | `tilt_degrees?: number` | — | — | `[PASS]` | Đã xóa field `tilt_degrees` khỏi `lib/inventoryApi.ts` (21/12/2026) |
| **M5** (`lib/workflowApi.ts` L1-100) | REST | `GET /api/workflows`, `POST/PUT/DELETE /api/workflows` | `WorkflowWrite` (`name, description, type, code, status, steps[]`) | `WorkflowListPage`, `WorkflowRecord`, `WorkflowMetadata` | `[MISMATCH]` | Vẫn import `apiClient` từ `runtimeApi.ts` (nên chuyển sang `httpClient`) |
| **M6** (`lib/jobApi.ts` L9-95) | Type/REST | `BackendJob`, `JobExecutionState`, `apiGet`, `apiPost` | `BackendJob` còn `runtimeId`, `execution_mode` | `BackendJobListResponse` | `[LEGACY_LEFT]` | Dọn `runtimeId`/`execution_mode` khỏi `jobApi.ts` |

---

### 4.5 Phase 4 (P4): Đồng bộ `ZONE`, `Charger Queue` & Camera WebRTC (`MediaMTX`)
- **Trạng thái Phase:** `[x] Đã quét & đối soát xong (21/12/2026)`
- **Cổng đối soát (Done Gate) P4:**
  - [x] `RealtimeCamera.tsx` sử dụng **WebRTC (WHEP)** qua `POST /api/robots/{id}/stream-token` (`whepUrl` đã gắn `?token=...`), không còn fallback MJPEG/MQTT camera.
  - [x] `mapAdminApi.ts` (`getZones`, `createZone`, `updateZone`, `deleteZone`) khớp `ZoneController.cs` (`KEEP_OUT` / `NO_STOP` / `SPEED_LIMIT`, `maxSpeed`).
  - [ ] **Điểm thiếu `[MISSING]`:** `OperationsPage.tsx` & `operationsApi.ts` (`SnapshotRobot.session`) chưa đọc `isCharging` / `waitingChargerAtParkEndpointId` và chưa subscribe `AutoChargeStarted` để hiển thị trạng thái **hàng đợi trạm sạc (`Charger Queue`)** trên UI.

- **Bảng Báo cáo Chi tiết P4 (M0-WebRTC + M4-Zone + M1-ChargerQueue):**

| Module | Loại | Endpoint / SignalR Event | Dữ liệu Gửi (Request / Args) | Dữ liệu Nhận (Response / Payload) | Trạng thái | Ghi chú / Sai lệch |
|---|---|---|---|---|---|---|
| **M0** (`RealtimeCamera.tsx` L82-110) | REST + WebRTC WHEP | `POST /api/robots/{id}/stream-token`; `POST whepUrl` (`Content-Type: application/sdp`) | `robotId: Guid`; SDP Offer | `{ robotId, streamToken, expiresAtUtc, whepUrl }` (`?token=...`); SDP Answer → `RTCPeerConnection` `srcObject` | `[PASS]` | Khớp `RobotsController.IssueStreamToken` (L343-358); không còn MJPEG |
| **M4** (`mapAdminApi.ts` L85-110) | REST | `GET /api/maps/{id}/zones`, `POST/PUT/DELETE /api/zones` | `MapZoneRecord` (`mapId, name, zoneType: KEEP_OUT\|NO_STOP\|SPEED_LIMIT, maxSpeed, minX, minY, maxX, maxY, isActive`) | `MapZoneRecord` + cập nhật `MAP.zonesChecksum` | `[PASS]` | Khớp `MapController.cs` & `ZoneController.cs` |
| **M1** (`OperationsPage.tsx`, `operationsApi.ts`) | SignalR + Snapshot | `AutoChargeStarted`; `RobotTelemetryUpdated.isCharging` | `mapId`, `robotId` | Đã bổ sung `isCharging` trong `SnapshotRobot.session` + subscribe `AutoChargeStarted` để refresh snapshot | `[PASS]` | Đã nối `AutoChargeStarted` & `isCharging` (21/12/2026); có thể thêm badge hiển thị hàng đợi `PARK` nếu BE trả `waitingChargerAtParkEndpointId` |

---

### 4.6 Phase 5 (P5): Wi-Fi Hotspot (`LIBBOT-SETUP`), Offline Cache & Factory Reset 2 đầu
- **Trạng thái Phase:** `[x] Đã quét & đối soát xong (21/12/2026)`
- **Cổng đối soát (Done Gate) P5:**
  - [x] `robotAdminApi.factoryResetRobot(id)` (`POST /api/robots/{id}/factory-reset`) & `RobotManagementPage.tsx` (L195) đã nối sẵn với `RobotsController.FactoryReset` (trả `device_json` mới 1 lần).
  - [x] `OnboardingWizardModal.tsx` (L151) đã có luồng hướng dẫn `LIBBOT-SETUP` (`Cách 2`).

- **Bảng Báo cáo Chi tiết P5 (M3-FactoryReset & Onboarding):**

| Module | Loại | Endpoint / SignalR Event | Dữ liệu Gửi (Request / Args) | Dữ liệu Nhận (Response / Payload) | Trạng thái | Ghi chú / Sai lệch |
|---|---|---|---|---|---|---|
| **M3** (`robotAdminApi.ts` L138-140, `RobotManagementPage.tsx` L195) | REST | `POST /api/robots/{id}/factory-reset` | Route `id: Guid` | `RobotProvisioningResult` (`{ robot, device_json }`) | `[PASS]` | Khớp `RobotsController.FactoryReset` (L96-101); tải `device.json` mới qua `downloadDeviceJsonFile` |
| **M3** (`OnboardingWizardModal.tsx` L151) | UI Wizard | Hướng dẫn nạp `device.json` qua `LIBBOT-SETUP` (`192.168.4.1`) | — | — | `[PASS]` | Khớp `Cách 2` trong `libbot_robot_e2e_flow.pdf` |

---

## 5. Kế hoạch Quét Triệt để Phần Còn lại — Chia nhỏ theo Từng Đợt (`Batch S1 → S7`)

> [!IMPORTANT]
> Để đảm bảo **không bỏ sót bất kỳ API, SignalR event, field JSON hay tàn dư legacy nào** ở các trang con chưa đọc hết từng dòng, phần còn lại được chia thành **7 đợt quét nhỏ (`S1 → S7`)**. Mỗi đợt chỉ xử lý 1 cụm file gọn, đối soát trực tiếp với Controller tương ứng của `Libbot_BE`, sửa ngay (nếu cần), chạy `npm run build` và cập nhật bảng kết quả ngay trong tài liệu này.

| Đợt | Phạm vi File FE cần đọc từng dòng | BE Controller / Hub đối soát | Hạng mục soi kỹ (Zero-miss Checklist) | Trạng thái |
|---|---|---|---|---|
| **Batch S1**<br>*(M2 — Báo cáo)* | `src/pages/reports/ReportsPage.tsx`<br>`src/pages/reports/ReportDetailPage.tsx`<br>`src/features/reports/ReportDetailViews.tsx`<br>`src/lib/reportApi.ts` | `WorkflowReportsController.cs`<br>`WorkflowDataController.cs` | - Toàn bộ filter (`robotId`, `mapId`, `floorId`, `fromUtc`, `toUtc`), `PatrolReportStatus`, R2 evidence URL (`getPatrolImageUrl`), cập nhật vị trí sách sai (`bookItemApi`) đều `[PASS]`.<br>- **Đã sửa bug `[MISMATCH]`:** `ReportDetailViews.tsx` L162 `inventoryResultLabel('MISSING')` trước đó trả nhầm `'Đúng vị trí'` → đã sửa thành `'Thiếu'`, `npm run build` pass. | `[x] Đã quét & sửa xong (21/12/2026)` |
| **Batch S2**<br>*(M2 + Cam — Kiểm kê trực tiếp)* | `src/pages/inventory/InventoryPage.tsx`<br>`src/pages/inventory/InventoryResultsPage.tsx`<br>`src/pages/camera/ShelfCameraTest.tsx`<br>`src/features/inventory/api/*`<br>`src/lib/inventoryApi.ts` | `InventoryWorkflowController.cs`<br>`WorkflowDataController.cs`<br>`RobotsController.cs` | - Đã xóa toàn bộ `InventoryRuntime = 'real'` & `runtimeId = 'real'` ở `InventoryPage`, `InventoryResultsPage`, `ShelfCameraTest`, `features/inventory/types/inventory.ts`, `lib/inventoryApi.ts` → chuyển sang chọn `robotId` động từ `robotAdminApi.listRobots({ provisioningState: 'ACTIVE' })`.<br>- `ShelfCameraTest.tsx` đã bỏ `getRobotRuntimes()` (`/robot-runtimes`) và truyền `robot.id` (UUID) vào `<RealtimeCamera />` để WebRTC WHEP hoạt động đúng.<br>- `features/inventory/api/*` (`/workflow-data/inventory/{scan,issues,reports}`) `[PASS]`, `npm run build` pass. | `[x] Đã quét & sửa xong (21/12/2026)` |
| **Batch S3**<br>*(M5 — Quy trình)* | `src/pages/workflows/WorkflowList.tsx`<br>`src/pages/workflows/WorkflowDetail.tsx`<br>`src/pages/workflows/WorkflowCreate.tsx`<br>`src/features/workflows/MapPointPickerModal.tsx`<br>`src/features/workflows/EndpointCombobox.tsx`<br>`src/features/workflows/WorkflowStepInspector.tsx`<br>`src/lib/workflowApi.ts` | `WorkflowController.cs`<br>`MapController.cs`<br>`EndpointController.cs` | - Đã chuyển `lib/workflowApi.ts` (`/workflows`, `/workflows/metadata`, `/workflows/{id}`) sang dùng `httpClient` (bỏ hoàn toàn `runtimeApi.ts`).<br>- Đã chuyển `apiErrorMessage` sang `services/http/error.ts` và cập nhật `WorkflowList/Detail/Create.tsx` (không còn file nào import `features/operations/api.ts`).<br>- Lưu ý còn lại: `MapPointPickerModal.tsx` vẫn gọi `getSavedMaps` / `getSavedRobotMapDetails` / `getSavedMapEndpoints` từ `runtimeApi.ts` qua `LiveOccupancyMap` (xử lý khi dọn `runtimeApi.ts` ở Batch S5/S6). `npm run build` pass. | `[x] Đã quét & sửa xong (21/12/2026)` |
| **Batch S4**<br>*(M6 — Nhiệm vụ)* | `src/pages/tasks/TaskList.tsx`<br>`src/pages/tasks/TaskCreate.tsx`<br>`src/features/operations/components/JobProgressModal.tsx`<br>`src/lib/jobApi.ts`<br>*(đã xóa `LiveJobList.tsx`, `LiveJobDetail.tsx`)* | `JobController.cs`<br>`RobotHub.cs` | - `TaskList.tsx` & `TaskCreate.tsx` khớp 100% `JobController.cs` (`robotId`, `mapId`, `scopeContext`, `JobStatusChanged`).<br>- **Đã xóa dead files** `LiveJobList.tsx` & `LiveJobDetail.tsx` (không được import ở đâu, chứa `'real'`, `execution_mode`, `OperationsMap2D`).<br>- **Đã xóa `execution_mode`** khỏi `lib/jobApi.ts`.<br>- **Đã thay `setInterval` 2s** trong `JobProgressModal.tsx` bằng SignalR `JobStepChanged` & `JobStatusChanged` (debounce 250ms). `npm run build` pass. | `[x] Đã quét & sửa xong (21/12/2026)` |
| **Batch S5**<br>*(M1/M3/M4 — Subcomponents)* | `DispatchBookPicker.tsx`, `RobotMobilePairingCard.tsx`, `RobotModelsTab.tsx`, `CreateRobotModal.tsx`, `RobotDetailDrawer.tsx`, `LiveOccupancyMap.tsx`, `MapDetail.tsx` | `RobotsController.cs`<br>`RobotModelsController.cs`<br>`MobileController.cs`<br>`BookGuidanceController.cs` | - `DispatchBookPicker.tsx`, `RobotMobilePairingCard.tsx` (`MobileDeviceStatusChanged`), `RobotModelsTab.tsx` (đủ 9 `default_params` & `capabilities`) đều `[PASS]`.<br>- `MapDetail.tsx` không có trong `router/index.tsx` (dùng `RobotMapDetail.tsx`). | `[x] Đã quét xong (21/12/2026)` |
| **Batch S6**<br>*(Dọn Legacy & Dữ liệu nền)* | `src/features/workflows/MapPointPickerModal.tsx`<br>`src/components/notifications/LibrarianPatrolAlert.tsx`<br>*(đã xóa hẳn `runtimeApi.ts`, `features/operations/api.ts`, `OperationsMap2D.tsx`)* | `FloorController.cs`<br>`ShelfController.cs`<br>`BookGuidanceController.cs` | - **Đã xóa hẳn 100%** `runtimeApi.ts`, `features/operations/api.ts`, và `OperationsMap2D.tsx`.<br>- **Đã chuyển `MapPointPickerModal.tsx`** sang `mapAdminApi` (`fetchPreviewUrl` + `MapVectorOverlay`), **chuyển `inspectRobotShelf`** sang `robotAdminApi.ts`, và **chuyển `LibrarianPatrolAlert.tsx`** sang `httpClient`. | `[x] Đã dọn sạch 100% (21/12/2026)` |
| **Batch S7**<br>*(Global Verification Gate)* | *(Toàn bộ `Libbot_FE/src/`)* | *(Cross-check toàn bộ `Libbot_BE`)* | - Global grep `runtimeApi`, `'real'`, `armRuntime`, `disarmRuntime`, `leaseId`, `SubscribeRuntime`, `UnsubscribeRuntime`, `robot-battery-configs`, `tilt_degrees`, `execution_mode`: **0 kết quả (`ZERO_LEGACY_MATCHES`)**.<br>- `setInterval`: chỉ còn 2 timer UI hợp lệ (`OperationsMapCanvas.tsx` 10 Hz hold-drive & `RobotMobilePairingCard.tsx` 1s countdown).<br>- `npm run build` (`tsc && vite build`): **0 lỗi, pass**.<br>- `npx vitest run`: **8/8 test files pass (29/29 tests pass, 0 fail)**. | `[x] Pass 100% (21/12/2026)` |
