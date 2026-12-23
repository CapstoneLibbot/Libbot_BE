# Đặc tả Chi tiết E2E & Giao tiếp Dữ liệu 5 Luồng Hệ thống LiBot

> Tài liệu đặc tả **chuẩn thiết kế E2E đã chốt cho toàn bộ 5 Luồng chính + Luồng phụ (`GENERAL`)** (cùng `Idle Return to PARK`) giữa **FE / Mobile / Voice ↔ BE ↔ EMQX ↔ Robot**, và tổng hợp đầy đủ **18 điểm bất hợp lý từ code cũ kèm cách giải quyết chuẩn hóa** tại **Mục 6**.

---

## 0. Kênh Giao tiếp Chuẩn Chung

| Chiều giao tiếp | Giao thức | Endpoint / Topic | Dữ liệu chính |
|---|---|---|---|
| **FE / Mobile → BE** | HTTP REST (JWT) | `/api/book-guidance/start`, `/api/facility-guidance/start`, `/api/jobs`, `/api/jobs/{id}/start` | Khởi tạo & kích hoạt Job trên `robotId` + `mapId` (`ACTIVE + ONLINE + LOCALIZED`). |
| **BE → Robot** | EMQX MQTT (`QoS 1`) | `libot/v1/robots/{robot_id}/backend/command` | `preflight_workflow`, `start_workflow` (`job_id`, `workflow_type`, `steps[]`), `start_auto_charge`, `cancel_workflow`, `start_navigation`. |
| **Robot → BE** | EMQX MQTT (`QoS 1`) | `libot/v1/robots/{robot_id}/robot/event` | `job.execution.state` (`ACCEPTED`, `RUNNING`, `STEP_COMPLETED`, `STEP_FAILED`), `job.execution.completed` (`SUCCEEDED`, `FAILED`, `CANCELLED`). |
| **Robot → BE** | EMQX MQTT (`QoS 0`) | `libot/v1/robots/{robot_id}/robot/telemetry` | `pose`, `twist`, `battery`, `isCharging`, `localizationState`, `navigationState`, `activeGoalId`, `plannedPath`, `activeMapId`. |
| **Robot → BE** | HTTP REST | `/api/workflow-data/inventory/*`, `/api/workflow-data/patrol/*` | `inspect-frame`, `VERIFY_BOOK` (`inventory/actions`), `patrol/evidence`. |
| **BE → FE / Mobile** | SignalR (`/robotHub`) | `JobStepChanged`, `JobStatusChanged`, `RobotTelemetryUpdated`, `PATROL_COMPLETED`, `LibrarianNotification` | Cập nhật timeline bước, phát TTS trên Mobile (`NOTIFY` + `SPEAKER_TTS`), cập nhật vị trí robot 5 Hz. |

---

## 1. Luồng 1 & 2 (Đã chốt chuẩn mới): Dẫn đến Sách (`SEARCH_AND_GUIDE_TO_BOOK`) & Dẫn đến Khu vực (`SEARCH_AND_GUIDE_TO_FACILITY`)

### 1.1 Luồng chạy chuẩn giữa các bên

```mermaid
sequenceDiagram
    participant UI as FE (/operations) / Mobile / Voice Agent
    participant BE as Libbot_BE
    participant MQTT as EMQX
    participant RB as Robot (ROS2/Nav2)

    UI->>BE: FE & Mobile: POST /api/book-guidance/start | /api/facility-guidance/start<br/>Voice MCP: search_books / search_locations -> start_book_guidance / start_location_guidance
    Note over BE: Kiểm tra ACTIVE+ONLINE+LOCALIZED<br/>Chọn endpoint gần session.Pose nhất (Start vs End của SHELF_ANCHOR)
    BE->>MQTT: command: start_workflow (steps: NOTIFY -> WAIT -> MOVE -> NOTIFY -> WAIT -> END)
    MQTT->>RB: Nhận steps[]
    RB->>BE: event job.execution.state (STEP_COMPLETED: NOTIFY start, content="Mời bạn đi theo tôi.")
    BE-->>UI: SignalR JobStepChanged -> Mobile đọc TTS câu mời đi theo
    Note over RB: WAIT (duration_sec cấu hình được, vd 2-3s) chờ Mobile đọc xong rồi mới chạy
    RB->>BE: event job.execution.state (STEP_COMPLETED: MOVE)
    RB->>BE: event job.execution.state (STEP_COMPLETED: NOTIFY arrival, channel="SPEAKER_TTS", message=...)
    BE-->>UI: SignalR JobStepChanged -> Mobile đọc TTS thông báo tới nơi
    Note over RB: WAIT (duration_sec cấu hình được, vd 4s) giữ ổn định để Mobile đọc xong TTS
    RB->>BE: event job.execution.completed (status="SUCCEEDED")
    BE-->>UI: SignalR JobStatusChanged (status="COMPLETED")
    Note over BE: Mobile chuyển màn Đánh giá; BE bắt đầu đếm idle_return_park_sec
```

### 1.2 Dữ liệu gửi/nhận chuẩn
- **FE Web (`/operations`) & Mobile thủ công → BE (gọi 1 bước duy nhất):**
  - Dẫn đến sách: `POST /api/book-guidance/start` (`{ bookId, robotId }`)
  - Dẫn đến khu vực: `POST /api/facility-guidance/start` (`{ endpointId, robotId }`)
- **Voice Agent (`Libbot_Voice` ↔ `LiBotVoiceTools.cs` qua MCP):**
  1. `search_books(query, robotId)` / `search_locations(query, robotId)` → đối chiếu `ActiveMapId` / `ActiveFloorId` của robot.
  2. `start_book_guidance(bookId, robotId, query)` / `start_location_guidance(endpointId, robotId, query)` (`query` lưu vào `Job.Description`) → tạo `Job`, đẩy `start_workflow` và trả `jobId`.
- **BE → Robot (`start_workflow` — 6 bước chuẩn):**
  1. `NOTIFY` *(bắt đầu)*: `{ channel: "SPEAKER_TTS", content: string }` *(nội dung cấu hình được, vd `"Mời bạn đi theo tôi."`)*.
  2. `WAIT` *(trước khi chạy)*: `{ duration_sec: number }` *(cấu hình được trên workflow, vd `2–3s`, chờ Mobile đọc xong câu mời trước khi lăn bánh)*.
  3. `MOVE`: `{ target: { endpoint_id, name, x, y, theta }, max_speed?: number (m/s) }` *(bỏ `speed_mode` & `obstacle_policy`; điểm đích của Sách chọn gần `session.Pose` nhất giữa `StartEndpointId` & `EndEndpointId`)*.
  4. `NOTIFY` *(tới nơi)*: `{ channel: "SPEAKER_TTS", content: "Đã đến vị trí sách {BookTitle}." | "Đã đến {EndpointName}." }`.
  5. `WAIT` *(sau khi tới nơi)*: `{ duration_sec: number }` *(cấu hình được trên workflow, vd `4s`, đợi Mobile đọc trọn câu TTS)*.
  6. `END`: `{ result_status: "SUCCEEDED" }`.
- **Robot → BE → Mobile:**
  - Thân xe không có loa nên cả 2 bước `NOTIFY` đều được `NotifyStep` skip phần cứng (`delivery: "skipped"`) và phát `STEP_COMPLETED` (`stepType = "NOTIFY"`, `channel = "SPEAKER_TTS"`, `message`) → BE đẩy SignalR `JobStepChanged` → `Libbot_Mobile` đọc TTS qua loa điện thoại/tablet. Sau bước `WAIT` cuối và `END`, Mobile chuyển màn Đánh giá và BE bắt đầu đếm `idle_return_park_sec`.

---

## 2. Luồng 3 (Đã chốt chuẩn mới): Kiểm kê Kệ sách (`BOOKSHELF_INVENTORY`)

### 2.1 Luồng chạy & Dữ liệu gửi/nhận chuẩn
1. **FE Web (`/operations`) → BE (1 bước duy nhất):** `POST /api/inventory/jobs` (`{ robotId, mapId, shelfIds: Guid[] }`).
   - BE kiểm tra `ACTIVE + ONLINE + LOCALIZED`, mọi kệ thuộc `shelfIds` phải có `SHELF_ANCHOR` trên `reported_active_map_id`, rồi lấy `start_endpoint`, `end_endpoint` và `expected_levels` (**chính là số lượng `ShelfLevel` của kệ trong DB**, tức `shelf.Levels.Count`, hiện tại là `2` tầng).
2. **BE → Robot (`start_workflow` — gửi `steps[]` toàn flow 1 lần, trải phẳng từng kệ, bỏ vòng lặp `ADVANCE_INVENTORY_SCOPE`):**
   - Với mỗi Kệ `i` (`i = 1..N`), BE sinh chuỗi 4 step envelope nối tiếp nhau (ví dụ Kệ A là Step `1..4`, Kệ B là Step `5..8`, kết thúc ở Step `9`):
     - **Step `MOVE`:** `{ id, type: "MOVE", params: { target: start_endpoint, max_speed?: number (m/s) }, transitions: { on_success: "SCAN", on_error: "FAIL", on_timeout: "FAIL" } }`.
     - **Step `SCAN`:** `{ id, type: "SCAN", params: { shelf_id, shelf_code, start_endpoint, end_endpoint, expected_levels, shelf_clearance_m, book_detect_conf_threshold }, outputs: { scanned_items, missing_qr_books }, transitions: { on_success: "VERIFY", on_error: "FAIL", on_timeout: "FAIL" } }`.
       - Tại đầu kệ, mỗi `0.35m` dọc kệ và cuối kệ, `ScanStep._sweep_and_scan_shelf()` chụp ảnh gốc trên Pi (`capture` → `raw_image_base64`), bắn tiến độ segment qua MQTT `job.execution.state` (`RUNNING`), và gọi **BE** `POST /api/workflow-data/inventory/inspect-frame` *(Robot Auth)* gửi `{ image_base64: raw_image_base64, threshold: book_detect_conf_threshold, expected_levels, include_missing_qr: true, with_overlay: false }` (`include_missing_qr: true` để trả cả gáy sách không đọc được QR; `with_overlay: false` để không vẽ đè ảnh, tiết kiệm băng thông) → BE forward sang sidecar **`docker/inventory-vision`** (`POST /inspect`).
       - Sidecar trả về `{ status, tiers, books[], summary, inference_ms }` (`tiers`: đường chia tầng `divider_y` & `coverage_complete`; `books[]`: `level_number`, `qr_code`, `status: "OK"|"QR_ONLY"|"MISSING_QR"`, `is_tilted`, `bbox: [x1,y1,x2,y2]` khung pixel gáy sách; `summary`: thống kê frame; `inference_ms`: thời gian AI xử lý).
       - Nếu `tiers` thiếu tầng so với `expected_levels` hoặc lỗi góc nhìn/timeout → hủy số liệu dở dang của Kệ `i`, nhảy sang `RECORD_SHELF_FAILURE`.
       - **Không chụp/lưu ảnh bằng chứng (`evidence`):** Để tối ưu băng thông & lưu trữ, Robot **không upload ảnh lên BE/R2** sau khi AI đọc xong frame; chỉ giữ dữ liệu nhẹ `scanned_items: [{ qr_code, level_number, is_tilted }]` và `missing_qr_books: [{ level_number, is_tilted }]` (bỏ `bbox`, bỏ `tiltDegrees`).
     - **Step `PROCESS_DATA` (`VERIFY_BOOK`):** `{ id, type: "PROCESS_DATA", params: { action: "VERIFY_BOOK", payload: { shelf_id, scanned_items: [{ qr_code, level_number, is_tilted }], missing_qr_books: [{ level_number, is_tilted }] } }, transitions: { on_success: "NEXT_SHELF_MOVE", on_error: "FAIL" } }` — gọi **HTTP REST trực tiếp** `POST /api/workflow-data/inventory/actions` để BE đối soát **read-only** với `BookItems` & `ShelfLevel` (`AVAILABLE` / `MISPLACED` / `UNKNOWN`) và ghi tạm kết quả vào **`InventoryReportDetails`** (`ReviewStatus = Pending`, kèm cờ `IsTilted` & số `missing_qr` theo tầng) — **không cập nhật bảng `BookItems` ở bước này** — rồi đi tiếp sang `MOVE` của **Kệ `i + 1`**.
     - **Step `PROCESS_DATA` (`RECORD_SHELF_FAILURE` — nhánh lỗi của Kệ `i`):** `{ id, type: "PROCESS_DATA", params: { action: "RECORD_SHELF_FAILURE", payload: { shelf_id, reason } }, transitions: { on_success: "NEXT_SHELF_MOVE" } }` — hủy số liệu dở dang, ghi nhận Kệ `i` bị `FAILED` + lý do vào báo cáo (và ghi log thực thi vào `JobEvents`), rồi đi tiếp sang `MOVE` của **Kệ `i + 1`**.
   - **Step `END` (cuối danh sách):** `{ id, type: "END", params: { result_status: "SUCCEEDED" | "FAILED", message } }` (`SUCCEEDED` nếu có ≥ 1 kệ đối soát xong; `FAILED` nếu toàn bộ kệ lỗi).
3. **Khi chạy xong luồng (Robot → BE → FE Web):**
   - **Robot → BE (`EMQX MQTT`, `robot/event`):** Cuối luồng Robot gửi sự kiện chốt Job **`job.execution.completed`**: `{ jobId, status: "SUCCEEDED" | "FAILED" | "CANCELLED", message }`.
   - **BE tổng hợp (`GENERATE_REPORT`) & đẩy SignalR:** Chuyển `Job` sang `COMPLETED` (hoặc `FAILED`), chốt **`InventoryReport`** (`PENDING_REVIEW`): tính `MISSING` cho sách thuộc các kệ đã quét thành công nhưng không thấy QR, giữ các kệ lỗi ở trạng thái `FAILED` + lý do, gắn `UNKNOWN` & số lượng `MISSING_QR` theo tầng làm cảnh báo để thủ thư kiểm tra thực tế (không tự tạo `BookItem`). Phát SignalR `JobStatusChanged` lên FE Web và bắt đầu đếm `idle_return_park_sec` về `PARK` trống.
4. **Thủ thư xem & duyệt trên FE Web (`GET /api/workflow-data/inventory/reports/{jobId}`):**
   - Xem báo cáo phân cấp **Kệ → Tầng (`ShelfLevel`) → Item** (Đủ / Sai vị trí / Thiếu / QR lạ / Đánh dấu sách nghiêng `is_tilted` / Số sách thiếu QR theo tầng / Kệ `FAILED`).
   - Thủ thư **duyệt áp dụng theo từng Kệ, từng Tầng, hoặc từng Item** (hoặc duyệt/từ chối toàn bộ): **chỉ khi thủ thư bấm duyệt**, BE mới cập nhật `CurrentShelfLevelId` và `Status` (`Available` / `Misplaced` / `Missing`) trong bảng `BookItems`, **giữ nguyên `ExpectedShelfLevelId`** chuẩn ban đầu.
5. **Lưu trữ Workflow & Hiển thị UI (`/operations`):**
   - **Template (`Workflow`):** Chỉ lưu 1 chu kỳ mẫu 3 bước cốt lõi (`MOVE → SCAN → VERIFY_BOOK`, kèm nhánh `RECORD_SHELF_FAILURE` & `END`), **không** lưu vòng lặp `ADVANCE_INVENTORY_SCOPE`. Khi gọi `POST /api/inventory/jobs`, BE trải phẳng template thành `JobSteps` theo từng Kệ `1..N` để lưu DB và gửi Robot.
   - **Hiển thị UI:** Lúc chọn giao việc chỉ hiện tóm tắt chu kỳ mẫu + danh sách chọn Kệ; lúc đang chạy (tab `Việc`), UI **gom nhóm `JobSteps` theo từng Kệ** (ví dụ: `Đang kiểm kê: 2/4 kệ` → từng dòng Kệ: `Hoàn tất ✅` / `Đang quét đoạn 3/5 🔄` / `Lỗi góc nhìn ⚠️` / `Chờ ⏳`) thay vì liệt kê hàng chục bước phẳng.

---

## 3. Luồng 4 (Đã chốt chuẩn mới): Tuần tra (`LIBRARY_PATROL`)
1. **FE Web (`/operations`) → BE (1 bước duy nhất):** `POST /api/patrol/jobs` (`{ robotId, mapId, name, description?, endpointIds: Guid[] }`).
   - Thủ thư đặt **tên nhiệm vụ** (`name`, nếu bỏ trống BE tự sinh tên mặc định theo bản đồ & thời gian); BE kiểm tra `ACTIVE + ONLINE + LOCALIZED`, load tọa độ các `Endpoint` trên `reported_active_map_id`, tạo `Job` + `PatrolReport` (kèm `PatrolReportItems` theo thứ tự `1..N`), rồi trải phẳng `steps[]` gửi 1 lần xuống Robot.
2. **BE → Robot (`start_workflow` — gửi `steps[]` toàn flow 1 lần, trải phẳng từng Điểm `1..N`, bỏ `ADVANCE_PATROL_ENDPOINT`):**
   - **Step `MOVE`:** `{ id, type: "MOVE", params: { target: endpoint_i, max_speed?: number (m/s) }, transitions: { on_success: "CAPTURE", on_error: "FAIL", on_timeout: "FAIL" } }` — Nav2 tự né vật cản (bỏ `PatrolObstacleMonitor`, bỏ `speed_mode` & `obstacle_policy`).
   - **Step `CAPTURE_IMAGE`:** Chụp ảnh JPEG tại Điểm `i` và đẩy thẳng lên **HTTP REST** `POST /api/workflow-data/patrol/evidence` *(Robot Auth `X-Robot-Id` / `X-Robot-Secret`)*: BE upload ảnh lên **Object Storage (Cloudflare R2, qua `IObjectStorageService` — không gắn cứng tên S3/MinIO)** theo cấu trúc tường minh `patrol/{yyyy-MM-dd}/job-{jobId}/{sequence:02d}-{endpointSlug}_{evidenceId}.jpg`, lưu kết quả vào **`PatrolReportItems`** (`sequence`, `EndpointId`, `EndpointName`, `Status = CAPTURED`, `ObjectKey`, `CapturedAtUtc`) — không nhét vào `JobEvents` — rồi đi tiếp `MOVE` của **Điểm `i + 1`**.
   - **Step `PROCESS_DATA` (`RECORD_PATROL_FAILURE` — nhánh lỗi của Điểm `i`):** Ghi nhận Điểm `i` bị `FAILED` + `failureReason` vào `PatrolReportItems` (và ghi log vào `JobEvents`), rồi đi tiếp `MOVE` của **Điểm `i + 1`**.
   - **Step `END`:** `SUCCEEDED` nếu có ≥ 1 điểm chụp xong; `FAILED` nếu toàn bộ điểm lỗi.
3. **Kết thúc Job → Báo cáo & Giao diện UI (`GET /api/workflow-data/patrol/reports/{jobId}`):**
   - Robot gửi MQTT `job.execution.completed` → BE chốt **`PatrolReports`** (`reportId`, `jobId`, `jobName`, `robotName`, `mapName`, `startedAtUtc`, `completedAtUtc`, `durationSec`, `status: COMPLETED|PARTIAL|FAILED`, `totalEndpoints`, `capturedCount`, `failedCount`), phát SignalR `JobStatusChanged` & `PATROL_COMPLETED` lên FE Web và đếm `idle_return_park_sec` về `PARK` trống.
   - **UI xem từ Tổng quan → Chi tiết:**
     - *Màn Tổng quan (Danh sách phiên):* Tên nhiệm vụ (`jobName`), Bản đồ/Tầng, Robot, Thời gian chạy, Tỷ lệ hoàn thành (`4/5 điểm`), Trạng thái (`Hoàn tất` / `Hoàn tất một phần` / `Thất bại`).
     - *Màn Chi tiết (1 phiên):* Header tổng quan + 3 thẻ KPI (`Tổng điểm`, `Đã chụp`, `Điểm lỗi`), bên dưới là Grid/Timeline từng Điểm `1 → N` (mỗi card gồm STT + Tên điểm + Giờ chụp + Ảnh từ R2 qua `.../download-url` để phóng to/tải về, hoặc cảnh báo + `failureReason` nếu `FAILED`).
   - **Template & UI giao việc:** Template chỉ lưu 1 chu kỳ mẫu (`MOVE → CAPTURE_IMAGE` + nhánh `RECORD_PATROL_FAILURE`); khi chạy trên `/operations`, tab `Việc` gom nhóm `JobSteps` theo từng Điểm (`Đang tuần tra: 2/5 điểm`).

---

## 4. Luồng 5 (Đã chốt chuẩn mới): Về điểm sạc (`ROBOT_RETURN_AND_CHARGING`) & Đỗ chờ (`Idle Return to PARK`)
1. **`ROBOT_RETURN_AND_CHARGING` (Có tạo `Job`):**
   - **Kích hoạt:** Thủ công qua 1 API typed (`POST /api/charging/jobs` với `{ robotId, mapId }`) hoặc tự động từ `LowBatteryChargingCoordinator` khi `battery <= battery_low_pct` và `isCharging == false` (Hysteresis `+5%`, preemption ở bước an toàn qua `start_auto_charge`, Charger Queue cho xe sau về `PARK` trống khi `CHARGER` bận).
   - **Không bị chặn bởi `has_auto_dock = false`:** Bỏ kiểm tra chặn `!capabilities.HasAutoDock`; xe vẫn tạo `Job` và chạy tới tọa độ `CHARGER` để đứng chờ người cắm dây sạc.
   - **BE → Robot (`start_workflow`):** `1. MOVE` (`{ target: charger_endpoint, max_speed?: number (m/s) }`, bỏ `speed_mode` & `obstacle_policy`) → `2. NOTIFY` (`SPEAKER_TTS`: `"Robot đã đến điểm sạc. Vui lòng kết nối bộ sạc."` → Mobile đọc TTS & BE phát SignalR `LibrarianNotification` lên FE Web) → `3. END` (`SUCCEEDED`).
2. **`Idle Return to PARK` (Không tạo `Job`):**
   - Sau khi Job Luồng 1–4 kết thúc `COMPLETED`, `IdleReturnCoordinator` đếm `idle_return_park_sec` (mặc định `20s`), chọn 1 `PARK` trống trên `reported_active_map_id`, rồi gửi thẳng lệnh điều hướng đơn **`start_navigation`** qua MQTT (nếu có việc mới tới thì hủy lệnh về `PARK` ngay, không ghi rác vào bảng `Jobs`).

---

## 5. Luồng phụ tự tạo (`GENERAL` — Đã chốt chuẩn mới)
1. **4 Block nguyên tử & Lưu trữ tuyến tính (`Workflows` / `WorkflowSteps`):**
   - Chỉ gồm 4 step an toàn: **`MOVE` · `WAIT` · `NOTIFY` · `END`** (không cho nhét `SCAN` / `EVALUATE` / `PROCESS_DATA`).
   - Lưu tuần tự `Sequence = 1..N` (bước cuối là `END`); BE tự động nối `on_success: step + 1` và `on_error/on_timeout` → `END (FAILED)` khi gửi xuống Robot, không bắt người dùng cấu hình `transitions`.
2. **Cấu hình mặc định trên Template & Ghi đè tùy chọn khi chạy Job (`stepOverrides`):**
   - **`MOVE`:** Template lưu `target_mode` (`"RUNTIME"` | `"FIXED"` + `endpoint_id?`) và `max_speed?` (m/s, bỏ `speed_mode` & `obstacle_policy`). Khi chạy Job: bắt buộc truyền `endpointId` nếu `"RUNTIME"`, hoặc tùy chọn override nếu `"FIXED"`.
   - **`WAIT`:** Template lưu `duration_sec` mặc định. Khi chạy Job: `durationSec?` **optional** — nhập thì dùng giá trị mới, bỏ trống thì lấy mặc định từ Workflow.
   - **`NOTIFY`:** Template lưu `channel` (`SPEAKER_TTS` | `LIBRARIAN_ALERT` | `BOTH`) và `content` mặc định. Khi chạy Job: `content?` / `channel?` **optional** — nhập thì dùng giá trị mới, bỏ trống thì lấy mặc định từ Workflow.
   - **`END`:** `result_status: "SUCCEEDED"`, `message`.
3. **API chạy 1 bước (`POST /api/jobs`):**
   - `{ workflowId, robotId, mapId, name?, stepOverrides?: [{ sequence, endpointId?, maxSpeed?, durationSec?, channel?, content? }] }`.
   - BE kiểm tra `ACTIVE + ONLINE + LOCALIZED`, resolve `endpointId` trên `reported_active_map_id`, merge `stepOverrides` với giá trị mặc định của Workflow thành `JobSteps`, rồi gửi `steps[]` qua `start_workflow`. Kết thúc `COMPLETED` thì `IdleReturnCoordinator` đếm `idle_return_park_sec` về `PARK`.

---

## 6. Tổng hợp: Những Điểm Bất Hợp Lý & Cách Giải Quyết

### 6.1 Nhóm vấn đề chung & Luồng 1–2 (Đã chốt)

| STT | Điểm bất hợp lý (Hiện trạng) | Cách giải quyết chuẩn hóa | Trạng thái |
|---|---|---|---|
| **1** | **Dùng `scopeContext` kiểu JSON tự do + gọi 2 API (`create` → `start`) trên FE:** Dư thừa `map_id`/`floor_id`/`target` từ FE, dễ sai tên key (`target_shelves` vs `shelf_ids`), trộn input gốc với data resolve của BE. | **Bỏ `scopeContext` tự do khỏi API.** Tách 5 API Typed riêng (gọi 1 lần chạy luôn):<br/>- Dẫn sách: `POST /api/book-guidance/start` (`{ bookId, robotId }`) *(FE Web `/operations` dùng chung API này với Mobile)*<br/>- Dẫn khu vực: `POST /api/facility-guidance/start` (`{ endpointId, robotId }`)<br/>- Kiểm kê: `POST /api/inventory/jobs` (`{ robotId, mapId, shelfIds }`)<br/>- Tuần tra: `POST /api/patrol/jobs` (`{ robotId, mapId, endpointIds }`)<br/>- Sạc: `POST /api/charging/jobs` (`{ robotId, mapId }`)<br/>Riêng Custom `GENERAL` giữ `POST /api/jobs` với `{ workflowId, robotId, mapId, name?, stepOverrides }`. Cột `JOB.ScopeContext` trong DB chỉ lưu snapshot tham số đầu vào sạch để đối soát lịch sử. | Đã chốt |
| **2** | **Dẫn đến Sách chỉ lấy `StartEndpointId`:** `BookGuidanceRepository`, `MobileRepository`, `LiBotVoiceTools` bỏ qua `EndEndpointId` của `SHELF_ANCHOR`, có thể bắt robot đi vòng xa hơn. | Load cả `StartEndpointId` và `EndEndpointId` từ `SHELF_ANCHOR`, tính khoảng cách tới `session.Pose` và **chọn endpoint gần robot nhất**. | Đã chốt |
| **3** | **Mobile đọc câu start lệch nhịp + dễ chuyển sang Đánh giá khi chưa đọc xong TTS + `notifyText` dài:** Mobile tự đọc câu start hardcode trong khi xe đã chạy; `MOVE → NOTIFY → END` chạy liền không có khoảng dừng; `StartBookGuidanceAsync` & `JobController` ghép câu thông báo quá dài. | - Đổi chuỗi thành **`NOTIFY (start) → WAIT (start) → MOVE → NOTIFY (arrival) → WAIT (arrival) → END`** (`NOTIFY.content` & `WAIT.duration_sec` cấu hình được, vd `2–3s` đầu và `4s` cuối).<br/>- Rút gọn `notifyText` tới nơi thành `"Đã đến vị trí sách {BookTitle}."`.<br/>- Trên `Libbot_Mobile` (`useGuidanceAnnouncer.ts`): bỏ đọc `GUIDANCE_SPEECH_TEXTS.START` hardcode (tránh đọc 2 lần) và chỉ chuyển màn Đánh giá sau khi đọc xong TTS. | Đã chốt |
| **4** | **`speed_mode` & `obstacle_policy` enum cũ + template rác `MISPLACED_BOOK_DETECTION`:** `speed_mode` không thực sự chỉnh tốc độ Nav2; `obstacle_policy: "REROUTE"` thừa thãi vì Nav2 mặc định vốn đã tự né; `WorkflowTemplates.cs` còn template hardcode `Kệ A3`. | - Bỏ hẳn cả 2 enum `speed_mode` và `obstacle_policy` ở BE & Robot.<br/>- Bước `MOVE` chỉ truyền **`target`** + tùy chọn **`max_speed`** dạng số thực (`m/s`, mặc định chạy theo `EffectiveParams.max_linear_speed` & `ZONE` `SPEED_LIMIT`).<br/>- Xóa template `MISPLACED_BOOK_DETECTION`. | Đã chốt |

### 6.2 Nhóm vấn đề Luồng 3 (`BOOKSHELF_INVENTORY` — Đã chốt)

| STT | Điểm bất hợp lý (Hiện trạng) | Cách giải quyết chuẩn hóa | Trạng thái |
|---|---|---|---|
| **5** | **Vòng lặp `ADVANCE_INVENTORY_SCOPE` gọi ngược về BE + `_expand_inventory_workflow` thừa:** Robot giữ sẵn mảng `shelves[]` nhưng mỗi kệ lại gọi ngược về BE chỉ để tăng biến đếm; timeline UI khó đọc; tồn tại 2 cơ chế quét song song. | **BE trải phẳng từng kệ thành chuỗi bước tuyến tính** (`MOVE → SCAN → VERIFY_BOOK` cho Kệ `1..N`), bỏ hẳn `ADVANCE_INVENTORY_SCOPE`, vòng lặp `EVALUATE`, và `_expand_inventory_workflow` trong `workflow_engine.py`. | Đã chốt |
| **6** | **Lỗi 1 kệ làm sập toàn bộ Job:** Step `MOVE`, `SCAN`, `VERIFY_BOOK` đều nối `on_error`/`on_timeout` thẳng tới `END FAILED`. | Thêm nhánh `RECORD_SHELF_FAILURE` cho từng kệ để ghi nhận Kệ `i` lỗi vào báo cáo rồi **đi tiếp sang Kệ `i + 1`**. Chỉ `FAILED` nếu toàn bộ kệ lỗi. | Đã chốt |
| **7** | **Hardcode 2 tầng ở cả BE & Robot:** `InventoryWorkflowService.cs` bắt buộc `levelByNumber.Count == 2`; `ScanStep` báo cứng `"both shelf levels are visible"`. | Tham số hóa **`expected_levels`** theo số lượng `ShelfLevel` thực tế của kệ trong DB (`shelf.Levels.Count`, hiện tại là `2`, sẵn sàng mở rộng `3–4` tầng); `ScanStep` & `VERIFY_BOOK` dùng chung giá trị này thay cho check cứng 2 tầng/tiers. | Đã chốt |
| **8** | **Giao tiếp Robot → BE đi vòng qua MQTT RPC & token cũ:** `VERIFY_BOOK` qua `robot/rpc-request`; `inspect-frame` còn dùng `media_access_token()` cũ. | Chuyển `/api/workflow-data/inventory/inspect-frame` và `/api/workflow-data/inventory/actions` sang gọi **HTTP REST trực tiếp** bằng Robot Auth (`X-Robot-Id` / `X-Robot-Secret`). | Đã chốt |
| **9** | **Bug `NameError` ở `scan.py` + luồng upload `inventory/evidence` & validate `TiltDegrees (15–90)` thừa:** `_inspect_remote_frame` dùng biến `deadline` chưa khai báo; code cũ upload ảnh nghiêng kèm góc `15..90°` gây nặng mạng & storage. | Sửa `remaining` theo `timeout_sec` trong `_inspect_remote_frame`; **bỏ hẳn luồng upload ảnh `inventory/evidence` & `TiltDegrees`** khỏi kiểm kê, chỉ giữ cờ `is_tilted` và `missing_qr_books` cho gọn nhẹ. | Đã chốt |
| **10** | **`docker/inventory-vision` ẩn sách thiếu QR & chưa nhận tham số động:** `app.py` gọi `analyze_shelf_frame` với `include_missing_qr=False` (mất sạch `MISSING_QR`); BE `inspect-frame` & `/inspect` chưa nhận `threshold` và `expected_levels`. | Mở rộng `InspectFrameRequest` ở cả BE (`inspect-frame`) và `docker/inventory-vision` (`/inspect`) nhận thêm `threshold`, `expected_levels` và `include_missing_qr: true`. | Đã chốt |
| **11** | **Tự ý ghi đè `BookItems` ngay khi Robot đang quét:** `InventoryWorkflowService.cs` ép `applyImmediately = true` và `SaveShelfScanAndUpdateAsync` sửa `CurrentShelfLevelId` & `Status` ngay trong `VERIFY_BOOK` trước khi thủ thư kiểm tra. | `VERIFY_BOOK` chỉ đối soát **read-only** và ghi tạm vào `InventoryReportDetails` (`PENDING_REVIEW`). Chỉ khi thủ thư duyệt trên FE (theo **Kệ / Tầng / từng Item**) mới cập nhật `CurrentShelfLevelId` & `Status` trong `BookItems`, giữ nguyên `ExpectedShelfLevelId`. | Đã chốt |
| **12** | **Storage gắn cứng tên `S3` / `Patrol` (`IPatrolEvidenceStorage`, `S3CompatiblePatrolEvidenceStorage`) & `objectKey` khó đọc:** Gom chung ảnh vào `evidence/{date}/{jobId:N}_{evidenceId:N}.jpg`. | Chuẩn hóa interface chung **`IObjectStorageService`** (adapt linh hoạt nhiều Object Storage, hiện dùng **Cloudflare R2**) cho Map & Tuần tra (`patrol/{yyyy-MM-dd}/job-{jobId}/{sequence:02d}-{endpointSlug}_{evidenceId}.jpg`); bỏ hẳn upload R2 ở kiểm kê. | Đã chốt |
| **13** | **Nhét toàn bộ dữ liệu nghiệp vụ kiểm kê vào cột JSON `JobEvents.Data`:** Code cũ lưu `INVENTORY_SCAN`, `INVENTORY_TILT_OBSERVATION`, `INVENTORY_REPORT_REVIEW`, `INVENTORY_ACTION_IDEMPOTENCY` vào `JobEvents` rồi parse JSON trộn lại khi đọc báo cáo. | **Tách bạch vai trò bảng:** `JobEvents` chỉ làm **Execution / Audit Log** cho `JobStep`; toàn bộ dữ liệu kiểm kê đưa gọn về đúng 2 bảng **`InventoryReports`** + **`InventoryReportDetails`** (có `ReviewStatus` từng item, `IsTilted`, `MissingQrCount`), không cần thêm bảng `InventoryObservations`. | Đã chốt |

### 6.3 Nhóm vấn đề Luồng 4 (`LIBRARY_PATROL` — Đã chốt)

| STT | Điểm bất hợp lý (Hiện trạng) | Cách giải quyết chuẩn hóa | Trạng thái |
|---|---|---|---|
| **14** | **Vòng lặp `ADVANCE_PATROL_ENDPOINT` + `EVALUATE` & lỗi 1 điểm dừng cả tuyến:** Giống Luồng 3 cũ, Robot phải tự lặp và nếu `MOVE`/`CAPTURE_IMAGE` lỗi ở 1 điểm thì nhảy thẳng `END FAILED`. | **BE trải phẳng từng Điểm `1..N`** (`MOVE → CAPTURE_IMAGE`), thêm nhánh `RECORD_PATROL_FAILURE` để ghi nhận điểm lỗi rồi **đi tiếp sang điểm kế tiếp**. Template chỉ lưu 1 chu kỳ mẫu. | Đã chốt |
| **15** | **`PatrolObstacleMonitor` thừa trong `MoveStep`:** Khi chạy tuần tra, `MoveStep` bật monitor chụp/gửi `PATROL_OBSERVATION` dọc đường thay vì chỉ cần Nav2 tự né. | **Dọn bỏ `PatrolObstacleMonitor`** khỏi `MoveStep`; tuần tra chỉ cần Nav2 tự né vật cản khi di chuyển và chụp ảnh tại các điểm đã chọn. | Đã chốt |
| **16** | **5 action dư thừa trong `PatrolActionsController` + nhét dữ liệu tuần tra vào `JobEvents.Data`:** Sinh 5 action (`PATROL_SCOPE`, `BUILD_PATROL_COVERAGE_PLAN`, `CLASSIFY_PATROL_OBSERVATIONS`, `UPDATE_PATH_COVERAGE`, `GENERATE_PATROL_REPORT`) và lưu `PATROL_ENDPOINT_CAPTURE` / `PATROL_OBSERVATION` vào JSON `JobEvents.Data`; upload R2 lòng vòng (`upload-url`). | Dọn bỏ 5 action thừa; Robot đẩy ảnh thẳng `POST /api/workflow-data/patrol/evidence` (Robot Auth) lên Cloudflare R2 (`patrol/{yyyy-MM-dd}/job-{jobId}/{sequence:02d}-{endpointSlug}_{evidenceId}.jpg`) qua `IObjectStorageService` và lưu báo cáo chi tiết từng điểm vào bảng chuyên biệt **`PatrolReports`** + **`PatrolReportItems`** (`JobEvents` chỉ làm Execution Log). | Đã chốt |

### 6.4 Nhóm vấn đề Luồng 5 (`ROBOT_RETURN_AND_CHARGING` & `Idle Return to PARK` — Đã chốt)

| STT | Điểm bất hợp lý (Hiện trạng) | Cách giải quyết chuẩn hóa | Trạng thái |
|---|---|---|---|
| **17** | **Chặn tự động về sạc khi `has_auto_dock = false` (`LowBatteryChargingCoordinator.cs`):** Code kiểm tra `if (!capabilities.HasAutoDock) return;`, khiến robot phần cứng thật không bao giờ tự về sạc khi pin yếu. | **Bỏ điều kiện chặn `HasAutoDock`:** Xe vẫn tạo `Job` `ROBOT_RETURN_AND_CHARGING` chạy tới `CHARGER`, sau đó phát `NOTIFY` + SignalR `LibrarianNotification` để người ra cắm dây sạc. | Đã chốt |
| **18** | **Template Sạc còn `speed_mode`/`obstacle_policy` & `scopeContext` cũ:** Bấm tay gọi 2 bước qua `scopeContext`; `MOVE` truyền `speed_mode` thừa. | Bấm tay dùng `POST /api/charging/jobs` (`{ robotId, mapId }`); `MOVE` bỏ `speed_mode` & `obstacle_policy`. Giữ `ROBOT_RETURN_AND_CHARGING` có tạo `Job` (hiển thị tab `Việc` + giữ slot `CHARGER`), còn **`Idle Return to PARK` không tạo `Job`** (chỉ gửi `start_navigation`). | Đã chốt |

---

## 7. Kiến trúc Tổ chức & Lưu trữ Workflow 3 Tầng (Đã chốt)

| Tầng | Bảng / Thành phần | Vai trò với 5 Luồng `SYSTEM` | Vai trò với Luồng phụ `GENERAL` |
|---|---|---|---|
| **1. Khuôn mẫu** | `Workflows`, `WorkflowSteps` | `Workflows` lưu `Id`, `Code`, `Name`, `Description`, `Type = "SYSTEM"`, `Status`, `CreateAt`. `PlanBuilder` C# dựng `steps[]` gửi Robot (không dùng JSON `${...}` hay `transitions`).<br/>• **Luồng 1 & 2 (6 bước cố định):** Lưu thẳng vào `WorkflowSteps.Configuration` (`Step 1 NOTIFY`: `content`, `Step 2 WAIT`: `duration_sec`, `Step 3 MOVE`: `max_speed?`, `Step 4 NOTIFY`: `content_template`, `Step 5 WAIT`: `duration_sec`, `Step 6 END`) → thủ thư sửa trực tiếp trên UI mà không cần sửa code.<br/>• **Luồng 3, 4, 5:** `WorkflowSteps` lưu tóm tắt 1 chu kỳ mẫu để hiển thị UI; `PlanBuilder` trải phẳng theo `N` kệ / điểm lúc chạy. | Lưu định nghĩa thật `SequenceNo = 1..N` (`MOVE`, `WAIT`, `NOTIFY`, `END`) và `Configuration` JSON sạch (không `transitions`/`policy`). Khi tạo Job, BE merge với `stepOverrides` rồi tự nối `k → k + 1`. |
| **2. Phiên chạy** | `Jobs`, `JobSteps` | `Jobs` lưu metadata (`Name`, `RobotId`, `MapId`, `Status`, `ScopeContext` chỉ giữ snapshot input sạch). `JobSteps` lưu **danh sách bước đã trải phẳng & resolve tọa độ** (theo từng Kệ / Điểm) để tab `Việc` trên FE hiển thị tiến độ chính xác. | `Jobs` & `JobSteps` lưu danh sách bước tuyến tính đã merge `stepOverrides` và resolve tọa độ sẵn gửi Robot. |
| **3. Log & Báo cáo** | `JobEvents`, `InventoryReports*`, `PatrolReports*` | **`JobEvents`** chỉ làm Execution / Audit Log. Dữ liệu nghiệp vụ tách riêng sang **`InventoryReports` + `InventoryReportDetails`** (Luồng 3) và **`PatrolReports` + `PatrolReportItems`** (Luồng 4, ảnh R2 qua `IObjectStorageService`). `Idle Return to PARK` không tạo `Job`. | **`JobEvents`** ghi Execution / Audit Log của các bước thực thi. |
