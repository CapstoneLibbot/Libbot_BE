# LiBot (`LIBBOT`): Kiến trúc Production & Lộ trình Triển khai (P1 → P5)

> [!IMPORTANT]
> **Tài liệu này là Single Source of Truth duy nhất** hợp nhất toàn bộ đánh giá kiến trúc, thiết kế DB, EMQX, MediaMTX WebRTC, Onboarding (`user_setup.md`), và kế hoạch triển khai **P1 → P5** cho 3 repo (`Libbot_Robot`, `Libbot_BE`, `Libbot_FE`).

**Mục lục nhanh:**
- **Mục 1:** Handoff nhanh, Trạng thái 3 repo & Quyết định đã chốt
- **Mục 2:** Kiến trúc Dữ liệu (ER Diagram, Từ điển bảng/cột/JSON, State Machine, Phân ranh giới cấu hình)
- **Mục 3:** Các Cơ chế Vận hành Cốt lõi (`3.1` Giao tiếp → `3.2` Onboarding → `3.3` Map/SLAM → `3.4` Auto-Localization → `3.5` Zone → `3.6` Auto-Charge & Idle Return → `3.7` 5 Workflows → `3.8` Kịch bản End-to-End)
- **Mục 4:** Lộ trình Triển khai (`P1 → P5`)
- **Mục 5:** Tham chiếu Audit P1

---

## 1. Handoff nhanh (Đọc 1 phút để nắm toàn bộ bối cảnh)

### 1.1 Trạng thái dự án & Môi trường Dev hiện tại
- **[x] Đã hoàn thành P1 & Đồng bộ nhánh `refactor/remove-sim` trên cả 3 repo (đã merge `main`, sẵn sàng check local trước khi vào P2):**
  - `Libbot_Robot` (branch `refactor/remove-sim`, commit `f95f335`, đã chứa `main` `8cbc44d`): xóa Gazebo, `use_sim_time`, nhánh `simulation` trong `robot_app`.
  - `Libbot_BE` (branch `refactor/remove-sim`, commit `a7c4c41` — đã merge `main` `9f6e551` & resolve conflict, `dotnet test LiBot.sln` pass): xóa sim stores/endpoints, thêm migration `20261213100000_RemoveExecutionMode`, nhận enum `PatrolReportStatus` từ `main`.
  - `Libbot_FE` (branch `refactor/remove-sim`, commit `ce6c334` — tách từ `main` đã gồm `fix/database`, `npm run build` pass): đã có cập nhật giao diện luồng 3-4-5 & `PatrolReportStatusBadge` từ `main` *(lưu ý: `src/router/index.tsx` vẫn còn route `/dispatch` dùng `DispatchWorkflowPage.tsx` và lazy-import `RobotScene3D.tsx` — sẽ **xóa hẳn `/dispatch`, `DispatchWorkflowPage.tsx` và `RobotScene3D.tsx`** ở P3a để thống nhất dùng duy nhất Tab Vận hành `/operations` `OperationsPage.tsx` + `OperationsMap2D.tsx`)*.
- **Môi trường Dev đang dùng:**
  - **SQL Server Dev:** `LiBotDb_Dev` trên VM `103.72.96.219,1433` (giữ nguyên `LiBotDb` cho container `libbot-api` trên VM).
  - **Local BE:** `http://127.0.0.1:5205` (trỏ `LiBotDb_Dev`).
  - **Local FE:** `http://127.0.0.1:5173`.
  - **Sidecar Kiểm kê AI:** `docker/inventory-vision` (`LiBot Inventory Vision Sidecar`, port `8001`).
- **Bước tiếp theo cần làm:** Triển khai **[ ] P2** (xem Mục 4.2).

### 1.2 Các quyết định kiến trúc đã chốt (Không hỏi lại)
| Hạng mục | Quyết định đã chốt |
|---|---|
| **Gazebo / Sim** | Xóa hẳn (đã hoàn tất P1 trên cả 3 repo). |
| **Tên sản phẩm & Hotspot** | **`LIBBOT`** (`LIBBOT-M1`, `LIBBOT-SETUP`, `LIBBOT-XXXX`). *(Lưu ý: topic MQTT & path OS giữ `libot` theo code hiện tại: `libot/v1/...`, `/etc/libot/device.json`, `/var/lib/libot/`).* |
| **Model robot & Cấu hình** | Bảng **`ROBOT_MODEL`** (`code`, `capabilities` JSON, `default_params` JSON) + **`ROBOT.param_overrides`**, kế thừa qua `merge(default_params, param_overrides)`. |
| **Multi-tenancy & Phân cấp** | Mỗi khách tự host BE riêng (single-tenant, không thêm `ORGANIZATION`/`SITE`); **`FLOOR`** là cấp cao nhất. |
| **MQTT Broker** | **EMQX Open Source** (`emqx/emqx`, `EMQX_NODE_NAME=emqx@emqx.local`, HTTP Auth & ACL gọi internal API của .NET BE). |
| **Lưu trữ & Hiển thị Map** | Lưu `.pgm`/`.yaml`/PNG trực tiếp trên **local disk/volume của BE**; UI hiển thị **toàn bộ map `READY` của tầng** dùng chung giữa các robot (gắn nhãn *"Đang chạy trên Robot X"* theo `ROBOT.reported_active_map_id`). |
| **Nạp `device.json` & Onboarding** | Làm sẵn **Admin UI + CLI** xuất `device.json` từ P2; hỗ trợ **Cách 1 (CLI/SSH)** & **Cách 2 (Upload qua hotspot `LIBBOT-SETUP` bảo vệ bằng `LIBBOT_FACTORY_SETUP_PIN` env — ưu tiên trước mắt, tự khóa `403` sau khi ghi)**. Luồng gọn `REGISTERED → ACTIVE → DECOMMISSIONED` (bỏ `CLAIMED`/`claim_code`). |
| **Phân quyền Admin vs Thủ thư** | **Admin:** tạo/sửa `ROBOT_MODEL`, tạo/cấp lại/reset/ngừng `ROBOT`, tạo toàn bộ dữ liệu nền (`FLOOR`, quét `MAP`, `ZONE`, `ENDPOINT`, `SHELF`/`SHELF_ANCHOR`, sách). **Thủ thư:** chọn Tầng → Map `READY` → Robot `ACTIVE`, kích hoạt map, giao 5 luồng Job, xem WebRTC & báo cáo *(nghiệp vụ sách, mượn/trả... giữ nguyên như cũ; tương lai mở rộng tự động quét map cho Thủ thư)*. |
| **Định vị khi bật máy / đổi map** | Auto-Localization 4 lớp: **Last Known Pose (verify LiDAR) → `CHARGER` Endpoint Pose → AMCL Global Localization (xoay 360°) → Manual `initialpose` trên FE**. Giữ nguyên `LOCALIZED` khi idle/reconnect trên cùng map. |
| **Auto-Charge & Charger Queue** | Bỏ `CONFIG_BATTERY_ROBOT`, dùng `battery_low_pct` trong `ROBOT_MODEL`/`param_overrides`; `CHARGER` bận → cho robot sau về `PARK` trống chờ trong hàng đợi và tự động điều vào khi `CHARGER` trống. |
| **Camera Live Stream** | **WebRTC (WHEP) qua `bluenviron/mediamtx`** (H.264 640×480/720p từ robot, tách hoàn toàn khỏi MQTT, bỏ `robot/camera` JPEG/MJPEG cũ). |
| **Tuần tra vs Kiểm kê** | **Tuần tra:** đi qua điểm đã chọn, chụp ảnh upload R2 (kèm `endpoint_name`). **Kiểm kê:** gọi `docker/inventory-vision` (`books_v1.onnx` local + `qr_code_reader.py`) phát hiện sách, sách nghiêng (`is_tilted`, bỏ `tilt_degrees`), giải mã QR. |

### 1.3 Quy tắc thực thi & Báo lỗi phát sinh khi code (Agent Protocol)
Khi triển khai từng phase (`P2 → P5`) theo tài liệu này, nếu Agent đọc vào code thực tế (`Libbot_Robot`, `Libbot_BE`, `Libbot_FE`) và phát hiện **lỗi logic, lỗ hổng bảo mật, hardcode ẩn, hoặc xung đột nghiệp vụ** chưa được liệt kê trong doc:
1. **Giữ đánh giá khách quan tuyệt đối:** Không để code cũ, tên biến cũ hoặc context cũ kéo lệch kiến trúc mục tiêu trong doc; nếu code cũ sai với doc thì sửa code theo doc (hoặc raise hỏi nếu cần điều chỉnh thiết kế).
2. **Xây mới API sạch, KHÔNG vá chắp vá vào API cũ:** Tuyệt đối không cố nhồi hoặc bọc/vá logic mới vào các API cũ (`/api/robot-runtimes/real/...`, `maps/latest`, `arm/disarm`...) để tránh kéo theo nợ kỹ thuật cũ. Thay vào đó, **xây dựng luôn các API mới sạch sẽ** theo đúng hợp đồng trong tài liệu này (`/api/robot-models`, `/api/robots/...`, `/api/device/config`, `/api/floors/{floorId}/maps`, `/api/maps/{mapId}/operations-snapshot`, `/api/internal/mqtt/...`, `/api/internal/mediamtx/...`); các API cũ chỉ giữ tạm hoặc đánh dấu `[Obsolete]`/deprecated để **sau khi toàn bộ luồng mới chạy ổn định sẽ quét xóa sạch một lượt**.
3. **Không âm thầm bỏ qua lỗi hoặc tự ý đổi hướng.**
4. **Raise ngay cho user** theo mẫu ngắn gọn: **`[Repo / File:Dòng]` Mô tả lỗi thực tế → Ảnh hưởng → Đề xuất hướng xử lý chuẩn**.
5. **Thống nhất với user trước khi sửa** (nếu thay đổi đụng tới luồng nghiệp vụ/schema/API), sau đó cập nhật lại vào tài liệu này để giữ Single Source of Truth luôn chính xác.

---

## 2. Kiến trúc Dữ liệu & Phân ranh giới Cấu hình

### 2.1 ER Diagram & Các bảng chính

```mermaid
erDiagram
    ROBOT_MODEL ||--o{ ROBOT : "defines config for"
    FLOOR ||--o{ MAP : contains
    ROBOT ||--o{ MAP : "scanned by (source_robot_id)"
    ROBOT |o--o| MAP : "desired_active_map_id"
    MAP ||--o{ ENDPOINT : has
    MAP ||--o{ ZONE : has
    MAP ||--o{ SHELF_ANCHOR : "shelf pose on this map"
    FLOOR ||--o{ SHELF : "physical shelf"
    SHELF ||--o{ SHELF_ANCHOR : "anchored per map"
    ROBOT ||--o{ ROBOT_CREDENTIAL : authenticates
    ROBOT ||--o{ MOBILE_DEVICE : "pairs mobile screen"
    ROBOT ||--o{ JOB : runs
```

- **`ROBOT_MODEL`**: `id`, `code` (UNIQUE, vd `LIBBOT-M1`), `capabilities` (JSON), `default_params` (JSON), `is_active`, `created_at`, `updated_at`.
  - **`capabilities` (JSON — Hardware Feature Flags, dùng trực tiếp trong logic BE / FE / Robot):**
    `{"has_camera": true, "has_speaker": true, "has_auto_dock": true}`
    - `has_camera`: Có camera hay không (*BE* chặn kiểm kê/tuần tra nếu `false`; *FE* ẩn nút xem camera/kiểm kê; *Robot* bật/tắt luồng H.264 & chụp ảnh).
    - `has_speaker`: Có loa phát âm thanh/TTS hay không (*BE/Robot* tự bỏ qua bước `NOTIFY SPEAKER_TTS` nếu `false`).
    - `has_auto_dock`: Có hỗ trợ tự động lùi vào trạm sạc hay không (*BE* chặn auto-charge & luồng về sạc nếu `false`).
  - **`default_params` (JSON — 9 thông số vận hành mặc định của dòng máy, xem giải thích từng trường ở Mục 2.3):**
    `{"max_linear_speed": 0.5, "max_angular_speed": 1.0, "footprint_radius": 0.3, "battery_low_pct": 20, "telemetry_hz": 5, "book_detect_conf_threshold": 0.50, "shelf_clearance_m": 0.40, "amcl_localization_timeout_sec": 20.0, "idle_return_park_sec": 20}`
- **`ROBOT`** *(bỏ `map_id NOT NULL`)*:
  - `id` (UUID PK): Khóa chính nội bộ dùng cho API, DB, MQTT topic (`libot/v1/robots/{robot_id}/#`), SignalR.
  - `serial_number` (UNIQUE): Số sê-ri vật lý in tem trên thân xe (vd `LIBBOT-M1-0001`) để người dùng đối chiếu khi lắp đặt/Factory Reset.
  - `model_id` (FK → `ROBOT_MODEL.id`): Dòng máy mà robot kế thừa `capabilities` và `default_params`.
  - `name`: Tên hiển thị thân thiện trên Web (vd *"Libbot Tầng 1 - Xe 01"*).
  - `provisioning_state`: Trạng thái cấp phát (`REGISTERED` → `ACTIVE` → `DECOMMISSIONED`).
  - `param_overrides` (JSON nullable): Chỉ chứa **các key cần chỉnh riêng** cho con robot này (vd `{"max_linear_speed": 0.35}` để chạy chậm hơn mặc định). Nếu `NULL` thì dùng 100% `default_params` của `ROBOT_MODEL`; khi chạy sẽ gộp theo công thức `merge(default_params, param_overrides)`.
  - `desired_active_map_id` (FK nullable → `MAP.id`): Bản đồ mà User **mong muốn** robot chạy (Device Twin).
  - `reported_active_map_id` (FK nullable → `MAP.id`): Bản đồ mà Robot **báo về** là đang nạp và chạy thực tế.
  - `localization_state`: Trạng thái định vị (`UNLOCALIZED` | `LOCALIZING` | `LOCALIZED`).
  - `connection_state`: Trạng thái kết nối MQTT (`OFFLINE` | `ONLINE`).
  - `last_seen_at`: Thời điểm cuối cùng BE nhận được telemetry/heartbeat từ robot.
  - *Quy tắc lưu trữ & hiệu năng cho 5 cột trạng thái trên `ROBOT`:*
    - **Tách `desired` vs `reported`:** Tránh tình huống vừa bấm đổi sang Map B đã cho giao Job trên Map B trong khi robot thực tế vẫn đang chạy Nav2 ở Map A (hoặc tải Map B lỗi).
    - **Chặn Job an toàn:** Luôn kiểm tra đồng thời **`connection_state == ONLINE && localization_state == LOCALIZED`** (không tin `LOCALIZED` cũ khi xe đang `OFFLINE`).
    - **Chống `ONLINE` ảo khi BE restart:** Lúc BE khởi động lại, reset các xe đang `ONLINE` về `OFFLINE` (hoặc coi `last_seen_at` quá 30s là `OFFLINE`) cho tới khi nhận telemetry mới.
    - **Không spam SQL Server:** Tọa độ/vận tốc/pin 5 Hz chỉ giữ trong RAM (`RobotSessionRegistry`) và đẩy SignalR; SQL Server chỉ `UPDATE` bảng `ROBOT` **khi state thực sự thay đổi**, còn `last_seen_at` chỉ ghi giãn cách **30–60s/lần**.
  - *Tóm tắt 3 nhóm thuộc tính của `ROBOT` (dễ nhớ trước khi xem bảng chi tiết):*
    - **Nhóm 1 — Thông tin do Admin gõ trên Web (Lưu thẳng vào DB):** `id` (tự sinh 1 lần), `serial_number`, `model_id`, `name`, `param_overrides` (sửa `model_id`/`param_overrides` sẽ bắn MQTT `sync_config` cho xe `ONLINE`).
    - **Nhóm 2 — Vòng đời & Bản đồ chọn cho xe (Hành động quản lý → Lưu vào DB):** `provisioning_state` (`REGISTERED` → `ACTIVE` → `DECOMMISSIONED`) và `desired_active_map_id` (lưu map User chọn và gửi `activate_map` xuống xe).
    - **Nhóm 3 — Tình trạng thực tế từ Robot báo về (Giữ ở RAM, chỉ ghi DB khi thay đổi):** `reported_active_map_id` và `localization_state` (nhận từ telemetry 5 Hz, chỉ `UPDATE` SQL khi đổi giá trị); `connection_state` (chỉ ghi 1 lần khi đổi `ONLINE ↔ OFFLINE`); `last_seen_at` (RAM cập nhật liên tục, SQL ghi giãn cách `30–60s/lần`).
  - *Bảng quy định chi tiết cơ chế cập nhật từng thuộc tính của `ROBOT`:*

    | Thuộc tính | Nguồn & Thời điểm cập nhật | Cách ghi (RAM vs SQL Server) |
    |---|---|---|
    | `id` | BE tự sinh (UUID) lúc Admin tạo robot (`POST /api/robots`). | Ghi SQL 1 lần duy nhất, bất biến. |
    | `serial_number`, `model_id`, `name`, `param_overrides` | Admin nhập lúc tạo, hoặc sửa qua Admin UI (`PUT /api/robots/{id}`). | Ghi SQL ngay khi Admin lưu; nếu sửa `model_id`/`param_overrides`, BE bắn MQTT `sync_config` cho robot `ONLINE`. |
    | `provisioning_state` | `REGISTERED` (tạo mới / Factory Reset) → `ACTIVE` (BE tự nâng khi nhận `GET /api/device/config` + `robot/telemetry` đầu tiên) → `DECOMMISSIONED` (Admin ngừng dùng). | Ghi SQL ngay tại thời điểm chuyển trạng thái. |
    | `desired_active_map_id` | Admin/Thủ thư chọn kích hoạt map (`PUT /api/robots/{id}/active-map`), hoặc đặt `NULL` khi Factory Reset. | Ghi SQL ngay khi user bấm kích hoạt/reset, đồng thời BE gửi MQTT `activate_map`. |
    | `reported_active_map_id` | Robot gửi lên trong `robot/telemetry` (`activeMapId`). | Cập nhật RAM liên tục; **chỉ `UPDATE` SQL khi giá trị mới khác giá trị cũ trong RAM** (hoặc `NULL` khi Factory Reset). |
    | `localization_state` | Robot gửi lên trong `robot/telemetry` (`localizationState`). | Cập nhật RAM liên tục; **chỉ `UPDATE` SQL khi giá trị mới khác giá trị cũ trong RAM** (`UNLOCALIZED` ↔ `LOCALIZING` ↔ `LOCALIZED`). |
    | `connection_state` | `ONLINE`: nhận `robot/status: "online"` hoặc telemetry đầu tiên.<br/>`OFFLINE`: nhận `robot/status: "offline"` (LWT từ EMQX khi đứt kết nối đột ngột), hoặc watchdog thấy quá `30s` không có telemetry (dự phòng khi EMQX restart/rớt LWT), hoặc khi BE mới khởi động lại.<br/>*(Lưu ý: Xe đứng im ở `PARK`/kệ vẫn gửi `robot/telemetry` đều đặn `2–5 Hz` như nhịp tim nên vẫn luôn `ONLINE`; chỉ khi sập nguồn/mất Wi-Fi hẳn quá `30s` mới thành `OFFLINE`).* | Ghi SQL **1 lần duy nhất mỗi khi đổi `ONLINE ↔ OFFLINE`** và đẩy SignalR báo FE. |
    | `last_seen_at` | Mỗi khi BE nhận được `robot/telemetry` hoặc `robot/status` từ EMQX. | Cập nhật RAM mỗi gói tin; **chỉ `UPDATE` SQL khi chuyển `ONLINE ↔ OFFLINE` hoặc đã qua `30–60s` kể từ lần ghi DB trước**. |
- **`ROBOT_CREDENTIAL`**:
  - `id`, `robot_id` (FK → `ROBOT.id`), `type` (`MQTT_PASSWORD`), `secret_hash` (bản băm của `mqtt_secret`), `revoked_at` (nullable — khác `NULL` nghĩa là khóa đã bị thu hồi khi reset/decommission), `created_at`.
- **`MOBILE_DEVICE`** *(tách biệt với `ROBOT_CREDENTIAL` — xác thực màn hình cảm ứng / Mobile App gắn trên robot)*:
  - `id`, `robot_id` (FK → `ROBOT.id`), `device_name` (NVARCHAR(120), nullable), `secret_hash` (NVARCHAR(255), nullable khi đang chờ pair), `pairing_code_hash` (NVARCHAR(255), nullable — mã 6 chữ số `0–9` VD `492817`, dùng 1 lần), `pairing_expires_at_utc` (DATETIME2, TTL 5 phút), `paired_at_utc` (DATETIME2, nullable), `revoked_at_utc` (DATETIME2, nullable — khác `NULL` nghĩa là đã thu hồi), `created_at_utc` (DATETIME2).
  - *Quy tắc*: Cấp mã hoặc thu hồi `MOBILE_DEVICE` **không** làm gián đoạn kết nối MQTT/EMQX (`ROBOT_CREDENTIAL`) hay job đang chạy của robot. Mobile pair thành công dùng `deviceId + deviceSecret` để xin JWT ngắn hạn (`role=Reader`, claim `robot_id`).
- **`FLOOR`** (cấp cao nhất — single-tenant):
  - `id`, `name` (vd *"Tầng 1"*), `floor_number` (`1`, `2`...), `created_at`.
- **`MAP` (`LibraryMap`)** *(bỏ `MapData` `NVARCHAR(MAX)`)*:
  - `id`, `floor_id` (FK → `FLOOR.id`), `source_robot_id` (FK nullable → `ROBOT.id`, ghi nhận robot nào đã quét map này).
  - `name`, `status` (`DRAFT` → `READY` → `ARCHIVED`), `created_at` (dùng để sắp xếp bản đồ mới nhất lên đầu; **bỏ cột `version`** vì mỗi bản đồ trên tầng là một thực thể độc lập cho từng khu vực/lần quét, đã có `id`, `name`, `created_at` và `checksum_sha256` phân biệt nên không cần đánh số version).
  - `resolution` (mét/pixel, vd `0.05`), `origin_x`, `origin_y`, `origin_yaw` (tọa độ gốc `(0,0)` và góc xoay của bản đồ ROS), `width`, `height` (kích thước pixel của ảnh map).
  - `storage_path_pgm`, `storage_path_yaml`, `storage_path_preview`: Đường dẫn file trên ổ cứng BE.
  - `checksum_sha256`: Mã SHA-256 của file map (robot dùng để cache, không tải lại nếu giống nhau).
  - `zones_checksum`: Mã hash danh sách `ZONE` trên map (đổi mỗi khi CRUD `ZONE` để robot offline biết đường vẽ lại mask).
  - `created_at`.
- **`ENDPOINT`** *(thuộc từng `MAP`)*:
  - `id`, `map_id` (FK → `MAP.id`), `name`, `endpoint_type` (**chuẩn duy nhất 3 giá trị:** `WAYPOINT` = điểm điều hướng/tuần tra/đầu-cuối kệ; `CHARGER` = điểm trạm sạc; `PARK` = điểm đỗ chờ), `description`, `position_x`, `position_y`, `theta`, `is_active`.
  - *Quy tắc đa robot & ràng buộc toàn vẹn `ENDPOINT`:*
    - **Nhiều `PARK` trên 1 map:** Cho phép tạo nhiều điểm `PARK` (`PARK-1`, `PARK-2`...); khuyến nghị số `PARK` ≥ số robot chạy đồng thời trên map đó. Khi kích hoạt map (`PUT /api/robots/{id}/active-map`), nếu số robot dùng chung map > số `PARK` hiện có → BE cảnh báo trên UI. Khi điều xe về `PARK`, BE luôn chọn 1 `PARK` đang trống (không có xe khác đỗ hoặc đang di chuyển tới).
    - **Chặn xóa/tắt `Endpoint` đang dùng:** Trước khi xóa (`DELETE`) hoặc tắt (`IsActive = false`) một `Endpoint`, BE kiểm tra `SHELF_ANCHOR` (`start_endpoint_id` / `end_endpoint_id`). Nếu đang gắn với kệ → chặn (`409 Conflict` / `400`) và báo rõ tên kệ sách đang tham chiếu. Tương tự, chặn xóa/tắt `CHARGER` hoặc `PARK` cuối cùng của map đang có robot gán `desired_active_map_id`.
- **`SHELF` & `SHELF_ANCHOR`**:
  - `SHELF` gắn với `FLOOR` (qua `AISLE`) lưu thông tin nghiệp vụ/sách vật lý; bỏ `StartEndpointId`/`EndEndpointId` trực tiếp trên `Shelf`.
  - **`SHELF_ANCHOR`**: `id`, `shelf_id` (FK → `SHELF.id`), `map_id` (FK → `MAP.id`), `start_endpoint_id` (FK → `ENDPOINT.id`, điểm đầu kệ trên map này), `end_endpoint_id` (FK → `ENDPOINT.id`, điểm cuối kệ để robot quét dọc kệ khi kiểm kê).
- **`JOB`**: dùng `robot_id` (FK → `ROBOT.id`) + thêm `map_id` (FK nullable → `MAP.id` để ghi nhận tường minh job chạy trên bản đồ nào).

#### 2.1.1 Bảng tổng hợp State Machine & Luồng chuyển trạng thái chuẩn

| Đối tượng / Trường | Các trạng thái hợp lệ | Luồng chuyển trạng thái chuẩn & Giải thích chi tiết |
|---|---|---|
| **`MAP.status`** | `DRAFT`, `READY`, `ARCHIVED` | **Chỉ dùng 3 trạng thái sạch (không có `ACTIVE` và không có `MAPPING` trên `MAP`):**<br/>- **`DRAFT`** *(bản nháp — chưa có file map, cấm `activate_map`/Job)*: Admin tạo mới trên `FLOOR` (mỗi map là bản ghi độc lập, sắp xếp theo `created_at DESC`). Trong lúc robot đang chạy `start_mapping` (SLAM), `MAP.status` **vẫn giữ `DRAFT`**, còn trạng thái *"đang quét"* hiển thị qua cờ runtime `mappingActive = true` trong telemetry/RAM (nếu đứt mạng/sập nguồn giữa chừng không bị kẹt DB — Admin chỉ việc quét lại hoặc xóa hẳn `DRAFT`).<br/>- **`DRAFT → READY`**: Robot `finish_mapping` upload xong `.pgm` + `.yaml` lên disk BE, tạo xong `preview.png` và tính xong `checksum_sha256` + metadata → map sẵn sàng cho mọi robot trên tầng gắn điểm và kích hoạt. *(Không có chiều `READY → DRAFT`; muốn quét lại bản mới cho tầng thì tạo bản ghi `DRAFT` mới).*<br/>- **`READY → ARCHIVED`**: Lưu trữ map cũ để giữ lịch sử `JOB` (**chặn** nếu còn robot đang trỏ `desired_active_map_id` hoặc `reported_active_map_id` tới map này).<br/>- **`ARCHIVED → READY`**: Cho phép khôi phục nếu file `.pgm`/`.yaml` vẫn còn nguyên vẹn trên disk BE. *(Chỉ cho phép xóa hẳn `DELETE` khi map đang ở `DRAFT`)*. |
| **`ROBOT.provisioning_state`** | `REGISTERED`, `ACTIVE`, `DECOMMISSIONED` | **Luồng gọn 3 trạng thái:**<br/>- `REGISTERED`: Admin vừa tạo robot trên UI/CLI (đã sinh `device.json`), chờ nạp vào Pi.<br/>- `REGISTERED → ACTIVE`: Robot nạp `device.json`, kết nối EMQX (`mqtt_secret`), đồng bộ `GET /api/device/config` và gửi `robot/telemetry` đầu tiên thành công.<br/>- `ACTIVE → DECOMMISSIONED`: Ngừng sử dụng hẳn; thu hồi `mqtt_secret` (`revoked_at`) để chặn EMQX nhưng giữ lịch sử `JOB`.<br/>- *Factory Reset (`ACTIVE → REGISTERED`):* Thu hồi `mqtt_secret` cũ, cấp `device.json` mới, đưa về `REGISTERED` (và xóa `device.json` trên Pi để mở lại `LIBBOT-SETUP`). |
| **`ROBOT.connection_state`** | `OFFLINE`, `ONLINE` | - `OFFLINE → ONLINE`: Robot `CONNECT` EMQX thành công (HTTP Auth) và gửi telemetry/heartbeat.<br/>- `ONLINE → OFFLINE`: Mất kết nối (EMQX LWT) hoặc quá timeout không có heartbeat. |
| **`ROBOT.localization_state`** | `UNLOCALIZED`, `LOCALIZING`, `LOCALIZED` | - `UNLOCALIZED`: Robot mới boot, vừa đổi `map_id` (`activate_map`), hoặc mất định vị (`amcl_pose` covariance vượt ngưỡng) — **chặn mọi job di chuyển**.<br/>- `UNLOCALIZED → LOCALIZING`: Robot đang chạy chuỗi Auto-Localization 4 lớp.<br/>- `LOCALIZING → LOCALIZED`: AMCL hội tụ ổn định (qua `last_pose` / `CHARGER` / xoay 360° / chấm tay). **Giữ nguyên `LOCALIZED`** khi đứng chờ ở kệ, xong job, reconnect mạng, hoặc update Zone trên cùng map.<br/>- `LOCALIZING / LOCALIZED → UNLOCALIZED`: Quá timeout 4 lớp chưa hội tụ (báo FE chấm tay) hoặc bị đẩy lệch vị trí. |
| **Device Twin (`ROBOT` Map Sync)** | `desired_active_map_id` vs `reported_active_map_id` | - User bấm kích hoạt map (`PUT /api/robots/{id}/active-map`) → BE đặt `desired_active_map_id = mapId`.<br/>- Robot tải map (nếu khác `checksum_sha256`), khởi động Nav2 (`MAP_LOADED`), và báo về `reported_active_map_id = mapId` (khớp với `desired`).<br/>- Vì nằm trên từng `ROBOT`, 1 tầng có thể có nhiều map `READY` (vd Khu A, Khu B) cho nhiều robot chạy đồng thời. |

> [!NOTE]
> **Phân biệt rõ `ACTIVE` vs `ONLINE` (tránh nhầm 2 khái niệm):**
> - **`provisioning_state = ACTIVE`** *(Hồ sơ / Quyền vận hành)*: Xe đã nạp `device.json` và đồng bộ hợp lệ → là xe chính thức được phép dùng. **Khi tắt máy đi ngủ, xe vẫn giữ là `ACTIVE`**.
> - **`connection_state = ONLINE`** *(Tình trạng mạng ngay lúc này)*: Ngay giây phút này xe đang bật nguồn, có Wi-Fi và nối MQTT với Server (tắt máy / rớt mạng thành `OFFLINE`).
> - **Điều kiện chạy:** Kích hoạt bản đồ (`activate_map`) cần **`ACTIVE + ONLINE`** (xe hợp lệ và đang bật máy); giao Job di chuyển cần đủ 3 điều kiện **`ACTIVE + ONLINE + LOCALIZED`** (hợp lệ + đang bật máy + đã biết vị trí trên map).

#### 2.1.2 Chi tiết luồng chuyển trạng thái của `MAP.status` (`DRAFT` | `READY` | `ARCHIVED`)

| Chuyển từ → sang | Ai / Sự kiện kích hoạt | Điều kiện & Ràng buộc bắt buộc |
|---|---|---|
| *(Tạo mới)* → **`DRAFT`** | Admin tạo bản đồ mới trên tầng (`POST /api/floors/{floorId}/maps`) | Nhập `name` phân biệt khu vực/lần quét (sắp xếp danh sách theo `created_at DESC`). |
| **`DRAFT`** *(giữ nguyên)* | Robot chạy `start_mapping` / hủy quét / sập nguồn giữa chừng | Trạng thái *"đang quét"* hiển thị qua **`mappingActive = true`** từ telemetry của Robot (trong RAM/SignalR), **không đổi DB**. Nếu đứt giữa chừng, map vẫn là `DRAFT` → Admin bấm quét lại hoặc xóa hẳn được ngay. |
| **`DRAFT` → `READY`** | Robot `finish_mapping` & upload `.pgm` + `.yaml` (`POST /api/robots/{id}/maps/{mapId}/upload`) | **Chỉ chuyển sang `READY` khi** BE đã lưu xong `.pgm`/`.yaml`, tạo xong `preview.png`, tính xong `checksum_sha256` và metadata (`resolution`, `origin`, `width`, `height`). |
| **`READY` → `ARCHIVED`** | Admin bấm Lưu trữ map cũ | **Chặn** nếu còn bất kỳ robot nào đang trỏ `desired_active_map_id` hoặc `reported_active_map_id` vào map này (buộc chuyển robot sang map khác trước). |
| **`ARCHIVED` → `READY`** | Admin bấm Khôi phục *(nếu lỡ Archive nhầm)* | Chỉ cho khôi phục nếu file `.pgm`/`.yaml` + `checksum_sha256` của map đó vẫn còn nguyên vẹn trên disk BE. |
| **`DRAFT`** → *(Xóa hẳn)* | Admin bấm Xóa (`DELETE`) | Chỉ cho xóa cứng khi ở `DRAFT` (chưa từng có `JOB`). Đã lên `READY` thì chỉ chuyển `ARCHIVED` để bảo toàn lịch sử `JOB`. |

*(Lưu ý: Không có chiều `READY → DRAFT` — muốn quét lại bản đồ mới cho tầng, Admin tạo bản đồ mới ở `DRAFT` với `name` mới để không làm hỏng `SHELF_ANCHOR` và lịch sử `JOB` của bản đồ cũ.)*

### 2.2 Bảng đối chiếu thay đổi Database (Hiện tại → Mục tiêu & Lý do)

| Bảng | Hiện trạng trong code (`LiBot.Domain`) | Cần thêm / sửa / bỏ | Lý do cụ thể |
|---|---|---|---|
| **`ROBOT_MODEL`** | Chưa có (tham số đang rải/hardcode) | **Tạo mới** (`id`, `code`, `capabilities`, `default_params`, `is_active`) | Tránh hardcode tốc độ/footprint/tính năng cho từng robot; tạo robot mới chỉ cần chọn model để kế thừa cấu hình. |
| **`ROBOT`** | Chỉ có `Id`, `MapId` (NOT NULL), `Name`, `SerialNumber`, `Status` | **Bỏ `MapId` NOT NULL**; **thêm** `ModelId`, `ProvisioningState`, `ParamOverrides`, `DesiredActiveMapId`, `ReportedActiveMapId`, `LocalizationState`, `ConnectionState`, `LastSeenAt` | Robot xuất xưởng chưa gắn map và sẽ đổi nhiều map/tầng. Tách `Desired` vs `Reported` theo Device Twin; `LocalizationState` chặn job khi chưa định vị. |
| **`ROBOT_CREDENTIAL`** | Chưa có (MQTT dùng user tĩnh `real`/`sim`) | **Tạo mới** (`id`, `robot_id`, `type`, `secret_hash`, `revoked_at`, `created_at`) | Mỗi robot có mật khẩu MQTT riêng để EMQX HTTP Auth/ACL cô lập theo `robot_id`; hỗ trợ thu hồi & rotate secret khi cấp lại/reset. |
| **`MOBILE_DEVICE`** | Chưa có (Mobile chạy ẩn danh / `runtime="real"`) | **Tạo mới** (`id`, `robot_id`, `device_name`, `secret_hash`, `pairing_code_hash`, `pairing_expires_at_utc`, `paired_at_utc`, `revoked_at_utc`, `created_at_utc`) | Ghép nối màn hình Mobile trên robot bằng mã 6 chữ số (TTL 5 phút) không dùng mật khẩu; cấp JWT `role=Reader` + `robot_id`, tách biệt hoàn toàn với `ROBOT_CREDENTIAL` MQTT. |
| **`LibraryMap` (`MAP`)** | Có `FloorId`, `Name`, `Version` (string), `Width`, `Height`, `MapData` (`NVARCHAR(MAX)`), `Status` | **Thêm** `SourceRobotId`, `Resolution`, `OriginX/Y/Yaw`, `StoragePathPgm`, `StoragePathYaml`, `StoragePathPreview`, `ChecksumSha256`, `ZonesChecksum`; **bỏ `Version`** & **bỏ `MapData`** | Lưu `.pgm`/`.yaml`/PNG trên disk BE thay vì nhét JSON cell vào SQL Server; `ChecksumSha256` cache map; `ZonesChecksum` chống lệch zone khi offline; bỏ `Version` vì mỗi map trên tầng là thực thể độc lập (đã có `name`, `created_at`, `checksum_sha256`). |
| **`Shelf`** | Đang gắn `StartEndpointId`, `EndEndpointId` trực tiếp trên `Shelf` | **Tách `StartEndpointId`, `EndEndpointId` ra khỏi `Shelf`** (sang `SHELF_ANCHOR`) | `Endpoint` thuộc 1 `MAP` cụ thể. Gắn cứng trên `Shelf` làm 1 kệ chỉ tồn tại được trên 1 map duy nhất. |
| **`SHELF_ANCHOR`** | Chưa có | **Tạo mới** (`id`, `shelf_id`, `map_id`, `start_endpoint_id`, `end_endpoint_id`) | Ghim tọa độ của cùng 1 kệ vật lý (`SHELF`) lên từng bản đồ (`MAP`) của tầng (vì mỗi lần SLAM tạo gốc `(0,0)` khác nhau). |
| **`Job`** | Có `RobotId`, `WorkflowId`, `ScopeContext` (đã bỏ `ExecutionMode` ở P1) | **Thêm** `MapId` (FK nullable → `LibraryMap.Id`) | Ghi nhận tường minh job chạy trên map nào thay vì nhét ngầm vào `ScopeContext` JSON. |
| **`CONFIG_BATTERY_ROBOT`** | Bảng riêng (controller còn lỗi reset `is_active = 0` toàn bảng thiếu `WHERE`) | **Bỏ hẳn bảng `CONFIG_BATTERY_ROBOT`** & `RobotBatteryConfigController` | Gom `battery_low_pct` vào `ROBOT_MODEL.default_params` + `ROBOT.param_overrides` để có 1 nguồn cấu hình duy nhất. |
| **`WORKFLOW`** | Đang trùng 4 bản ghi `BOOKSHELF_INVENTORY`; chưa có unique constraint | **Dọn còn 1 bản chuẩn** + khóa `UNIQUE(Code)` cho workflow `SYSTEM` | Tránh chạy nhầm bản workflow cũ chứa fixture `ke-A` hoặc sai format step. |

### 2.3 Phân ranh giới cấu hình động & Giải thích `default_params`

| Tầng lưu trữ | Cấu hình nằm ở đây | Lý do phân loại |
|---|---|---|
| **DB (`ROBOT_MODEL.default_params` + `ROBOT.param_overrides`)** | `max_linear_speed`, `max_angular_speed`, `footprint_radius`, `battery_low_pct`, `telemetry_hz`, `book_detect_conf_threshold`, `shelf_clearance_m`, `amcl_localization_timeout_sec`, `idle_return_park_sec` | Thông số vận hành/nghiệp vụ dùng chung cho cả dòng máy hoặc chỉnh riêng từng con qua `GET /api/device/config` mà không cần SSH vào Pi. |
| **Local Robot (`/etc/libot/device.json` & `settings.json`/code trên Pi)** | - `device.json`: `robot_id`, `serial_number`, `mqtt_secret`, `broker_host`, `api_base_url`.<br/>- `settings.json`/hằng số an toàn: `STM32_ACK_TIMEOUT_SEC` (`0.15s`), `topic: "/cmd_vel"`, `imx500-tcp://127.0.0.1:9011`, `MANUAL_WHEEL_L_PLUS_W_M` (`0.30`), driver (`espeak`, `ros`). | Danh tính gốc của phần cứng và giao tiếp nội bộ cấp thấp trên Pi. **Không đưa lên DB** để tránh làm rối schema. |
| **Server BE (`.env` / `appsettings.json`)** | EMQX host/port (`8883`), MediaMTX URL, `CommandTimeoutSeconds`, `InternalApiBaseUrl`, thư mục lưu map trên disk BE, URL `docker/inventory-vision` | Cấu hình hạ tầng của server tự host; thay đổi theo môi trường deploy. |

**Ý nghĩa 9 thuộc tính trong `ROBOT_MODEL.default_params`:**
1. `max_linear_speed` (`0.5` m/s): Tốc độ tịnh tiến tối đa (Nav2, lái tay, và kẹp trần `min(robot, zone)`).
2. `max_angular_speed` (`1.0` rad/s): Tốc độ xoay tại chỗ / chuyển hướng tối đa.
3. `footprint_radius` (`0.3` m): Bán kính thân xe cho Nav2 costmap & hiển thị trên FE.
4. `battery_low_pct` (`20` %): Ngưỡng pin yếu kích hoạt auto-charge.
5. `telemetry_hz` (`5` Hz): Tần suất đẩy telemetry lên EMQX mỗi giây (có thể giảm xuống `2 Hz` nếu mạng yếu).
6. `book_detect_conf_threshold` (`0.50`, 0.0–1.0): Ngưỡng tin cậy tối thiểu để sidecar `inventory-vision` (`books_v1.onnx`) phát hiện sách & sách nghiêng khi **Kiểm kê**.
7. `shelf_clearance_m` (`0.40` m): Khoảng cách chuẩn robot giữ song song mặt kệ khi quét kiểm kê bằng LiDAR + Camera.
8. `amcl_localization_timeout_sec` (`20.0` s): Thời gian chờ tối đa khi chạy Auto-Localization trước khi báo `UNLOCALIZED`.
9. `idle_return_park_sec` (`20` s): Thời gian robot đứng chờ tại chỗ sau khi hoàn thành Job trước khi tự quay về điểm `PARK` trống (`> 0` chờ N giây; `= 0` về ngay sau khi xong Job; `< 0` tắt tự động về `PARK`).

---

## 3. Các Cơ chế Vận hành Cốt lõi

### 3.1 Giao tiếp `robot_id`, EMQX Open Source & Camera WebRTC (`MediaMTX`)
- **EMQX Open Source (`emqx/emqx`):**
  - Chạy container trong Docker Compose (`1883` MQTT, `8883` MQTTS, `18083` Dashboard), bắt buộc `EMQX_NODE_NAME=emqx@emqx.local`.
  - **HTTP Auth & ACL (thay cho `acl.conf` tĩnh):**
    - `POST /api/internal/mqtt/auth`: xác thực `username = robot_id`, `password = mqtt_secret` đối chiếu `ROBOT_CREDENTIAL` (`revoked_at IS NULL`).
    - `POST /api/internal/mqtt/acl`: chỉ cho phép `robot_id` pub/sub đúng namespace `libot/v1/robots/{robot_id}/#` (chặn robot này đọc/ghi topic robot khác).
  - **Topic MQTT:** `libot/v1/robots/{robot_id}/{backend/command | robot/telemetry | robot/map | robot/event | ...}`.
  - **SignalR / REST / JWT:** SignalR group `robot:{robot_id}`; REST `/api/robots/{robotId}/...`; JWT cấp cho robot dùng `sub=robot:{id}`, `role=Robot` (**tuyệt đối không** cấp `Admin`). Trạng thái runtime keyed theo `robot_id` trên Memory/DB (hoặc Redis khi scale).
- **Camera Live Stream qua WebRTC (`bluenviron/mediamtx`):**
  - *Hiện trạng lỗi:* `_camera_stream_worker` (`runtime_gateway.py` L560–579) mở/đóng `urllib.urlopen` từng frame từ `snapshot.jpg` (ảnh AI nặng) rồi đẩy qua **cùng kết nối TCP MQTT** (`robot/camera`) → `RobotCameraStreamService` → HTTP MJPEG, gây TCP Head-of-Line Blocking, trễ 2–5s và làm khựng lệnh/telemetry.
  - *Giải quyết:* Thêm container `bluenviron/mediamtx`; robot encode **H.264** (`640×480` hoặc `720p`, ~500–800 kbps) đẩy lên path `robots/{robot_id}`. **FE không gọi tự do không xác thực vào MediaMTX:** FE xin `stream_token` ngắn hạn từ BE (BE check quyền Admin/Thủ thư), rồi trình duyệt nối **WebRTC (WHEP)** tới MediaMTX qua chung Reverse Proxy; **MediaMTX chỉ gọi HTTP Auth về BE (`POST /api/internal/mediamtx/auth`) lúc bắt tay kết nối** để kiểm tra quyền `publish` (Robot: `robot_id`/`mqtt_secret`) và `read` (FE: `stream_token`). Sau khi bắt tay xong, luồng video UDP (< 300ms, 24–30 fps) chạy thẳng MediaMTX ↔ FE, tách hoàn toàn khỏi MQTT và BE (chỉ giữ `snapshot.jpg` nội bộ trên robot cho AI/QR).

#### 3.1.1 Đánh giá khách quan & Hướng phân tách giao tiếp toàn hệ thống

**1. Đánh giá khách quan hiện trạng (`Libbot_Robot` + `Libbot_BE`):**
- **Điểm bất hợp lý hiện tại:**
  1. `RobotMqttTransport.request_http()` đang bọc các route REST (`/api/book-guidance/...`, `/api/workflow-data/...`, `/api/jobs/...`) thành MQTT RPC (`robot/rpc-request`), rồi trên BE `RobotMqttRpcDispatcher` lại dùng `HttpClient` gọi loopback vào chính API của mình với **JWT `role=Admin`**. Trong khi đó, Robot **vẫn phải gọi HTTP trực tiếp** tới BE để upload ảnh và sắp tới là `GET /api/device/config`, upload/download `.pgm`/`.yaml`. Việc đi vòng qua MQTT RPC vừa tốn 2 lần serialize + HTTP loopback, vừa tạo lỗ hổng leo quyền (`Admin`).
  2. `robot/camera` đang nhồi binary JPEG qua MQTT gây nghẽn TCP cho cả lệnh điều khiển và telemetry.
- **Hướng kiến trúc chuẩn cần chốt:**
  - **Không dùng MQTT làm "ống dẫn thay HTTP".** Chỉ dùng **MQTT (qua EMQX)** cho dữ liệu **realtime, bất đồng bộ, phát hiện online/offline (LWT), và lệnh điều khiển tức thời**.
  - Dùng **HTTP/REST trực tiếp** (xác thực bằng token/credential `role=Robot`) cho **đồng bộ cấu hình, tải/upload file nặng (`.pgm`/`.yaml`/ảnh), và các tác vụ request-response dữ liệu nghiệp vụ** (báo cáo kiểm kê/tuần tra, tra cứu sách). *(Trong lúc chuyển tiếp P2, nếu tạm giữ `robot/rpc-request` cho một số step cũ thì bắt buộc hạ JWT từ `Admin` → `Robot` và thay `"real"` bằng `robot_id`, sau đó chuyển dần sang REST trực tiếp ở P3).*
  - Tách hẳn **Video Live** sang **MediaMTX (WebRTC)** và **UI Realtime** sang **SignalR** (FE không bao giờ nối trực tiếp MQTT).

**2. Ma trận giao tiếp chuẩn (Bên nào ↔ Bên nào | Giao thức | Trao đổi thông tin gì):**

| Bên gửi ↔ Bên nhận | Giao thức | Vai trò & Thông tin trao đổi cụ thể |
|---|---|---|
| **BE → Robot**<br>*(qua EMQX)* | **MQTT** (QoS 1)<br>`libot/v1/robots/{robot_id}/backend/command` | **Lệnh điều khiển tức thời & Job:**<br>- Map & SLAM: `activate_map` (metadata `map_id`, `checksum_sha256`, `zones_checksum`, `download_url`, `zones`, `endpoints`), `start_mapping`, `finish_mapping`, `update_navigation_zones`.<br>- Di chuyển & Nav2: `start_navigation`, `cancel_navigation`, `set_initial_pose`, `manual_velocity`, `manual_stop`.<br>- Hệ thống: `factory_reset`, lệnh điều phối bước Job. |
| **Robot → BE**<br>*(qua EMQX)* | **MQTT**<br>`libot/v1/robots/{robot_id}/robot/...` | **Trạng thái realtime & Sự kiện:**<br>- `robot/telemetry` (QoS 0, `telemetry_hz`): `timestamp`, `pose (x,y,yaw)`, `twist`, `battery`, `localizationState`, `navigationState`, `activeGoalId`, `plannedPath`, `mappingActive`, `navigationActive`, `reported_active_map_id`, `error`.<br>- `robot/map` (QoS 1): Lưới OccupancyGrid live khi robot đang quét SLAM (`mappingActive = true`).<br>- `robot/command-reply` (QoS 1): Kết quả nhận/chạy lệnh khớp theo `correlationId`.<br>- `robot/status` (QoS 1, retain + **LWT**): `{"status": "online" \| "offline"}` để EMQX báo rớt mạng.<br>- `robot/event` (QoS 1): Sự kiện tiến độ/hoàn tất Job (`job.execution.state`, `job.execution.completed`). |
| **Robot → BE**<br>*(trực tiếp)* | **HTTP / REST**<br>*(JWT `role=Robot`)* | **Cấu hình gốc, File nặng & Dữ liệu nghiệp vụ:**<br>- `GET /api/device/config`: Lấy `capabilities`, `effective_params`, `desired_active_map_id`, `zones_checksum` khi boot/reconnect.<br>- `POST /api/robots/{id}/maps/{mapId}/upload`: Upload `.pgm`, `.yaml` sau `finish_mapping`.<br>- `GET /api/maps/{mapId}/files`: Tải `.pgm`/`.yaml` về cache khi khác `checksum_sha256`.<br>- Upload ảnh/evidence & báo cáo: `/api/workflow-data/patrol/evidence` (R2 + `endpoint_name`), `/api/workflow-data/inventory/{reports,evidence}`, tra cứu `book-guidance` / `facility-guidance`. |
| **EMQX / MediaMTX → BE** | **HTTP / REST**<br>*(Internal API)* | **Xác thực & Phân quyền hạ tầng:**<br>- `POST /api/internal/mqtt/auth` & `/acl`: Xác thực `robot_id` + `mqtt_secret` (`ROBOT_CREDENTIAL`) và khóa quyền pub/sub đúng `libot/v1/robots/{robot_id}/#`.<br>- MediaMTX HTTP Auth: Kiểm tra quyền publish/read stream `robots/{robot_id}`. |
| **Robot → MediaMTX → FE** | **RTSP/WHIP → WebRTC (WHEP)** | **Camera Live Stream:** Luồng video **H.264** (`640×480`/720p) độ trễ `< 300ms`. FE xin `stream_token` từ BE, rồi nối WebRTC tới MediaMTX (qua Reverse Proxy); MediaMTX hỏi BE lúc bắt tay, sau đó video chạy thẳng MediaMTX ↔ FE. |
| **FE ↔ BE** | **REST + SignalR** | - **REST:** Quản trị `ROBOT_MODEL`, `ROBOT` (tạo/cấp lại/reset/gán map), `FLOOR`/`MAP`/`ZONE`/`ENDPOINT`/`SHELF_ANCHOR`, tạo Job, xem báo cáo, xin `stream_token`, nút bấm đơn lẻ / dừng khẩn cấp.<br>- **SignalR** (group `map:{mapId}` & `robot:{robot_id}`): **(1) BE → FE:** đẩy realtime telemetry của tất cả robot đang chạy trên `map:{mapId}`, live SLAM map (ở Trang Quản lý Bản đồ), trạng thái định vị/sạc, và tiến độ từng bước Job (`JobStepUpdated`); **(2) FE → BE (lái tay liên tục WASD/Joystick 10–15 Hz):** gửi vận tốc theo `robotId` qua SignalR, BE check giới hạn tốc độ từ RAM (`RobotSessionRegistry`, không query SQL) rồi đẩy `manual_velocity` (`QoS 0`) xuống MQTT. Robot có **Dead-man switch** tự dừng nếu quá `0.3–0.5s` không có nhịp lệnh mới. |
| **BE → `inventory-vision`** | **HTTP / REST**<br>*(nội bộ Docker, port 8001)* | **Kiểm kê AI local:** Gửi ảnh chụp kệ + `conf_threshold` (`book_detect_conf_threshold`) tới `POST /inspect`; nhận lại số lượng sách theo tầng kệ, cờ `is_tilted`, mã QR. |
| **Admin → Robot AP** | **HTTP (Local)**<br>`192.168.4.1` | **Onboarding tại chỗ:** Nạp `device.json` qua hotspot `LIBBOT-SETUP` (bảo vệ bởi `LIBBOT_FACTORY_SETUP_PIN`, tự khóa `403` sau khi ghi) và cấu hình Wi-Fi trên `LIBBOT-XXXX`. |

### 3.2 Onboarding, Phân quyền Admin/Thủ thư, Nạp `device.json` (2 Cách) & Factory Reset
- **3 tầng trạng thái độc lập:** (1) Network/MQTT (`LIBBOT-SETUP` / `LIBBOT-XXXX` AP fallback), (2) Provisioning (`REGISTERED → ACTIVE → DECOMMISSIONED`, bỏ `CLAIMED`/`claim_code`), (3) Device Twin (`desired` vs `reported` map + `MAP_LOADED` vs `LOCALIZED`).
- **Phân quyền rõ ràng:**
  - **Admin:** Tạo/sửa `ROBOT_MODEL`, tạo `ROBOT`, nạp `device.json`, cấp lại credential, Factory Reset / Decommission robot, và tạo toàn bộ dữ liệu nền (`FLOOR`, quét `MAP`, `ZONE`, `ENDPOINT`, `SHELF`/`SHELF_ANCHOR`, sách).
  - **Thủ thư (`Librarian`):** Chọn **Tầng** & **Map `READY`**, chọn **Robot `ACTIVE`**, kích hoạt map (`activate_map`), chấm `initialpose` khi cần, giao 5 luồng Job, xem camera WebRTC & duyệt báo cáo Kiểm kê/Tuần tra. *(Nghiệp vụ sách, mượn/trả... giữ nguyên như cũ; tương lai mở rộng thêm tính năng robot tự động quét map để Thủ thư tự tạo map & setup dữ liệu bản đồ giống Admin).*

```mermaid
flowchart LR
    A["Admin UI: Tạo ROBOT<br/>(serial, model_id) → REGISTERED"] --> B["BE sinh mqtt_secret<br/>→ Tải device.json (1 lần)"]
    B -->|"Cách 1: CLI/SSH"| C1["Script scp vào /etc/libot/device.json<br/>(chmod 600) + restart service"]
    B -->|"Cách 2: Wi-Fi Hotspot (ưu tiên)"| C2["Robot phát AP LIBBOT-SETUP<br/>→ Nhập PIN (env) upload device.json<br/>→ Tự khóa (403) & đổi AP LIBBOT-XXXX"]
    C1 --> D["Bật robot: chưa có Wi-Fi<br/>→ phát AP LIBBOT-XXXX (NetworkManager)"]
    C2 --> D
    D --> E["Nhập Wi-Fi → robot nối EMQX (HTTP Auth)<br/>→ gọi GET /api/device/config + telemetry → ACTIVE"]
```

- **Cách 1 (CLI/SSH):** Chạy script `./scripts/provision_robot.sh` `scp` vào `/etc/libot/device.json` (`chmod 600`) + restart service.
- **Cách 2 (Wi-Fi Hotspot — ưu tiên trước mắt):** Robot chưa có `device.json` phát `LIBBOT-SETUP` (`http://192.168.4.1`), yêu cầu nhập **PIN động qua `LIBBOT_FACTORY_SETUP_PIN` env (không hardcode)** → upload & ghi `/etc/libot/device.json` (`chmod 600`) → **tự khóa endpoint (`403`)** → đổi AP sang `LIBBOT-<4-ký-tự-cuối-serial>`. Trang setup local sau đó chỉ giữ cấu hình Wi-Fi, xem `serial_number`/trạng thái và Factory Reset.
- **Factory Reset (2 đầu: Tại chỗ trên `192.168.4.1` & Từ xa trên Web Admin):**
  - *Factory Reset tại chỗ trên Robot (`http://192.168.4.1`, bảo vệ bằng `LIBBOT_FACTORY_SETUP_PIN`):* Chỉ chạy nội bộ trên Pi (không sửa DB trên BE) — xóa `/etc/libot/device.json`, xóa Wi-Fi đã lưu, xóa cache (`/var/lib/libot/maps/...`, `last_pose.json`, cache `device/config`), mở khóa lại cổng upload (`403`) và phát lại `LIBBOT-SETUP`. Biến xe thành **"xe trắng"** hoàn toàn, sẵn sàng nạp `device.json` của server cũ hoặc mang sang server/thư viện khác dùng như xe mới.
  - *Factory Reset trên Web Admin (Thu hồi hoàn toàn / cấp lại từ đầu):*
    - Trên BE: Revoke `ROBOT_CREDENTIAL` cũ (`revoked_at = UtcNow`), đưa về `REGISTERED` (`desired_active_map_id = NULL`, `reported_active_map_id = NULL`, `localization_state = UNLOCALIZED`, vẫn giữ lịch sử `JOB`), sinh `mqtt_secret` mới và trả về `device.json` mới (1 lần) cho Admin tải.
    - Xuống Robot: Nếu đang `ONLINE`, BE gửi lệnh MQTT `factory_reset` để Pi tự xóa sạch thành "xe trắng" (`LIBBOT-SETUP`) rồi kick kết nối EMQX cũ; nếu đang `OFFLINE`, Admin bấm thêm Factory Reset trên `192.168.4.1` để xóa `device.json` cũ và nạp file mới. *(Nếu chuyển xe sang thư viện/server khác hẳn, chuyển bản ghi ở server cũ sang `DECOMMISSIONED`).*

#### 3.2.1 Chi tiết Payload & Hợp đồng dữ liệu (`device.json` & `GET /api/device/config`)
1. **Nội dung file `/etc/libot/device.json` (lưu trên Pi, `chmod 600`, BE chỉ xuất 1 lần khi tạo robot):**
   ```json
   {
     "robot_id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
     "serial_number": "LIBBOT-M1-0001",
     "mqtt_secret": "raw-secret-chi-xuat-1-lan",
     "broker_host": "mqtt.libbot.local",
     "broker_port": 8883,
     "broker_use_tls": true,
     "api_base_url": "https://api.libbot.local"
   }
   ```
   - *Ý nghĩa các trường & vì sao tách `robot_id` vs `serial_number`:*
     - `robot_id`: Khóa chính UUID do hệ thống dùng nội bộ (DB, API, MQTT username & topic `libot/v1/robots/{robot_id}/#`, SignalR) để ổn định tuyệt đối, không bị lỗi ký tự hay đổi format tên/tem xe.
     - `serial_number`: Số sê-ri vật lý in tem dán trên thân xe cho con người đọc và đối chiếu trên trang setup local.
     - `mqtt_secret`: Mật khẩu riêng của robot để đăng nhập EMQX và xác thực gọi API lên BE.
     - `broker_host`, `broker_port` (`8883` TLS / `1883`), `broker_use_tls`, `api_base_url`: Địa chỉ EMQX Broker và Backend API của thư viện tự host (vì robot xuất xưởng chưa biết trước địa chỉ server của từng nơi).
2. **Đồng bộ cấu hình (`GET /api/device/config` — Robot → BE khi boot / reconnect):**
   - *Xác thực:* Robot gửi `robot_id` + `mqtt_secret` (qua header `X-Robot-Id` / `X-Robot-Secret` hoặc đổi lấy JWT `role=Robot`); BE kiểm tra `ROBOT_CREDENTIAL` (`revoked_at IS NULL`) và `provisioning_state != DECOMMISSIONED`.
   - *Dữ liệu BE trả về cho Robot:*
     ```json
     {
       "robot_id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
       "serial_number": "LIBBOT-M1-0001",
       "name": "Libbot Tầng 1 - Xe 01",
       "provisioning_state": "REGISTERED",
       "model_code": "LIBBOT-M1",
       "capabilities": {
         "has_camera": true,
         "has_speaker": true,
         "has_auto_dock": true
       },
       "effective_params": {
         "max_linear_speed": 0.5,
         "max_angular_speed": 1.0,
         "footprint_radius": 0.3,
         "battery_low_pct": 20,
         "telemetry_hz": 5,
         "book_detect_conf_threshold": 0.50,
         "shelf_clearance_m": 0.40,
         "amcl_localization_timeout_sec": 20.0,
         "idle_return_park_sec": 20
       },
       "desired_active_map": {
         "map_id": "8c12a100-...",
         "floor_id": "1a2b3c4d-...",
         "checksum_sha256": "e3b0c442...",
         "zones_checksum": "9f86d081...",
         "download_url": "/api/maps/8c12a100-.../files",
         "zones": [],
         "endpoints": []
       }
     }
     ```
     *(Lưu ý: `desired_active_map` sẽ là `null` nếu robot chưa được gán bản đồ nào.)*
   - *Điều kiện chuyển `REGISTERED → ACTIVE`:* Khi robot đang ở `REGISTERED`, gọi `GET /api/device/config` thành công **và** kết nối EMQX gửi telemetry/heartbeat lần đầu → BE tự động chuyển sang **`ACTIVE`**.
3. **Luồng chi tiết chuyển từ `REGISTERED` → `ACTIVE` (sau khi đã nạp `device.json` & nhập Wi-Fi):**
   ```mermaid
   sequenceDiagram
       participant R as Robot (Pi)
       participant M as EMQX (MQTT)
       participant BE as Backend + DB
       participant FE as Web (SignalR)
       R->>R: Vào Wi-Fi thư viện, tắt AP LIBBOT-XXXX, đọc /etc/libot/device.json
       R->>M: CONNECT (username=robot_id, password=mqtt_secret, LWT=offline)
       M->>BE: POST /api/internal/mqtt/auth
       BE-->>M: 200 OK (ROBOT_CREDENTIAL hợp lệ, != DECOMMISSIONED)
       M-->>R: CONNACK
       R->>M: SUBSCRIBE backend/command & PUBLISH robot/status {"status":"online"}
       M->>BE: POST /api/internal/mqtt/acl (khóa libot/v1/robots/{robot_id}/#)
       R->>BE: GET /api/device/config (X-Robot-Id + X-Robot-Secret)
       BE-->>R: 200 OK (capabilities, effective_params, desired_active_map)
       R->>R: Bật/tắt module phần cứng theo capabilities & nạp params
       R->>M: PUBLISH robot/telemetry (gói đầu tiên)
       M->>BE: Forward robot/telemetry
       BE->>BE: Check: REGISTERED + synced config + ONLINE → DB: ACTIVE, last_seen_at
       BE-->>FE: SignalR (robot:{robot_id}) → UI nhảy sang ACTIVE / Trực tuyến
   ```
   - **Nguyên tắc phân biệt lần đầu vs lần bật lại (Stateless Robot, Stateful Backend):**
     - **Phía Robot:** Không phân biệt lần đầu hay lần thứ N; **mỗi lần khởi động** đều chạy đúng 1 quy trình chuẩn: nối Wi-Fi → EMQX → `GET /api/device/config` → check map cache & Auto-Localization 4 lớp (nếu có `desired_active_map`) → gửi `robot/telemetry`.
     - **Phía Backend:** Nhìn vào `ROBOT.provisioning_state` trong DB khi nhận `GET /api/device/config` + `robot/telemetry`: đang `REGISTERED` thì tự động nâng lên `ACTIVE` + `ONLINE`; đã `ACTIVE` sẵn (lần bật lại sau) thì giữ nguyên `ACTIVE`, chỉ bật `ONLINE` và cập nhật `last_seen_at`.
     - **Nếu mất mạng / tắt máy giữa chừng khi đang chuyển `REGISTERED → ACTIVE`:** DB vẫn giữ nguyên `REGISTERED`; hôm sau bật máy lại, robot chạy lại đúng quy trình khởi động trên và BE tự hoàn tất chuyển `REGISTERED → ACTIVE` (không bị kẹt state).

#### 3.2.2 Edge Cases & Cơ chế chống kẹt State (Onboarding & Vận hành)

1. **Giai đoạn Tạo → Kích hoạt (`REGISTERED` → `ACTIVE`):**
   - **Quên tải / làm mất file `device.json` khi còn ở `REGISTERED`:** Admin bấm **"Cấp lại `device.json`"** (`POST /api/robots/{id}/reissue-credentials`) hoặc xóa bản ghi `REGISTERED` để tạo lại. Khi cấp lại, BE: (1) kiểm tra `provisioning_state == REGISTERED`, (2) đặt `revoked_at = UtcNow` cho toàn bộ `ROBOT_CREDENTIAL` cũ (+ kick EMQX nếu đang nối bằng secret cũ), (3) giữ nguyên `robot_id`/`serial_number`, sinh `mqtt_secret` mới và lưu hash vào DB, (4) trả về `device.json` mới (1 lần).
   - **Ghi `device.json` qua `LIBBOT-SETUP` bị rớt mạng/lỗi giữa chừng:** Ghi theo kiểu **atomic write** (ghi file tạm → kiểm tra JSON đủ trường → rename sang `/etc/libot/device.json`), **chỉ khóa `403` sau khi ghi thành công**.
   - **Nạp nhầm `device.json` giữa các xe:** Trang setup local (`192.168.4.1`) hiển thị rõ `serial_number` của file vừa nạp để đối chiếu tem vật lý (và AP đổi thành `LIBBOT-<4 ký tự cuối serial>`); nếu nạp nhầm chỉ cần bấm **Factory Reset trên `192.168.4.1`** để mở lại `LIBBOT-SETUP` và nạp đúng file.
   - **Rớt mạng đúng lúc đồng bộ lần đầu (`REGISTERED → ACTIVE`):** Robot retry `GET /api/device/config` theo backoff (`5s → 10s → 30s`); BE xử lý chuyển `REGISTERED → ACTIVE` **idempotent**.

2. **Giai đoạn Đã `ACTIVE` & Đang vận hành:**
   - **Admin sửa `ROBOT_MODEL` (`default_params`, `capabilities`) hoặc `param_overrides` khi xe đang `ACTIVE`:** BE đẩy lệnh MQTT **`sync_config`** xuống các xe `ONLINE` bị ảnh hưởng để gọi lại `GET /api/device/config` (thông số nhẹ áp dụng ngay; nếu đang chạy Job thì đợi xong Job mới áp dụng).
   - **Admin xóa / `ARCHIVE` bản đồ đang được robot gán active:** BE **chặn xóa / `ARCHIVE`** nếu còn robot trỏ `desired_active_map_id` hoặc `reported_active_map_id` tới map đó (buộc chuyển robot sang map khác trước).
   - **Sửa `Zone` hoặc đổi `active-map` lúc robot đang `OFFLINE` hoặc đang chạy Job:** Đang chạy Job thì chặn đổi `active-map` (hoặc yêu cầu hủy Job trước); đang `OFFLINE` thì robot tự đồng bộ lại qua `GET /api/device/config` (`desired_active_map_id`, `zones_checksum`) khi bật máy.
   - **Đứt quét SLAM giữa chừng hoặc lỗi `activate_map`:** Vì bỏ trạng thái `MAPPING` trong DB, nếu robot mất kết nối khi đang quét thì map vẫn ở `DRAFT` (không bị kẹt DB), User bấm **Quét lại từ đầu** hoặc **Xóa** ngay; nếu tải map/Nav2 lỗi khi `activate_map` thì robot bắn sự kiện `MAP_LOAD_FAILED` kèm lý do qua `robot/event` để FE báo lỗi ngay.
   - **Chuyển `DECOMMISSIONED` / Factory Reset khi xe đang `ONLINE`:** Khi revoke `ROBOT_CREDENTIAL`, BE gửi `factory_reset` (nếu online) **và** gọi EMQX API ngắt (kick) kết nối hiện tại của `robot_id` đó ngay lập tức.
   - **Lệch đồng hồ (Clock Skew) trên Pi khi mới bật offline:** Bật đồng bộ giờ NTP trên Pi; với lệnh điều khiển tức thời ưu tiên `ttl_seconds` tương đối thay vì chỉ dựa vào đồng hồ UTC tuyệt đối của Pi.
   - **Robot mới `ACTIVE` nhưng chưa được gán bản đồ (`desired_active_map == null`):** Nav2 chưa khởi động (`navigationActive = false`, `localization_state = UNLOCALIZED`, `reported_active_map_id = null`), nhưng robot vẫn phải giữ kết nối EMQX và gửi `robot/telemetry` bình thường để hiển thị `ONLINE` và sẵn sàng nhận `start_mapping` hoặc `activate_map`.
   - **Rớt Wi-Fi vài giây trong lúc ĐANG chạy Job:** Nav2 chạy cục bộ dưới Pi nên xe vẫn đi tiếp và hoàn thành bước đó; Robot phải có **retry queue ngắn hạn** cho sự kiện quan trọng (`job.execution.state`, `job.execution.completed`, `MAP_LOAD_FAILED`) khi mất mạng; phía BE nếu thấy robot `OFFLINE` quá lâu (vd `> 3 phút`) khi Job đang `Running` thì đánh dấu cảnh báo/timeout để không bị treo vĩnh viễn trong `Active Jobs`.

### 3.3 Quản lý nhiều Map theo Tầng (`SHELF` vs `SHELF_ANCHOR`) & Vòng đời Map
- **Vì sao tách `SHELF` và `SHELF_ANCHOR`:** Cùng 1 kệ sách vật lý ở Tầng 1 nhưng trên Map 1 và Map 2 sẽ có gốc tọa độ `(0,0)` và góc xoay khác nhau. `SHELF` lưu thông tin nghiệp vụ/sách thuộc `FLOOR`; `SHELF_ANCHOR (shelf_id, map_id, start_endpoint_id, end_endpoint_id)` ghim tọa độ kệ riêng cho từng map. Khi activate map, BE kiểm tra map đã đủ `SHELF_ANCHOR`, `CHARGER`, `PARK` chưa.

```mermaid
sequenceDiagram
    participant U as User (Web app)
    participant BE as Backend + Local Map Disk
    participant R as Robot
    U->>BE: POST /api/floors/{floorId}/maps {name} → MAP(DRAFT)
    U->>BE: POST /api/robots/{id}/mapping/start {mapId}
    BE->>R: start_mapping {map_id}
    R-->>BE: robot/map (live grid) + telemetry mappingActive=true (MAP vẫn là DRAFT)
    U->>BE: POST /api/robots/{id}/mapping/finish
    BE->>R: finish_mapping {map_id}
    R->>BE: POST /api/robots/{id}/maps/{mapId}/upload (map.pgm, map.yaml)
    BE->>BE: Lưu file lên disk BE, tính checksum_sha256 → MAP(READY)
    U->>BE: (gắn SHELF_ANCHOR, CHARGER/PARK, ZONE trên map)
    U->>BE: PUT /api/robots/{id}/active-map {mapId}
    BE->>BE: Check đủ anchor/CHARGER/PARK → ROBOT.desired_active_map_id = mapId
    BE->>R: activate_map {map_id, checksum, zones_checksum, download_url, zones, endpoints}
    R->>BE: GET /api/maps/{mapId}/files (chỉ tải khi cache local khác checksum)
    R->>R: Restart Nav2 với map mới → chạy Auto-Localization 4 lớp
    R-->>BE: telemetry reported_active_map_id = mapId, LOCALIZED (hoặc UNLOCALIZED)
```

- **Kiểm tra Map đủ điểm (2 thời điểm — chỉ gắn điểm sau khi Map đã `READY`):**
  1. *Trên UI chỉnh sửa/danh sách Map:* Chỉ khi map đạt `READY` (đã có `preview.png`, `resolution`, `origin`), Admin mới gắn `CHARGER`/`PARK`/`WAYPOINT`/`ZONE`/`SHELF_ANCHOR`. BE lấy danh sách toàn bộ kệ (`SHELF`) thuộc tầng đó đối chiếu với bảng `SHELF_ANCHOR` của map này để trả về **Checklist sẵn sàng** (ví dụ: `CHARGER` ✅ 1 điểm; `PARK` ✅ 2 điểm; `Kệ A, B` ✅ đã ghim; `Kệ C, D, E` ⚠️ chưa ghim).
  2. *Khi user bấm Kích hoạt map (`PUT /api/robots/{id}/active-map`):* Thiếu `CHARGER` hoặc `PARK` thì **chặn không cho activate**; nếu số robot đang dùng chung map > số điểm `PARK` hiện có thì cảnh báo bổ sung thêm `PARK`; còn thiếu `SHELF_ANCHOR` của một vài kệ (như `Kệ C, D, E`) thì **vẫn cho activate** (vì map có thể chỉ phục vụ Khu A), nhưng cảnh báo trên UI và chặn ở bước tạo job Kiểm kê/Tìm sách cho riêng các kệ chưa ghim đó.
- **Lệnh `activate_map` (BE → Robot qua MQTT):** Là lệnh MQTT do **BE gửi xuống cho Robot** trên topic `libot/v1/robots/{robot_id}/backend/command` ngay khi user chọn map (`PUT /api/robots/{id}/active-map`), hoặc robot tự thực hiện khi bật máy đồng bộ `GET /api/device/config` thấy `desired_active_map_id != reported_active_map_id` (thay thế cho cặp `start_navigation_mode` + `maps/latest` cũ). Khi nhận `activate_map`, robot thực hiện 4 bước: (1) đặt `localization_state = UNLOCALIZED` & `navigationReady = false`, check cache tải `.pgm`/`.yaml` nếu khác `checksum_sha256`, (2) rebuild `keepout_mask`/`speed_mask` nếu khác `zones_checksum`, (3) tắt Nav2 cũ (hoặc SLAM nếu đang chạy) và restart Nav2 với map mới (`MAP_LOADED`), (4) chạy Auto-Localization 4 lớp và báo `reported_active_map_id` về BE. *(Lưu ý: Trong lúc Nav2 đang restart chuyển map, BE chỉ cho phép chạy Job / `Test Move` khi đủ điều kiện **`reported_active_map_id == desired_active_map_id && navigationReady == true && localization_state == LOCALIZED`**).*
- **Device Twin & Cache:** `ROBOT.desired_active_map_id` vs `reported_active_map_id` lưu trạng thái chọn map bền vững trong DB. Đổi tầng chỉ là chọn map `READY` thuộc Floor 2 rồi activate.

#### 3.3.1 Quy trình Tạo Map (`DRAFT`) → Quét SLAM → Lưu (`READY`) & Tổ chức lưu trữ Disk
1. **Quy trình từng bước từ lúc tạo đến khi Map đạt `READY` và sẵn sàng chạy nhiệm vụ:**
   - **Bước 1 — Tạo bản đồ (`→ DRAFT`):** Admin chọn `FLOOR`, nhập `name` và chọn robot `ACTIVE` + `ONLINE` đi quét (`POST /api/floors/{floorId}/maps`) → BE tạo dòng `MAP` với `status = DRAFT`, `source_robot_id = robotId` (chưa có file trên disk). *(Nếu tạo xong chưa quét gì cả hoặc muốn làm lại, Admin xóa cứng dễ dàng qua `DELETE /api/maps/{mapId}` rồi tạo lại, hoặc giữ nguyên `DRAFT` đó để bấm quét luôn).*
   - **Bước 2 — Bắt đầu quét (`start_mapping` — Loại trừ lẫn nhau với Nav2):** Admin bấm Bắt đầu quét (`POST /api/robots/{id}/mapping/start { mapId }`) → BE kiểm tra robot không chạy Job nào rồi gửi MQTT `start_mapping`. **Bắt buộc trên Robot:** Phải **tắt hẳn Nav2/AMCL trước** khi bật **ROS SLAM** (đưa `navigationActive = false`, `localization_state = UNLOCALIZED`, `reported_active_map_id = null`, `mappingActive = true`) để tránh 2 node cùng chiếm `/scan`, `/cmd_vel` và phát xung đột transform `map → odom`. *(Trong DB, `MAP.status` vẫn là `DRAFT`).*
   - **Bước 3 — Vừa lái tay vừa xem độ phủ SLAM trực tiếp:**
     - Admin lái tay WASD/Joystick trên Web (qua **SignalR → BE → MQTT `manual_velocity`**).
     - ROS SLAM liên tục xuất lưới ô vuông `OccupancyGrid` (`-1` = chưa quét **xám**, `0` = vùng trống **trắng**, `100` = tường/kệ **đen**).
     - Cứ mỗi `1–2s` (khi bản đồ mở rộng), Robot nén lưới gửi qua **MQTT (`robot/map`)** lên BE; BE **không lưu vào SQL** lúc đang quét mà đẩy thẳng xuống FE qua **SignalR** cùng với tọa độ xe từ `robot/telemetry` → `<canvas>` trên FE vẽ bản đồ nở rộng dần để thấy góc nào còn **xám** mà lái vào quét kín. *(Nếu sập nguồn/rớt mạng giữa chừng, map vẫn là `DRAFT` để quét lại hoặc xóa, không bị kẹt).*
   - **Bước 4 — Kết thúc quét & Lưu file (`finish_mapping` → `READY` — Chống mất map):**
     - Admin bấm Lưu/Kết thúc (`POST /api/robots/{id}/mapping/finish`) → BE gửi MQTT `finish_mapping`.
     - Robot xuất `map.pgm` (ảnh bản đồ Nav2) và `map.yaml` (`resolution`, `origin`) **lưu tạm vào `/var/lib/libot/tmp_mapping/{mapId}/` trước**, rồi mới tắt SLAM (`mappingActive = false`, xe ở trạng thái nghỉ `navigationActive = false`) và gọi **HTTP `POST /api/robots/{id}/maps/{mapId}/upload`** gửi lên BE. *(Nếu upload rớt Wi-Fi, giữ lại file tạm để retry mà không mất công quét lại; chỉ xóa thư mục tạm khi BE trả `200 OK`).*
     - BE lưu `map.pgm`, `map.yaml` vào `/var/lib/libbot/maps/floor-{floorId}/{mapId}/`, sinh ảnh **`preview.png`** cho FE, đọc `resolution`/`origin`/`width`/`height` từ `map.yaml`, tính **`checksum_sha256`**, rồi cập nhật DB bảng `MAP` sang **`status = READY`**.
   - **Bước 5 — Gắn dữ liệu lên Map `READY` (Admin làm 1 lần):** Ảnh `preview.png` hiện trên Web để Admin chấm **`CHARGER`** (≥ 1), **`PARK`** (khuyên ≥ số robot chạy chung), **`WAYPOINT`** (khu vực/tuần tra/đầu-cuối kệ), vẽ **`ZONE`** (`KEEPOUT`/`SPEED_LIMIT`), và ghim **`SHELF_ANCHOR`** cho từng kệ trên tầng (Web hiển thị checklist điểm còn thiếu).
   - **Bước 6 — Kích hoạt Map & Định vị để chạy nhiệm vụ:** Thủ thư/Admin chọn **Tầng → Map `READY` → Robot `ACTIVE` (`ONLINE`)** → bấm kích hoạt (`PUT /api/robots/{id}/active-map`) → Robot nhận `activate_map`, tải cache nếu khác `checksum_sha256`, dựng mask `ZONE`, bật Nav2, báo `reported_active_map_id` và tự chạy **Auto-Localization 4 lớp** tới **`LOCALIZED`**. Đủ 3 điều kiện **`ACTIVE` + `ONLINE` + `LOCALIZED`** là giao được ngay 5 luồng nhiệm vụ.
2. **Tổ chức lưu trữ Map (tách rạch ròi Metadata SQL vs File vật lý trên Disk):**
   - **SQL Server (bảng `MAP`):** Chỉ lưu metadata nhẹ (`id`, `floor_id`, `source_robot_id`, `name`, `status`, `resolution`, `origin_x/y/yaw`, `width`, `height`, `checksum_sha256`, `zones_checksum`, đường dẫn file, `created_at`).
   - **Ổ cứng Server BE (Docker Volume `/var/lib/libbot/maps`):** Tổ chức theo cây phân cấp cố định để không bao giờ trùng tên và dễ xóa/backup:
     ```text
     /var/lib/libbot/maps/floor-{floorId}/{mapId}/
     ├── map.pgm       # Bản đồ gốc cho Nav2
     ├── map.yaml      # Tỉ lệ & gốc tọa độ ROS
     └── preview.png   # Ảnh nền sắc nét cho FE
     ```
   - **Ổ cứng Robot (Cache `/var/lib/libot/maps`):**
     ```text
     /var/lib/libot/maps/{mapId}/{checksum_sha256}/
     ├── map.pgm / map.yaml
     └── keepout_mask.pgm / speed_mask.pgm   # Sinh từ Zone theo zones_checksum
     ```
   - **Cơ chế Checksum:** Khi nhận `activate_map`, Robot kiểm tra đã có thư mục `{mapId}/{checksum_sha256}` chưa — có rồi thì dùng luôn, khác/chưa có mới gọi `GET /api/maps/{mapId}/files` tải về. Tương tự, khi thấy `zones_checksum` thay đổi lúc đồng bộ `GET /api/device/config`, Robot tự vẽ lại `keepout_mask`/`speed_mask` mới.
- **Phân ranh giới 3 màn hình trên FE (không nhồi nhét, không chắp vá — bỏ hẳn `/dispatch` / `DispatchWorkflowPage.tsx`):**
  1. **Trang Quản lý Bản đồ (Admin):** Tạo `DRAFT`, quét SLAM (`start_mapping` → render `<canvas>` SLAM live → `finish_mapping` → `READY`), và gắn dữ liệu tĩnh trên map `READY` (`CHARGER`, `PARK`, `WAYPOINT`, `ZONE`, `SHELF_ANCHOR` + Checklist).
     - *UX đặt `Endpoint` chuẩn xác ngoài đời thật (khắc phục việc chấm mò trên ảnh 2D `5cm/pixel`):*
       1. **Nút *"Lấy tọa độ hiện tại của Robot"* (`Use Current Robot Pose` — ưu tiên nhất cho `CHARGER` & `SHELF_ANCHOR`):** Lái tay robot ngoài đời (kết hợp xem Camera WebRTC) tới đúng vị trí & góc xoay mong muốn (vd lùi vừa khít trạm sạc hoặc đứng trước đầu/cuối kệ canh vừa khung sách) rồi bấm nút này để tự điền chính xác `(position_x, position_y, theta)` từ `robot/telemetry`.
       2. **Hiển thị `footprint_radius` (`0.3m`) & cảnh báo đè tường:** Khi kéo đặt điểm trên bản đồ 2D, vẽ luôn vòng tròn thân xe + mũi tên hướng xoay được; nếu vòng tròn chạm pixel tường đen thì cảnh báo đỏ để tránh Nav2 bị kẹt costmap.
       3. **Nút *"Chạy thử tới điểm này"* (`Test Move`):** Khi robot đang `ACTIVE + ONLINE + LOCALIZED`, cho phép chạy thử tới `(x, y, theta)` vừa đặt để kiểm tra thực tế ngoài đời & qua Camera rồi tinh chỉnh lại nếu lệch.
  2. **Trang Quản lý Robot (Admin):** Tạo/sửa `ROBOT_MODEL`, tạo/cấp lại `device.json`, Factory Reset / Decommission, và **Gán / Kích hoạt Map (`PUT /api/robots/{id}/active-map`) cho từng Robot** *(việc gán map cho robot nằm ở đây, không nằm trong Tab Vận hành)*.
  3. **Tab Vận hành (`/operations` — `OperationsPage.tsx` + `OperationsMap2D.tsx`):** **Chỉ** vận hành & theo dõi robot trên các bản đồ **`READY`** theo luồng 4 bước trực quan:
     - *Bước 1 — Chọn Tầng (`FLOOR`):* Gọi `GET /api/floors/{floorId}/maps?status=READY` hiển thị các map `READY` của tầng.
     - *Bước 2 — Chọn 1 Map `READY` (`selectedMapId`):* Hiển thị nền `preview.png` (metadata `resolution`/`origin`/`width`/`height`) cùng `Endpoint` (`CHARGER`/`PARK`/`WAYPOINT`), `Zone`, `SHELF_ANCHOR`. FE **subscribe SignalR group `map:{mapId}`** để vẽ **tất cả robot `ACTIVE + ONLINE` đang chạy map này** (`reported_active_map_id == mapId`) lên bản đồ, đồng thời hiển thị danh sách các robot đó và danh sách `Active Jobs` trên map.
     - *Bước 3 — Chọn 1 Robot (`selectedRobotId` — đồng bộ 2 chiều Map ↔ Danh sách):* Bấm chọn từ danh sách **HOẶC click thẳng icon robot trên bản đồ** (cả 2 tự highlight/select đồng bộ). Trên bản đồ highlight nổi bật robot đang chọn + `plannedPath` của riêng nó; panel điều khiển mở khóa: chấm `initialpose` (nếu `UNLOCALIZED`), **Lái thủ công** (WASD/Joystick qua SignalR + E-Stop) & **Camera WebRTC**, và **Giao nhiệm vụ** (chọn 1 trong 5 luồng hoặc Custom workflow, nhập param thuộc `selectedMapId` rồi bấm Chạy — tự khóa nếu thiếu `capabilities`, thiếu `SHELF_ANCHOR`, hoặc chưa đạt `ACTIVE + ONLINE + LOCALIZED`).
     - *Bước 4 — Danh sách Nhiệm vụ đang chạy (`Active Jobs`) & Pop-up Chi tiết từng bước:* Hiển thị Job đang `Pending`/`Running` (cập nhật qua SignalR); click vào 1 Job mở **Pop-up (Modal/Drawer)** xem **Timeline từng bước (`WORKFLOW_STEP`: đã xong / đang chạy / lỗi)**, `job_id`, `map_id`, `robot_id`, tham số & dữ liệu kết quả từng bước (tiện cho Dev debug), kèm nút **Hủy Job** và link **Xem Báo cáo chi tiết**.
  - *Dọn code cũ từ `DispatchWorkflowPage` trong `OperationsPage.tsx`:* (1) bỏ hardcode `runtimeId = 'real'` & `isReal`, thay bằng `map:{mapId}` + `selectedRobotId`; (2) dời API/types/utils đang import từ `../dispatch/*` sang `features/operations/` trước khi xóa thư mục `features/dispatch`; (3) bỏ `occupancyGridToMapMetadata` (JSON cell), bỏ `setInterval` polling thừa (dùng SignalR), bỏ cơ chế `arm/disarm`/`leaseId` cũ (dùng JWT + `ROBOT.provisioning_state = ACTIVE`); (4) tách `OperationsPage.tsx` thành các component con gọn nhẹ.

### 3.4 Auto-Localization 4 lớp & Vòng đời `LOCALIZED` (chuẩn Nav2/AMCL)
- *Hiện trạng lỗi:* `start_navigation_mode` trong `runtime_gateway.py` (L1093, L1238–1241) luôn reset cứng `localization_state = "UNLOCALIZED"` khi được gọi lại, khiến robot đứng yên ở kệ sách 1 lúc bị bắt chấm tay lại dù không hề mất vị trí.
- **Vòng đời 3 trạng thái (`UNLOCALIZED` ↔ `LOCALIZING` ↔ `LOCALIZED`):**
  ```mermaid
  stateDiagram-v2
      [*] --> UNLOCALIZED: Boot / Đổi map / Mất định vị
      UNLOCALIZED --> LOCALIZING: Bắt đầu 4 lớp hoặc nhận initialpose
      LOCALIZING --> LOCALIZED: Khớp LiDAR & AMCL hội tụ
      LOCALIZING --> UNLOCALIZED: Quá timeout 20s (chờ chấm tay)
      LOCALIZED --> UNLOCALIZED: Bị đẩy lệch / covariance vượt ngưỡng
  ```
  *(Cả `UNLOCALIZED` và `LOCALIZING` đều **chặn mọi Job di chuyển**; chỉ `LOCALIZED` mới được chạy Job.)*
- **Robot chạy Localization chính xác KHI NÀO? (4 thời điểm):**
  1. **Mới bật máy / Khởi động lại Nav2:** Khi gọi `GET /api/device/config` thấy đã có `desired_active_map != null` → nạp map, bật Nav2 → chạy chuỗi 4 lớp. *(Chưa gán map thì giữ nguyên `UNLOCALIZED`).*
  2. **Đổi sang Bản đồ mới (`activate_map`):** Khi đổi `map_id` hoặc `checksum_sha256` mới → reset `UNLOCALIZED`, khởi động lại Nav2 với map mới → chạy chuỗi 4 lớp.
  3. **Bị đẩy lệch / trượt bánh nặng khi đang `LOCALIZED`:** AMCL phát hiện `amcl_pose` covariance vượt ngưỡng an toàn → tự tụt về `UNLOCALIZED` (ngắt di chuyển để tránh đâm tường) và chạy lại định vị.
  4. **User chủ động chấm tay `initialpose` trên `/operations`:** Khi Lớp 1–3 thất bại hoặc user muốn chỉnh lại vị trí → nạp tọa độ mới vào AMCL (`LOCALIZING` kiểm tra khớp LiDAR 1–2s) → `LOCALIZED`.
- **Khi nào KHÔNG chạy lại (Giữ nguyên `LOCALIZED`):** Nav2/AMCL vẫn chạy liên tục trên **cùng `map_id` & `checksum_sha256`** — đứng chờ ở `PARK`/kệ sách, vừa xong Job, rớt Wi-Fi/MQTT rồi reconnect, hoặc chỉ cập nhật `ZONE` (`keepout_mask`/`speed_mask`).
- **Chuỗi fallback 4 lớp:**
  1. **Lớp 1 — Last Known Pose (có kiểm chứng LiDAR):** Đọc `(map_id, x, y, yaw)` từ `/var/lib/libot/last_pose.json`, nạp `/initialpose` và **kiểm tra `amcl_pose` covariance hội tụ** trong 2–3s → `LOCALIZED`.
  2. **Lớp 2 — `CHARGER` Endpoint Pose:** Nếu `last_pose` không khớp (vd vừa chuyển sang Floor 2 và đặt ở trạm sạc), nạp tọa độ `(x, y, yaw)` của `ENDPOINT` loại `CHARGER` trên map active và kiểm tra khớp LiDAR 2–3s → `LOCALIZED`.
  3. **Lớp 3 — AMCL Global Localization + Tự xoay chậm 360°:** Gọi `/reinitialize_global_localization` rải hạt toàn map + xoay chậm tại chỗ (check LiDAR tránh va chạm) tối đa `amcl_localization_timeout_sec` (`20s`) để AMCL hội tụ → `LOCALIZED`.
  4. **Lớp 4 — Unhappy case (Manual Initial Pose trên FE):** Quá timeout vẫn chưa hội tụ → dừng xoay, giữ `UNLOCALIZED` (**chặn job di chuyển**) và báo Tab Vận hành (`/operations`) để user chấm tay.

### 3.5 Đồng bộ `ZONE` khi có nhiều Robot & nhiều Map
- *Hiện trạng lỗi:* `ZoneController.RefreshActiveRuntimeZones` duyệt `RobotRuntimeService` theo `ExecutionMode` (`real`), bỏ sót robot đang offline (bật lại chạy theo mask cũ!), lưu phẳng `maps/`, và chưa kẹp trần tốc độ theo `ROBOT_MODEL`.
- *Giải quyết:*
  - Thêm `MAP.zones_checksum` (đổi mỗi khi CRUD `ZONE`); khi robot gọi `GET /api/device/config` hoặc `activate_map`, nếu khác checksum local thì tự rebuild `keepout_mask`/`speed_mask` trước khi chạy job.
  - Đổi `RefreshActiveRuntimeZones(mapId)` sang duyệt theo `robot_id` (`reported_active_map_id == mapId`).
  - Lưu mask gọn trong `/var/lib/libot/maps/{map_id}/{checksum}/`; áp dụng `effective_max_speed = min(robot.effective_params.max_linear_speed, zone.max_speed)`. *(Tương lai nếu map nghiêng góc, mở rộng thêm `polygon_json` nullable).*

### 3.6 Auto-Charge, Hàng đợi trạm sạc (`CHARGER`) & Tự động về `PARK` khi rảnh
- *Hiện trạng lỗi (`LowBatteryChargingCoordinator.cs` & `RobotBatteryConfigController.cs`):*
  1. Gắn cứng `"real"` (L44, L79, L83, L240) và tra ngược `robotId` từ `mapId` (`GetRobotIdByMapAsync`, L100) → sai hoàn toàn khi 2 robot dùng chung 1 map.
  2. Đọc ngưỡng pin từ `CONFIG_BATTERY_ROBOT` (L109) và `RobotBatteryConfigController` chạy `UPDATE ... SET is_active = 0` thiếu `WHERE robot_id`.
  3. Chưa kiểm tra `capabilities.has_auto_dock`, `localization_state == LOCALIZED`, và `is_charging == false` (đang cắm sạc ở mức `15% → 19%` vẫn có thể bị hiểu nhầm là pin yếu).
  4. Chưa có **Hysteresis** (L122 reset `Triggered = false` ngay khi `battery > threshold`, dễ nhấp nháy kích hoạt lại khi pin dao động `19.8% ↔ 20.2%`).
  5. Chặn cứng nếu map có `> 1` điểm `CHARGER` (L209 `chargers.Count != 1`), và chưa có hàng đợi khi dùng chung `CHARGER`.
- *Cách adapt / sửa chuẩn:*
  - Bỏ `CONFIG_BATTERY_ROBOT`, dùng `effective_params.battery_low_pct`.
  - `LowBatteryChargingCoordinator` keyed `_episodes` theo `robot_id` từ telemetry; kiểm tra `capabilities.has_auto_dock == true` (nếu `false` chỉ cảnh báo FE, không tạo job sạc), `localization_state == LOCALIZED`, `is_charging == false`.
  - **Chống nhấp nháy & xung đột Job:** Dùng **Hysteresis `+5%`** (chỉ reset `Triggered = false` khi `battery > battery_low_pct + 5` và không còn job sạc đang chạy). Nếu pin yếu đúng lúc robot đang chạy Job khác, BE hủy/dừng sạch Job đang chạy đó trước khi dispatch Job về sạc để tránh 2 Job tranh chấp Nav2.
  - **Charger Queue (`charger_endpoint_id`):** Cho phép map có `≥ 1` điểm `CHARGER` — ưu tiên chọn `CHARGER` **đang trống**; nếu mọi `CHARGER` đều bận → đưa Robot 2 vào `waiting_charger_queue`, chọn 1 điểm `PARK` **đang trống** (chưa có xe khác đỗ hoặc đang tới) để điều về chờ & báo FE; khi Robot 1 rời `CHARGER` (nhận job mới hoặc sạc đầy tự nhường ra `PARK` trống nếu có xe chờ) → giải phóng và **tự động pop Robot 2** vào `CHARGER`.
- **Tự động quay về `PARK` khi rảnh sau khi xong Job (`Idle Return to PARK`):**
  - *Hiện trạng lỗi (`Libbot_Robot`):* `workflow_engine.py` (L555–615) tự chạy bước `__return_to_wait_point` ngay trong lòng mỗi Job (trừ sạc), làm Job bị kéo dài thêm thời gian quay về `PARK` mới báo xong; đồng thời `runtime_gateway.py` (`get_park_endpoint()`, L896–900) ném `ValueError` nếu map có `> 1` điểm `PARK` (`"keep only one"`), còn lọc `'WAIT'`/`'WAIT POINT'` cũ và robot tự chọn `PARK` không biết xe khác có đang đỗ không.
  - *Cách adapt / sửa chuẩn:*
    1. Bỏ `__return_to_wait_point` trong `workflow_engine.py` (chạy xong bước `END` là báo Job `COMPLETED` ngay) và bỏ hàm `get_park_endpoint()` cứng 1 `PARK` trong `runtime_gateway.py`.
    2. Chuyển quyền điều phối về **Backend** dựa trên **`effective_params.idle_return_park_sec`** (mặc định `20s`; `0` = về ngay; `< 0` = tắt): khi robot báo Job `COMPLETED` (không phải `ROBOT_RETURN_AND_CHARGING`) và không có Job `Pending` tiếp theo, BE bắt đầu đếm `idle_return_park_sec`.
    3. Hết thời gian chờ mà robot vẫn `ONLINE` + `LOCALIZED` + rảnh → BE chọn 1 điểm `PARK` **đang trống**, giữ chỗ và gửi lệnh di chuyển về `PARK` xuống robot.
    4. **Preempt:** Nếu đang đếm chờ hoặc đang chạy về `PARK` mà có **Job mới** hoặc **Auto-Charge**, BE hủy ngay việc về `PARK` và giải phóng chỗ `PARK` vừa giữ để ưu tiên Job mới / về sạc.

### 3.7 Adapt 5 Luồng Workflow chuẩn, `docker/inventory-vision` & Nâng cấp Báo cáo FE
Giữ nguyên thuật ngữ step trong DB (`PROCESS_DATA`, `EVALUATE`, `MOVE`, `SCAN`, `CAPTURE_IMAGE`, `NOTIFY`, `END`):

| Luồng | Chuỗi Step (`WORKFLOW_STEP`) | Adapt & Sửa lỗi cần làm |
|---|---|---|
| **Luồng 1: Dẫn đến sách** | `MOVE` → `NOTIFY` (`SPEAKER_TTS`) → `END` | Resolve `target` từ `SHELF_ANCHOR(shelf_id, reported_active_map_id)`; gắn `JOB.robot_id` + `JOB.map_id`; skip `NOTIFY` nếu `has_speaker = false`. |
| **Luồng 2: Dẫn đến khu vực** | `MOVE` → `NOTIFY` (`SPEAKER_TTS`) → `END` | Chặn nếu `UNLOCALIZED` hoặc `Endpoint` không thuộc `reported_active_map_id`; skip `NOTIFY` nếu `has_speaker = false`. |
| **Luồng 3: Kiểm kê (`BOOKSHELF_INVENTORY`)** | `PROCESS_DATA` (`ADVANCE_INVENTORY_SCOPE`) → `EVALUATE` → `MOVE` → `SCAN` → `PROCESS_DATA` (`VERIFY_BOOK`) → `END` | Dọn 4 bản trùng DB còn **1 bản chuẩn**; resolve `start`/`end_endpoint` từ **`SHELF_ANCHOR`**; `SCAN` gọi **`docker/inventory-vision`** (`POST /inspect` + `conf_threshold = book_detect_conf_threshold`) chạy `books_v1.onnx` local (phân tầng `detect_shelf_tiers`, sách nghiêng `is_tilted`, giải mã QR `qr_code_reader.py`); **nâng cấp Báo cáo Kiểm kê FE** sang **thống kê Kệ → Tầng** (*Đủ `X/Y` / Thiếu / Sai vị trí / Có sách nghiêng*, bỏ `tilt_degrees`). |
| **Luồng 4: Tuần tra (`LIBRARY_PATROL`)** | `PROCESS_DATA` (`ADVANCE_PATROL_ENDPOINT`) → `EVALUATE` → `MOVE` (`PATROL`) → `CAPTURE_IMAGE` → `END` | Override `target_endpoints` theo `reported_active_map_id`; `CAPTURE_IMAGE` upload ảnh lên **R2** (không chạy detect sách) kèm `endpoint_id`, `endpoint_name` cho `PatrolReportView`. |
| **Luồng 5: Về điểm sạc (`ROBOT_RETURN_AND_CHARGING`)** | `MOVE` → `NOTIFY` (`SPEAKER_TTS`) → `END` | Lấy `CHARGER` thuộc `reported_active_map_id`, đi qua **Charger Queue** (`CHARGER` bận → `PARK` trống chờ → tự vào khi trống). |

- **Code cũ cần loại bỏ để tránh nhầm lẫn:**
  1. `Libbot_Robot/robot_app/hardware/roboflow_patrol.py`, lệnh `patrol_begin`/`patrol_loop` gọi `serverless.roboflow.com` và biến `patrol_threshold` (đã thay bằng `docker/inventory-vision` ONNX local).
  2. `CONFIG_BATTERY_ROBOT` & `RobotBatteryConfigController`.
  3. Luồng `robot/camera` JPEG qua MQTT & `RobotCameraStreamService` HTTP MJPEG (thay bằng WebRTC MediaMTX ở P4).
  4. Logic `LiBotDatabaseInitializer.SeedLibraryReferenceDataAsync` tự chèn lại dữ liệu mẫu (`LIB-A3-0001`...) mỗi lần restart BE dù DB đã có dữ liệu thật (`B0001`...).

### 3.8 Kịch bản End-to-End: Từ Tạo Robot đến Chạy Nhiệm vụ (7 Bước)
1. **Admin tạo Robot trên Web (`→ REGISTERED`):** Chọn `ROBOT_MODEL` (`LIBBOT-M1`), nhập `serial_number` & tên → BE lưu `REGISTERED` và xuất file `device.json` (1 lần).
2. **Nạp `device.json` & Nhập Wi-Fi thư viện:** Qua **Cách 1** (CLI/SSH `./scripts/provision_robot.sh`) hoặc **Cách 2** (Hotspot `LIBBOT-SETUP` nhập PIN `LIBBOT_FACTORY_SETUP_PIN` upload `device.json` → tự khóa `403` & đổi `LIBBOT-XXXX` → nhập Wi-Fi thư viện).
3. **Robot tự kết nối & lên `ACTIVE` (`REGISTERED → ACTIVE`):** Robot vào Wi-Fi → nối EMQX (`POST /api/internal/mqtt/auth` & `/acl`) → gọi `GET /api/device/config` nhận `capabilities` + `effective_params` → gửi `robot/telemetry` đầu tiên → BE tự động chuyển sang **`ACTIVE`** và báo Web qua SignalR.
4. **Chuẩn bộ Bản đồ của Tầng *(nếu tầng chưa có map `READY`)*:** Admin tạo `MAP` (`DRAFT`), chạy `start_mapping` (vừa lái tay qua SignalR vừa xem lưới SLAM `robot/map` trên `<canvas>`) → `finish_mapping` upload `.pgm`/`.yaml` → `MAP(READY)`; sau đó gắn `CHARGER`, `PARK`, `ZONE` và `SHELF_ANCHOR`.
5. **Thủ thư chọn Robot & Kích hoạt Bản đồ (`activate_map`):** Chọn **Tầng → Map `READY` → Robot `ACTIVE`** → bấm kích hoạt map (`PUT /api/robots/{id}/active-map`) → BE gửi lệnh `activate_map` qua MQTT → Robot kiểm tra cache `/var/lib/libot/maps/{mapId}/{checksum_sha256}/` (tải nếu khác), dựng mask `ZONE`, bật Nav2 và báo `reported_active_map_id`.
6. **Robot tự Định vị 4 lớp (`UNLOCALIZED → LOCALIZED`):** Tự chạy fallback `last_pose.json` → `CHARGER` → xoay 360° toàn map → (nếu quá timeout mới báo FE chấm tay `initialpose`), đạt **`LOCALIZED`**.
7. **Giao & Chạy 5 Luồng Nhiệm vụ:** Thủ thư giao Job (Dẫn đến sách / Dẫn đến khu vực / Kiểm kê / Tuần tra / Về điểm sạc) → BE kiểm tra `ACTIVE` + `ONLINE` + `LOCALIZED` + `capabilities` + `SHELF_ANCHOR` → đẩy lệnh xuống robot thực thi và trả kết quả/báo cáo về Web.

---

## 4. Lộ trình Triển khai (P1 → P5)

### 4.1 Đã hoàn thành
- **[x] P1 & Đồng bộ `main` vào `refactor/remove-sim`:** Đã xong & verify build/test trên cả 3 repo đều đứng tại nhánh `refactor/remove-sim`: `Libbot_Robot` (`f95f335`), `Libbot_BE` (`a7c4c41`, `dotnet test LiBot.sln` pass), `Libbot_FE` (`ce6c334`, `npm run build` pass).

### 4.2 Kế hoạch các Phase tiếp theo (P2 → P5)

| Phase | Mục tiêu chính | Deliverables cốt lõi | Tiêu chí kiểm thử (Done) |
|---|---|---|---|
| **[ ] P2: Multi-Robot, `ROBOT_MODEL`, EMQX & Onboarding P1 (`Cách 1`)** | Đổi `execution_mode`/`real` sang `robot_id`; quản lý model linh hoạt; EMQX Open Source; chạy trọn `REGISTERED → ACTIVE`; vá bảo mật & dọn DB | - **DB:** thêm `ROBOT_MODEL`, `ROBOT_CREDENTIAL`, sửa `ROBOT` (`model_id`, bỏ `MapId` NOT NULL), `JOB.robot_id`, bỏ `CONFIG_BATTERY_ROBOT`; dọn 4 bản trùng `BOOKSHELF_INVENTORY` + khóa `UNIQUE(Code)`.<br/>- **BE:** chặn `LiBotDatabaseInitializer` seed đè DB có sẵn; CRUD `/api/robot-models` & `/api/robots`, `POST /api/robots/{id}/reissue-credentials`, `GET /api/device/config`, `RobotSessionRegistry` (keyed theo `robot_id`, telemetry 5 Hz chỉ giữ RAM + SignalR, SQL chỉ `UPDATE` khi state đổi, throttle `last_seen_at` 30–60s, reset stale `ONLINE` khi BE khởi động + watchdog `30s`), `LowBatteryChargingCoordinator` (keyed theo `robot_id`, dùng `battery_low_pct` + `has_auto_dock` + `is_charging == false` + Hysteresis `+5%` + dừng sạch Job đang chạy), `POST /api/internal/mqtt/{auth,acl}`, bắn MQTT `sync_config` khi sửa config, sửa JWT `role=Robot` (bỏ `Admin`), bỏ `[AllowAnonymous]` ở API nhạy cảm.<br/>- **Tooling & FE:** **Admin UI + CLI** tạo model/robot, xuất & cấp lại `device.json` (**Cách 1** `./scripts/provision_robot.sh`); trong `OperationsPage.tsx` bỏ `'real'`/`isReal`, bỏ `arm/disarm`/`leaseId` & `setInterval` polling thừa, chọn robot `ACTIVE` theo `robotId` & subscribe SignalR `robot:{robotId}`.<br/>- **Infra:** `emqx/emqx` (`EMQX_NODE_NAME=emqx@emqx.local`).<br/>- **Robot:** đọc `robot_id` từ `/etc/libot/device.json`, gọi `GET /api/device/config`, topic `libot/v1/robots/{robot_id}/#`, ưu tiên `ttl_seconds` trên lệnh tức thời + bật NTP. | Restart BE không đẻ lại dữ liệu mẫu/trùng workflow; Admin tạo robot (`REGISTERED`) → nạp `device.json` → Robot kết nối EMQX & đồng bộ (`ACTIVE`), kể cả khi mất mạng bật lại sau; 2 robot chạy đồng thời & cô lập topic trên EMQX; SQL Server không bị spam 5 Hz. |
| **[ ] P3a: Multi-Map/Floor, `SHELF_ANCHOR`, SLAM/Lái tay & Auto-Localization** | 1 robot nhiều map nhiều tầng; Device Twin; lưu trữ Map disk chuẩn; lái tay SignalR; tự định vị 4 lớp (giữ `LOCALIZED`); dọn hẳn UI 3D | - **DB:** `FLOOR` (cấp cao nhất), `MAP` (`status` 3 trạng thái `DRAFT`/`READY`/`ARCHIVED`, `checksum_sha256`, `storage_path_*`, bỏ `MapData` & `Version`), tách `SHELF_ANCHOR` khỏi `Shelf`.<br/>- **BE:** `/api/floors/{id}/maps` (trả toàn bộ map `READY` của tầng), lưu Map chuẩn `/var/lib/libbot/maps/floor-{floorId}/{mapId}/map.{pgm,yaml}` + `preview.png`, `PUT /api/robots/{id}/active-map` (check anchor/`CHARGER`/`PARK`, cảnh báo nếu thiếu `PARK` cho nhiều xe, chặn xóa/Archive map đang gán), chặn xóa/tắt `Endpoint` đang gắn `SHELF_ANCHOR` hoặc `CHARGER`/`PARK` cuối cùng, lái tay liên tục qua **SignalR** (check RAM `RobotSessionRegistry` → MQTT `QoS 0`).<br/>- **Robot:** cache `/var/lib/libot/maps/{mapId}/{checksum_sha256}/`, `activate_map`, gửi `MAP_LOAD_FAILED` nếu lỗi, giữ `LOCALIZED` khi idle/reconnect, Auto-Localization 4 lớp, chặn job khi `UNLOCALIZED`, **Dead-man switch `0.3–0.5s`** cho `manual_velocity`.<br/>- **FE:** dời import từ `../dispatch/*` sang `features/operations/` rồi **xóa hẳn route `/dispatch`, `DispatchWorkflowPage.tsx` & `RobotScene3D.tsx`**; tách riêng **Trang Quản lý Bản đồ** (SLAM `<canvas>` + UX đặt `Endpoint`: *Lấy tọa độ Robot*, `footprint_radius`, *Chạy thử tới điểm*), **Trang Quản lý Robot** (gán map `active-map`), và **Tab Vận hành `/operations`** (`OperationsPage.tsx` + `OperationsMap2D.tsx` tách component nhỏ, bỏ `occupancyGridToMapMetadata`, chọn **Tầng → Map `READY`**, subscribe `map:{mapId}` hiện mọi robot `ONLINE` trên map, chọn 2 chiều Map ↔ List, lái tay SignalR, giao 5 flow/Custom, `Active Jobs` + Pop-up Timeline từng bước). | Vừa lái tay qua SignalR vừa xem SLAM phủ xám/trắng/đen ở Trang Quản lý Bản đồ; lưu & switch map Floor 1 / Floor 2 ở Trang Quản lý Robot; trên `/operations` chọn Tầng → Map `READY` thấy mọi robot trên map, click chọn 1 robot trên map/list để highlight, lái tay, giao Job & bấm vào `Active Jobs` xem Pop-up tiến độ từng bước. |
| **[ ] P3b: 5 Workflow chuẩn, `Idle Return to PARK`, REST Migration & Báo cáo FE** | Adapt 5 luồng theo `SHELF_ANCHOR` & `capabilities`; điều phối về `PARK` trống; chuyển RPC nghiệp vụ sang REST; nâng cấp báo cáo Kiểm kê | - **DB:** thêm `JOB.map_id`.<br/>- **BE:** điều phối **Idle Return to `PARK` trống** theo `idle_return_park_sec` (preempt khi có Job mới/sạc), chuyển dần RPC nghiệp vụ (`inventory/patrol/guidance`) sang **REST trực tiếp** (bỏ `maps.latest`), adapt **5 luồng** (`SHELF_ANCHOR`, `capabilities`, `inventory-vision` nhận `conf_threshold`, `CAPTURE_IMAGE` kèm `endpoint_name`).<br/>- **Robot:** bỏ `__return_to_wait_point` (`workflow_engine.py`) & `get_park_endpoint()` cứng 1 `PARK` (`runtime_gateway.py`), xóa `roboflow_patrol.py`/`patrol_threshold`.<br/>- **FE:** **nâng cấp Báo cáo Kiểm kê** Kệ → Tầng (Đủ/Thiếu/Sai/Nghiêng, bỏ `tilt_degrees`). | 5 luồng & báo cáo Kệ→Tầng chạy chuẩn trên nhiều map/robot; hết `idle_return_park_sec` tự về `PARK` trống; sạch code Roboflow & MQTT RPC loopback cũ. |
| **[ ] P4: Đồng bộ `ZONE`, Charger Queue & Camera WebRTC (`MediaMTX`)** | Chống lệch Zone khi offline; Charger Queue dùng chung; stream camera WebRTC < 300ms có xác thực qua BE | - **DB & BE:** `MAP.zones_checksum`, `ZoneController` đẩy theo `robot_id`; **Charger Queue** (`CHARGER` bận → chọn `PARK` trống chờ → tự vào); `POST /api/internal/mediamtx/auth` & cấp `stream_token` cho FE; bỏ `robot/camera` MQTT/MJPEG cũ.<br/>- **Infra:** thêm `bluenviron/mediamtx` qua Reverse Proxy (hỏi BE khi `publish` & `read`).<br/>- **Robot:** cache `keepout_mask.pgm`/`speed_mask.pgm` trong `/var/lib/libot/maps/{mapId}/{checksum_sha256}/`, đồng bộ `zones_checksum`, `min(robot_speed, zone_speed)`, đẩy **H.264** lên MediaMTX.<br/>- **FE:** xin `stream_token` từ BE rồi xem camera **WebRTC (WHEP)**; hiển thị trạng thái chờ sạc tại `PARK`. | Sửa Zone lúc robot tắt → bật lại tự rebuild mask; 2 robot xếp hàng `CHARGER` qua các `PARK` trống; WebRTC mượt (< 300ms), có phân quyền xem, không nghẽn MQTT. |
| **[ ] P5: Wi-Fi Hotspot (`LIBBOT-SETUP`), Offline Cache & Factory Reset** | Nạp `device.json` qua `LIBBOT-SETUP` (**Cách 2**); AP fallback Wi-Fi; cache offline; Factory Reset 2 đầu *(mở rộng sau: tự động quét map cho Thủ thư)* | - **BE:** Factory Reset (revoke `ROBOT_CREDENTIAL`, kick EMQX nếu online, đưa về `REGISTERED` giữ lịch sử `JOB`, cấp `device.json` mới), cấp `device/config` đầy đủ.<br/>- **Robot:** trang setup local (`http://192.168.4.1`) hỗ trợ **Cách 2** (`LIBBOT-SETUP`, **PIN động `LIBBOT_FACTORY_SETUP_PIN` env**, atomic write kiểm tra JSON hợp lệ rồi mới khóa `403` → `LIBBOT-XXXX`), hiển thị `serial_number` đối chiếu & nút **Factory Reset tại chỗ** (xóa `device.json`, Wi-Fi, cache → mở lại `LIBBOT-SETUP`), NetworkManager Wi-Fi + AP fallback + cache `device/config` offline.<br/>- **FE:** Admin UI nút Factory Reset & tải `device.json` mới. | Robot chưa có `device.json` phát `LIBBOT-SETUP` → nhập PIN upload → tự khóa & đổi `LIBBOT-XXXX` → nhập Wi-Fi → offline vẫn chạy được từ cache; Factory Reset tại chỗ hoặc từ Web Admin đưa xe thành "xe trắng" dùng lại được trên server khác. |

---

## 5. Tham chiếu Audit P1 (Các vấn đề cấu trúc gốc đã phát hiện)

- **Bản chất `real`/`sim` cũ:** Trước P1, hệ thống gộp chung 4 khái niệm (danh tính `robot_id`, mẫu phần cứng `ROBOT_MODEL`, môi trường ROS, dữ liệu test) vào một cờ `execution_mode = "real" | "sim"`.
- **Các điểm còn tồn đọng từ Audit P1 cần xử lý tiếp trong P2–P3:**
  - `RobotRuntimeService` đang dùng `appsettings.json` (`RobotRuntimes:real`) thay vì đọc từ bảng `ROBOT` trong DB; `VoiceTools` đang mặc định `GuidanceRuntimeId = "real"`.
  - `RobotMqttRpcDispatcher.cs` L50–51 cấp JWT `role=Admin` cho RPC từ robot; một số endpoint (`arm`/`cancel`/`execution events`/`inventory scan`) đang để `[AllowAnonymous]`.
  - Lưu map SLAM trước đây luôn gắn vào Floor đầu tiên (`GetFirstFloorIdAsync`) và không nhận `floorId`; `MAP.Version` cũ lưu dạng chuỗi bị sắp xếp sai (`"9"` trước `"10"`) và không có ý nghĩa khi 1 tầng có nhiều map độc lập (bỏ hẳn ở P3, dùng `name`, `created_at`, `checksum_sha256`).
