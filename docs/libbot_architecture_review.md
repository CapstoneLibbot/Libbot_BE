# LiBot (`LIBBOT`): Kiến trúc Production & Lộ trình Triển khai (P1 → P5)

> [!IMPORTANT]
> **Tài liệu này là Single Source of Truth duy nhất** hợp nhất toàn bộ đánh giá kiến trúc, thiết kế DB, EMQX, MediaMTX WebRTC, Onboarding (`user_setup.md`), và kế hoạch triển khai **P1 → P5** cho 3 repo (`Libbot_Robot`, `Libbot_BE`, `Libbot_FE`).

---

## 1. Handoff nhanh (Đọc 1 phút để nắm toàn bộ bối cảnh)

### 1.1 Trạng thái dự án & Môi trường Dev hiện tại
- **[x] Đã hoàn thành P1 & Đồng bộ nhánh `refactor/remove-sim` trên cả 3 repo (đã merge `main`, sẵn sàng check local trước khi vào P2):**
  - `Libbot_Robot` (branch `refactor/remove-sim`, commit `f95f335`, đã chứa `main` `8cbc44d`): xóa Gazebo, `use_sim_time`, nhánh `simulation` trong `robot_app`.
  - `Libbot_BE` (branch `refactor/remove-sim`, commit `a7c4c41` — đã merge `main` `9f6e551` & resolve conflict, `dotnet test LiBot.sln` pass): xóa sim stores/endpoints, thêm migration `20261213100000_RemoveExecutionMode`, nhận enum `PatrolReportStatus` từ `main`.
  - `Libbot_FE` (branch `refactor/remove-sim`, commit `ce6c334` — tách từ `main` đã gồm `fix/database`, `npm run build` pass): đã xóa UI 3D/sim, có sẵn cập nhật giao diện luồng 3-4-5 & `PatrolReportStatusBadge` từ `main`.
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
| **Model robot & Cấu hình** | Bảng **`ROBOT_MODEL`** (`code`, `drive_type`, `capabilities` JSON, `default_params` JSON) + **`ROBOT.param_overrides`**, kế thừa qua `merge(default_params, param_overrides)` (mặc định `MECANUM`, dễ mở rộng). |
| **Multi-tenancy & Phân cấp** | Mỗi khách tự host BE riêng (single-tenant, bỏ `ORGANIZATION` & `SITE`); **`FLOOR`** là cấp cao nhất. |
| **MQTT Broker** | **EMQX Open Source** (`emqx/emqx`, `EMQX_NODE_NAME=emqx@emqx.local`, HTTP Auth & ACL gọi internal API của .NET BE). |
| **Lưu trữ & Hiển thị Map** | Lưu `.pgm`/`.yaml`/PNG trực tiếp trên **local disk/volume của BE**; UI hiển thị **toàn bộ map `READY` của tầng** dùng chung giữa các robot (gắn nhãn *"Đang chạy trên Robot X"* theo `ROBOT.reported_active_map_id`). |
| **Nạp `device.json` & Onboarding** | Làm sẵn **Admin UI + CLI** xuất `device.json` từ P2; hỗ trợ **Cách 1 (CLI/SSH)** & **Cách 2 (Upload qua hotspot `LIBBOT-SETUP` bảo vệ bằng `LIBBOT_FACTORY_SETUP_PIN` env — ưu tiên trước mắt, tự khóa `403` sau khi ghi)**. Giữ đúng chuẩn `REGISTERED → CLAIMED → ACTIVE` (không nhảy tắt). |
| **Phân quyền Admin vs Thủ thư** | **Admin:** tạo/sửa `ROBOT_MODEL`, tạo/claim/active/reset `ROBOT`, tạo toàn bộ dữ liệu nền (`FLOOR`, quét `MAP`, `ZONE`, `ENDPOINT`, `SHELF`/`SHELF_ANCHOR`, sách). **Thủ thư:** chọn Tầng → Map `READY` → Robot `ACTIVE`, kích hoạt map, giao 5 luồng Job, xem WebRTC & báo cáo *(nghiệp vụ sách, mượn/trả... giữ nguyên như cũ; tương lai mở rộng tự động quét map cho Thủ thư)*. |
| **Định vị khi bật máy / đổi map** | Auto-Localization 4 lớp: **Last Known Pose (verify LiDAR) → `DOCK` Endpoint Pose → AMCL Global Localization (xoay 360°) → Manual `initialpose` trên FE**. Giữ nguyên `LOCALIZED` khi idle/reconnect trên cùng map. |
| **Auto-Charge & Dock Queue** | Bỏ `CONFIG_BATTERY_ROBOT`, dùng `battery_low_pct` trong `ROBOT_MODEL`/`param_overrides`; `DOCK` bận → cho robot sau về `PARK` chờ trong hàng đợi và tự động điều vào khi `DOCK` trống. |
| **Camera Live Stream** | **WebRTC (WHEP) qua `bluenviron/mediamtx`** (H.264 640×480/720p từ robot, tách hoàn toàn khỏi MQTT, bỏ `robot/camera` JPEG/MJPEG cũ). |
| **Tuần tra vs Kiểm kê** | **Tuần tra:** đi qua điểm đã chọn, chụp ảnh upload R2 (kèm `endpoint_name`). **Kiểm kê:** gọi `docker/inventory-vision` (`books_v1.onnx` local + `qr_code_reader.py`) phát hiện sách, sách nghiêng (`is_tilted`, bỏ `tilt_degrees`), giải mã QR. |

### 1.3 Quy tắc thực thi & Báo lỗi phát sinh khi code (Agent Protocol)
Khi triển khai từng phase (`P2 → P5`) theo tài liệu này, nếu Agent đọc vào code thực tế (`Libbot_Robot`, `Libbot_BE`, `Libbot_FE`) và phát hiện **lỗi logic, lỗ hổng bảo mật, hardcode ẩn, hoặc xung đột nghiệp vụ** chưa được liệt kê trong doc:
1. **Giữ đánh giá khách quan tuyệt đối:** Không để code cũ, tên biến cũ hoặc context cũ kéo lệch kiến trúc mục tiêu trong doc; nếu code cũ sai với doc thì sửa code theo doc (hoặc raise hỏi nếu cần điều chỉnh thiết kế).
2. **Không âm thầm bỏ qua hoặc vá chắp vá.**
3. **Raise ngay cho user** theo mẫu ngắn gọn: **`[Repo / File:Dòng]` Mô tả lỗi thực tế → Ảnh hưởng → Đề xuất hướng xử lý chuẩn**.
4. **Thống nhất với user trước khi sửa** (nếu thay đổi đụng tới luồng nghiệp vụ/schema/API), sau đó cập nhật lại vào tài liệu này để giữ Single Source of Truth luôn chính xác.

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
    ROBOT ||--o{ JOB : runs
```

- **`ROBOT_MODEL`**: `id`, `code` (UNIQUE, vd `LIBBOT-M1`), `name`, `drive_type` (`MECANUM` mặc định; giữ để mở rộng `DIFF`), `capabilities` (JSON), `default_params` (JSON), `is_active`, `created_at`, `updated_at`.
  - **`capabilities` (JSON — Hardware Feature Flags, dùng trực tiếp trong logic BE / FE / Robot):**
    `{"has_camera": true, "has_mic": true, "has_speaker": true, "has_auto_dock": true}`
    - `has_camera`: Có camera hay không (*BE* chặn kiểm kê/tuần tra nếu `false`; *FE* ẩn nút xem camera/kiểm kê; *Robot* bật/tắt luồng H.264 & chụp ảnh).
    - `has_mic`: Có micro thu âm nhận lệnh/tìm kiếm giọng nói hay không.
    - `has_speaker`: Có loa phát âm thanh/TTS hay không (*BE/Robot* tự bỏ qua bước `NOTIFY SPEAKER_TTS` nếu `false`).
    - `has_auto_dock`: Có hỗ trợ tự động lùi vào trạm sạc hay không (*BE* chặn auto-charge & luồng về sạc nếu `false`).
  - **`default_params` (JSON — 9 thông số vận hành mặc định của dòng máy, xem giải thích từng trường ở Mục 2.3):**
    `{"max_linear_speed": 0.5, "max_angular_speed": 1.0, "footprint_radius": 0.3, "battery_low_pct": 20, "telemetry_hz": 5, "book_detect_conf_threshold": 0.50, "shelf_clearance_m": 0.40, "amcl_localization_timeout_sec": 20.0, "nav2_profile": "mecanum_default"}`
- **`ROBOT`** *(bỏ `map_id NOT NULL`, bỏ `ORGANIZATION`, bỏ `SITE`)*:
  - `id` (UUID PK): Khóa chính nội bộ dùng cho API, DB, MQTT topic (`libot/v1/robots/{robot_id}/#`), SignalR.
  - `serial_number` (UNIQUE): Số sê-ri vật lý in tem trên thân xe (vd `LIBBOT-M1-0001`) để người dùng đối chiếu khi lắp đặt/Claim.
  - `model_id` (FK → `ROBOT_MODEL.id`): Dòng máy mà robot kế thừa `capabilities` và `default_params`.
  - `name`: Tên hiển thị thân thiện trên Web (vd *"Libbot Tầng 1 - Xe 01"*).
  - `provisioning_state`: Trạng thái cấp phát (`REGISTERED` → `CLAIMED` → `ACTIVE` → `DECOMMISSIONED`).
  - `claim_code_hash`: Mã băm một chiều của `claim_code` (BE không lưu `claim_code` gốc).
  - `param_overrides` (JSON nullable): Chỉ chứa **các key cần chỉnh riêng** cho con robot này (vd `{"max_linear_speed": 0.35}` để chạy chậm hơn mặc định). Nếu `NULL` thì dùng 100% `default_params` của `ROBOT_MODEL`; khi chạy sẽ gộp theo công thức `merge(default_params, param_overrides)`.
  - `desired_active_map_id` (FK nullable → `MAP.id`): Bản đồ mà User **mong muốn** robot chạy (Device Twin).
  - `reported_active_map_id` (FK nullable → `MAP.id`): Bản đồ mà Robot **báo về** là đang nạp và chạy thực tế.
  - `localization_state`: Trạng thái định vị (`UNLOCALIZED` | `LOCALIZING` | `LOCALIZED`).
  - `connection_state`: Trạng thái kết nối MQTT (`OFFLINE` | `ONLINE`).
  - `last_seen_at`: Thời điểm cuối cùng BE nhận được telemetry/heartbeat từ robot.
- **`ROBOT_CREDENTIAL`**:
  - `id`, `robot_id` (FK → `ROBOT.id`), `type` (`MQTT_PASSWORD`), `secret_hash` (bản băm của `mqtt_secret`), `revoked_at` (nullable — khác `NULL` nghĩa là khóa đã bị thu hồi khi reset/decommission), `created_at`.
- **`FLOOR`** (cấp cao nhất — single-tenant):
  - `id`, `name` (vd *"Tầng 1"*), `floor_number` (`1`, `2`...), `created_at`.
- **`MAP` (`LibraryMap`)** *(bỏ `MapData` `NVARCHAR(MAX)`)*:
  - `id`, `floor_id` (FK → `FLOOR.id`), `source_robot_id` (FK nullable → `ROBOT.id`, ghi nhận robot nào đã quét map này).
  - `name`, `version` (`int`: 1, 2, 3... để sắp xếp đúng số học), `status` (`DRAFT` → `MAPPING` → `READY` → `ARCHIVED`).
  - `resolution` (mét/pixel, vd `0.05`), `origin_x`, `origin_y`, `origin_yaw` (tọa độ gốc `(0,0)` và góc xoay của bản đồ ROS), `width`, `height` (kích thước pixel của ảnh map).
  - `storage_path_pgm`, `storage_path_yaml`, `storage_path_preview`: Đường dẫn file trên ổ cứng BE.
  - `checksum_sha256`: Mã SHA-256 của file map (robot dùng để cache, không tải lại nếu giống nhau).
  - `zones_checksum`: Mã hash danh sách `ZONE` trên map (đổi mỗi khi CRUD `ZONE` để robot offline biết đường vẽ lại mask).
  - `created_at`.
- **`SHELF` & `SHELF_ANCHOR`**:
  - `SHELF` gắn với `FLOOR` (qua `AISLE`) lưu thông tin nghiệp vụ/sách vật lý; bỏ `StartEndpointId`/`EndEndpointId` trực tiếp trên `Shelf`.
  - **`SHELF_ANCHOR`**: `id`, `shelf_id` (FK → `SHELF.id`), `map_id` (FK → `MAP.id`), `start_endpoint_id` (FK → `ENDPOINT.id`, điểm đầu kệ trên map này), `end_endpoint_id` (FK → `ENDPOINT.id`, điểm cuối kệ để robot quét dọc kệ khi kiểm kê).
- **`JOB`**: dùng `robot_id` (FK → `ROBOT.id`) + thêm `map_id` (FK nullable → `MAP.id` để ghi nhận tường minh job chạy trên bản đồ nào).

#### 2.1.1 Bảng tổng hợp State Machine & Luồng chuyển trạng thái chuẩn

| Đối tượng / Trường | Các trạng thái hợp lệ | Luồng chuyển trạng thái chuẩn & Giải thích chi tiết |
|---|---|---|
| **`MAP.status`** | `DRAFT`, `MAPPING`, `READY`, `ARCHIVED` | **Không có trạng thái `ACTIVE` trên `MAP`** (vì 1 tầng có thể có 2 map `READY` cho Robot 1 và Robot 2 chạy song song; việc map nào đang active nằm trên từng `ROBOT`).<br/>- `DRAFT`: User vừa bấm tạo bản đồ mới trên `FLOOR`.<br/>- `DRAFT / MAPPING → MAPPING`: Robot nhận lệnh `start_mapping` và bắt đầu chạy SLAM stream lưới map. *(Nếu đang `MAPPING` mà bị hủy hoặc robot tắt máy/mất kết nối trước khi upload xong thì map không chuyển `READY`; user có thể chọn lại chính map đó để **quét lại từ đầu** hoặc xóa đi).*<br/>- `MAPPING → READY`: `finish_mapping` upload xong `.pgm`/`.yaml`/PNG lên disk BE kèm `checksum_sha256`; map sẵn sàng để mọi robot trên tầng chọn dùng.<br/>- `READY → ARCHIVED`: Map cũ được lưu trữ khi không còn dùng nữa nhưng vẫn giữ cho lịch sử `JOB`. |
| **`ROBOT.provisioning_state`** | `REGISTERED`, `CLAIMED`, `ACTIVE`, `DECOMMISSIONED` | **Giữ đúng thứ tự, không nhảy tắt:**<br/>- `REGISTERED`: Admin vừa tạo robot trên UI/CLI (đã sinh `device.json` + `claim_code`), chờ nạp vào Pi.<br/>- `REGISTERED → CLAIMED`: Admin bấm Claim / nhập `claim_code` trên Web (`POST /api/robots/claim`) khớp `claim_code_hash`.<br/>- `CLAIMED → ACTIVE`: Robot online kết nối EMQX và đồng bộ `GET /api/device/config` / heartbeat thành công lần đầu.<br/>- `ACTIVE → DECOMMISSIONED`: Ngừng sử dụng hẳn; thu hồi `mqtt_secret` (`revoked_at`) để chặn EMQX nhưng giữ lịch sử `JOB`.<br/>- *Unclaim / Factory Reset (`CLAIMED`/`ACTIVE → REGISTERED`):* Đổi vị trí/cấu hình lại (cấp `claim_code` mới, giữ `device.json`) hoặc Factory Reset hoàn toàn (thu hồi `mqtt_secret` cũ, xóa `device.json` trên Pi để mở lại `LIBBOT-SETUP`). |
| **`ROBOT.connection_state`** | `OFFLINE`, `ONLINE` | - `OFFLINE → ONLINE`: Robot `CONNECT` EMQX thành công (HTTP Auth) và gửi telemetry/heartbeat.<br/>- `ONLINE → OFFLINE`: Mất kết nối (EMQX LWT) hoặc quá timeout không có heartbeat. |
| **`ROBOT.localization_state`** | `UNLOCALIZED`, `LOCALIZING`, `LOCALIZED` | - `UNLOCALIZED`: Robot mới boot, vừa đổi `map_id` (`activate_map`), hoặc mất định vị (`amcl_pose` covariance vượt ngưỡng) — **chặn mọi job di chuyển**.<br/>- `UNLOCALIZED → LOCALIZING`: Robot đang chạy chuỗi Auto-Localization 4 lớp.<br/>- `LOCALIZING → LOCALIZED`: AMCL hội tụ ổn định (qua `last_pose` / `DOCK` / xoay 360° / chấm tay). **Giữ nguyên `LOCALIZED`** khi đứng chờ ở kệ, xong job, reconnect mạng, hoặc update Zone trên cùng map.<br/>- `LOCALIZING / LOCALIZED → UNLOCALIZED`: Quá timeout 4 lớp chưa hội tụ (báo FE chấm tay) hoặc bị đẩy lệch vị trí. |
| **Device Twin (`ROBOT` Map Sync)** | `desired_active_map_id` vs `reported_active_map_id` | - User bấm kích hoạt map (`PUT /api/robots/{id}/active-map`) → BE đặt `desired_active_map_id = mapId`.<br/>- Robot tải map (nếu khác `checksum_sha256`), khởi động Nav2 (`MAP_LOADED`), và báo về `reported_active_map_id = mapId` (khớp với `desired`).<br/>- Vì nằm trên từng `ROBOT`, 1 tầng có thể có nhiều map `READY` (vd Khu A, Khu B) cho nhiều robot chạy đồng thời. |

### 2.2 Bảng đối chiếu thay đổi Database (Hiện tại → Mục tiêu & Lý do)

| Bảng | Hiện trạng trong code (`LiBot.Domain`) | Cần thêm / sửa / bỏ | Lý do cụ thể |
|---|---|---|---|
| **`ROBOT_MODEL`** | Chưa có (tham số đang rải/hardcode) | **Tạo mới** (`id`, `code`, `name`, `drive_type`, `capabilities`, `default_params`, `is_active`) | Tránh hardcode tốc độ/footprint/tính năng cho từng robot; tạo robot mới chỉ cần chọn model để kế thừa cấu hình. |
| **`ROBOT`** | Chỉ có `Id`, `MapId` (NOT NULL), `Name`, `SerialNumber`, `Status` | **Bỏ `MapId` NOT NULL**; **thêm** `ModelId`, `ProvisioningState`, `ClaimCodeHash`, `ParamOverrides`, `DesiredActiveMapId`, `ReportedActiveMapId`, `LocalizationState`, `ConnectionState`, `LastSeenAt` | Robot xuất xưởng chưa gắn map và sẽ đổi nhiều map/tầng. Tách `Desired` vs `Reported` theo Device Twin; `LocalizationState` chặn job khi chưa định vị. |
| **`ROBOT_CREDENTIAL`** | Chưa có (MQTT dùng user tĩnh `real`/`sim`) | **Tạo mới** (`id`, `robot_id`, `type`, `secret_hash`, `revoked_at`, `created_at`) | Mỗi robot có mật khẩu MQTT riêng để EMQX HTTP Auth/ACL cô lập theo `robot_id`; hỗ trợ thu hồi & rotate secret khi unclaim/reset. |
| **`LibraryMap` (`MAP`)** | Có `FloorId`, `Name`, `Version` (string), `Width`, `Height`, `MapData` (`NVARCHAR(MAX)`), `Status` | **Thêm** `SourceRobotId`, `Resolution`, `OriginX/Y/Yaw`, `StoragePathPgm`, `StoragePathYaml`, `StoragePathPreview`, `ChecksumSha256`, `ZonesChecksum`; đổi `Version` sang `int`; **bỏ `MapData`** | Lưu `.pgm`/`.yaml`/PNG trên disk BE thay vì nhét JSON cell vào SQL Server; `ChecksumSha256` cache map; `ZonesChecksum` chống lệch zone khi offline. |
| **`Shelf`** | Đang gắn `StartEndpointId`, `EndEndpointId` trực tiếp trên `Shelf` | **Tách `StartEndpointId`, `EndEndpointId` ra khỏi `Shelf`** (sang `SHELF_ANCHOR`) | `Endpoint` thuộc 1 `MAP` cụ thể. Gắn cứng trên `Shelf` làm 1 kệ chỉ tồn tại được trên 1 map duy nhất. |
| **`SHELF_ANCHOR`** | Chưa có | **Tạo mới** (`id`, `shelf_id`, `map_id`, `start_endpoint_id`, `end_endpoint_id`) | Ghim tọa độ của cùng 1 kệ vật lý (`SHELF`) lên từng bản đồ (`MAP`) của tầng (vì mỗi lần SLAM tạo gốc `(0,0)` khác nhau). |
| **`Job`** | Có `RobotId`, `WorkflowId`, `ScopeContext` (đã bỏ `ExecutionMode` ở P1) | **Thêm** `MapId` (FK nullable → `LibraryMap.Id`) | Ghi nhận tường minh job chạy trên map nào thay vì nhét ngầm vào `ScopeContext` JSON. |
| **`CONFIG_BATTERY_ROBOT`** | Bảng riêng (controller còn lỗi reset `is_active = 0` toàn bảng thiếu `WHERE`) | **Bỏ hẳn bảng `CONFIG_BATTERY_ROBOT`** & `RobotBatteryConfigController` | Gom `battery_low_pct` vào `ROBOT_MODEL.default_params` + `ROBOT.param_overrides` để có 1 nguồn cấu hình duy nhất. |
| **`WORKFLOW`** | Đang trùng 4 bản ghi `BOOKSHELF_INVENTORY`; chưa có unique constraint | **Dọn còn 1 bản chuẩn** + khóa `UNIQUE(Code)` cho workflow `SYSTEM` | Tránh chạy nhầm bản workflow cũ chứa fixture `ke-A` hoặc sai format step. |

### 2.3 Phân ranh giới cấu hình động & Giải thích `default_params`

| Tầng lưu trữ | Cấu hình nằm ở đây | Lý do phân loại |
|---|---|---|
| **DB (`ROBOT_MODEL.default_params` + `ROBOT.param_overrides`)** | `max_linear_speed`, `max_angular_speed`, `footprint_radius`, `battery_low_pct`, `telemetry_hz`, `book_detect_conf_threshold`, `shelf_clearance_m`, `amcl_localization_timeout_sec`, `nav2_profile` | Thông số vận hành/nghiệp vụ dùng chung cho cả dòng máy hoặc chỉnh riêng từng con qua `GET /api/device/config` mà không cần SSH vào Pi. |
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
9. `nav2_profile` (`"mecanum_default"`): Tên bộ cấu hình Nav2 (planner/controller/costmap) theo model.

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
| **Robot → BE**<br>*(qua EMQX)* | **MQTT**<br>`libot/v1/robots/{robot_id}/robot/...` | **Trạng thái realtime & Sự kiện:**<br>- `robot/telemetry` (QoS 0, `telemetry_hz`): `timestamp`, `pose (x,y,yaw)`, `twist`, `battery`, `localizationState`, `navigationState`, `activeGoalId`, `plannedPath`, `mappingActive`, `navigationActive`, `reported_active_map_id`, `error`.<br>- `robot/map` (QoS 1): Lưới OccupancyGrid live khi đang `MAPPING` (SLAM).<br>- `robot/command-reply` (QoS 1): Kết quả nhận/chạy lệnh khớp theo `correlationId`.<br>- `robot/status` (QoS 1, retain + **LWT**): `{"status": "online" \| "offline"}` để EMQX báo rớt mạng.<br>- `robot/event` (QoS 1): Sự kiện tiến độ/hoàn tất Job (`job.execution.state`, `job.execution.completed`). |
| **Robot → BE**<br>*(trực tiếp)* | **HTTP / REST**<br>*(JWT `role=Robot`)* | **Cấu hình gốc, File nặng & Dữ liệu nghiệp vụ:**<br>- `GET /api/device/config`: Lấy `capabilities`, `effective_params`, `desired_active_map_id`, `zones_checksum` khi boot/reconnect.<br>- `POST /api/robots/{id}/maps/{mapId}/upload`: Upload `.pgm`, `.yaml` sau `finish_mapping`.<br>- `GET /api/maps/{mapId}/files`: Tải `.pgm`/`.yaml` về cache khi khác `checksum_sha256`.<br>- Upload ảnh/evidence & báo cáo: `/api/workflow-data/patrol/evidence` (R2 + `endpoint_name`), `/api/workflow-data/inventory/{reports,evidence}`, tra cứu `book-guidance` / `facility-guidance`. |
| **EMQX / MediaMTX → BE** | **HTTP / REST**<br>*(Internal API)* | **Xác thực & Phân quyền hạ tầng:**<br>- `POST /api/internal/mqtt/auth` & `/acl`: Xác thực `robot_id` + `mqtt_secret` (`ROBOT_CREDENTIAL`) và khóa quyền pub/sub đúng `libot/v1/robots/{robot_id}/#`.<br>- MediaMTX HTTP Auth: Kiểm tra quyền publish/read stream `robots/{robot_id}`. |
| **Robot → MediaMTX → FE** | **RTSP/WHIP → WebRTC (WHEP)** | **Camera Live Stream:** Luồng video **H.264** (`640×480`/720p) độ trễ `< 300ms`. FE xin `stream_token` từ BE, rồi nối WebRTC tới MediaMTX (qua Reverse Proxy); MediaMTX hỏi BE lúc bắt tay, sau đó video chạy thẳng MediaMTX ↔ FE. |
| **FE ↔ BE** | **REST + SignalR** | - **REST:** Quản trị `ROBOT_MODEL`, `ROBOT`, `FLOOR`/`MAP`/`ZONE`/`ENDPOINT`/`SHELF_ANCHOR`, kích hoạt map, tạo Job, xem báo cáo, xin `stream_token`, nút bấm đơn lẻ / dừng khẩn cấp.<br>- **SignalR** (group `robot:{robot_id}`): **(1) BE → FE:** đẩy realtime telemetry, live SLAM map, trạng thái định vị/sạc/Job; **(2) FE → BE (lái tay liên tục WASD/Joystick 10–15 Hz):** gửi vận tốc qua SignalR, BE check giới hạn tốc độ từ RAM (`RobotSessionRegistry`, không query SQL) rồi đẩy `manual_velocity` (`QoS 0`) xuống MQTT. Robot có **Dead-man switch** tự dừng nếu quá `0.3–0.5s` không có nhịp lệnh mới. |
| **BE → `inventory-vision`** | **HTTP / REST**<br>*(nội bộ Docker, port 8001)* | **Kiểm kê AI local:** Gửi ảnh chụp kệ + `conf_threshold` (`book_detect_conf_threshold`) tới `POST /inspect`; nhận lại số lượng sách theo tầng kệ, cờ `is_tilted`, mã QR. |
| **Admin → Robot AP** | **HTTP (Local)**<br>`192.168.4.1` | **Onboarding tại chỗ:** Nạp `device.json` qua hotspot `LIBBOT-SETUP` (bảo vệ bởi `LIBBOT_FACTORY_SETUP_PIN`, tự khóa `403` sau khi ghi) và cấu hình Wi-Fi trên `LIBBOT-XXXX`. |

### 3.2 Onboarding, Phân quyền Admin/Thủ thư, Nạp `device.json` (2 Cách) & Unclaim/Reset
- **3 tầng trạng thái độc lập:** (1) Network/MQTT (`LIBBOT-SETUP` / `LIBBOT-XXXX` AP fallback), (2) Provisioning (`REGISTERED → CLAIMED → ACTIVE → DECOMMISSIONED`, giữ đúng thứ tự không nhảy tắt), (3) Device Twin (`desired` vs `reported` map + `MAP_LOADED` vs `LOCALIZED`).
- **Phân quyền rõ ràng:**
  - **Admin:** Tạo/sửa `ROBOT_MODEL`, tạo `ROBOT`, nạp `device.json`, thực hiện Claim & chuyển các trạng thái robot, và tạo toàn bộ dữ liệu nền (`FLOOR`, quét `MAP`, `ZONE`, `ENDPOINT`, `SHELF`/`SHELF_ANCHOR`, sách).
  - **Thủ thư (`Librarian`):** Chọn **Tầng** & **Map `READY`**, chọn **Robot `ACTIVE`**, kích hoạt map (`activate_map`), chấm `initialpose` khi cần, giao 5 luồng Job, xem camera WebRTC & duyệt báo cáo Kiểm kê/Tuần tra. *(Nghiệp vụ sách, mượn/trả... giữ nguyên như cũ; tương lai mở rộng thêm tính năng robot tự động quét map để Thủ thư tự tạo map & setup dữ liệu bản đồ giống Admin).*

```mermaid
flowchart LR
    A["Admin UI: Tạo ROBOT<br/>(serial, model_id) → REGISTERED"] --> B["BE sinh mqtt_secret + claim_code<br/>→ Tải device.json (1 lần) + QR"]
    B -->|"Cách 1: CLI/SSH"| C1["Script scp vào /etc/libot/device.json<br/>(chmod 600) + restart service"]
    B -->|"Cách 2: Wi-Fi Hotspot (ưu tiên)"| C2["Robot phát AP LIBBOT-SETUP<br/>→ Nhập PIN (env) upload device.json<br/>→ Tự khóa (403) & đổi AP LIBBOT-XXXX"]
    C1 --> D["Bật robot: chưa có Wi-Fi<br/>→ phát AP LIBBOT-XXXX (NetworkManager)"]
    C2 --> D
    D --> E["Admin nhập Wi-Fi → robot online,<br/>MQTT CONNECT vào EMQX (HTTP Auth)"]
    E --> F["Admin UI → Claim robot<br/>(nhập / quét claim_code)"]
    F --> G["BE verify claim_code_hash → CLAIMED<br/>→ đồng bộ config/heartbeat → ACTIVE"]
```

- **Cách 1 (CLI/SSH):** Chạy script `./scripts/provision_robot.sh` `scp` vào `/etc/libot/device.json` (`chmod 600`) + restart service.
- **Cách 2 (Wi-Fi Hotspot — ưu tiên trước mắt):** Robot chưa có `device.json` phát `LIBBOT-SETUP` (`http://192.168.4.1`), yêu cầu nhập **PIN động qua `LIBBOT_FACTORY_SETUP_PIN` env (không hardcode)** → upload & ghi `/etc/libot/device.json` (`chmod 600`) → **tự khóa endpoint (`403`)** → đổi AP sang `LIBBOT-<4-ký-tự-cuối-serial>`. Trang setup local sau đó chỉ giữ cấu hình Wi-Fi, xem `serial_number`/trạng thái và Factory Reset.
- **Unclaim / Factory Reset (2 kịch bản + nút Reset tại chỗ trên `192.168.4.1`):**
  - *Factory Reset tại chỗ trên Robot (`http://192.168.4.1`, bảo vệ bằng `LIBBOT_FACTORY_SETUP_PIN`):* Chỉ chạy nội bộ trên Pi (không sửa DB trên BE) — xóa `/etc/libot/device.json`, xóa Wi-Fi đã lưu, xóa cache (`/var/lib/libot/maps/...`, `last_pose.json`, cache `device/config`), mở khóa lại cổng upload (`403`) và phát lại `LIBBOT-SETUP`. Biến xe thành **"xe trắng"** hoàn toàn, sẵn sàng nạp `device.json` của server cũ hoặc mang sang server/thư viện khác dùng như xe mới.
  - *Kịch bản A — Unclaim trên Web Admin (Chuyển vị trí/cấu hình lại trên cùng BE):* Đưa `provisioning_state` về `REGISTERED`, `desired_active_map_id = NULL`, `reported_active_map_id = NULL`, `localization_state = UNLOCALIZED`, sinh `claim_code` mới; **giữ nguyên `device.json`** trên Pi.
  - *Kịch bản B — Factory Reset trên Web Admin (Thu hồi hoàn toàn / cấp lại từ đầu):*
    - Trên BE: Revoke `ROBOT_CREDENTIAL` cũ (`revoked_at = UtcNow`), đưa về `REGISTERED` (`desired_active_map_id = NULL`, `reported_active_map_id = NULL`, `localization_state = UNLOCALIZED`, vẫn giữ lịch sử `JOB`), sinh `mqtt_secret` mới + `claim_code` mới và trả về `device.json` mới (1 lần) cho Admin tải.
    - Xuống Robot: Nếu đang `ONLINE`, BE gửi lệnh MQTT `factory_reset` để Pi tự xóa sạch thành "xe trắng" (`LIBBOT-SETUP`) rồi kick kết nối EMQX cũ; nếu đang `OFFLINE`, Admin bấm thêm Factory Reset trên `192.168.4.1` để xóa `device.json` cũ và nạp file mới. *(Nếu chuyển xe sang thư viện/server khác hẳn, chuyển bản ghi ở server cũ sang `DECOMMISSIONED`).*

#### 3.2.1 Chi tiết Payload & Hợp đồng dữ liệu (`device.json`, Claim, `GET /api/device/config`)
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
2. **Claim robot (`POST /api/robots/claim` — Admin Web → BE):**
   - Request: `{ "serial_number": "LIBBOT-M1-0001", "claim_code": "ABCD-1234" }`
   - BE đối chiếu `claim_code_hash`; nếu hợp lệ và robot đang ở `REGISTERED` → chuyển sang `CLAIMED`.
   - *Vì sao `claim_code` tách riêng khỏi `device.json`:* `device.json` nạp **vào bên trong xe** để xe nối mạng; còn `claim_code` do **người quản lý giữ ở ngoài** (hoặc dán QR) để xác nhận trên Web rằng đang nhận đúng chiếc xe thật trước khi cho phép chuyển `CLAIMED → ACTIVE` (tránh trường hợp lộ `device.json` là tự kích hoạt được xe).
3. **Đồng bộ cấu hình (`GET /api/device/config` — Robot → BE khi boot / reconnect):**
   - *Xác thực:* Robot gửi `robot_id` + `mqtt_secret` (qua header `X-Robot-Id` / `X-Robot-Secret` hoặc đổi lấy JWT `role=Robot`); BE kiểm tra `ROBOT_CREDENTIAL` (`revoked_at IS NULL`) và `provisioning_state != DECOMMISSIONED`.
   - *Dữ liệu BE trả về cho Robot:*
     ```json
     {
       "robot_id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
       "serial_number": "LIBBOT-M1-0001",
       "name": "Libbot Tầng 1 - Xe 01",
       "provisioning_state": "CLAIMED",
       "model_code": "LIBBOT-M1",
       "drive_type": "MECANUM",
       "capabilities": {
         "has_camera": true,
         "has_mic": true,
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
         "nav2_profile": "mecanum_default"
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
   - *Điều kiện chuyển `CLAIMED → ACTIVE`:* Khi robot đã ở trạng thái `CLAIMED`, gọi `GET /api/device/config` thành công **và** kết nối EMQX gửi telemetry/heartbeat lần đầu → BE tự động chuyển sang **`ACTIVE`**.
4. **Luồng chi tiết chuyển từ `CLAIMED` → `ACTIVE` (sau khi đã nạp `device.json` & nhập Wi-Fi):**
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
       BE->>BE: Check: CLAIMED + synced config + ONLINE → DB: ACTIVE, last_seen_at
       BE-->>FE: SignalR (robot:{robot_id}) → UI nhảy sang ACTIVE / Trực tuyến
   ```
   *(Nếu robot nối mạng từ trước khi bấm Claim: dừng ở `REGISTERED`; ngay lúc Admin bấm Claim, BE đẩy lệnh MQTT `sync_config` để robot chạy lại bước `GET /api/device/config` → `robot/telemetry` → `ACTIVE` mà không cần khởi động lại).*
   - **Nguyên tắc phân biệt lần đầu vs lần bật lại (Stateless Robot, Stateful Backend):**
     - **Phía Robot:** Không phân biệt lần đầu hay lần thứ N; **mỗi lần khởi động** đều chạy đúng 1 quy trình chuẩn: nối Wi-Fi → EMQX → `GET /api/device/config` → check map cache & Auto-Localization 4 lớp (nếu có `desired_active_map`) → gửi `robot/telemetry`.
     - **Phía Backend:** Nhìn vào `ROBOT.provisioning_state` trong DB khi nhận `GET /api/device/config` + `robot/telemetry`: đang `REGISTERED` thì giữ nguyên (chặn Job); đang `CLAIMED` thì nâng lên `ACTIVE` + `ONLINE`; đã `ACTIVE` sẵn (lần bật lại sau) thì giữ nguyên `ACTIVE`, chỉ bật `ONLINE` và cập nhật `last_seen_at`.
     - **Nếu mất mạng / tắt máy giữa chừng khi đang chuyển `CLAIMED → ACTIVE`:** DB vẫn giữ nguyên `CLAIMED`; hôm sau bật máy lại, robot chạy lại đúng quy trình khởi động trên và BE tự hoàn tất chuyển `CLAIMED → ACTIVE` (không bị kẹt state).

#### 3.2.2 Edge Cases & Cơ chế chống kẹt State (Onboarding & Vận hành)

1. **Giai đoạn Tạo → Kích hoạt (`REGISTERED` → `CLAIMED` → `ACTIVE`):**
   - **Quên tải `device.json` / mất `claim_code` khi còn ở `REGISTERED`:** Tách làm 2 trường hợp để tránh phải reset robot oan:
     - *Chỉ mất `claim_code` (đã nạp `device.json` vào robot rồi):* Admin bấm **"Cấp lại `claim_code`"** (`POST /api/robots/{id}/reissue-claim-code`) — chỉ sinh `claim_code` mới cập nhật `claim_code_hash`, **giữ nguyên `ROBOT_CREDENTIAL` (`mqtt_secret`)** để không phải nạp lại `device.json`.
     - *Mất `device.json` (hoặc mất cả 2):* Admin bấm **"Cấp lại credential & `claim_code`"** (`POST /api/robots/{id}/reissue-credentials`) hoặc xóa bản ghi `REGISTERED` để tạo lại. Khi cấp lại, BE: (1) kiểm tra `provisioning_state == REGISTERED`, (2) đặt `revoked_at = UtcNow` cho toàn bộ `ROBOT_CREDENTIAL` cũ (+ kick EMQX nếu đang nối bằng secret cũ), (3) giữ nguyên `robot_id`/`serial_number`, sinh `mqtt_secret` + `claim_code` mới và lưu hash vào DB, (4) trả về `device.json` mới + `claim_code` mới (1 lần).
   - **Robot bật lên & nối mạng TRƯỚC khi Admin bấm Claim:** Khi `REGISTERED`, robot giữ kết nối nhưng bị chặn nhận Job. Ngay khi Admin bấm Claim (`REGISTERED → CLAIMED`), BE đẩy lệnh MQTT **`sync_config`** (đồng thời robot đang chờ Claim tự poll lại `GET /api/device/config` mỗi 10–15s) để tự chuyển `CLAIMED → ACTIVE` **không cần khởi động lại xe**.
   - **Ghi `device.json` qua `LIBBOT-SETUP` bị rớt mạng/lỗi giữa chừng:** Ghi theo kiểu **atomic write** (ghi file tạm → kiểm tra JSON đủ trường → rename sang `/etc/libot/device.json`), **chỉ khóa `403` sau khi ghi thành công**.
   - **Nạp nhầm `device.json` giữa các xe:** Trang setup local (`192.168.4.1`) hiển thị rõ `serial_number` của file vừa nạp để đối chiếu tem vật lý; `POST /api/robots/claim` bắt buộc khớp cả `serial_number` và `claim_code`.
   - **Rớt mạng đúng lúc đồng bộ lần đầu sau `CLAIMED`:** Robot retry `GET /api/device/config` theo backoff (`5s → 10s → 30s`); BE xử lý chuyển `CLAIMED → ACTIVE` **idempotent**.

2. **Giai đoạn Đã `ACTIVE` & Đang vận hành:**
   - **Admin sửa `ROBOT_MODEL` (`default_params`, `capabilities`) hoặc `param_overrides` khi xe đang `ACTIVE`:** BE đẩy lệnh MQTT **`sync_config`** xuống các xe `ONLINE` bị ảnh hưởng để gọi lại `GET /api/device/config` (thông số nhẹ áp dụng ngay; nếu đang chạy Job hoặc đổi `nav2_profile` thì đợi xong Job mới áp dụng).
   - **Admin xóa / `ARCHIVE` bản đồ đang được robot gán active:** BE **chặn xóa / `ARCHIVE`** nếu còn robot trỏ `desired_active_map_id` hoặc `reported_active_map_id` tới map đó (buộc chuyển robot sang map khác trước).
   - **Sửa `Zone` hoặc đổi `active-map` lúc robot đang `OFFLINE` hoặc đang chạy Job:** Đang chạy Job thì chặn đổi `active-map` (hoặc yêu cầu hủy Job trước); đang `OFFLINE` thì robot tự đồng bộ lại qua `GET /api/device/config` (`desired_active_map_id`, `zones_checksum`) khi bật máy.
   - **Kẹt `MAP.status = MAPPING` hoặc lỗi `activate_map`:** Map `MAPPING` bị đứt giữa chừng cho phép User bấm **Quét lại từ đầu** hoặc **Xóa**; nếu tải map/Nav2 lỗi thì robot bắn sự kiện `MAP_LOAD_FAILED` kèm lý do qua `robot/event` để FE báo lỗi ngay.
   - **Chuyển `DECOMMISSIONED` / Factory Reset khi xe đang `ONLINE`:** Khi revoke `ROBOT_CREDENTIAL`, BE gửi `factory_reset` (nếu online) **và** gọi EMQX API ngắt (kick) kết nối hiện tại của `robot_id` đó ngay lập tức.
   - **Lệch đồng hồ (Clock Skew) trên Pi khi mới bật offline:** Bật đồng bộ giờ NTP trên Pi; với lệnh điều khiển tức thời ưu tiên `ttl_seconds` tương đối thay vì chỉ dựa vào đồng hồ UTC tuyệt đối của Pi.

### 3.3 Quản lý nhiều Map theo Tầng (`SHELF` vs `SHELF_ANCHOR`) & Vòng đời Map
- **Vì sao tách `SHELF` và `SHELF_ANCHOR`:** Cùng 1 kệ sách vật lý ở Tầng 1 nhưng trên Map 1 và Map 2 sẽ có gốc tọa độ `(0,0)` và góc xoay khác nhau. `SHELF` lưu thông tin nghiệp vụ/sách thuộc `FLOOR`; `SHELF_ANCHOR (shelf_id, map_id, start_endpoint_id, end_endpoint_id)` ghim tọa độ kệ riêng cho từng map. Khi activate map, BE kiểm tra map đã đủ `SHELF_ANCHOR`, `DOCK`, `PARK` chưa.

```mermaid
sequenceDiagram
    participant U as User (Web app)
    participant BE as Backend + Local Map Disk
    participant R as Robot
    U->>BE: POST /api/floors/{floorId}/maps {name} → MAP(DRAFT)
    U->>BE: POST /api/robots/{id}/mapping/start {mapId}
    BE->>R: start_mapping {map_id}
    R-->>BE: robot/map (live grid) → MAP(MAPPING)
    U->>BE: POST /api/robots/{id}/mapping/finish
    BE->>R: finish_mapping {map_id}
    R->>BE: POST /api/robots/{id}/maps/{mapId}/upload (map.pgm, map.yaml)
    BE->>BE: Lưu file lên disk BE, tính checksum_sha256 → MAP(READY)
    U->>BE: (gắn SHELF_ANCHOR, DOCK/PARK, ZONE trên map)
    U->>BE: PUT /api/robots/{id}/active-map {mapId}
    BE->>BE: Check đủ anchor/DOCK/PARK → ROBOT.desired_active_map_id = mapId
    BE->>R: activate_map {map_id, checksum, zones_checksum, download_url, zones, endpoints}
    R->>BE: GET /api/maps/{mapId}/files (chỉ tải khi cache local khác checksum)
    R->>R: Restart Nav2 với map mới → chạy Auto-Localization 4 lớp
    R-->>BE: telemetry reported_active_map_id = mapId, LOCALIZED (hoặc UNLOCALIZED)
```

- **Kiểm tra Map đủ điểm (2 thời điểm):**
  1. *Trên UI chỉnh sửa/danh sách Map:* Sau khi map đạt `READY`, BE trả checklist sẵn sàng (`DOCK`, `PARK`, và `SHELF_ANCHOR` của từng kệ trên tầng) để user thấy ngay điểm nào còn thiếu.
  2. *Khi user bấm Kích hoạt map (`PUT /api/robots/{id}/active-map`):* Thiếu `DOCK` hoặc `PARK` thì chặn/cảnh báo không cho activate; còn thiếu `SHELF_ANCHOR` của một vài kệ thì cảnh báo trên UI và chặn ở bước tạo job Kiểm kê/Tìm sách cho riêng kệ đó (các job Tuần tra/điểm thường vẫn chạy bình thường).
- **Lệnh `activate_map` (BE → Robot qua MQTT):** Là lệnh MQTT do **BE gửi xuống cho Robot** trên topic `libot/v1/robots/{robot_id}/backend/command` ngay khi user chọn map (`PUT /api/robots/{id}/active-map`), hoặc robot tự thực hiện khi bật máy đồng bộ `GET /api/device/config` thấy `desired_active_map_id != reported_active_map_id` (thay thế cho cặp `start_navigation_mode` + `maps/latest` cũ). Khi nhận `activate_map`, robot thực hiện 4 bước: (1) check cache tải `.pgm`/`.yaml` nếu khác `checksum_sha256`, (2) rebuild `keepout_mask`/`speed_mask` nếu khác `zones_checksum`, (3) restart Nav2 với map mới (`MAP_LOADED`), (4) chạy Auto-Localization 4 lớp và báo `reported_active_map_id` về BE.
- **Device Twin & Cache:** `ROBOT.desired_active_map_id` vs `reported_active_map_id` lưu trạng thái chọn map bền vững trong DB. Đổi tầng chỉ là chọn map `READY` thuộc Floor 2 rồi activate.

#### 3.3.1 Xem SLAM trực tiếp trên FE & Tổ chức lưu trữ Map chuẩn (BE Disk vs Robot Cache)
1. **Cách FE vừa điều khiển vừa xem độ phủ SLAM trực tiếp:**
   - Khi bật `start_mapping`, ROS SLAM liên tục xuất ra lưới ô vuông `OccupancyGrid` (`-1` = chưa quét **xám**, `0` = vùng trống **trắng**, `100` = tường/kệ **đen**).
   - Cứ mỗi `1–2s` (khi bản đồ mở rộng), Robot nén lưới này gửi qua **MQTT (`robot/map`)** lên BE; BE **không lưu vào SQL** lúc đang quét mà đẩy thẳng xuống FE qua **SignalR** cùng với tọa độ xe từ `robot/telemetry`.
   - UI FE render lưới 3 màu lên `<canvas>` và vẽ icon xe đè lên đúng tọa độ `(x, y, yaw)` → người vận hành nhìn thấy ngay vùng nào còn **màu xám (chưa quét)** để lái xe vào quét kín trước khi bấm `finish_mapping`.
2. **Tổ chức lưu trữ Map (tách rạch ròi Metadata SQL vs File vật lý trên Disk):**
   - **SQL Server (bảng `MAP`):** Chỉ lưu metadata nhẹ (`id`, `floor_id`, `source_robot_id`, `name`, `version int`, `status`, `resolution`, `origin_x/y/yaw`, `width`, `height`, `checksum_sha256`, `zones_checksum`, đường dẫn file).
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
- **Giao diện Bản đồ 2D trên FE (tham khảo Tab Vận hành hiện có):**
  - Giữ nguyên trải nghiệm trực quan, sắc nét của `OperationsMap2D`: thanh trạng thái Robot (`Trực tuyến/Ngoại tuyến`, `Pin %`, tọa độ `(x, y)`), toolbar (`Điểm (N)`, `Vùng (N)`, `Hiện tất cả tên`, zoom, `Điểm đích`, `Vị trí ban đầu`), nền map PNG rõ tường đen/vùng trống trắng/xám (render từ ảnh PNG + metadata `resolution`/`origin`/`width`/`height` lưu trên disk BE thay cho `MapData` SQL), các `Zone` tô màu bán trong suốt viền nét đứt, `Endpoint` tròn có mũi tên hướng phân màu theo loại (`DOCK`/`PARK`/thường), và icon robot.
  - **Bổ sung bộ chọn Tầng (`FLOOR`) → Map (`READY`):** Chọn `Tầng 1` → chọn map `LiBotmapV4` thì hiển thị đúng nền PNG và toàn bộ `Endpoint`, `Zone`, `SHELF_ANCHOR` của `LiBotmapV4`; chuyển sang map khác sẽ load đúng nền và dữ liệu của map đó.

### 3.4 Auto-Localization 4 lớp & Quy tắc giữ `LOCALIZED` (chuẩn Nav2/AMCL)
- *Hiện trạng lỗi:* `start_navigation_mode` trong `runtime_gateway.py` (L1093, L1238–1241) luôn reset cứng `localization_state = "UNLOCALIZED"` khi được gọi lại, khiến robot đứng yên ở kệ sách 1 lúc bị bắt chấm tay lại dù không hề mất vị trí.
- *Quy tắc giữ trạng thái chuẩn:*
  - **Giữ nguyên `LOCALIZED` (không reset, không chạy lại 4 lớp) khi:** Nav2/AMCL vẫn chạy liên tục trên **cùng `map_id` & `checksum_sha256`** (robot đứng chờ ở kệ, vừa xong job, rớt Wi-Fi/MQTT rồi reconnect, hoặc chỉ update **Zone** filter mask).
  - **Chỉ chạy lại Auto-Localization 4 lớp khi:** (a) Mới boot / Nav2 restart; (b) `activate_map` đổi `map_id` hoặc `checksum_sha256`; hoặc (c) `amcl_pose` covariance vượt ngưỡng an toàn (bị đẩy/trượt bánh nặng).
- **Chuỗi fallback 4 lớp:**
  1. **Lớp 1 — Last Known Pose (có kiểm chứng LiDAR):** Đọc `(map_id, x, y, yaw)` từ `/var/lib/libot/last_pose.json`, nạp `/initialpose` và **kiểm tra `amcl_pose` covariance hội tụ** trong 2–3s → `LOCALIZED`.
  2. **Lớp 2 — `DOCK` Endpoint Pose:** Nếu `last_pose` không khớp (vd vừa chuyển sang Floor 2 và đặt ở trạm sạc), nạp tọa độ `(x, y, yaw)` của `ENDPOINT` loại `DOCK` trên map active và kiểm tra khớp LiDAR → `LOCALIZED`.
  3. **Lớp 3 — AMCL Global Localization + Tự xoay chậm 360°:** Gọi `/reinitialize_global_localization` rải hạt toàn map + xoay chậm tại chỗ (check LiDAR tránh va chạm) 10–20s để AMCL hội tụ → `LOCALIZED`.
  4. **Lớp 4 — Unhappy case (Manual Initial Pose trên FE):** Quá timeout vẫn chưa hội tụ → dừng xoay, giữ `UNLOCALIZED` (**chặn job di chuyển**) và báo FE để user chấm tay.

### 3.5 Đồng bộ `ZONE` khi có nhiều Robot & nhiều Map
- *Hiện trạng lỗi:* `ZoneController.RefreshActiveRuntimeZones` duyệt `RobotRuntimeService` theo `ExecutionMode` (`real`), bỏ sót robot đang offline (bật lại chạy theo mask cũ!), lưu phẳng `maps/`, và chưa kẹp trần tốc độ theo `ROBOT_MODEL`.
- *Giải quyết:*
  - Thêm `MAP.zones_checksum` (đổi mỗi khi CRUD `ZONE`); khi robot gọi `GET /api/device/config` hoặc `activate_map`, nếu khác checksum local thì tự rebuild `keepout_mask`/`speed_mask` trước khi chạy job.
  - Đổi `RefreshActiveRuntimeZones(mapId)` sang duyệt theo `robot_id` (`reported_active_map_id == mapId`).
  - Lưu mask gọn trong `/var/lib/libot/maps/{map_id}/{checksum}/`; áp dụng `effective_max_speed = min(robot.effective_params.max_linear_speed, zone.max_speed)`. *(Tương lai nếu map nghiêng góc, mở rộng thêm `polygon_json` nullable).*

### 3.6 Auto-Charge & Hàng đợi trạm sạc (`DOCK`) dùng chung
- *Hiện trạng lỗi:* `LowBatteryChargingCoordinator` gắn cứng `"real"` và tra ngược `robotId` từ `mapId` (sai khi 2 robot dùng chung 1 map); `RobotBatteryConfigController` chạy `UPDATE CONFIG_BATTERY_ROBOT SET is_active = 0` thiếu `WHERE robot_id`; chưa check `has_auto_dock`/`LOCALIZED`/`is_charging`; chưa có hàng đợi khi dùng chung `DOCK`.
- *Giải quyết:*
  - Bỏ `CONFIG_BATTERY_ROBOT`, dùng `effective_params.battery_low_pct`.
  - `LowBatteryChargingCoordinator` keyed `_episodes` theo `robot_id`, kiểm tra `capabilities.has_auto_dock == true`, `localization_state == LOCALIZED`, `is_charging == false`.
  - **Dock Queue (`dock_endpoint_id`):** `DOCK` trống → khóa `dock_owner = Robot 1`, vào sạc; `DOCK` bận → đưa Robot 2 vào `waiting_dock_queue`, điều về `PARK` trống chờ & báo FE; khi Robot 1 rời `DOCK` (nhận job mới hoặc sạc đầy tự nhường ra `PARK` nếu có xe chờ) → giải phóng và **tự động pop Robot 2** vào `DOCK`.

### 3.7 Adapt 5 Luồng Workflow chuẩn, `docker/inventory-vision` & Nâng cấp Báo cáo FE
Giữ nguyên thuật ngữ step trong DB (`PROCESS_DATA`, `EVALUATE`, `MOVE`, `SCAN`, `CAPTURE_IMAGE`, `NOTIFY`, `END`):

| Luồng | Chuỗi Step (`WORKFLOW_STEP`) | Adapt & Sửa lỗi cần làm |
|---|---|---|
| **Luồng 1: Dẫn đến sách** | `MOVE` → `NOTIFY` (`SPEAKER_TTS`) → `END` | Resolve `target` từ `SHELF_ANCHOR(shelf_id, reported_active_map_id)`; gắn `JOB.robot_id` + `JOB.map_id`; skip `NOTIFY` nếu `has_speaker = false`. |
| **Luồng 2: Dẫn đến khu vực** | `MOVE` → `NOTIFY` (`SPEAKER_TTS`) → `END` | Chặn nếu `UNLOCALIZED` hoặc `Endpoint` không thuộc `reported_active_map_id`; skip `NOTIFY` nếu `has_speaker = false`. |
| **Luồng 3: Kiểm kê (`BOOKSHELF_INVENTORY`)** | `PROCESS_DATA` (`ADVANCE_INVENTORY_SCOPE`) → `EVALUATE` → `MOVE` → `SCAN` → `PROCESS_DATA` (`VERIFY_BOOK`) → `END` | Dọn 4 bản trùng DB còn **1 bản chuẩn**; resolve `start`/`end_endpoint` từ **`SHELF_ANCHOR`**; `SCAN` gọi **`docker/inventory-vision`** (`POST /inspect` + `conf_threshold = book_detect_conf_threshold`) chạy `books_v1.onnx` local (phân tầng `detect_shelf_tiers`, sách nghiêng `is_tilted`, giải mã QR `qr_code_reader.py`); **nâng cấp Báo cáo Kiểm kê FE** sang **thống kê Kệ → Tầng** (*Đủ `X/Y` / Thiếu / Sai vị trí / Có sách nghiêng*, bỏ `tilt_degrees`). |
| **Luồng 4: Tuần tra (`LIBRARY_PATROL`)** | `PROCESS_DATA` (`ADVANCE_PATROL_ENDPOINT`) → `EVALUATE` → `MOVE` (`PATROL`) → `CAPTURE_IMAGE` → `END` | Override `target_endpoints` theo `reported_active_map_id`; `CAPTURE_IMAGE` upload ảnh lên **R2** (không chạy detect sách) kèm `endpoint_id`, `endpoint_name` cho `PatrolReportView`. |
| **Luồng 5: Về điểm sạc (`ROBOT_RETURN_AND_CHARGING`)** | `MOVE` → `NOTIFY` (`SPEAKER_TTS`) → `END` | Lấy `DOCK` thuộc `reported_active_map_id`, đi qua **Dock Queue** (`DOCK` bận → `PARK` chờ → tự vào khi trống). |

- **Code cũ cần loại bỏ để tránh nhầm lẫn:**
  1. `Libbot_Robot/robot_app/hardware/roboflow_patrol.py`, lệnh `patrol_begin`/`patrol_loop` gọi `serverless.roboflow.com` và biến `patrol_threshold` (đã thay bằng `docker/inventory-vision` ONNX local).
  2. `CONFIG_BATTERY_ROBOT` & `RobotBatteryConfigController`.
  3. Luồng `robot/camera` JPEG qua MQTT & `RobotCameraStreamService` HTTP MJPEG (thay bằng WebRTC MediaMTX ở P4).
  4. Logic `LiBotDatabaseInitializer.SeedLibraryReferenceDataAsync` tự chèn lại dữ liệu mẫu (`LIB-A3-0001`...) mỗi lần restart BE dù DB đã có dữ liệu thật (`B0001`...).

---

## 4. Lộ trình Triển khai (P1 → P5)

### 4.1 Đã hoàn thành
- **[x] P1 & Đồng bộ `main` vào `refactor/remove-sim`:** Đã xong & verify build/test trên cả 3 repo đều đứng tại nhánh `refactor/remove-sim`: `Libbot_Robot` (`f95f335`), `Libbot_BE` (`a7c4c41`, `dotnet test LiBot.sln` pass), `Libbot_FE` (`ce6c334`, `npm run build` pass).

### 4.2 Kế hoạch các Phase tiếp theo (P2 → P5)

| Phase | Mục tiêu chính | Deliverables cốt lõi | Tiêu chí kiểm thử (Done) |
|---|---|---|---|
| **[ ] P2: Multi-Robot, `ROBOT_MODEL`, EMQX & Onboarding P1 (`Cách 1`)** | Đổi `execution_mode`/`real` sang `robot_id`; quản lý model linh hoạt; EMQX Open Source; chạy trọn `REGISTERED → CLAIMED → ACTIVE`; vá bảo mật & dọn DB | - **DB:** thêm `ROBOT_MODEL`, `ROBOT_CREDENTIAL`, sửa `ROBOT` (`model_id`, bỏ `MapId` NOT NULL, bỏ `SITE`/`ORGANIZATION`), `JOB.robot_id`, bỏ `CONFIG_BATTERY_ROBOT`; dọn 4 bản trùng `BOOKSHELF_INVENTORY` + khóa `UNIQUE(Code)`.<br/>- **BE:** chặn `LiBotDatabaseInitializer` seed đè DB có sẵn; CRUD `/api/robot-models` & `/api/robots`, `POST /api/robots/claim`, `POST /api/robots/{id}/reissue-claim-code`, `POST /api/robots/{id}/reissue-credentials`, `GET /api/device/config`, `RobotSessionRegistry` & `LowBatteryChargingCoordinator` keyed theo `robot_id`, `POST /api/internal/mqtt/{auth,acl}`, bắn MQTT `sync_config` khi Claim/sửa config, sửa JWT `role=Robot` (bỏ `Admin`), bỏ `[AllowAnonymous]` ở API nhạy cảm.<br/>- **Tooling & FE:** **Admin UI + CLI** tạo model/robot, xuất `device.json` (**Cách 1** `./scripts/provision_robot.sh`), nút **Claim** & cấp lại `claim_code`/credential trên Admin UI; Tab Vận hành chọn robot theo `robotId`.<br/>- **Infra:** `emqx/emqx` (`EMQX_NODE_NAME=emqx@emqx.local`).<br/>- **Robot:** đọc `robot_id` từ `/etc/libot/device.json`, gọi `GET /api/device/config`, topic `libot/v1/robots/{robot_id}/#`, ưu tiên `ttl_seconds` trên lệnh tức thời + bật NTP. | Restart BE không đẻ lại dữ liệu mẫu/trùng workflow; Admin tạo robot (`REGISTERED`) → nạp `device.json` → Claim (`CLAIMED`) → Robot kết nối EMQX & đồng bộ (`ACTIVE`), kể cả khi robot nối mạng trước lúc Claim hoặc mất mạng bật lại sau; cấp lại `claim_code` không làm hỏng `device.json` đã nạp; 2 robot chạy đồng thời & cô lập topic trên EMQX. |
| **[ ] P3: Multi-Map/Floor, `SHELF_ANCHOR`, SLAM/Lái tay, Auto-Localization & 5 Workflow** | 1 robot nhiều map nhiều tầng; Device Twin; lưu trữ Map disk chuẩn; lái tay SignalR; tự định vị 4 lớp (giữ `LOCALIZED`); adapt 5 luồng & báo cáo Kiểm kê | - **DB:** `FLOOR` (cấp cao nhất), `MAP` (`status`, `version int`, `checksum_sha256`, `storage_path_*`, bỏ `MapData`), tách `SHELF_ANCHOR` khỏi `Shelf`, thêm `JOB.map_id`.<br/>- **BE:** `/api/floors/{id}/maps` (trả toàn bộ map `READY` của tầng), lưu Map chuẩn `/var/lib/libbot/maps/floor-{floorId}/{mapId}/map.{pgm,yaml}` + `preview.png`, `PUT /api/robots/{id}/active-map` (check anchor/`DOCK`/`PARK`, chặn xóa/Archive map đang gán), lái tay liên tục qua **SignalR** (check RAM `RobotSessionRegistry` → MQTT `QoS 0`), chuyển dần RPC nghiệp vụ (`inventory/patrol/guidance`) sang **REST trực tiếp** (bỏ `maps.latest`), adapt **5 luồng** (`SHELF_ANCHOR`, `capabilities`, `inventory-vision` nhận `conf_threshold`, `CAPTURE_IMAGE` kèm `endpoint_name`).<br/>- **Robot:** cache `/var/lib/libot/maps/{mapId}/{checksum_sha256}/`, `activate_map`, gửi `MAP_LOAD_FAILED` nếu lỗi, giữ `LOCALIZED` khi idle/reconnect, Auto-Localization 4 lớp, chặn job khi `UNLOCALIZED`, **Dead-man switch `0.3–0.5s`** cho `manual_velocity`, xóa `roboflow_patrol.py`/`patrol_threshold`.<br/>- **FE:** giữ giao diện 2D đẹp chuẩn `OperationsMap2D` + render SLAM live `<canvas>` (`robot/map`), bộ chọn **Tầng → Map `READY`**, lái tay WASD/Joystick qua SignalR, **nâng cấp Báo cáo Kiểm kê** Kệ → Tầng (Đủ/Thiếu/Sai/Nghiêng, bỏ `tilt_degrees`). | Vừa lái tay qua SignalR vừa xem SLAM phủ xám/trắng/đen trực tiếp; lưu & switch map Floor 1 / Floor 2 mượt; tự định vị `DOCK`/xoay 360°; đứng chờ ở Kệ A không mất `LOCALIZED`; 5 luồng & báo cáo Kệ→Tầng chạy chuẩn. |
| **[ ] P4: Đồng bộ `ZONE`, Dock Queue & Camera WebRTC (`MediaMTX`)** | Chống lệch Zone khi offline; Dock Queue dùng chung; stream camera WebRTC < 300ms có xác thực qua BE | - **DB & BE:** `MAP.zones_checksum`, `ZoneController` đẩy theo `robot_id`; **Dock Queue** (`DOCK` bận → `PARK` chờ → tự vào); `POST /api/internal/mediamtx/auth` & cấp `stream_token` cho FE; bỏ `robot/camera` MQTT/MJPEG cũ.<br/>- **Infra:** thêm `bluenviron/mediamtx` qua Reverse Proxy (hỏi BE khi `publish` & `read`).<br/>- **Robot:** cache `keepout_mask.pgm`/`speed_mask.pgm` trong `/var/lib/libot/maps/{mapId}/{checksum_sha256}/`, đồng bộ `zones_checksum`, `min(robot_speed, zone_speed)`, đẩy **H.264** lên MediaMTX.<br/>- **FE:** xin `stream_token` từ BE rồi xem camera **WebRTC (WHEP)**; hiển thị trạng thái chờ sạc tại `PARK`. | Sửa Zone lúc robot tắt → bật lại tự rebuild mask; 2 robot xếp hàng `DOCK` qua `PARK`; WebRTC mượt (< 300ms), có phân quyền xem, không nghẽn MQTT. |
| **[ ] P5: Wi-Fi Hotspot (`LIBBOT-SETUP`), Offline Cache & Unclaim/Factory Reset** | Nạp `device.json` qua `LIBBOT-SETUP` (**Cách 2**); AP fallback Wi-Fi; cache offline; Unclaim / Factory Reset 2 đầu *(mở rộng sau: tự động quét map cho Thủ thư)* | - **BE:** Unclaim (Kịch bản A) & Factory Reset (Kịch bản B: revoke `ROBOT_CREDENTIAL`, kick EMQX nếu online, đưa về `REGISTERED` giữ lịch sử `JOB`, cấp `device.json` + `claim_code` mới), cấp `device/config` đầy đủ.<br/>- **Robot:** trang setup local (`http://192.168.4.1`) hỗ trợ **Cách 2** (`LIBBOT-SETUP`, **PIN động `LIBBOT_FACTORY_SETUP_PIN` env**, atomic write kiểm tra JSON hợp lệ rồi mới khóa `403` → `LIBBOT-XXXX`), hiển thị `serial_number` đối chiếu & nút **Factory Reset tại chỗ** (xóa `device.json`, Wi-Fi, cache → mở lại `LIBBOT-SETUP`), NetworkManager Wi-Fi + AP fallback + cache `device/config` offline.<br/>- **FE:** Admin UI nút Unclaim / Factory Reset & xem `claim_code`/QR để nạp lại. | Robot chưa có `device.json` phát `LIBBOT-SETUP` → nhập PIN upload → tự khóa & đổi `LIBBOT-XXXX` → nhập Wi-Fi → offline vẫn chạy được từ cache; Factory Reset tại chỗ hoặc từ Web Admin đưa xe thành "xe trắng" dùng lại được trên server khác. |

---

## 5. Tham chiếu Audit P1 (Các vấn đề cấu trúc gốc đã phát hiện)

- **Bản chất `real`/`sim` cũ:** Trước P1, hệ thống gộp chung 4 khái niệm (danh tính `robot_id`, mẫu phần cứng `ROBOT_MODEL`, môi trường ROS, dữ liệu test) vào một cờ `execution_mode = "real" | "sim"`.
- **Các điểm còn tồn đọng từ Audit P1 cần xử lý tiếp trong P2–P3:**
  - `RobotRuntimeService` đang dùng `appsettings.json` (`RobotRuntimes:real`) thay vì đọc từ bảng `ROBOT` trong DB; `VoiceTools` đang mặc định `GuidanceRuntimeId = "real"`.
  - `RobotMqttRpcDispatcher.cs` L50–51 cấp JWT `role=Admin` cho RPC từ robot; một số endpoint (`arm`/`cancel`/`execution events`/`inventory scan`) đang để `[AllowAnonymous]`.
  - Lưu map SLAM trước đây luôn gắn vào Floor đầu tiên (`GetFirstFloorIdAsync`) và không nhận `floorId`; `MAP.Version` sắp xếp theo chuỗi (`"9"` trước `"10"`).
