# Kế hoạch Triển khai Chi tiết: Chuẩn hóa 5 Luồng Chính & Luồng Phụ (`GENERAL`)

> **Tài liệu đặc tả chuẩn:** [five_workflows_spec.md](file:///Users/mac/Projects/captones/Libbot_BE/docs/five_workflows_spec.md)
> **Nguyên tắc cốt lõi:** Triển khai theo đúng thứ tự **AI Sidecar (`docker/inventory-vision`) & `Libbot_BE` trước** để khóa chặt DB schema và API/MQTT contract; sau đó mới cập nhật **`Libbot_Robot`** adapt theo đúng contract mới — loại bỏ triệt để logic cũ chắp vá (`scopeContext`, `speed_mode`, `obstacle_policy`, `ADVANCE_*_SCOPE`, `PatrolObstacleMonitor`, `tiltDegrees`, `JobEvents.Data` chứa nghiệp vụ).

---

## GIAI ĐOẠN 0 — CHUẨN HÓA `docker/inventory-vision` (Sidecar AI)

> Có thể làm đầu tiên và test độc lập ngay bằng ảnh mẫu qua Swagger `/docs` trước khi nối vào BE.

1. **Bổ sung dependency (`docker/inventory-vision/requirements.txt`):**
   - Thêm `python-multipart>=0.0.9,<1` để FastAPI hỗ trợ upload file `multipart/form-data`.
2. **Làm sạch & tham số hóa logic phân tích (`docker/inventory-vision/hardware/shelf_vision.py`):**
   - Cho `analyze_shelf_frame(...)` nhận `conf_thresh: float = 0.50` (truyền vào `_detect_books_onnx`) và `expected_levels: int = 2` (thay cho check cứng 2 tầng).
   - Chuẩn hóa đầu ra tinh gọn (bỏ các trường debug thừa như `tilt_angle_deg`, `bbox`, `center_x/y`, `book_index`, `tier_1_count/tier_2_count`, `frame_width`, `span_width`, `divider_top/bottom`, `qr_items`, `unmatched_qrs`).
3. **Cập nhật API `POST /inspect` & thêm API test `POST /inspect/upload` (`docker/inventory-vision/app.py`):**
   - **`POST /inspect`** (`InspectFrameRequest`):
     - Input: `{ image_base64, threshold = 0.50, expected_levels = 2, include_missing_qr = true, with_overlay = false }`.
     - Output chuẩn:
       ```json
       {
         "status": "ok",
         "tiers": { "expected_levels": 2, "detected_levels": 2, "coverage_complete": true, "divider_source": "red_bar" },
         "books": [
           { "qr_code": "BOOK-001", "level_number": 1, "is_tilted": false, "status": "OK" }
         ],
         "summary": { "total_books": 1, "ok_count": 1, "missing_qr_count": 0, "tilted_count": 0 },
         "inference_ms": 145
       }
       ```
       *(Chỉ trả thêm `image_base64` khi `with_overlay == true`.)*
   - **`POST /inspect/upload`** *(API test upload ảnh)*:
     - Nhận `multipart/form-data` (`file: UploadFile`, kèm `threshold`, `expected_levels`, `include_missing_qr`, `with_overlay = true`) để test trực tiếp độ nhận diện qua Swagger `/docs` hoặc curl/Postman.
   - **Verify:** Chạy container / `uvicorn app:app`, upload thử ảnh kệ sách vào `POST /inspect/upload` kiểm tra JSON trả về sạch và đúng ngưỡng.

---

## GIAI ĐOẠN 1 — TRIỂN KHAI `Libbot_BE`

### Phase BE-1: Chuẩn hóa Object Storage (`IObjectStorageService`) & DB Migration
1. **Abstraction Object Storage (Cloudflare R2):**
   - Thay `IPatrolEvidenceStorage` / `S3CompatiblePatrolEvidenceStorage` và `EvidenceObjectKey.cs` bằng interface **`IObjectStorageService`** (adapter cấu hình qua `ObjectStorage` cho **Cloudflare R2**, không gắn cứng tên `S3` / `MinIO` / `Patrol`).
   - Chuẩn hóa `objectKey` tuần tra:
     `patrol/{yyyy-MM-dd}/job-{jobId}/{sequence:02d}-{endpointSlug}_{evidenceId}.jpg`.
2. **Tác động DB & Migration:**
   - **Các bảng giữ nguyên 100% schema (không sửa cột):** `Jobs` *(đã có `Name`, `Description`, `Status`, `RobotId`, `WorkflowId`, `MapId`, `ScopeContext`)*, `Workflows`, `WorkflowSteps`, `JobSteps`, `JobEvents` *(chỉ làm Execution Log)*, `InventoryReports` *(đã có `TotalTilted`, `Status`, `Data`, v.v.)*.
   - **Không tạo bảng `InventoryObservations`** *(do đã bỏ upload ảnh `evidence` ở kiểm kê)*.
   - **2 thay đổi cần Migration:**
     1. **Sửa `InventoryReportDetails`:** Thêm `ReviewStatus` (`Pending` | `Approved` | `Rejected`) và `IsTilted` (`bool`). *(Còn số lượng `missing_qr_count` theo từng Kệ/Tầng và danh sách kệ lỗi `failed_shelves` lưu gọn trong `InventoryReports.Data` vì sách mất QR không có `BookItemId`/`QrCode` để tạo dòng `InventoryReportDetail`.)*
     2. **Sửa `PatrolReports` & Thêm `PatrolReportItems`:**
        - `PatrolReports`: bổ sung `JobName`, `TotalEndpoints`, `CapturedCount`, `FailedCount`.
        - `PatrolReportItems` *(bảng mới)*: `Id`, `ReportId` (FK → `PatrolReports`), `Sequence`, `EndpointId` (FK → `Endpoints`), `EndpointName`, `Status` (`CAPTURED` | `FAILED` | `SKIPPED`), `FailureReason`, `ObjectKey`, `CapturedAtUtc`.

### Phase BE-2: Kiến trúc Workflow 3 Tầng & `PlanBuilder`
1. **Dọn `WorkflowTemplates.cs` & Seed `Workflows` / `WorkflowSteps`:**
   - Xóa template rác `MISPLACED_BOOK_DETECTION` (`Kệ A3`).
   - Bỏ hoàn toàn enum `speed_mode` và `obstacle_policy`; bước `MOVE` chỉ dùng `target` + `max_speed?` (`m/s`).
   - **Luồng 1 & 2 (`SEARCH_AND_GUIDE_TO_BOOK`, `SEARCH_AND_GUIDE_TO_FACILITY`):** Seed/cập nhật 6 `WorkflowSteps` cố định (`NOTIFY start → WAIT start → MOVE → NOTIFY arrival → WAIT arrival → END`) kèm `content` / `content_template` và `duration_sec` trong `WorkflowSteps.Configuration`.
   - **Luồng 3, 4, 5:** `WorkflowSteps` chỉ lưu 1 chu kỳ tóm tắt hiển thị mô tả trên UI.
2. **Xây dựng `PlanBuilder` C# typed (bỏ parse `${...}` & vòng lặp `EVALUATE`):**
   - **Luồng 1 & 2:** Đọc `NOTIFY`/`WAIT` từ `WorkflowSteps.Configuration`; với Sách, load cả `StartEndpointId` & `EndEndpointId` từ `SHELF_ANCHOR`, so khoảng cách tới `session.Pose` chọn endpoint gần robot nhất; rút gọn `notifyText` tới nơi thành `"Đã đến vị trí sách {BookTitle}."`. **Đồng bộ dùng chung `PlanBuilder` này cho cả FE Web, Mobile (`MobileRepository`) và Voice Agent (`LiBotVoiceTools.cs`).**
   - **Luồng 3 (`BOOKSHELF_INVENTORY`):** Lấy `start_endpoint`, `end_endpoint`, `expected_levels` (`shelf.Levels.Count`) từ DB; trải phẳng thành chuỗi `MOVE → SCAN → VERIFY_BOOK` + nhánh `RECORD_SHELF_FAILURE` cho từng Kệ `1..N`, kết thúc `END`.
   - **Luồng 4 (`LIBRARY_PATROL`):** Trải phẳng từng Điểm `1..N` (`MOVE → CAPTURE_IMAGE` + nhánh `RECORD_PATROL_FAILURE`), kết thúc `END`.
   - **Luồng 5 (`ROBOT_RETURN_AND_CHARGING`):** `MOVE (CHARGER) → NOTIFY → END`.
   - **Luồng phụ (`GENERAL`):** Đọc tuyến tính `WorkflowSteps` (`MOVE · WAIT · NOTIFY · END`), merge `stepOverrides` (`endpointId?`, `maxSpeed?`, `durationSec?`, `channel?`, `content?`), BE tự nối `on_success: k + 1` và `on_error/on_timeout → END (FAILED)`.

### Phase BE-3: Typed APIs, Kiểm kê, Tuần tra & Sạc
1. **5 API Typed (1 bước chạy luôn) + 1 API `GENERAL`:**
   - `POST /api/book-guidance/start` (`{ bookId, robotId }`)
   - `POST /api/facility-guidance/start` (`{ endpointId, robotId }`)
   - `POST /api/inventory/jobs` (`{ robotId, mapId, name?, shelfIds }`)
   - `POST /api/patrol/jobs` (`{ robotId, mapId, name, description?, endpointIds }`)
   - `POST /api/charging/jobs` (`{ robotId, mapId }`)
   - `POST /api/jobs` cho `GENERAL` (`{ workflowId, robotId, mapId, name?, stepOverrides }`).
   - Lưu `ScopeContext` chỉ như snapshot input sạch; `Jobs.Name` tự sinh mặc định nếu FE bỏ trống.
2. **Kiểm kê (`InventoryWorkflowController`, `InventoryWorkflowService`):**
   - `POST /api/workflow-data/inventory/inspect-frame` (Robot Auth `X-Robot-Id` / `X-Robot-Secret` — kiểm tra `[Authorize(Policy = AuthPolicies.RobotOrLibrarian)]`): forward `{ image_base64, threshold, expected_levels, include_missing_qr }` sang `docker/inventory-vision` (`/inspect`).
   - `POST /api/workflow-data/inventory/actions` (Robot Auth):
     - `VERIFY_BOOK`: bỏ hardcode `levelByNumber.Count != 2`; đối soát **read-only** với `BookItems` & `ShelfLevel`, ghi tạm vào `InventoryReportDetails` (`ReviewStatus = Pending`, `IsTilted`), **tuyệt đối không cập nhật `BookItems`**.
     - `RECORD_SHELF_FAILURE`: ghi nhận Kệ `i` bị `FAILED` + lý do (và log vào `JobEvents`).
     - Bỏ `ADVANCE_INVENTORY_SCOPE`.
   - Bỏ hoàn toàn `POST /api/workflow-data/inventory/evidence` và validate `TiltDegrees (15–90)`.
   - Bổ sung API duyệt báo cáo theo **Kệ / Tầng / từng Item**: chỉ khi thủ thư bấm duyệt mới cập nhật `CurrentShelfLevelId` & `Status` (`Available` | `Misplaced` | `Missing`) vào `BookItems`, giữ nguyên `ExpectedShelfLevelId`.
3. **Tuần tra (`WorkflowDataController` & dọn `PatrolActionsController`):**
   - Xóa 5 action thừa (`PATROL_SCOPE`, `BUILD_PATROL_COVERAGE_PLAN`, `CLASSIFY_PATROL_OBSERVATIONS`, `UPDATE_PATH_COVERAGE`, `GENERATE_PATROL_REPORT`) và bỏ `patrol/evidence/upload-url`.
   - `POST /api/workflow-data/patrol/evidence` (Robot Auth): upload ảnh JPEG lên R2 qua `IObjectStorageService`, lưu vào `PatrolReportItems`.
   - Bổ sung `RECORD_PATROL_FAILURE` và `GET /api/workflow-data/patrol/reports/{jobId}` (trả `PatrolReports` + `PatrolReportItems` + URL ảnh R2).
4. **Sạc & Đỗ chờ (`LowBatteryChargingCoordinator.cs`, `IdleReturnCoordinator.cs`):**
   - Bỏ điều kiện chặn `if (!capabilities.HasAutoDock) return;` trong `LowBatteryChargingCoordinator.cs`.
   - Giữ `IdleReturnCoordinator` chỉ bắn `start_navigation` về `PARK` trống (không tạo `Job`).

### Phase BE-4: Build & Kiểm thử `Libbot_BE`
- `dotnet build` và `dotnet test` toàn solution.
- Kiểm thử: `PlanBuilder` cả 5+1 luồng, `VERIFY_BOOK` không sửa `BookItems`, duyệt báo cáo Kệ/Tầng/Item, `PatrolReports`, và `LowBatteryChargingCoordinator` khi `has_auto_dock = false`.

### Phase BE-5: Deploy lên VM & Chuẩn hóa `tools/sim-robot` (Verify E2E giống Robot thật 100%)
> **Mục tiêu:** Đảm bảo `tools/sim-robot` không hardcode/chắp vá khác với robot thật, để test pass trên VM + `sim-robot` là phản ánh đúng 100% hành vi khi chạy trên Pi thật.
1. **Deploy lên VM (`ssh -i /Users/mac/.ssh/team-server.pem -p 24700 root@103.72.96.219`):**
   - Pull code mới, rebuild & restart container `docker/inventory-vision` và `Libbot_BE`, chạy EF Core migration cho `InventoryReportDetails` & `PatrolReports`/`PatrolReportItems`.
2. **Chuẩn hóa `tools/sim-robot` dùng đúng Contract thật của `five_workflows_spec.md`:**
   - Thực thi tuyến tính `steps[]` đã trải phẳng từ MQTT `start_workflow` (bỏ `speed_mode`, `obstacle_policy`, `ADVANCE_*_SCOPE`).
   - Dùng **Robot Auth (`X-Robot-Id` / `X-Robot-Secret`)** gọi HTTP REST thật lên VM:
     - Luồng 3 (`SCAN`): gửi **ảnh kệ mẫu thật** lên `POST /api/workflow-data/inventory/inspect-frame` để đi qua **`docker/inventory-vision`** thật (không tự bịa kết quả giả bỏ qua AI!), rồi gọi `VERIFY_BOOK` / `RECORD_SHELF_FAILURE` qua `POST /api/workflow-data/inventory/actions`.
     - Luồng 4 (`CAPTURE_IMAGE`): upload ảnh JPEG thật lên `POST /api/workflow-data/patrol/evidence` (lên Cloudflare R2 thật) hoặc rẽ nhánh `RECORD_PATROL_FAILURE`.
   - Bắn `job.execution.state` (kể cả `NOTIFY` skip loa cho Mobile TTS) và `job.execution.completed` qua EMQX MQTT đúng format của `Libbot_Robot`.
3. **Verify E2E trên VM + `sim-robot` (Gate trước khi qua Giai đoạn 2):**
   - Chạy đủ cả 5 luồng `SYSTEM` + Luồng phụ `GENERAL` (`stepOverrides`) + `Idle Return to PARK` + case lỗi từng kệ/từng điểm + pin yếu `has_auto_dock = false`.

---

## GIAI ĐOẠN 2 — TRIỂN KHAI `Libbot_Robot` ADAPT THEO DOC

### Phase RB-1: Dọn Legacy Engine, `MoveStep`, `NotifyStep` & `WaitStep`
1. `robot_app/core/workflow_engine.py`: xóa `_expand_inventory_workflow` và logic nhảy vòng lặp cũ; thực thi tuyến tính `steps[]` từ BE.
2. `robot_app/steps/move.py`: xóa `speed_mode`, `obstacle_policy`, và gỡ bỏ `PatrolObstacleMonitor`; chỉ dùng `target` + `max_speed?` (`m/s`).
3. `robot_app/steps/notify.py` & `wait.py`: `NotifyStep` skip phần cứng loa + phát `STEP_COMPLETED (NOTIFY)`; `WaitStep` chờ đúng `duration_sec`.

### Phase RB-2: Chuẩn hóa `ScanStep` (`robot_app/steps/scan.py`) cho Luồng 3
1. Sửa bug `NameError` biến `deadline` trong `_inspect_remote_frame`.
2. Đổi `_inspect_remote_frame` và `VERIFY_BOOK` sang gọi **HTTP REST trực tiếp** với Robot Auth (`X-Robot-Id` / `X-Robot-Secret`), bỏ `media_access_token()` và bỏ MQTT RPC `robot/rpc-request`.
3. Gửi `{ image_base64, threshold: book_detect_conf_threshold, expected_levels, include_missing_qr: true, with_overlay: false }` tới `/api/workflow-data/inventory/inspect-frame`.
4. Kiểm tra `tiers` theo `expected_levels` động (bỏ check cứng `"both shelf levels are visible"`).
5. Xóa `_upload_inventory_evidence` và `tilt_angle_deg`; chỉ trả `scanned_items: [{ qr_code, level_number, is_tilted }]` và `missing_qr_books: [{ level_number, is_tilted }]`.
6. Lỗi `MOVE` hoặc `SCAN` ở Kệ `i` → chuyển `RECORD_SHELF_FAILURE` rồi đi tiếp Kệ `i + 1`.

### Phase RB-3: Chuẩn hóa `CaptureImageStep` (`robot_app/steps/camera.py`) cho Luồng 4
1. Đẩy ảnh JPEG trực tiếp lên `POST /api/workflow-data/patrol/evidence` bằng Robot Auth (`X-Robot-Id` / `X-Robot-Secret`), bỏ `upload-url` / `media_access_token()`.
2. Lỗi chụp hoặc upload ở Điểm `i` → chuyển `RECORD_PATROL_FAILURE` rồi đi tiếp Điểm `i + 1`.

### Phase RB-4: Kiểm thử `Libbot_Robot` & E2E
- Chạy `pytest` trên `Libbot_Robot`.
- Test E2E trên VM + Pi: Luồng 1–2 (Mobile TTS), Luồng 3 (kiểm kê + duyệt từng phần), Luồng 4 (tuần tra + ảnh R2), Luồng 5 (`has_auto_dock = false` + `Idle Return to PARK`), và Luồng phụ `GENERAL` (`stepOverrides`).

---

## GIAI ĐOẠN 3 — ĐỒNG BỘ CLIENT (`Libbot_Mobile` & `Libbot_FE`)
- **`Libbot_Mobile` (`useGuidanceAnnouncer.ts`):** Bỏ đọc câu start hardcode; đợi đọc xong TTS cuối mới chuyển màn Đánh giá.
- **`Libbot_FE` (`/operations` & Báo cáo):**
  - Chuyển sang gọi 5 API typed + `POST /api/jobs` (`stepOverrides`).
  - Tab `Việc`: gom nhóm `JobSteps` theo Kệ (Luồng 3) hoặc Điểm (Luồng 4).
  - Màn Báo cáo Kiểm kê: duyệt theo Kệ / Tầng / từng Item.
  - Màn Báo cáo Tuần tra: xem từ Tổng quan danh sách phiên → Chi tiết từng điểm + ảnh R2.

---

## CHECKLIST NGHIỆM THU CUỐI (DEFINITION OF DONE)
- [ ] **Giai đoạn 0 (`docker/inventory-vision`):** `POST /inspect/upload` test ảnh thật qua Swagger trả JSON sạch đúng format (`tiers`, `books[]`, `summary`, `inference_ms`) và tôn trọng `threshold` / `expected_levels` / `include_missing_qr`.
- [ ] **Giai đoạn 1 (`Libbot_BE` + VM + `tools/sim-robot`):** `dotnet build` & `dotnet test` pass; VM chạy đủ migration (`InventoryReportDetails`, `PatrolReports`, `PatrolReportItems`); `tools/sim-robot` dùng đúng 100% Contract thật chạy pass E2E cả 5 luồng `SYSTEM` + `GENERAL` (`stepOverrides`) + `Idle Return to PARK` + `has_auto_dock = false`.
- [ ] **Giai đoạn 2 (`Libbot_Robot`):** `pytest` pass; không còn `speed_mode`, `obstacle_policy`, `PatrolObstacleMonitor`, `_expand_inventory_workflow`, `tilt_angle_deg`, `media_access_token()`; test E2E trên Pi + VM pass toàn bộ luồng.
- [ ] **Giai đoạn 3 (Client):** Mobile đọc đúng TTS 2 nhịp từ `NOTIFY` và đợi xong TTS mới chuyển Đánh giá; FE `/operations` gọi 5 API typed + `stepOverrides` và hiển thị báo cáo Kiểm kê (duyệt Kệ/Tầng/Item) & Tuần tra (Tổng quan → Chi tiết R2).
