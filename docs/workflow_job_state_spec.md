# Đặc tả Chuẩn hóa Workflow, Job, Step & State Tracking (BE ↔ FE)

> **Mục tiêu:** Thiết lập một mô hình State & Progress Tracking thống nhất từ **Database → Backend API → Robot MQTT/HTTP → Frontend UI**, loại bỏ hoàn toàn trạng thái trùng lặp, dữ liệu progress chỉ nằm trên RAM, và tình trạng nhiều job zombie treo trên cùng 1 robot.

---

## 1. Nguyên tắc kiến trúc cốt lõi

1. **Database là nguồn sự thật duy nhất (Single Source of Truth):**
   - Tiến độ thực thi (`JOB`, `JOB_STEP`, `JOB_EVENT`) phải được lưu bền vững trong SQL Server.
   - Không phụ thuộc vào state tạm trên RAM (`JobExecutionRuntime`) để hiển thị tiến độ hay `currentStep`; khi API restart, tiến độ job đang chạy hoặc đã xong vẫn phải đọc được đầy đủ từ DB.
2. **1 Robot = tối đa 1 Job đang thực thi tại một thời điểm:**
   - Một robot vật lý không thể đồng thời chạy 2 nhiệm vụ.
   - Hệ thống phải chặn `Start` job mới nếu robot đó đang có job ở trạng thái `RUNNING` hoặc `CANCELLING`.
3. **Workflow là State Machine (có rẽ nhánh & vòng lặp), không phải danh sách tuyến tính tĩnh:**
   - Luồng 1, 2, 5 có 2 nhánh kết thúc loại trừ nhau (`END SUCCEEDED` vs `END FAILED`).
   - Luồng 3 (Kiểm kê) & Luồng 4 (Tuần tra) có vòng lặp qua từng kệ / từng điểm (`1 → 2 → 3 → 4 → [5] → quay lại 1`), mỗi lượt chạy ghi nhận lịch sử riêng vào `JOB_EVENT`.
4. **Contract rõ ràng 1-1 giữa BE và FE:**
   - Không để nhiều bộ tên field (`name` vs `workflowName`, `createdAt` vs `createdAtUtc`) hay enum số (`1, 2, 3`) lẫn lộn với chuỗi.

---

## 2. Bảng State chuẩn (Canonical States)

### 2.1. `WorkflowStatus` (Định nghĩa quy trình — chuỗi JSON)
| Giá trị | Nhãn tiếng Việt | Ý nghĩa |
| :--- | :--- | :--- |
| `Draft` | Bản nháp | Đang soạn thảo, chưa hiển thị ở danh sách giao việc |
| `Active` | Đang hoạt động | Sẵn sàng giao cho robot chạy |
| `Inactive` | Ngừng hoạt động | Đã tắt, không giao mới |

### 2.2. `JobStatus` (Vòng đời 1 lần chạy Job — đúng 6 trạng thái)
*(Loại bỏ các trạng thái trùng/nội bộ như `ACCEPTED`, `QUEUED`, `SUCCEEDED` khỏi API giao tiếp với FE).*

| Giá trị | Nhãn tiếng Việt | Ý nghĩa & Quy tắc chuyển trạng thái |
| :--- | :--- | :--- |
| `PENDING` | Chờ chạy | Job vừa được tạo (`POST /api/jobs`), chưa gửi xuống robot |
| `RUNNING` | Đang thực hiện | Robot đã nhận `start_workflow` và đang chạy |
| `CANCELLING` | Đang hủy | Đã gửi lệnh hủy xuống robot, chờ robot xác nhận dừng |
| `COMPLETED` | Hoàn thành | Robot đã chạm nhánh `END (SUCCEEDED)` |
| `FAILED` | Thất bại | Lỗi ở một bước hoặc timeout (kèm `errorMessage`) |
| `CANCELLED` | Đã hủy | Robot đã dừng hẳn hoặc người vận hành buộc hủy |

**Sơ đồ chuyển trạng thái hợp lệ:**
```text
PENDING ──(start)──▶ RUNNING ──(completed: SUCCEEDED)──▶ COMPLETED
   │                    │
   │                    ├──(completed: FAILED / error)──▶ FAILED
   │                    │
   │                    └──(cancel)──▶ CANCELLING ──(robot stopped / force)──▶ CANCELLED
   │
   └──(cancel)──▶ CANCELLED
```

### 2.3. `JobStepStatus` (Trạng thái từng bước của Job — đúng 5 trạng thái)
| Giá trị | Nhãn tiếng Việt | Ý nghĩa |
| :--- | :--- | :--- |
| `PENDING` | Chờ tới lượt | Bước chưa được thực thi |
| `RUNNING` | Đang thực hiện | Robot đang thực thi bước này |
| `COMPLETED` | Hoàn thành | Bước đã chạy xong thành công |
| `FAILED` | Thất bại | Lỗi xảy ra tại bước này (kèm `error`) |
| `SKIPPED` | Bỏ qua | Nhánh không được đi vào (ví dụ nhánh `END FAILED` khi job `COMPLETED`, hoặc ngược lại) |

---

## 3. Vòng đời dữ liệu: Workflow → Step → Job → JobStep → JobEvent

1. **Tạo Workflow (`WORKFLOW` & `WORKFLOW_STEP`):**
   - `WORKFLOW`: `{ id, name, description, type ("SYSTEM" | "GENERAL"), code, status ("Draft" | "Active" | "Inactive") }`.
   - `WORKFLOW_STEP`: `{ id, workflowId, sequenceNo, name, stepType, configuration }`.
   - `stepType` chuẩn: `PROCESS_DATA`, `EVALUATE`, `MOVE`, `SCAN`, `CAPTURE_IMAGE`, `NOTIFY`, `WAIT`, `END`.

2. **Tạo Job (`POST /api/jobs`):**
   - Validate `robotId`, `mapId`, `workflowId` (`Active`), và `scopeContext` theo từng loại flow:
     - `BOOKSHELF_INVENTORY`: `{ map_id, floor_id, target_shelves: [...] }`
     - `LIBRARY_PATROL`: `{ map_id, target_endpoints: [...] }`
     - `SEARCH_AND_GUIDE_TO_BOOK`: `{ map_id, book_id, endpoint_id, target: { x, y, theta } }`
     - `SEARCH_AND_GUIDE_TO_FACILITY`: `{ map_id, endpoint_id, target: { x, y, theta } }`
     - `ROBOT_RETURN_AND_CHARGING`: `{ map_id }`
     - `GENERAL` (Custom): `{ map_id, targets: { "<seq>": { x, y, theta } } }`
   - Tạo `JOB` (`status = PENDING`) và clone toàn bộ `WORKFLOW_STEP` thành `JOB_STEP` (`status = PENDING`), đồng thời bơm dữ liệu thực tế vào `JOB_STEP.configuration`.

3. **Khởi chạy (`POST /api/jobs/{id}/start`):**
   - Kiểm tra robot `ONLINE` + `LOCALIZED` trên `mapId`.
   - Kiểm tra robot **không có job nào khác đang `RUNNING` hoặc `CANCELLING`** (nếu có → trả `409 Conflict` với thông báo rõ tên job đang bận).
   - Gửi MQTT `preflight_workflow` → nhận `ok` → chuyển `JOB.Status = RUNNING` → gửi MQTT `start_workflow` kèm mảng `steps`.

4. **Robot báo tiến độ & Ghi `JOB_EVENT` (`POST /api/jobs/{id}/execution/events/state`):**
   - **Chuẩn dữ liệu `JOB_EVENT` (nhật ký bất biến, chỉ thêm mới):**
     - `jobStepId`: gắn với bước nào.
     - `eventType`: `STEP_STARTED` *(bắt đầu vào bước)*, `STEP_PROGRESS` *(tiến độ giữa chừng)*, `STEP_COMPLETED` *(xong 1 lượt)*, `STEP_FAILED` *(lỗi tại lượt này)*.
     - `iteration`: số thứ tự lượt lặp (`1, 2, 3...` — bắt buộc cho vòng lặp Kiểm kê & Tuần tra).
     - `eventTimeUtc`: thời điểm xảy ra.
     - `data` (JSON): `{ input, output, error }` (vd: `shelfName`, `endpointName`, `finalPose`, `scannedCount`, `imageUrl`, hoặc `error` chi tiết).
   - Khi bắt đầu bước `sequence`: Robot gửi `{ status: "RUNNING", stepId: "<seq>", iteration, stepType, stepName, result }`:
     - BE chuyển `JOB_STEP` tương ứng sang `RUNNING`, chốt các `JOB_STEP` trước đó đang `RUNNING` thành `COMPLETED`, và ghi `JOB_EVENT` (`STEP_STARTED`).
   - Khi hoàn thành / lỗi bước `sequence`: Robot gửi `{ status: "STEP_COMPLETED" | "STEP_FAILED", stepId: "<seq>", iteration, result, error }`:
     - BE cập nhật `JOB_STEP.Status` (`COMPLETED` hoặc `FAILED`) và ghi `JOB_EVENT` (`STEP_COMPLETED` / `STEP_FAILED`).
   - **Cách FE theo dõi tiến độ:** BE bắn SignalR `JobProgressUpdated(jobId)` mỗi khi `JOB_STEP`/`JOB_EVENT` thay đổi; FE tải `GET /api/jobs/{id}/progress` (đọc thẳng từ DB) + poll nhẹ mỗi 2–3s khi popup đang mở với job `RUNNING` để đảm bảo an toàn khi rớt SignalR.

5. **Kết thúc Job (`POST /api/jobs/{id}/execution/completed`):**
   - Robot gửi `{ status: "SUCCEEDED" | "FAILED", error }`.
   - Nếu `SUCCEEDED`:
     - `JOB.Status = COMPLETED`, `completedAtUtc = now`.
     - Các `JOB_STEP` còn `RUNNING` → `COMPLETED`; bước `END (SUCCEEDED)` → `COMPLETED`; bước `END (FAILED)` → `SKIPPED`.
   - Nếu `FAILED`:
     - `JOB.Status = FAILED`, lưu `errorMessage`.
     - Bước đang `RUNNING` (nếu chưa đánh dấu) → `FAILED`; bước `END (FAILED)` → `COMPLETED`; bước `END (SUCCEEDED)` và các bước chưa chạy → `SKIPPED`.

6. **Xử lý sự cố & Hủy nhiệm vụ (Resilience & Cancellation):**
   - **Kịch bản A — Backend sập / restart giữa lúc Robot đang chạy:**
     - Phía Robot (Pi): Tiếp tục chạy bước hiện tại; nếu callback HTTP lên BE lỗi kết nối thì **lưu tạm event vào hàng đợi local và tự retry** khi BE sống lại.
     - Phía BE: Vì `JOB`, `JOB_STEP`, `JOB_EVENT` nằm trong DB (không phụ thuộc RAM), khi BE khởi động lại vẫn giữ nguyên tiến độ và nhận tiếp callback bình thường.
   - **Kịch bản B — Robot tắt nguồn / mất Wi-Fi (`OFFLINE`) giữa chừng:**
     - Broker MQTT (EMQX) phát hiện `Last Will (LWT)` → đánh dấu Robot `OFFLINE`.
     - Background Monitor áp dụng **ngưỡng ân hạn 60 giây**: nếu quá 60s vẫn `OFFLINE`, BE tự động chuyển Job đang `RUNNING` của robot đó sang `FAILED` (`error: "Robot mất kết nối khi đang thực hiện Bước X"`), chuyển `JOB_STEP` đang `RUNNING` sang `FAILED` và ghi `JOB_EVENT` (`STEP_FAILED`).
   - **Kịch bản C — Người dùng bấm Hủy (`POST /api/jobs/{id}/cancel?force=true|false`):**
     - **Hủy mềm:** Job `PENDING` → chốt ngay `CANCELLED` (các step → `SKIPPED`). Job `RUNNING` → chuyển `CANCELLING` + gửi lệnh MQTT `cancel_workflow` xuống Robot (Robot hủy Nav2 goal, phanh `cmd_vel = 0`, dừng camera/scan rồi báo về BE chốt `CANCELLED`).
     - **Hủy cứng (`force=true` hoặc timeout `CANCELLING` > 30s):** UI hiện nút **"Buộc hủy ngay"** → BE chốt thẳng `CANCELLED` để giải phóng robot và bỏ qua callback muộn của `jobId` đã hủy.

---

## 4. Contract API chuẩn cho UI Theo dõi tiến độ (`GET /api/jobs/{id}/progress`)

Thay vì FE phải gọi rời 2 API (`/steps` + `/execution`) rồi tự ghép, BE cung cấp **1 API tổng hợp duy nhất**:

```json
{
  "success": true,
  "data": {
    "id": "guid",
    "name": "Kiểm kê kệ sách — xe tầng 1",
    "workflowCode": "BOOKSHELF_INVENTORY",
    "status": "RUNNING",
    "robotId": "guid",
    "robotName": "xe tầng 1",
    "mapId": "guid",
    "currentStepSequence": 3,
    "error": null,
    "createdAtUtc": "2026-12-20T01:30:00Z",
    "startedAtUtc": "2026-12-20T01:30:02Z",
    "completedAtUtc": null,
    "steps": [
      {
        "id": "guid",
        "sequence": 1,
        "name": "Chọn kệ kiểm kê tiếp theo",
        "stepType": "PROCESS_DATA",
        "status": "COMPLETED",
        "input": { "action": "ADVANCE_INVENTORY_SCOPE", "shelvesCount": 2 },
        "latestOutput": { "selected_shelf": "Kệ Chính trị", "has_next": true },
        "error": null,
        "events": [
          {
            "id": "guid",
            "eventType": "STEP_COMPLETED",
            "eventTimeUtc": "2026-12-20T01:30:03Z",
            "data": { "selected_shelf": "Kệ Chính trị" }
          }
        ]
      }
    ]
  }
}
```

---

## 5. Thiết kế UI/UX chuẩn trên Tab `Việc` & Pop-up chi tiết

### 5.1. Tab `Việc` (Right Panel của Trung tâm vận hành)
- Chia làm **2 nhóm rõ ràng**:
  1. **Đang thực hiện / Chờ chạy** (các job có status `PENDING`, `RUNNING`, `CANCELLING`):
     - Hiện nổi bật ở trên cùng, kèm tóm tắt bước hiện tại (`Đang ở bước 3: Di chuyển tới vị trí`) và nút **Hủy** (hoặc **Buộc dừng** nếu đang `CANCELLING`).
  2. **Lịch sử gần đây** (`COMPLETED`, `FAILED`, `CANCELLED`):
     - Danh sách gọn bên dưới, badge màu chuẩn tiếng Việt, thời gian tạo chuẩn `HH:mm dd/MM/yyyy`.

### 5.2. Pop-up Chi tiết tiến độ (`JobProgressModal`)
- **Header:** Tên job + Badge trạng thái (`6 trạng thái chuẩn`) + Tên robot + Thời gian tạo / bắt đầu / kết thúc.
- **Hero Summary Banner:**
  - `RUNNING`: *"Đang thực hiện Bước 3 • Di chuyển tới vị trí"*
  - `COMPLETED`: *"Nhiệm vụ đã hoàn thành."*
  - `FAILED`: Khung đỏ hiện rõ bước lỗi & nguyên nhân lỗi (`"Thất bại tại Bước 3 (Di chuyển): ..."`).
  - `CANCELLING` / `CANCELLED`: Trạng thái hủy rõ ràng + nút **Buộc dừng** nếu bị kẹt.
- **Danh sách các bước dạng Accordion (bấm vào từng bước để xem dữ liệu):**
  - Ẩn các bước `SKIPPED` (hoặc thu gọn nhãn `Bỏ qua`) để không còn tình trạng hiện cả `Hoàn tất thành công` và `Kết thúc thất bại` cùng lúc.
  - **Header mỗi bước:** `Bước {sequence} • {Tên bước}` + Badge trạng thái + Badge `{N} lượt` (nếu là vòng lặp).
  - **Khi click mở 1 bước:**
    1. **Dữ liệu đầu vào (`input`):** Hiển thị gọn JSON/tóm tắt tham số của bước đó (vd: tọa độ `(x, y, θ)`, danh sách kệ, nội dung thông báo TTS).
    2. **Kết quả & Lỗi (`latestOutput` / `error`):** Hiển thị kết quả trả về hoặc khung đỏ báo lỗi chi tiết ngay tại bước bị fail.
    3. **Lịch sử các lượt chạy (`events[]`):** Hữu ích đặc biệt cho Kiểm kê & Tuần tra để thấy từng lượt robot đã đi qua kệ/điểm nào lúc mấy giờ.
- **Accordion `Thông số kỹ thuật` (thu gọn mặc định):** Dành cho dev soi raw ID và raw JSON khi debug.

---

## 6. Kế hoạch triển khai theo từng bước (Đối soát sau mỗi bước)

- **Bước 1 (Backend State & Guard):** Chuẩn hóa `JobStatus` (`PENDING/RUNNING/CANCELLING/COMPLETED/FAILED/CANCELLED`), `JobStepStatus` (`PENDING/RUNNING/COMPLETED/FAILED/SKIPPED`), khóa 1 Robot = 1 Job `RUNNING`, hỗ trợ `cancel?force=true`, và dọn sạch các job zombie cũ trong `LiBotDb_Dev`.
- **Bước 2 (Backend Progress API):** Triển khai `GET /api/jobs/{id}/progress` hợp nhất từ `JOB` + `JOB_STEP` + `JOB_EVENT` (không phụ thuộc RAM), cập nhật `JOB_STEP` đúng chuẩn `SKIPPED`/`COMPLETED`/`FAILED` khi kết thúc hoặc hủy.
- **Bước 3 (Frontend Contract & Tab Việc):** Cập nhật `operationsApi.ts`, `libbotLabels.ts`, `OperationsPage.tsx` tách 2 nhóm **Đang chạy** / **Lịch sử** và dùng đúng 6 trạng thái chuẩn.
- **Bước 4 (Frontend Pop-up Accordion từng bước):** Nâng cấp `JobProgressModal.tsx` dùng `GET /api/jobs/{id}/progress`, cho phép bấm mở từng bước xem `input`, `output/error`, và `events[]` từng lượt.
- **Bước 5 (Verify E2E với Robot giả lập):** Bật lại `sim_robot.py` cập nhật theo callback chuẩn, chạy test thực tế cả 5 luồng + Custom workflow + Hủy/Buộc dừng + Restart API kiểm tra persistence.

---

## 7. Quy tắc kết thúc cho workflow Về trạm sạc (`ROBOT_RETURN_AND_CHARGING`)

### 7.1. Vấn đề phát sinh trước đây
Trước đây Backend có ngoại lệ `keepJobRunning` / `keepChargingRunning` dành riêng cho `ROBOT_RETURN_AND_CHARGING`: khi robot chạy xong cả 3 bước (`Di chuyển tới vị trí` → `Phát thông báo` → `Hoàn tất thành công`) và gửi `POST /api/jobs/{id}/execution/completed` (`SUCCEEDED`), BE ghi event `CHARGING_WORKFLOW_COMPLETED` nhưng cố tình **không gọi `job.Complete()`**, giữ `Job.Status = Running`.

Hệ quả:
1. **Mâu thuẫn trạng thái trên UI:** Tất cả các bước đều `COMPLETED`, nhưng Job vẫn hiển thị `Đang thực hiện` (`RUNNING`) và banner rơi vào fallback `"Robot đang chuẩn bị thực hiện bước đầu tiên..."` vì không có bước nào đang chạy.
2. **Treo Job vĩnh viễn & Khóa Robot:** Hệ thống không có luồng tự động nào gọi `job.Complete()` sau đó, khiến robot bị kẹt quy tắc *1 Robot = 1 Job `RUNNING`*, không thể nhận nhiệm vụ mới.
3. **Sai lệch lịch sử:** Người dùng buộc phải bấm **Hủy nhiệm vụ**, biến một lượt về trạm sạc thành công thành `CANCELLED` trong lịch sử.

### 7.2. Quy tắc chuẩn hóa
- **Tách biệt vòng đời Job và trạng thái phần cứng Robot:**
  - `ROBOT_RETURN_AND_CHARGING` là nhiệm vụ *"Đưa robot về trạm sạc"*. Khi robot hoàn tất bước cuối (`END`) và callback `SUCCEEDED` / `COMPLETED`, **Job phải chuyển sang `COMPLETED` (`job.Complete()`) ngay** như mọi workflow khác, đồng thời kích hoạt hàng đợi (`QueueNextJob`) nếu có.
  - Trạng thái *đang cắm sạc / phần trăm pin* là trạng thái telemetry phần cứng của Robot (`robot.status`, `batteryPercent`), không gánh lên trạng thái `RUNNING` của Job.
- **UI Pop-up (`JobProgressModal`):** Nếu Job vẫn đang `RUNNING`/`CANCELLING` nhưng mọi bước hiển thị đã ở trạng thái kết thúc (`COMPLETED`/`FAILED`/`SKIPPED`), banner không hiển thị *"Robot đang chuẩn bị thực hiện bước đầu tiên..."* mà hiển thị *"Đang hoàn tất ghi nhận kết quả..."*.

---

## 8. Chuẩn hóa Custom Workflow (`GENERAL`) theo kiến trúc Multi-Floor / Multi-Map

### 8.1. Các điểm chắp vá cũ cần loại bỏ
1. **Bỏ quy ước `IsZeroTarget` (`{x:0, y:0, theta:0}`) và chuỗi `"${target}"`:** Hai quy ước này xung đột giữa Builder và `JobController`, đồng thời trùng với tọa độ gốc `(0,0,0)` của bản đồ.
2. **Bỏ gọi danh sách Endpoint toàn cục (`shelfApi.listEndpoints()`) trong Builder:** Theo [libbot_architecture_review.md](./libbot_architecture_review.md), mỗi `Endpoint` thuộc về 1 `MAP` cụ thể; chọn điểm cố định bắt buộc phải đi theo cây **`Tầng (Floor) → Bản đồ READY (Map) → Điểm (Endpoint)`**.
3. **Bỏ gửi tọa độ `{x, y, theta}` từ FE trong `scopeContext.targets`:** Khi giao việc ở `/operations`, FE chỉ gửi `endpointId`; Backend tự tra DB `ENDPOINT`, kiểm tra `endpoint.MapId == job.MapId && endpoint.IsActive`, rồi điền tọa độ chính xác xuống robot.
4. **Bỏ UI rẽ nhánh `transitions` / `WorkflowStateGraph` & `CAPTURE_IMAGE` thừa ở `GENERAL`:** Custom Workflow chạy tuyến tính theo `Sequence` (`1..N`) gồm 3 khối `{ MOVE, WAIT, NOTIFY }` và kết thúc bắt buộc bằng `END`.

### 8.2. Hợp đồng dữ liệu chuẩn cho từng khối bước (`WORKFLOW_STEP.Configuration`)

1. **`MOVE`:**
   - **Chọn điểm lúc giao việc (`target_mode: "RUNTIME"` — mặc định khuyên dùng, áp dụng được cho mọi tầng/map):**
     ```json
     {
       "type": "MOVE",
       "params": {
         "target_mode": "RUNTIME",
         "target": null
       }
     }
     ```
   - **Điểm cố định (`target_mode: "FIXED"`):**
     ```json
     {
       "type": "MOVE",
       "params": {
         "target_mode": "FIXED",
         "map_id": "<guid-map-ready>",
         "endpoint_id": "<guid-endpoint>",
         "endpoint_name": "Quầy thủ thư",
         "target": { "x": 1.25, "y": -0.8, "theta": 1.57 }
       }
     }
     ```
2. **`WAIT`:**
   ```json
   {
     "type": "WAIT",
     "params": {
       "duration_sec": 10
     }
   }
   ```
   *(Ràng buộc: số nguyên `1 <= duration_sec <= 3600`.)*
3. **`NOTIFY`:**
   ```json
   {
     "type": "NOTIFY",
     "params": {
       "channel": "SPEAKER_TTS",
       "content": "Xin chào, robot đã tới vị trí."
     }
   }
   ```
   *(Ràng buộc: `channel` thuộc `SPEAKER_TTS` | `SYSTEM`; `content` không rỗng. Nếu `robot.capabilities.has_speaker == false` thì bỏ qua bước phát loa giống System Workflow.)*
4. **`END`:**
   ```json
   {
     "type": "END",
     "params": {
       "result_status": "SUCCEEDED",
       "message": "Hoàn tất quy trình tùy chỉnh."
     }
   }
   ```

### 8.3. Quy tắc kiểm tra ở Backend (`Workflow` & `Job`)
- **Khi tạo / sửa Workflow `GENERAL` (`WorkflowDataController` / `WorkflowValidator`):**
  - `AllowedStepTypes` thống nhất: `["MOVE", "WAIT", "NOTIFY", "END"]`.
  - Phải có ít nhất 1 bước hành động (`MOVE | WAIT | NOTIFY`) và **bước cuối cùng bắt buộc là `END`**.
  - Validate chặt `params` theo schema Mục 8.2 (`target_mode`, `duration_sec`, `channel`, `content`); nếu `target_mode == "FIXED"` thì kiểm tra `map_id` và `endpoint_id` tồn tại, thuộc đúng map đó.
- **Khi tạo Job từ Workflow `GENERAL` (`POST /api/jobs` trong `JobController.cs`):**
  - Nếu bước `MOVE` có `target_mode == "FIXED"`: kiểm tra `step.map_id == job.MapId` (nếu khác map đang chọn thì trả `400 Bad Request` báo rõ không khớp bản đồ).
  - Nếu bước `MOVE` có `target_mode == "RUNTIME"`: đọc `scopeContext.targets["<sequence>"]` (nhận `endpointId` UUID, hoặc fallback object `{ x, y, theta }` chỉ nếu tương thích ngược có kiểm tra biên bản đồ), tra `ENDPOINT` trong DB xác nhận `endpoint.MapId == mapId && endpoint.IsActive`, rồi ghi `{ x, y, theta }` vào `RobotWorkflowStepDocument`.

### 8.4. Giao diện Builder & Trung tâm vận hành (`OperationsPage`)
- **Builder (`WorkflowCreate.tsx` & `WorkflowDetail.tsx`):**
  - Thống nhất `allowedStepTypes={['MOVE', 'WAIT', 'NOTIFY', 'END']}`; ẩn `WorkflowStateGraph` / chỉnh `transitions` cho `GENERAL`.
  - Khi chọn `MOVE` → `FIXED`, hiển thị combobox phân cấp **Tầng → Bản đồ `READY` → Điểm (`Endpoint`)** từ API `/api/floors`, `/api/floors/{id}/maps?status=READY`, `/api/maps/{id}/endpoints`.
- **Trung tâm vận hành (`OperationsPage.tsx`):**
  - Khi chọn Custom Workflow trong dropdown **Giao nhiệm vụ**:
    - Hiển thị tóm tắt chuỗi bước (vd: `1. Di chuyển (Chọn điểm) → 2. Chờ 10s → 3. Phát loa → 4. Kết thúc`).
    - Nếu có bước `FIXED` khác `selectedMapId` → hiển thị cảnh báo và khóa nút bắt đầu.
    - Với mỗi bước `MOVE` có `target_mode === 'RUNTIME'` → hiển thị ô chọn `Endpoint` thuộc `selectedMapId` kèm nhãn `Bước <seq>` và gửi `scopeContext.targets[seq] = endpointId` lên `POST /api/jobs`.

### 8.5. Kế hoạch triển khai theo từng bước
- **Bước CW-1 (Backend Validation & Job Compilation):** Cập nhật validator/compiler cho `GENERAL` (`target_mode: RUNTIME | FIXED`, resolve `endpointId` theo `mapId`, validate `WAIT`/`NOTIFY`/`END`) + unit test + deploy VM.
- **Bước CW-2 (Frontend Builder `WorkflowCreate` / `WorkflowDetail` / `WorkflowStepInspector`):** Bỏ `transitions` UI & `shelfApi.listEndpoints()` cũ, chuẩn hóa form `MOVE` (`RUNTIME` vs `FIXED` theo Tầng→Map→Endpoint), `WAIT`, `NOTIFY`, `END`.
- **Bước CW-3 (Frontend `OperationsPage` & Verify E2E):** Hiển thị tóm tắt bước, kiểm tra `FIXED` map mismatch, chọn `Endpoint` theo `RUNTIME` step, chạy thử với `sim_robot.py` từ tạo workflow → giao việc → theo dõi `JobProgressModal` hoàn thành.
