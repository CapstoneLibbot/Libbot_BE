# Đặc tả Chi tiết E2E & Giao tiếp Dữ liệu 5 Luồng Hệ thống LiBot

> Tài liệu đặc tả **chuẩn thiết kế E2E đã triển khai cho toàn bộ 5 Luồng chính (`SYSTEM`) + Luồng phụ (`GENERAL`)** (cùng `Idle Return to PARK`) giữa **FE / Mobile / Voice ↔ BE ↔ EMQX ↔ Robot**, và tổng hợp đầy đủ **18 điểm bất hợp lý từ code cũ kèm cách giải quyết chuẩn hóa** tại **Mục 6**.

---

## 0. Kênh Giao tiếp Chuẩn Chung

| Chiều giao tiếp | Giao thức | Endpoint / Topic | Dữ liệu chính |
|---|---|---|---|
| **FE / Mobile → BE** | HTTP REST (JWT) | `/api/book-guidance/start`, `/api/facility-guidance/start`, `/api/workflow-jobs/{inventory\|patrol\|charging\|general}`, `/api/jobs` | Khởi tạo & kích hoạt Job trên `robotId` + `mapId` (`ACTIVE + ONLINE + LOCALIZED`). |
| **BE → Robot** | EMQX MQTT (`QoS 1`) | `libot/v1/robots/{robot_id}/backend/command` | `preflight_workflow`, `start_workflow` (`job_id`, `workflow_type`, `steps[]`), `start_auto_charge`, `cancel_workflow`, `start_navigation`. |
| **Robot → BE** | EMQX MQTT (`QoS 1`) | `libot/v1/robots/{robot_id}/robot/event` | `job.execution.state` (`ACCEPTED`, `RUNNING`, `STEP_COMPLETED`, `STEP_FAILED`), `job.execution.completed` (`SUCCEEDED`, `FAILED`, `CANCELLED`). |
| **Robot → BE** | EMQX MQTT (`QoS 0`) | `libot/v1/robots/{robot_id}/robot/telemetry` | `pose`, `twist`, `battery`, `isCharging`, `localizationState`, `navigationState`, `activeGoalId`, `plannedPath`, `activeMapId`. |
| **Robot → BE** | HTTP REST | `/api/workflow-data/inventory/*`, `/api/workflow-data/patrol/*` | `inspect-frame`, `VERIFY_BOOK` (`inventory/actions`), `patrol/evidence`. |
| **BE → FE / Mobile** | SignalR (`/robotHub`) | `JobStepChanged`, `JobStatusChanged`, `RobotTelemetryUpdated`, `PATROL_COMPLETED`, `LibrarianNotification` | Cập nhật timeline bước, phát TTS trên Mobile (`NOTIFY` + `SPEAKER_TTS`), cập nhật vị trí robot 5 Hz. |

---

## 1. Luồng 1 & 2 (Đã chuẩn hóa): Dẫn đến Sách (`SEARCH_AND_GUIDE_TO_BOOK`) & Dẫn đến Khu vực (`SEARCH_AND_GUIDE_TO_FACILITY`)

### 1.1 Luồng chạy chuẩn giữa các bên

```mermaid
sequenceDiagram
    participant UI as FE (/operations) / Mobile / Voice Agent
    participant BE as Libbot_BE
    participant MQTT as EMQX
    participant RB as Robot (ROS2/Nav2)

    UI->>BE: FE & Mobile: POST /api/book-guidance/start | /api/facility-guidance/start<br/>Voice MCP: search_books / search_locations -> start_book_guidance / start_location_guidance
    Note over BE: Kiểm tra ACTIVE+ONLINE+LOCALIZED<br/>Đọc cấu hình Bước 1..5 từ WORKFLOW_STEP; chọn endpoint gần session.Pose nhất
    BE->>MQTT: command: start_workflow (steps: NOTIFY -> WAIT -> MOVE -> NOTIFY -> WAIT -> END [nhánh lỗi -> END 7])
    MQTT->>RB: Nhận steps[]
    RB->>BE: event job.execution.state (STEP_COMPLETED: NOTIFY start, content từ Bước 1)
    BE-->>UI: SignalR JobStepChanged -> Mobile đọc TTS câu mời đi theo (fallback getJobProgress nếu lỡ SignalR)
    Note over RB: WAIT (Bước 2: duration_sec cấu hình trên Workflow, mặc định 2s)
    RB->>BE: event job.execution.state (STEP_COMPLETED: MOVE)
    RB->>BE: event job.execution.state (STEP_COMPLETED: NOTIFY arrival, channel="SPEAKER_TTS", message từ Bước 4)
    BE-->>UI: SignalR JobStepChanged -> Mobile đọc TTS thông báo tới nơi
    Note over RB: WAIT (Bước 5: duration_sec cấu hình trên Workflow, mặc định 4s)
    RB->>BE: event job.execution.completed (status="SUCCEEDED")
    BE-->>UI: SignalR JobStatusChanged (status="COMPLETED")
    Note over BE: Mobile chuyển màn Đánh giá; BE bắt đầu đếm idle_return_park_sec
```

### 1.2 Cấu hình Workflow & Dữ liệu chạy thực tế
- **Template lưu trong DB (`WORKFLOW_STEP` — đủ 7 bước chuẩn):**
  1. `NOTIFY` *(bắt đầu)*: `{ channel: "SPEAKER_TTS", content: "Mời bạn đi theo tôi." }`
  2. `WAIT` *(trước khi chạy)*: `{ duration_sec: 2 }`
  3. `MOVE`: `{ target: "${endpoint}", max_speed?: number (m/s) }`
  4. `NOTIFY` *(tới nơi — hỗ trợ Placeholder)*:
     - Sách (`SEARCH_AND_GUIDE_TO_BOOK`): `{ channel: "SPEAKER_TTS", content: "Đã đến vị trí sách {BookTitle}, sách nằm ở {ShelfName}, ngăn {LevelNumber}." }`
     - Khu vực (`SEARCH_AND_GUIDE_TO_FACILITY`): `{ channel: "SPEAKER_TTS", content: "Đã đến {FacilityName}." }`
  5. `WAIT` *(sau khi tới nơi)*: `{ duration_sec: 4 }`
  6. `END` *(thành công)*: `{ result_status: "SUCCEEDED", message }`
  7. `END` *(thất bại)*: `{ result_status: "FAILED", message }` *(mọi nhánh `on_error` / `on_timeout` trỏ về Bước 7)*.
- **Cơ chế áp dụng tham số khi chạy Nhiệm vụ (`Job`):**
  - Cả **Voice (`LiBotVoiceTools`)**, **Mobile (`BookGuidanceService` / `FacilityGuidanceService` qua `GuidanceWireDocument.Prepare`)** và **Web (`JobController`)** đều đọc các tham số mặc định từ template trong DB (`NOTIFY` Bước 1, `WAIT` Bước 2 & 5, `MOVE.max_speed` Bước 3, và `NOTIFY` Bước 4).
  - Khi chạy nhiệm vụ, hệ thống **chỉ cần truyền đích đến** (`bookId` / `facilityId` / `endpointId` / `target`); nếu không truyền override cho `WAIT`/`NOTIFY`, hệ thống tự lấy giá trị từ Workflow và **thay thế các placeholder** `{BookTitle}`, `{ShelfName}`, `{LevelNumber}`, `{FacilityName}` bằng dữ liệu thực tế (nếu thủ thư sửa Bước 4 thành câu riêng trên UI thì đọc đúng câu đã sửa).
- **FE Web (`/operations`) & Mobile thủ công → BE:**
  - Dẫn đến sách: `POST /api/book-guidance/start` (`{ bookId, robotId }`)
  - Dẫn đến khu vực: `POST /api/facility-guidance/start` (`{ facilityId | endpointId, robotId }`)
- **Voice Agent (`Libbot_Voice` ↔ `LiBotVoiceTools.cs` qua MCP):**
  1. `search_books(query, robotId)` / `search_locations(query, robotId)` → đối chiếu `ActiveMapId` / `ActiveFloorId` của robot.
  2. `start_book_guidance(bookId, robotId, query)` / `start_location_guidance(endpointId, robotId, query)` → tạo `Job`, dựng plan 7 bước từ DB template và đẩy `start_workflow`.
- **Robot → BE → Mobile:**
  - Thân xe không có loa nên cả 2 bước `NOTIFY` đều được `NotifyStep` skip phần cứng (`delivery: "skipped"`) và phát `STEP_COMPLETED` (`stepType = "NOTIFY"`, `channel = "SPEAKER_TTS"`, `message`) → BE đẩy SignalR `JobStepChanged` → `Libbot_Mobile` đọc TTS qua loa điện thoại/tablet.
  - Trên Mobile, `useGuidanceExecutionTracking` tự đồng bộ và phát lại `NOTIFY` đã hoàn tất từ `getJobProgress` nếu màn hình mount sau khi Bước 1 đã chạy xong, đồng thời giữ TTS thông báo không bị ngắt khi đóng voice modal.

---

## 2. Luồng 3 (Đã chuẩn hóa): Kiểm kê Kệ sách (`BOOKSHELF_INVENTORY`)

### 2.1 Luồng chạy & Dữ liệu gửi/nhận chuẩn
1. **FE Web (`/operations` hoặc `/tasks/create`) → BE (1 bước duy nhất):** `POST /api/workflow-jobs/inventory` (`{ robotId, mapId, shelfIds: Guid[], name? }`).
   - BE kiểm tra `ACTIVE + ONLINE + LOCALIZED`, mọi kệ thuộc `shelfIds` phải có `SHELF_ANCHOR` trên `reported_active_map_id`, rồi lấy `start_endpoint`, `end_endpoint` và `expected_levels` (**số lượng `ShelfLevel` của kệ trong DB**, tức `shelf.Levels.Count`).
2. **BE → Robot (`start_workflow` — trải phẳng từng kệ 1..N):**
   - Với mỗi Kệ `i` (`i = 1..N`), BE sinh chuỗi step nối tiếp nhau:
     - **Step `MOVE`:** `{ id, type: "MOVE", params: { target: start_endpoint, max_speed?: number (m/s) }, transitions: { on_success: "SCAN", on_error: "RECORD_SHELF_FAILURE", on_timeout: "RECORD_SHELF_FAILURE" } }`.
     - **Step `SCAN`:** `{ id, type: "SCAN", params: { shelf_id, shelf_code, start_endpoint, end_endpoint, expected_levels, shelf_clearance_m, book_detect_conf_threshold }, outputs: { scanned_items, missing_qr_books } }`.
       - Dọc kệ, `ScanStep._sweep_and_scan_shelf()` chụp ảnh gốc trên Pi (`raw_image_base64`), gửi tiến độ segment qua MQTT và gọi **HTTP REST** `POST /api/workflow-data/inventory/inspect-frame` *(Robot Auth)* với `{ image_base64, threshold, expected_levels, include_missing_qr: true, with_overlay: false }` → BE forward sang sidecar **`docker/inventory-vision`** (`POST /inspect`).
       - Sidecar trả về `{ status, tiers, books[], summary, inference_ms }`. Nếu thiếu tầng so với `expected_levels` hoặc lỗi góc nhìn/timeout → hủy số liệu dở dang của Kệ `i`, nhảy sang `RECORD_SHELF_FAILURE`.
       - **Không upload ảnh bằng chứng (`evidence`) lên R2:** Chỉ giữ dữ liệu nhẹ `scanned_items: [{ qr_code, level_number, is_tilted }]` và `missing_qr_books: [{ level_number, is_tilted }]`.
     - **Step `PROCESS_DATA` (`VERIFY_BOOK`):** Gọi **HTTP REST trực tiếp** `POST /api/workflow-data/inventory/actions` để BE đối soát **read-only** với `BookItems` & `ShelfLevel` (`AVAILABLE` / `MISPLACED` / `UNKNOWN`) và ghi tạm vào **`InventoryReportDetails`** (`ReviewStatus = Pending`, kèm `IsTilted` & số `missing_qr` theo tầng) — **không cập nhật `BookItems` ngay** — rồi đi tiếp sang Kệ `i + 1`.
     - **Step `PROCESS_DATA` (`RECORD_SHELF_FAILURE`):** Ghi nhận Kệ `i` bị `FAILED` + lý do vào báo cáo (và ghi log vào `JobEvents`), rồi đi tiếp sang Kệ `i + 1`.
   - **Step `END`:** `SUCCEEDED` nếu có ≥ 1 kệ đối soát xong; `FAILED` nếu toàn bộ kệ lỗi.
3. **Khi chạy xong luồng → Báo cáo & Duyệt trên FE Web:**
   - Robot gửi `job.execution.completed` → BE chốt `InventoryReport` (`PENDING_REVIEW`), tính `MISSING` cho các kệ quét thành công nhưng thiếu QR, phát SignalR `JobStatusChanged` và bắt đầu đếm `idle_return_park_sec`.
   - Thủ thư xem báo cáo phân cấp **Kệ → Tầng → Item** (`GET /api/workflow-data/inventory/reports/{jobId}`) và duyệt áp dụng theo từng Kệ / Tầng / Item để cập nhật `CurrentShelfLevelId` & `Status` trong `BookItems` (giữ nguyên `ExpectedShelfLevelId`).
4. **Lưu trữ Workflow & Hiển thị UI:**
   - Trên DB (`WORKFLOW_STEP`), Luồng 3 lưu sơ đồ chu kỳ mẫu (hiển thị **chỉ đọc** phần điều phối hệ thống trên `WorkflowDetail`). Khi tạo Job, BE trải phẳng theo `N` kệ; tab `Việc` trên `/operations` gom nhóm tiến độ theo từng Kệ.

---

## 3. Luồng 4 (Đã chuẩn hóa): Tuần tra (`LIBRARY_PATROL`)
1. **FE Web (`/operations` hoặc `/tasks/create`) → BE (1 bước duy nhất):** `POST /api/workflow-jobs/patrol` (`{ robotId, mapId, name, description?, endpointIds: Guid[] }`).
   - BE kiểm tra `ACTIVE + ONLINE + LOCALIZED`, tạo `Job` + `PatrolReport` + `PatrolReportItems` (`1..N`), rồi trải phẳng `steps[]` gửi 1 lần xuống Robot.
2. **BE → Robot (`start_workflow` — trải phẳng từng Điểm 1..N):**
   - **Step `MOVE`:** `{ id, type: "MOVE", params: { target: endpoint_i, max_speed?: number (m/s) } }` — Nav2 tự né vật cản.
   - **Step `CAPTURE_IMAGE`:** Chụp ảnh JPEG tại Điểm `i` và đẩy thẳng lên **HTTP REST** `POST /api/workflow-data/patrol/evidence` *(Robot Auth)* → BE upload lên **Object Storage (Cloudflare R2 qua `IObjectStorageService`)** theo đường dẫn `patrol/{yyyy-MM-dd}/job-{jobId}/{sequence:02d}-{endpointSlug}_{evidenceId}.jpg`, lưu vào **`PatrolReportItems`** (`Status = CAPTURED`, `ObjectKey`, `CapturedAtUtc`) rồi đi tiếp Điểm `i + 1`.
   - **Step `PROCESS_DATA` (`RECORD_PATROL_FAILURE`):** Ghi nhận Điểm `i` bị `FAILED` + `failureReason` vào `PatrolReportItems`, rồi đi tiếp Điểm `i + 1`.
   - **Step `END`:** `SUCCEEDED` nếu có ≥ 1 điểm chụp xong; `FAILED` nếu toàn bộ điểm lỗi.
3. **Kết thúc Job → Báo cáo & Giao diện UI (`GET /api/workflow-data/patrol/reports/{jobId}`):**
   - Robot gửi `job.execution.completed` → BE chốt `PatrolReports` (`COMPLETED|PARTIAL|FAILED`), phát SignalR `JobStatusChanged` & `PATROL_COMPLETED` và đếm `idle_return_park_sec` về `PARK` trống.
   - UI xem từ Tổng quan (tên nhiệm vụ, tầng/map, robot, tỷ lệ chụp `4/5 điểm`, trạng thái) đến Chi tiết (KPI + từng card điểm kèm ảnh từ R2 qua `.../download-url` hoặc `failureReason`).

---

## 4. Luồng 5 (Đã chuẩn hóa): Về điểm sạc (`ROBOT_RETURN_AND_CHARGING`) & Đỗ chờ (`Idle Return to PARK`)
1. **`ROBOT_RETURN_AND_CHARGING` (Có tạo `Job`):**
   - **Kích hoạt:** Thủ công qua `POST /api/workflow-jobs/charging` (`{ robotId, mapId }`) hoặc tự động từ `LowBatteryChargingCoordinator` khi `battery <= battery_low_pct` và `isCharging == false` (Hysteresis `+5%`, preemption ở bước an toàn, Charger Queue đưa xe sau về `PARK` trống khi `CHARGER` bận).
   - **Không bị chặn bởi `has_auto_dock = false`:** Xe vẫn tạo `Job` chạy tới `CHARGER` đứng chờ người cắm sạc.
   - **BE → Robot (`start_workflow`):** `1. MOVE` (`charger_endpoint`, `max_speed?`) → `2. NOTIFY` (`SPEAKER_TTS`: `"Robot đã đến điểm sạc. Vui lòng kết nối bộ sạc."` + SignalR `LibrarianNotification`) → `3. END`.
2. **`Idle Return to PARK` (Không tạo `Job`):**
   - `IdleReturnCoordinator.ScheduleIdleReturn` được kích hoạt sau khi Job hoàn thành **hoặc ngay khi robot chuyển sang trạng thái `LOCALIZED`** (lúc mới bật máy hoặc vừa áp dụng map mới) nếu không có Job `Pending`/`Running` và không đang sạc (`!session.IsCharging`).
   - Sau `idle_return_park_sec` (mặc định `20s`), chọn 1 `PARK` trống trên `reported_active_map_id` và gửi thẳng lệnh điều hướng đơn **`start_navigation`** qua MQTT (bị hủy ngay nếu có Job mới hoặc Auto-Charge).

---

## 5. Luồng phụ tự tạo (`GENERAL` — Đã chuẩn hóa)
1. **4 Block nguyên tử & Lưu trữ tuyến tính (`WORKFLOW` / `WORKFLOW_STEP`):**
   - Chỉ gồm 4 step an toàn: **`MOVE` · `WAIT` · `NOTIFY` · `END`** (không cho nhét `SCAN` / `EVALUATE` / `PROCESS_DATA`).
   - Lưu tuần tự `SequenceNo = 1..N` (bước cuối là `END`); BE tự động nối `on_success: step + 1` và `on_error/on_timeout` → `END (FAILED)` khi dựng plan gửi Robot (`WorkflowPlanBuilder.BuildGeneralPlan`).
2. **Cấu hình mặc định trên Workflow & Ghi đè động khi tạo Nhiệm vụ (`stepOverrides`):**
   - **`MOVE`:** Workflow lưu `target_mode` (`"RUNTIME"` | `"FIXED"` + `endpoint_id?`) và `max_speed?` (m/s). Khi tạo Job: bắt buộc truyền `endpointId` nếu `"RUNTIME"`, tùy chọn override nếu `"FIXED"`, và tùy chọn `maxSpeed?`.
   - **`WAIT`:** Workflow lưu `duration_sec` mặc định. Khi tạo Job: `durationSec?` **optional** — nhập thì dùng giá trị mới, bỏ trống thì lấy mặc định từ Workflow.
   - **`NOTIFY`:** Workflow lưu `channel` (`SPEAKER_TTS` | `LOG` | `LIBRARIAN_ALERT`) và `content` mặc định. Khi tạo Job: `channel?` & `content?` **optional** — nhập thì dùng giá trị mới, bỏ trống thì lấy mặc định từ Workflow.
   - **`END`:** `result_status: "SUCCEEDED"`, `message`.
3. **API chạy 1 bước (`POST /api/workflow-jobs/general` — `TypedWorkflowJobsController.StartGeneralJob`):**
   - Payload: `{ workflowId, robotId, mapId, name?, description?, stepOverrides?: [{ sequence, endpointId?, maxSpeed?, durationSec?, channel?, content? }] }`.
   - BE kiểm tra `ACTIVE + ONLINE + LOCALIZED`, resolve `endpointId` trên `reported_active_map_id`, merge `stepOverrides` với giá trị mặc định của Workflow thành `JobSteps`, rồi gửi `steps[]` qua `start_workflow`. Kết thúc `COMPLETED` thì `IdleReturnCoordinator` đếm `idle_return_park_sec` về `PARK`.

---

## 6. Tổng hợp: Những Điểm Bất Hợp Lý & Cách Giải Quyết

### 6.1 Nhóm vấn đề chung & Luồng 1–2 (Đã chốt)

| STT | Điểm bất hợp lý (Hiện trạng) | Cách giải quyết chuẩn hóa | Trạng thái |
|---|---|---|---|
| **1** | **Dùng `scopeContext` kiểu JSON tự do + gọi 2 API (`create` → `start`) trên FE:** Dư thừa `map_id`/`floor_id`/`target` từ FE, dễ sai tên key (`target_shelves` vs `shelf_ids`), trộn input gốc với data resolve của BE. | **Bỏ `scopeContext` tự do khỏi API.** Dùng các API Typed riêng (gọi 1 lần chạy luôn):<br/>- Dẫn sách: `POST /api/book-guidance/start` (`{ bookId, robotId }`)<br/>- Dẫn khu vực: `POST /api/facility-guidance/start` (`{ facilityId \| endpointId, robotId }`)<br/>- Kiểm kê: `POST /api/workflow-jobs/inventory` (`{ robotId, mapId, shelfIds, name? }`)<br/>- Tuần tra: `POST /api/workflow-jobs/patrol` (`{ robotId, mapId, name, endpointIds }`)<br/>- Sạc: `POST /api/workflow-jobs/charging` (`{ robotId, mapId }`)<br/>- Custom `GENERAL`: `POST /api/workflow-jobs/general` (`{ workflowId, robotId, mapId, name?, stepOverrides }`). | Đã hoàn tất |
| **2** | **Dẫn đến Sách chỉ lấy `StartEndpointId`:** `BookGuidanceRepository`, `MobileRepository`, `LiBotVoiceTools` bỏ qua `EndEndpointId` của `SHELF_ANCHOR`, có thể bắt robot đi vòng xa hơn. | Load cả `StartEndpointId` và `EndEndpointId` từ `SHELF_ANCHOR`, tính khoảng cách tới `session.Pose` và **chọn endpoint gần robot nhất**. | Đã hoàn tất |
| **3** | **Mobile đọc câu start lệch nhịp + dễ chuyển sang Đánh giá khi chưa đọc xong TTS + `notifyText` cứng:** Mobile tự đọc câu start hardcode trong khi xe đã chạy; `MOVE → NOTIFY → END` chạy liền không có khoảng dừng; DB vẫn giữ 4 bước cũ và câu Bước 4 tĩnh. | - Đồng bộ DB `WORKFLOW_STEP` sang **7 bước chuẩn** (`NOTIFY → WAIT → MOVE → NOTIFY → WAIT → END` + `END FAILED`).<br/>- Bước 4 dùng **placeholder** (`{BookTitle}`, `{ShelfName}`, `{LevelNumber}`, `{FacilityName}`) để mặc định đọc đủ tên sách/kệ/ngăn hoặc tên khu vực, đồng thời áp dụng ngay nếu thủ thư chỉnh sửa trên UI cho cả Voice, Mobile và Web.<br/>- Mobile bỏ đọc `START` hardcode, tự replay `NOTIFY` bị lỡ từ `getJobProgress`, và chỉ chuyển màn Đánh giá sau khi đọc xong TTS. | Đã hoàn tất |
| **4** | **`speed_mode` & `obstacle_policy` enum cũ + template rác `MISPLACED_BOOK_DETECTION`:** `speed_mode` không thực sự chỉnh tốc độ Nav2; `obstacle_policy: "REROUTE"` thừa thãi vì Nav2 mặc định vốn đã tự né. | Bỏ hẳn `speed_mode` và `obstacle_policy`; bước `MOVE` chỉ truyền `target` + tùy chọn `max_speed` (`m/s`). Xóa template rác. | Đã hoàn tất |

### 6.2 Nhóm vấn đề Luồng 3 (`BOOKSHELF_INVENTORY` — Đã chốt)

| STT | Điểm bất hợp lý (Hiện trạng) | Cách giải quyết chuẩn hóa | Trạng thái |
|---|---|---|---|
| **5** | **Vòng lặp `ADVANCE_INVENTORY_SCOPE` gọi ngược về BE + `_expand_inventory_workflow` thừa:** Robot giữ sẵn mảng `shelves[]` nhưng mỗi kệ lại gọi ngược về BE chỉ để tăng biến đếm. | **BE trải phẳng từng kệ thành chuỗi bước tuyến tính** (`MOVE → SCAN → VERIFY_BOOK` cho Kệ `1..N`), bỏ hẳn vòng lặp ngược về BE khi thực thi. | Đã hoàn tất |
| **6** | **Lỗi 1 kệ làm sập toàn bộ Job:** Step `MOVE`, `SCAN`, `VERIFY_BOOK` đều nối `on_error`/`on_timeout` thẳng tới `END FAILED`. | Thêm nhánh `RECORD_SHELF_FAILURE` cho từng kệ để ghi nhận Kệ `i` lỗi vào báo cáo rồi **đi tiếp sang Kệ `i + 1`**. Chỉ `FAILED` nếu toàn bộ kệ lỗi. | Đã hoàn tất |
| **7** | **Hardcode 2 tầng ở cả BE & Robot:** `InventoryWorkflowService.cs` bắt buộc `levelByNumber.Count == 2`. | Tham số hóa **`expected_levels`** theo số lượng `ShelfLevel` thực tế của kệ trong DB (`shelf.Levels.Count`). | Đã hoàn tất |
| **8** | **Giao tiếp Robot → BE đi vòng qua MQTT RPC & token cũ:** `VERIFY_BOOK` qua `robot/rpc-request`; `inspect-frame` dùng token cũ. | Chuyển `/api/workflow-data/inventory/inspect-frame` và `/api/workflow-data/inventory/actions` sang **HTTP REST trực tiếp** bằng Robot Auth (`X-Robot-Id` / `X-Robot-Secret`). | Đã hoàn tất |
| **9** | **Bug `NameError` ở `scan.py` + luồng upload `inventory/evidence` & `TiltDegrees` thừa:** Code cũ upload ảnh nghiêng kèm góc `15..90°` gây nặng mạng & storage. | Sửa `remaining` theo `timeout_sec` trong `_inspect_remote_frame`; **bỏ hẳn luồng upload ảnh `inventory/evidence` & `TiltDegrees`**, chỉ giữ `is_tilted` và `missing_qr_books`. | Đã hoàn tất |
| **10** | **`docker/inventory-vision` ẩn sách thiếu QR & chưa nhận tham số động:** `app.py` gọi với `include_missing_qr=False`. | Mở rộng `InspectFrameRequest` ở cả BE và `docker/inventory-vision` nhận `threshold`, `expected_levels` và `include_missing_qr: true`. | Đã hoàn tất |
| **11** | **Tự ý ghi đè `BookItems` ngay khi Robot đang quét:** `SaveShelfScanAndUpdateAsync` sửa `CurrentShelfLevelId` & `Status` trước khi thủ thư kiểm tra. | `VERIFY_BOOK` chỉ đối soát **read-only** vào `InventoryReportDetails` (`PENDING_REVIEW`). Chỉ khi thủ thư duyệt trên FE mới cập nhật `CurrentShelfLevelId` & `Status` trong `BookItems` (giữ nguyên `ExpectedShelfLevelId`). | Đã hoàn tất |
| **12** | **Storage gắn cứng tên `S3` / `Patrol` & `objectKey` khó đọc.** | Chuẩn hóa interface chung **`IObjectStorageService`** (Cloudflare R2) cho Map & Tuần tra (`patrol/{yyyy-MM-dd}/job-{jobId}/{sequence:02d}-{endpointSlug}_{evidenceId}.jpg`); bỏ upload R2 ở kiểm kê. | Đã hoàn tất |
| **13** | **Nhét toàn bộ dữ liệu nghiệp vụ kiểm kê vào cột JSON `JobEvents.Data`.** | `JobEvents` chỉ làm **Execution / Audit Log** cho `JobStep`; dữ liệu kiểm kê đưa về **`InventoryReports` + `InventoryReportDetails`**. | Đã hoàn tất |

### 6.3 Nhóm vấn đề Luồng 4 (`LIBRARY_PATROL` — Đã chốt)

| STT | Điểm bất hợp lý (Hiện trạng) | Cách giải quyết chuẩn hóa | Trạng thái |
|---|---|---|---|
| **14** | **Vòng lặp `ADVANCE_PATROL_ENDPOINT` & lỗi 1 điểm dừng cả tuyến.** | **BE trải phẳng từng Điểm `1..N`** (`MOVE → CAPTURE_IMAGE`), thêm nhánh `RECORD_PATROL_FAILURE` để ghi nhận điểm lỗi rồi **đi tiếp sang điểm kế tiếp**. | Đã hoàn tất |
| **15** | **`PatrolObstacleMonitor` thừa trong `MoveStep`.** | **Dọn bỏ `PatrolObstacleMonitor`** khỏi `MoveStep`; tuần tra chỉ dùng Nav2 tự né vật cản. | Đã hoàn tất |
| **16** | **5 action dư thừa trong `PatrolActionsController` + nhét dữ liệu tuần tra vào `JobEvents.Data`.** | Dọn bỏ 5 action thừa; Robot đẩy ảnh thẳng `POST /api/workflow-data/patrol/evidence` lên Cloudflare R2 qua `IObjectStorageService` và lưu báo cáo chi tiết vào **`PatrolReports` + `PatrolReportItems`**. | Đã hoàn tất |

### 6.4 Nhóm vấn đề Luồng 5 (`ROBOT_RETURN_AND_CHARGING` & `Idle Return to PARK` — Đã chốt)

| STT | Điểm bất hợp lý (Hiện trạng) | Cách giải quyết chuẩn hóa | Trạng thái |
|---|---|---|---|
| **17** | **Chặn tự động về sạc khi `has_auto_dock = false` (`LowBatteryChargingCoordinator.cs`).** | **Bỏ điều kiện chặn `HasAutoDock`:** Xe vẫn tạo `Job` chạy tới `CHARGER`, sau đó phát `NOTIFY` + SignalR `LibrarianNotification` để người ra cắm sạc. | Đã hoàn tất |
| **18** | **Template Sạc còn `speed_mode`/`obstacle_policy` & `Idle Return to PARK` chỉ chạy sau Job.** | Bấm tay dùng `POST /api/workflow-jobs/charging`; bỏ `speed_mode`/`obstacle_policy`. **`Idle Return to PARK` không tạo `Job`**, và được kích hoạt cả sau khi Job hoàn thành lẫn khi robot vừa **`LOCALIZED`** (lúc bật máy hoặc đổi map) mà chưa sạc/chưa có Job. | Đã hoàn tất |

---

## 7. Kiến trúc Tổ chức & Lưu trữ Workflow 3 Tầng (Đã chuẩn hóa)

| Tầng | Bảng / Thành phần | Vai trò với 5 Luồng `SYSTEM` | Vai trò với Luồng phụ `GENERAL` |
|---|---|---|---|
| **1. Khuôn mẫu** | `WORKFLOW`, `WORKFLOW_STEP` | `WORKFLOW` lưu `id`, `code`, `name`, `description`, `type = "SYSTEM"`, `status`, `create_at` (trả về `createdAt` trên API `WorkflowResponse`).<br/>• **Luồng 1 & 2 (7 bước chuẩn trong DB):** `1. NOTIFY` (mở đầu) → `2. WAIT` (`2s`) → `3. MOVE` (`max_speed?`) → `4. NOTIFY` (tới nơi với placeholder `{BookTitle}`, `{ShelfName}`, `{LevelNumber}`, `{FacilityName}`) → `5. WAIT` (`4s`) → `6. END` (Thành công) & `7. END` (Thất bại). Thủ thư chỉnh trực tiếp tham số trên UI; cả Voice, Mobile và Web đều tự áp dụng.<br/>• **Luồng 3, 4, 5:** `WORKFLOW_STEP` lưu cấu trúc chuẩn để hiển thị sơ đồ (khối điều phối nội bộ chỉ đọc); `WorkflowPlanBuilder` trải phẳng theo `N` kệ / điểm lúc chạy. | Lưu định nghĩa thật `sequence_no = 1..N` (`MOVE`, `WAIT`, `NOTIFY`, `END`) với giá trị mặc định ngay trên Workflow (`MOVE` hỗ trợ `target_mode = "RUNTIME" \| "FIXED"`). Khi tạo Job qua `POST /api/workflow-jobs/general`, BE merge `stepOverrides` với mặc định của Workflow rồi tự nối `k → k + 1`. |
| **2. Phiên chạy** | `JOB`, `JOB_TASK` / `TASK_STEP` | `JOB` lưu metadata (`name`, `robot_id`, `map_id`, `status`, `scope_context` snapshot). Các bước đã trải phẳng & resolve tọa độ được lưu để tab `Việc` trên FE hiển thị tiến độ chính xác. | Lưu danh sách bước tuyến tính đã merge `stepOverrides` và resolve tọa độ sẵn gửi Robot. |
| **3. Log & Báo cáo** | `JobEvents`, `InventoryReports*`, `PatrolReports*` | **`JobEvents`** chỉ làm Execution / Audit Log. Dữ liệu nghiệp vụ tách riêng sang **`InventoryReports` + `InventoryReportDetails`** (Luồng 3) và **`PatrolReports` + `PatrolReportItems`** (Luồng 4, ảnh R2 qua `IObjectStorageService`). `Idle Return to PARK` không tạo `Job`. | **`JobEvents`** ghi Execution / Audit Log của các bước thực thi. |
