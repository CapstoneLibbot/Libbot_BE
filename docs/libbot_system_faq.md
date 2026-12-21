# Giải đáp Cơ chế Vận hành & Giao tiếp Hệ thống LiBot (`LIBBOT` — FAQ)

> [!NOTE]
> Tài liệu tổng hợp các câu hỏi thường gặp về luồng giao tiếp **FE ↔ BE ↔ EMQX / MediaMTX ↔ Robot**, vòng đời bản đồ SLAM, gán kệ sách (`SHELF_ANCHOR`) và xử lý lỗi thực tế theo kiến trúc [libbot_architecture_review.md](file:///Users/mac/Projects/captones/Libbot_BE/docs/libbot_architecture_review.md).

---

## Mục lục nhanh
1. [Kết nối SignalR trên FE được tạo khi nào? Đổi screen có dùng chung 1 kết nối không?](#1-kết-nối-signalr-trên-fe-được-tạo-khi-nào-đổi-screen-có-dùng-chung-1-kết-nối-không)
2. [Điều khiển robot khi vẽ map / vận hành đi qua giao thức nào để xuống tới bánh xe?](#2-điều-khiển-robot-khi-vẽ-map--vận-hành-đi-qua-giao-thức-nào-để-xuống-tới-bánh-xe)
3. [Camera trực tiếp trên UI đi qua đâu? Các screen có dùng chung 1 kết nối camera không?](#3-camera-trực-tiếp-trên-ui-đi-qua-đâu-các-screen-có-dùng-chung-1-kết-nối-camera-không)
4. [Bấm "Bắt đầu quét" và "Lưu" bản đồ SLAM thì bản ghi `MAP` được tạo khi nào?](#4-bấm-bắt-đầu-quét-và-lưu-bản-đồ-slam-thì-bản-ghi-map-được-tạo-khi-nào)
5. [Sau khi quét map xong (`READY`), gán kệ sách cần các bước, API và bản ghi nào?](#5-sau-khi-quét-map-xong-ready-gán-kệ-sách-cần-các-bước-api-và-bản-ghi-nào)
6. [Tại sao không đặt được `Endpoint` bên trong vùng Giới hạn tốc độ (`SPEED_LIMIT`)?](#6-tại-sao-không-đặt-được-endpoint-bên-trong-vùng-giới-hạn-tốc-độ-speed_limit)
7. [Tại sao mở FE lần đầu bị trống Tầng/Map (`reading 'items'`), chuyển tab/reload lại bình thường?](#7-tại-sao-mở-fe-lần-đầu-bị-trống-tầngmap-reading-items-chuyển-tabreload-lại-bình-thường)
8. [Khi CRUD một `Zone` trên bản đồ mà robot đang chạy thì điều gì xảy ra? Có áp dụng ngay không?](#8-khi-crud-một-zone-trên-bản-đồ-mà-robot-đang-chạy-thì-điều-gì-xảy-ra-có-áp-dụng-ngay-không)
9. [Mang robot đang `ONLINE` ở Tầng 1 lên Tầng 2 để quét map mới thì state thay đổi thế nào?](#9-mang-robot-đang-online-ở-tầng-1-lên-tầng-2-để-quét-map-mới-thì-state-thay-đổi-thế-nào)
10. [Đổi sang map khác cùng tầng hoặc mang lên tầng khác rồi gán map mới (`activate_map`) thì điều gì xảy ra?](#10-đổi-sang-map-khác-cùng-tầng-hoặc-mang-lên-tầng-khác-rồi-gán-map-mới-activate_map-thì-điều-gì-xảy-ra)
11. [Khi robot đang dùng, ấn "Đặt lại thiết bị gốc" (`Factory Reset`) và "Ngừng sử dụng robot" (`Decommission`) khác nhau thế nào?](#11-khi-robot-đang-dùng-ấn-đặt-lại-thiết-bị-gốc-factory-reset-và-ngừng-sử-dụng-robot-decommission-khác-nhau-thế-nào)

---

## 1. Kết nối SignalR trên FE được tạo khi nào? Đổi screen có dùng chung 1 kết nối không?

- **Chỉ có 1 kết nối SignalR (`/robotHub`) duy nhất** cho toàn bộ ứng dụng web trong 1 tab trình duyệt, quản lý qua singleton `signalRClient` ([signalRClient.ts](file:///Users/mac/Projects/captones/Libbot_FE/src/features/maps/services/signalRClient.ts)).
- **Thời điểm thiết lập:**
  - Chưa kết nối ở màn hình `/login`.
  - Ngay sau khi đăng nhập và `AppLayout` mount, hai component nền là [OperationBanner.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/components/layout/OperationBanner.tsx) và [LibrarianPatrolAlert.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/components/notifications/LibrarianPatrolAlert.tsx) gọi `signalRClient.subscribeLibrarian()`, kích hoạt `start()` tạo kết nối WebSocket tới `/robotHub` kèm JWT.
  - Nếu `connection.state` đã là `Connected` / `Connecting` / `Reconnecting`, `start()` sẽ **return ngay**, không mở kết nối thứ 2.
- **Khi chuyển qua các screen khác nhau:**
  - Toàn bộ các màn hình (**Trung tâm vận hành**, **Quét bản đồ**, **Chi tiết bản đồ**, **Quản lý Robot**, **Nhiệm vụ**) đều **dùng chung đúng 1 kết nối đó**.
  - Đổi màn hình chỉ thực hiện **join/leave SignalR Group** (`SubscribeMap`, `SubscribeRobot`, `UnsubscribeMap`, `UnsubscribeRobot`), không đóng/mở lại kết nối gốc.

---

## 2. Điều khiển robot khi vẽ map / vận hành đi qua giao thức nào để xuống tới bánh xe?

```mermaid
flowchart LR
    UI["FE: CreateMap / OperationsMapCanvas<br/>(WASD / D-pad 10 Hz)"] -->|"SignalR WebSocket<br/>SendManualVelocity(robotId, lx, 0, az)"| HUB["BE: RobotHub.cs<br/>Check ONLINE + Clamp EffectiveParams"]
    HUB -->|"EMQX MQTT (QoS 1, ttl=1s)<br/>libot/v1/robots/{robotId}/backend/command"| PI["Robot Pi: mqtt_transport.py<br/>Check ttl_seconds"]
    PI -->|"runtime_gateway._manual_velocity<br/>geometry_msgs/Twist"| ROS["ROS2 /cmd_vel -> STM32<br/>(4 bánh Mecanum)"]
```

1. **FE → BE (SignalR WebSocket):** [CreateMap.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/pages/maps/CreateMap.tsx) / [OperationsMapCanvas.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/features/operations/components/OperationsMapCanvas.tsx) invoke `SendManualVelocity(robotId, linearX, 0, angularZ)` qua `/robotHub`.
2. **BE → Robot (EMQX MQTT):** [RobotHub.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Api/Hubs/RobotHub.cs#L36-L61) kiểm tra robot `ONLINE` trong `RobotSessionRegistry`, giới hạn vận tốc theo `EffectiveParams` (`MaxLinearSpeed`, `MaxAngularSpeed`), rồi publish lên EMQX topic `libot/v1/robots/{robotId}/backend/command` (`command: "manual_velocity"`, `ttl_seconds: 1`, `payload: { linear_x, linear_y, angular_z, max_wheel_speed_mm_s }`).
3. **Robot Pi → ROS → STM32:** [mqtt_transport.py](file:///Users/mac/Projects/captones/Libbot_Robot/robot_app/core/mqtt_transport.py) kiểm tra `ttl_seconds` còn hạn, chuyển cho `runtime_gateway._manual_velocity()` ([runtime_gateway.py](file:///Users/mac/Projects/captones/Libbot_Robot/robot_app/runtime_gateway.py#L599-L645)) xuất `Twist` ra `/cmd_vel` và gửi xuống **STM32**.

---

## 3. Camera trực tiếp trên UI đi qua đâu? Các screen có dùng chung 1 kết nối camera không?

- **Luồng truyền video (tách hoàn toàn khỏi MQTT & BE .NET):**
  1. **Robot Pi → MediaMTX (RTSP `:8554`):** Robot dùng `ffmpeg` nén H.264 (~600 kbps) đẩy lên `libot-mediamtx` qua `rtsp://{robot_id}:{mqtt_secret}@{mediamtx_host}:8554/robots/{robot_id}`. MediaMTX gọi `POST /api/internal/mediamtx/auth` (`action = "publish"`) về BE để kiểm tra `ROBOT_CREDENTIAL`.
  2. **FE xin vé xem từ BE:** [RealtimeCamera.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/features/maps/components/RealtimeCamera.tsx) gọi `POST /api/robots/{robotId}/stream-token` lấy `whepUrl` (có `?token={streamToken}`).
  3. **Trình duyệt FE ↔ MediaMTX (WebRTC WHEP `:8889` / UDP `:8189`):** Trình duyệt tạo `RTCPeerConnection`, gửi SDP Offer tới `whepUrl`. MediaMTX hỏi BE (`action = "read"`) để verify `token`. Bắt tay xong, video chạy thẳng **MediaMTX ↔ Trình duyệt** qua WebRTC.
- **Có dùng chung 1 kết nối trên FE không?**
  - **Không.** Khác với SignalR, kết nối WebRTC trên FE được **tạo mới khi mở `<RealtimeCamera />`** và **tự đóng ngay (`peerConnection.close()`)** khi đóng khung camera hoặc chuyển sang screen khác (tránh tốn băng thông chạy ngầm).
  - Ở phía ngược lại, **Robot Pi chỉ đẩy 1 luồng RTSP duy nhất lên MediaMTX**; MediaMTX nhân bản luồng đó cho mọi trình duyệt đang xem.

---

## 4. Bấm "Bắt đầu quét" và "Lưu" bản đồ SLAM thì bản ghi `MAP` được tạo khi nào?

- **Khi bấm "Bắt đầu quét" (`handleStartScan` ở [CreateMap.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/pages/maps/CreateMap.tsx#L168-L195)):**
  - FE gọi ngay `POST /api/floors/{floorId}/maps` để **tạo 1 bản ghi `MAP` với `status = DRAFT`**, sau đó mới gọi `POST /api/robots/{id}/mapping/start` để robot bật SLAM.
  - Bản ghi `DRAFT` này chưa có file `.pgm`/`.yaml`/`.png` nên chưa kích hoạt được cho robot. Nếu bấm **"Hủy bản nháp"**, FE gọi `DELETE /api/maps/{id}` để xóa; nếu thoát ngang, bản ghi `DRAFT` vẫn nằm ở tab *Bản nháp (Chưa quét)* để quét lại hoặc xóa sau.
- **Khi quét xong và bấm "Lưu" (`handleFinishScan`):**
  - Không tạo bản ghi mới, mà **hoàn thiện chính bản ghi `DRAFT` đó**: robot xuất `.pgm` + `.yaml` và upload lên `POST /api/robots/{robotId}/maps/{mapId}/upload` ([MapController.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Api/Controllers/MapController.cs#L64-L135)).
  - **Chỉ khi BE lưu đủ `.pgm`, `.yaml`, tạo xong `preview.png`, đọc đủ metadata (`width`, `height`, `resolution`, `origin`) và tính xong `checksum_sha256`**, bản ghi `MAP` mới chuyển từ **`DRAFT` → `READY`**.

---

## 5. Sau khi quét map xong (`READY`), gán kệ sách cần các bước, API và bản ghi nào?

Trên trang chi tiết bản đồ `/maps/{mapId}` ([RobotMapDetail.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/pages/maps/RobotMapDetail.tsx#L544-L558)):

1. **Bước 1 — Tạo 2 Endpoint đầu & cuối kệ (Tab `Điểm`):**
   - Đặt 2 điểm loại `WAYPOINT` ở hai đầu kệ trên bản đồ.
   - **API:** `POST /api/endpoints` (`{ mapId, name, endpointType: "WAYPOINT", positionX, positionY, theta, isActive: true }`).
   - **DB:** Tạo 2 bản ghi trong bảng **`ENDPOINT`** gắn `map_id` hiện tại.
2. **Bước 2 — Gắn Kệ vào 2 điểm (Tab `Kệ`):**
   - Chọn Kệ sách thuộc tầng → chọn **Điểm đầu (`startEndpointId`)** & **Điểm cuối (`endEndpointId`)** → bấm Lưu.
   - **API:** `PUT /api/maps/{mapId}/shelf-anchors/{shelfId}` (`{ startEndpointId, endEndpointId }`, [MapController.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Api/Controllers/MapController.cs#L284-L303)).
   - **DB:** Tạo (hoặc cập nhật theo cặp unique `(shelf_id, map_id)`) **1 bản ghi trong bảng `SHELF_ANCHOR`** *(không tạo mới hay sửa bảng `SHELF` vật lý)*.
3. **Bước 3 — Kiểm tra Readiness (Tab `Tổng quan`):**
   - **API:** `GET /api/maps/{mapId}/readiness` xác nhận kệ đã có `anchored = true`.

---

## 6. Tại sao không đặt được `Endpoint` bên trong vùng Giới hạn tốc độ (`SPEED_LIMIT`)?

- **BE ([EndpointController.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Api/Controllers/EndpointController.cs)):** Cho phép đặt `Endpoint` trong vùng `SPEED_LIMIT` (chỉ kiểm tra tọa độ nằm trong biên map).
- **Nguyên nhân từng gặp trên FE:** Lớp SVG [MapVectorOverlay.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/features/maps/components/MapVectorOverlay.tsx#L110) gắn `pointer-events-auto` lên vùng Zone nếu có prop `onSelectZone`. Trước đây [RobotMapDetail.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/pages/maps/RobotMapDetail.tsx#L838-L841) truyền `onSelectZone` ở mọi chế độ nên SVG Zone đè lên `<canvas>` và nuốt mất click chuột.
- **Cách xử lý chuẩn (đã áp dụng):** Chỉ truyền `onSelectEndpoint`, `onSelectZone`, `onSelectShelfAnchor` khi `toolMode === 'VIEW'` (**Chọn / Kéo**); khi ở chế độ **Đặt điểm** hoặc **Khoanh vùng**, overlay giữ `pointer-events-none` để click thẳng xuống `<canvas>`.

---

## 7. Tại sao mở FE lần đầu bị trống Tầng/Map (`reading 'items'`), chuyển tab/reload lại bình thường?

- **Nguyên nhân:** Khi mở trang với `access_token` hết hạn, request đầu tiên (`GET /api/floors`) nhận `401` → [authTokens.ts](file:///Users/mac/Projects/captones/Libbot_FE/src/services/http/authTokens.ts#L168) refresh token và retry `client.request(request)`.
- Lúc này response đi qua Response Interceptor unwrap `BaseResponse` trong [client.ts](file:///Users/mac/Projects/captones/Libbot_FE/src/services/http/client.ts#L36-L49) **2 lần liên tiếp**: lượt 1 đã unwrap thành `{ items: [...] }`, lượt 2 đọc `.data` của `{ items: [...] }` ra `undefined` → gây lỗi `Cannot read properties of undefined (reading 'items')`. Khi chuyển tab hoặc reload, token mới đã nằm sẵn trong `localStorage` nên không bị `401` nữa.
- **Cách xử lý chuẩn (đã áp dụng):** Trong `client.ts`, nếu `response` đã được unwrap (`!('status' in response) || !('headers' in response)`) thì trả thẳng `response`, không unwrap lần 2.

---

## 8. Khi CRUD một `Zone` trên bản đồ mà robot đang chạy thì điều gì xảy ra? Có áp dụng ngay không?

**Có — vùng mới được áp dụng NGAY LẬP TỨC trên mọi robot đang `ONLINE` chạy bản đồ đó, không cần restart Nav2 và không làm mất trạng thái định vị `LOCALIZED`.**

1. **Phía BE ([ZoneController.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Api/Controllers/ZoneController.cs#L93-L139)):**
   - Ngay sau khi Create / Update / Delete `Zone` thành công, BE gọi `RefreshActiveRuntimeZones(mapId)`:
     - Tính lại **`MAP.zones_checksum`** mới.
     - Lấy toàn bộ `Zone` đang `IsActive` trên `mapId` và tìm mọi robot đang gán `mapId` mà hiện **`ONLINE`**.
     - Gửi lệnh MQTT **`update_navigation_zones`** (`map_id`, `zones_checksum`, `zones[]`) xuống từng robot `ONLINE`.
   - *(Nếu có robot đang `OFFLINE`, khi bật lại nó gọi `GET /api/device/config` sẽ phát hiện `zones_checksum` đổi và tự dựng lại mask).*
2. **Phía Robot Pi ([runtime_gateway.py](file:///Users/mac/Projects/captones/Libbot_Robot/robot_app/runtime_gateway.py#L2003-L2055)):**
   - Vẽ lại các file mask (`keepout_mask` / `speed_mask`) và **nạp nóng** vào costmap filter của Nav2 (`_load_navigation_zone_masks`, tự rollback mask cũ nếu lỗi).
   - Nếu robot đang di chuyển tới goal (`SENDING` / `NAVIGATING`), Pi tự động gọi **`_replan_active_navigation_goal()`** để **tính lại đường đi ngay lập tức** (né `KEEP_OUT` mới hoặc giảm tốc theo `SPEED_LIMIT` mới).

---

## 9. Mang robot đang `ONLINE` ở Tầng 1 lên Tầng 2 để quét map mới thì state thay đổi thế nào?

Giả sử robot đang `ONLINE`, `ACTIVE`, đang nạp map **Tầng 1** và đứng chờ ở điểm chờ (`IDLE`, không có job chạy):

1. **Khi vừa nhấc robot từ Tầng 1 lên Tầng 2 (chưa gửi lệnh mới):**
   - `ConnectionState` vẫn là `ONLINE` (nếu còn Wi-Fi/MQTT); `DesiredActiveMapId` và `ReportedActiveMapId` vẫn là ID map **Tầng 1**.
   - Nav2/AMCL trên robot vẫn giữ map Tầng 1 trong khi LiDAR quét thấy không gian Tầng 2 → vị trí AMCL trên map Tầng 1 sẽ bị sai lệch (hoặc rơi về `UNLOCALIZED` nếu khởi động lại nguồn).
2. **Khi chọn Tầng 2 + robot đó trên `CreateMap` và bấm "Bắt đầu quét":**
   - FE ([CreateMap.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/pages/maps/CreateMap.tsx#L170-L195)) tạo map `DRAFT` cho Tầng 2 rồi gọi `POST /api/robots/{id}/mapping/start`.
   - BE ([RobotsController.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Api/Controllers/RobotsController.cs#L181-L206)) chỉ kiểm tra `ACTIVE`, `ONLINE`, `!HasRunningJobAsync`, và `map.Status == DRAFT` (không kiểm tra robot đang ở tầng/map nào) rồi publish lệnh MQTT `start_mapping`.
3. **Khi Nav2 đã dừng và SLAM (`_start_mapping`) chạy thành công ([runtime_gateway.py](file:///Users/mac/Projects/captones/Libbot_Robot/robot_app/runtime_gateway.py#L737-L759), [runtime_gateway.py](file:///Users/mac/Projects/captones/Libbot_Robot/robot_app/runtime_gateway.py#L2971-L3009)):**
   - `LocalizationState`: reset về `"UNLOCALIZED"` (`_pose_map_path = None`, `_map = None`).
   - `MappingActive`: chuyển sang `true` (`ros2 launch libot_bringup mapping.launch.py` đang chạy).
   - `NavigationActive` & `NavigationReady`: là `false` (chỉ nhận lái thủ công `cmd_vel`, không nhận goal Nav2).
   - `DesiredActiveMapId` trong DB **vẫn giữ nguyên map Tầng 1** (vì quét map mới cho Tầng 2 không tự đổi map hoạt động mặc định của robot).
4. **Khi quét xong và bấm Lưu (`finish_mapping`):**
   - Robot ([runtime_gateway.py](file:///Users/mac/Projects/captones/Libbot_Robot/robot_app/runtime_gateway.py#L833-L881)) lưu `map.pgm` / `map.yaml`, tắt SLAM (`MappingActive = false`), dừng bánh (`_publish_stop`), upload lên BE → map Tầng 2 chuyển `DRAFT` → `READY`.
   - Robot giữ `ConnectionState = ONLINE`, `LocalizationState = UNLOCALIZED`, `NavigationReady = false`. Muốn robot chạy trên map Tầng 2 mới tạo thì phải **gán/activate** map Tầng 2 cho robot và đặt lại `InitialPose`.

> [!CAUTION]
> **[ISSUE-TO-REVIEW] Xung đột giữa `Nav2` đang chạy và lệnh `start_mapping`:**
> - **Hiện trạng trong code:**
>   - Cả FE (`CreateMap.tsx`) và BE (`RobotsController.StartMapping`) hiện **không** gửi lệnh `stop_navigation_mode` trước khi gửi `start_mapping`.
>   - Trong khi đó, hàm `_start_mapping()` trên robot ([runtime_gateway.py](file:///Users/mac/Projects/captones/Libbot_Robot/robot_app/runtime_gateway.py#L730-L731)) lại chặn cứng nếu Nav2 đang chạy:
>     `if self._navigation_process is not None and self._navigation_process.poll() is None: return self._failure("Stop Nav2 before starting SLAM mapping.")`
> - **Hệ quả:** Nếu robot đang chạy Nav2 ở Tầng 1 mà người dùng mang lên Tầng 2 và bấm "Bắt đầu quét" ngay, robot sẽ **từ chối lệnh `start_mapping`** với lỗi `"Stop Nav2 before starting SLAM mapping."` (lệch với đặc tả trong `libbot_robot_e2e_flow.pdf` là `start_mapping` tự dừng Nav2/AMCL rồi mở SLAM).
> - **Gợi ý hướng xử lý khi review:**
>   1. *(Khuyến nghị — khớp E2E flow)* Cho phép `_start_mapping()` trên robot chủ động dừng `_navigation_process` (tương tự `stop_navigation_mode`: tắt Nav2, clear `_active_map_id`, đặt `UNLOCALIZED`) rồi mới bật `mapping.launch.py`.
>   2. *(Hoặc phía BE/FE)* BE `StartMapping` tự động gửi `stop_navigation_mode` (hoặc chặn rõ ràng trên UI kèm nút "Dừng điều hướng để quét map").
>   3. Đồng thời kiểm tra lại việc clear `_active_map_id` khi vào SLAM để `ReportedActiveMapId` phản ánh đúng việc robot không còn chạy trên map Tầng 1.

---

## 10. Đổi sang map khác cùng tầng hoặc mang lên tầng khác rồi gán map mới (`activate_map`) thì điều gì xảy ra?

Cả hai trường hợp đều đi qua luồng **`PUT /api/robots/{id}/active-map`** ([RobotsController.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Api/Controllers/RobotsController.cs#L113-L174)) → lệnh MQTT **`activate_map`** → **`_activate_map()`** trên robot ([runtime_gateway.py](file:///Users/mac/Projects/captones/Libbot_Robot/robot_app/runtime_gateway.py#L884-L1026)).

### Điều kiện kiểm tra phía BE trước khi gán
- Robot phải `ACTIVE` và `ONLINE`, không có job nào đang `Running`.
- Map đích phải ở trạng thái `READY` và có tối thiểu **1 `CHARGER` active** + **1 `PARK` active** (thiếu sẽ trả `409 Conflict`).

### Cơ chế chung trên Robot khi nhận `activate_map`
1. **Khác với `start_mapping`:** `_activate_map()` **chủ động tắt** `_navigation_process` cũ (và `_mapping_process` nếu có), tải `map.yaml` / `map.pgm` mới (nếu chưa có trong cache) rồi khởi chạy Nav2 với bản đồ + `zones` mới.
2. Trong lúc chuyển đổi: `DesiredActiveMapId` đổi ngay sang map mới trên BE, còn `ReportedActiveMapId` tạm giữ map cũ vài giây rồi chuyển sang map mới khi Nav2 nạp xong; `NavigationReady` = `false`, `LocalizationState` chuyển `UNLOCALIZED` → **`LOCALIZING`**.
3. Robot chạy chuỗi **tự định vị 4 tầng (`_run_auto_localization`)**:
   - **Tầng 1 (`Last Known Pose`):** Chỉ dùng nếu `last_pose.json` có `map_id` trùng với map mới. *(Vì đổi sang map khác nên luôn bị bỏ qua).*
   - **Tầng 2 (`CHARGER` Pose):** Thử áp tọa độ điểm `CHARGER` của map mới và đợi AMCL hội tụ trong 3s.
   - **Tầng 3 (`AMCL Global Localization`):** Gọi `/reinitialize_global_localization` và **tự quay chậm 360° tại chỗ** (`angular.z <= 0.35 rad/s`, tối đa `AMCL_LOCALIZATION_TIMEOUT_SEC`, mặc định 20s) để khớp LiDAR với bản đồ mới.
   - **Tầng 4 (`Fallback`):** Nếu hết timeout vẫn chưa hội tụ, robot dừng xoay, chuyển về **`UNLOCALIZED`** kèm lỗi `INITIAL_POSE_REQUIRED` để người dùng đặt `InitialPose` thủ công trên UI.

### So sánh 2 tình huống thực tế

| Tình huống | Diễn biến định vị (`_run_auto_localization`) | Trạng thái cuối cùng |
| :--- | :--- | :--- |
| **1. Đang `LOCALIZED` trên map A (Tầng 1, đứng ở điểm chờ), gán sang map B (cũng Tầng 1)** | - Tầng 1 (`last_pose`) bỏ qua (`mapA` ≠ `mapB`).<br>- Tầng 2 (`CHARGER` map B) thường trượt vì robot đang ở điểm chờ, không ở trạm sạc.<br>- Tầng 3 xoay chậm tại chỗ: vì robot thực sự ở Tầng 1 nên nếu map B rõ và ít đối xứng, AMCL có thể tự hội tụ. | Nếu khớp → `LOCALIZED`, `NavigationReady = true`.<br>Nếu không khớp kịp → `UNLOCALIZED` (chờ đặt `InitialPose` trên UI map B). |
| **2. Mang robot lên Tầng 2, chọn map C (Tầng 2) và gán cho robot** | - Nav2 cũ của map A (Tầng 1) tự bị tắt (không bị chặn như `start_mapping`).<br>- Tầng 1 (`last_pose`) bỏ qua (`mapA` ≠ `mapC`).<br>- Nếu đặt robot đúng tại **`CHARGER` của Tầng 2** → Tầng 2 khớp ngay trong 3s.<br>- Nếu đặt ở vị trí bất kỳ trên Tầng 2 → Tầng 3 xoay 360° tại chỗ tối đa 20s để khớp với map C. | Nếu khớp → `LOCALIZED`, `NavigationReady = true`.<br>Nếu hết timeout → `UNLOCALIZED` (chờ đặt `InitialPose` trên UI map C). |

> [!TIP]
> Khi mang robot lên Tầng 2, chỉ cần đảm bảo robot còn kết nối Wi-Fi/MQTT `ONLINE` ở Tầng 2 để nhận lệnh `activate_map`. Trường hợp đổi map làm số robot gán vượt số `PARK` hoặc còn kệ trên tầng chưa có `SHELF_ANCHOR`, BE vẫn cho kích hoạt nhưng trả kèm danh sách `warnings` trong response.

---

## 11. Khi robot đang dùng, ấn "Đặt lại thiết bị gốc" (`Factory Reset`) và "Ngừng sử dụng robot" (`Decommission`) khác nhau thế nào?

### 1. Đặt lại thiết bị gốc (`POST /api/robots/{id}/factory-reset`)
Mục đích: đưa robot về trạng thái chờ cấu hình lại để **dùng tiếp** hồ sơ robot này.

- **Phía BE & DB ([RobotManagementService.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Application/Services/RobotManagementService.cs#L185-L223), [Robot.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Domain/Robot/Robot.cs#L76-L84)):**
  - Thu hồi toàn bộ credential cũ và **sinh `mqtt_secret` mới** (trả về `device.json` mới cho UI).
  - Cập nhật `ProvisioningState` = `REGISTERED`, `ConnectionState` = `OFFLINE`, `LocalizationState` = `UNLOCALIZED`, `DesiredActiveMapId` = `null`, `ReportedActiveMapId` = `null`.
  - Xóa session RAM (`sessions.Evict(robot.Id)`).
  - Nếu robot trước đó đang `ONLINE`, BE đẩy lệnh MQTT **`factory_reset`** xuống robot (best-effort; nếu offline thì reset cục bộ qua hotspot `192.168.4.1`).
- **Phía Robot Pi ([main.py](file:///Users/mac/Projects/captones/Libbot_Robot/robot_app/main.py#L111-L138), [device_config.py](file:///Users/mac/Projects/captones/Libbot_Robot/robot_app/core/device_config.py#L119-L135)):**
  - Xóa `device.json`, `device_config_cache.json`, `last_pose.json`, và thư mục cache `var/maps`.
  - Quên Wi-Fi đã lưu (`nm.forget_saved_wifi()`), bật lại Hotspot `LIBBOT-SETUP`, dừng Nav2/SLAM/MQTT để chờ nạp `device.json` mới.

### 2. Ngừng sử dụng robot (`POST /api/robots/{id}/decommission`)
Mục đích: **khóa vĩnh viễn** hồ sơ robot (nhưng giữ lại lịch sử job/telemetry để đối soát).

- **Phía BE & DB ([RobotManagementService.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Application/Services/RobotManagementService.cs#L225-L242), [Robot.cs](file:///Users/mac/Projects/captones/Libbot_BE/src/LiBot.Domain/Robot/Robot.cs#L68-L74)):**
  - Thu hồi vĩnh viễn toàn bộ `RobotCredential` (không cấp secret mới).
  - Cập nhật `ProvisioningState` = **`DECOMMISSIONED`**, `ConnectionState` = `OFFLINE`, `LocalizationState` = `UNLOCALIZED`.
  - Xóa session RAM ngay lập tức (`sessions.Evict(robot.Id)`): chặn mọi thao tác từ FE/Mobile và từ chối mọi xác thực MQTT/RTSP/`/api/device/config` từ robot (`401`/`403`).
- **Phía Robot Pi:** BE **không** gửi lệnh MQTT xuống Pi để xóa `device.json` hay quên Wi-Fi; nếu muốn tái sử dụng phần cứng vật lý đó cho hệ thống, phải tạo **hồ sơ robot mới** trên BE và reset cục bộ Pi để nạp `device.json` mới.

| Tiêu chí | Đặt lại thiết bị gốc (`Factory Reset`) | Ngừng sử dụng (`Decommission`) |
| :--- | :--- | :--- |
| **`ProvisioningState` mới** | `REGISTERED` | `DECOMMISSIONED` |
| **Credential** | Thu hồi cũ, **cấp secret mới** | Thu hồi **vĩnh viễn**, không cấp mới |
| **`DesiredActiveMapId` / `ReportedActiveMapId`** | Đặt về `null` | Giữ nguyên trong DB |
| **Lệnh MQTT xuống Pi** | Gửi `factory_reset` (nếu đang `ONLINE`) | **Không gửi** |
| **Pi xóa `device.json` & bật `LIBBOT-SETUP`** | **Có** | **Không** |
| **Dùng lại hồ sơ robot này** | **Được** (nạp `device.json` mới) | **Không** (khóa vĩnh viễn) |
