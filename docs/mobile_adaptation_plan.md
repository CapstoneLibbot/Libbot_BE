# Kế hoạch Chuẩn hóa & Chuyển đổi `Libbot_Mobile` (Mobile Adaptation Plan)

> **Mục tiêu:** Chuyển đổi toàn bộ ứng dụng `Libbot_Mobile` (màn hình cảm ứng gắn trên thân robot) sang kiến trúc chuẩn mới của `Libbot_BE` (`robotId` UUID, `JobController`, `SignalR` xác thực JWT, và ghép nối 6 chữ số không dùng mật khẩu thủ thư). Loại bỏ hoàn toàn các API cũ (`/api/robot-runtimes/*`, `/arm`, `/book-guidance/start`, `/facility-guidance/start`), loại bỏ polling `setInterval`, loại bỏ over-fetch và các `if/else` đoán mò.

---

## 1. Kiến trúc Auth, Database & Chuẩn hóa Thuật ngữ

### 1.1. Tác nhân & Quyền hạn (`Role = Mobile` + `robot_id`)
- Sử dụng **`AuthRoles.Mobile`** (`"Reader"`) sẵn có trên BE, kèm claim **`robot_id`** trong JWT cho thiết bị Mobile gắn trên robot.
- **Phân quyền tối thiểu**:
  - **ĐƯỢC PHÉP**: Đọc `/api/mobile/*`, `GET /api/maps/{mapId}`, `GET /api/books/categories`, `GET /api/book-guidance/books/{bookId}`, `GET /api/facility-guidance/facilities/{id}`; tạo/bắt đầu/xem tiến độ/hủy **chỉ** job dẫn đường (`SEARCH_AND_GUIDE_TO_BOOK`, `SEARCH_AND_GUIDE_TO_FACILITY`) cho đúng `robot_id` trong JWT; gửi feedback; kết nối SignalR `/robotHub`.
  - **BỊ CHẶN (`403 Forbidden`)**: Mọi API quản trị (`POST/PUT/DELETE` robot, map, workflow, account, duyệt báo cáo kiểm kê, hoặc điều khiển robot khác).

### 1.2. Cơ chế Auth: **1-Time 6-Digit Pairing Code (Bảng `MOBILE_DEVICE`)**
- Thêm bảng mới **`MOBILE_DEVICE`** (`id`, `robot_id`, `device_name`, `secret_hash`, `pairing_code_hash`, `pairing_expires_at_utc`, `paired_at_utc`, `revoked_at_utc`, `created_at_utc`), tách biệt hoàn toàn với `ROBOT_CREDENTIAL` (dùng cho MQTT/EMQX).
- **Luồng hoạt động & Tác động hệ thống**:
  1. **Cấp mã (Web Admin)**: Thủ thư bấm **"Tạo mã ghép nối Mobile"** trên `RobotDetailDrawer` → BE sinh ngẫu nhiên **mã 6 chữ số (`0–9`, VD `492817`, TTL 5 phút)**, lưu `pairing_code_hash` + `pairing_expires_at_utc`. **Không** ảnh hưởng kết nối MQTT/EMQX hay job của Robot, và **chưa** ngắt thiết bị Mobile đang ghép trước đó.
  2. **Ghép nối lần đầu (Mobile `Settings`)**: Nhập mã 6 số → gọi `POST /api/mobile/pair` → BE đánh dấu mã đã dùng, thu hồi `MOBILE_DEVICE` cũ của `robotId` (nếu có), cấp `{ deviceId, deviceSecret }` mới → Mobile lưu vào `SecureStore` (`expo-secure-store`).
  3. **Tự động lấy JWT**: Mobile gọi `POST /api/mobile/token` với `{ deviceId, deviceSecret }` → nhận JWT ngắn hạn (**15–30 phút**, `role=Mobile`, claim `robot_id`) dùng chung cho cả **REST (`Bearer`)** và **SignalR (`accessTokenFactory`)**.
  4. **Thu hồi (Revoke)**: Thủ thư bấm **"Hủy ghép nối"** (`DELETE /api/robots/{robotId}/mobile-device`) → BE đặt `revoked_at_utc = UtcNow` → Mobile cũ bị chặn `401` ngay khi xin token mới; **không** ảnh hưởng hoạt động của Robot.

### 1.3. Chuẩn hóa Thuật ngữ (BE ↔ Mobile ↔ FE)
| Thuật ngữ cũ trên Mobile | Chuẩn thống nhất mới |
| :--- | :--- |
| `kiosk` (`app/(kiosk)`, `useKioskStore`, `kioskTimeoutConfig`) | **`mobile`** (`app/(mobile)`, `useMobileStore`, `mobileIdleConfig`) |
| `catalog` (`features/catalog`, `CatalogSearchScreen`, `catalogApi`) | **`books`** (`features/books`, `BookSearchScreen`, `booksApi`) + **`BookCategory`** |
| `runtime` / `execution_mode = "real"` / `SubscribeRuntime("real")` | **`Robot`** (`robotId` UUID) + `SubscribeRobot(robotId)` |
| `arm` / `disarm` / `armLeaseId` | **Xóa bỏ hoàn toàn** |
| `BookGuidanceExecution` / `FacilityGuidanceExecution` | **`Job`** + **`JobProgress`** (`JobStepChanged`, `JobStatusChanged`) |
| `BOOK_GUIDANCE` / `LOCATION_GUIDANCE` | **`SEARCH_AND_GUIDE_TO_BOOK`** / **`SEARCH_AND_GUIDE_TO_FACILITY`** |
| `GazeboMap2D` / `GazeboMapMetadata` | **`LibraryMap2D`** / **`LibraryMapMetadata`** |

---

## 2. Thiết kế UI/UX, Voice & Contract API 1-1

### 2.1. UI/UX Thao tác Thủ công & Trợ lý Giọng nói ("Hey Bot")
> **Quy tắc ngôn ngữ UI**: Toàn bộ chữ hiển thị cho người dùng cuối trên **Mobile** và **Web** phải dùng **Tiếng Việt tự nhiên, chuẩn sản phẩm thư viện**, tuyệt đối không lộ thuật ngữ kỹ thuật/AI (`runtime`, `deviceId`, `payload`, `GUID`, `MCP`, `LLM`, `endpoint`, `kiosk`...).
1. **Tìm kiếm & Chi tiết Sách (`BookSearchScreen`, `BookDetailScreen`)**:
   - Hiển thị **toàn bộ đầu sách trong thư viện** (mặc định tab **`Tất cả`**, kèm chip **`Có thể dẫn tới (Tầng này)`** và lọc theo **`BookCategory`**).
   - Mỗi card hiển thị: **Tên sách**, **Tác giả**, **Thể loại**, **Số bản khả dụng**, badge vị trí (`Tầng X • Kệ Y` / `Hết sách` / `Chưa gắn bản đồ`) và nút **"Dẫn đường"** (chỉ bật khi `guidanceStatus === "CAN_GUIDE"`).
   - Chi tiết sách: hiển thị thông tin + danh sách từng vị trí (`Tầng • Kệ • Ngăn 1/2`) + **Bản đồ 2D highlight nổi bật `Endpoint` của kệ** (nếu thuộc `activeMapId`) + nút **"Dẫn đường tới kệ sách này"**.
2. **Tìm kiếm & Chi tiết Địa điểm (`FacilitySearchScreen`, `FacilityDetailScreen`)**:
   - Hiển thị toàn bộ khu vực thư viện, **mặc định lọc `Tầng này` (`currentFloorId`)**, có chip lọc theo tầng (**`Tầng này`** | **`Tất cả`** | từng tầng), gắn nhãn rõ **`Trên tầng này`** vs **`Ở Tầng X`**.
   - Chi tiết địa điểm: **Bản đồ 2D highlight nổi bật `Endpoint`** (nếu thuộc `activeMapId`) + nút **"Dẫn đường"**.
3. **Voice Agent ("Hey Bot" → `VoiceListeningModal`)**:
   - Luôn tra cứu **toàn thư viện**; Card kết quả hiển thị **Tên sách**, **Tác giả**, **Vị trí (`Tầng • Kệ • Ngăn`)** và nút **"Dẫn đường"** (nếu `CAN_GUIDE`).
   - Mã `GuidanceEligibility` & TTS:
     - `CAN_GUIDE`: *"Có sách [Tên] của tác giả [Tác giả], nằm ở [Kệ], ngăn [X] trên tầng này. Bạn có muốn tôi dẫn đến đó không?"*
     - `DIFFERENT_FLOOR`: *"Có sách [Tên] của tác giả [Tác giả], nhưng sách hiện nằm ở Tầng [X] ([Kệ], ngăn [Y]). Tôi chỉ phục vụ trên tầng này, bạn vui lòng lên Tầng [X] sẽ có người hỗ trợ hướng dẫn bạn nhé."*
     - `SHELF_NOT_MAPPED` / `OUT_OF_STOCK` / `ROBOT_UNAVAILABLE`: đọc rõ lý do cụ thể kèm vị trí (nếu có).

### 2.2. API Endpoints & JSON Envelope (Strict Contract — Zero Guessing)

#### A. Nhóm bọc `[WrapBaseResponse]` (`{ success: true, data: T }`)
| Method & Path | Auth | Request / Query | Response (`data`) |
| :--- | :--- | :--- | :--- |
| `GET /api/robots/{robotId}/mobile-device` | `LibraryManagement` | — | `{ isPaired, deviceId?, deviceName?, pairedAtUtc? }` |
| `POST /api/robots/{robotId}/mobile-pairing-code` | `LibraryManagement` | — | `{ pairingCode, expiresAtUtc, robotId }` |
| `DELETE /api/robots/{robotId}/mobile-device` | `LibraryManagement` | — | `204 No Content` |
| `POST /api/mobile/pair` | `AllowAnonymous` | `{ pairingCode, deviceName? }` | `{ deviceId, deviceSecret, robotId, robotName }` |
| `POST /api/mobile/token` | `AllowAnonymous` | `{ deviceId, deviceSecret }` | `{ accessToken, expiresAtUtc, robotId }` |
| `GET /api/mobile/context` | `Mobile` (`robot_id`) | — | `{ robotId, robotName, connectionState, localizationState, battery, activeMapId, mapName, floorId, floorName, bookGuidanceWorkflowId, facilityGuidanceWorkflowId, endpoints[], zones[] }` |
| `GET /api/mobile/books` | `Mobile` (`robot_id`) | `search?`, `categoryId?`, `onlyGuideReady=false`, `page=1`, `pageSize=20` | `{ items: [{ bookId, title, author, categoryName, image, availableCopies, floorName, shelfName, levelNumber, endpointId, guidanceStatus, canGuide }], page, pageSize, totalCount, hasMore }` |
| `GET /api/mobile/facilities` | `Mobile` (`robot_id`) | `search?`, `floorId?`, `onlyCurrentFloor=true`, `page=1`, `pageSize=20` | `{ items: [{ facilityId, name, type, floorId, floorName, mapId, endpointId, isCurrentFloor, guidanceStatus, canGuide }], page, pageSize, totalCount, hasMore }` |
| `GET /api/maps/{mapId}` | `Mobile` / `Librarian` | — | `{ id, name, width, height, data: { format, resolution, origin, cells } }` *(chỉ tải 1 lần khi `activeMapId` đổi)* |
| `GET /api/books/categories` | `LibraryRead` (`Mobile`) | — | `[{ id, name, description }]` |
| `POST /api/jobs` | `Mobile` (validate `robotId` + guidance code) | `{ workflowId, robotId, mapId, priority: "HIGH", scopeContext }` | `{ id, status, ... }` |
| `POST /api/jobs/{id}/start` | `Mobile` (`robot_id`) | — | `{ jobId, status }` |
| `POST /api/jobs/{id}/cancel` | `Mobile` (`robot_id`) | — | `{ jobId, status }` |
| `GET /api/jobs/{id}/progress` | `Mobile` (`robot_id`) | — | `{ jobId, status, currentStep, currentStepType, error, steps[] }` |

#### B. Nhóm Raw JSON (không bọc `BaseResponse`)
- `GET /api/book-guidance/books/{bookId}` (`AllowAnonymous` / `Mobile`): Chi tiết sách + `bookItems[]` (từng bản & `location`).
- `GET /api/facility-guidance/facilities/{facilityId}` (`AllowAnonymous` / `Mobile`): Chi tiết khu vực + `location.endpoint`.
- `POST /api/book-guidance/feedback` & `POST /api/facility-guidance/feedback`: `{ jobId, rating, comment? }`.

### 2.3. Giao thức Realtime: SignalR (`/robotHub`), Voice WS (`/ws/voice`) & MCP (`/mcp/voice-tools`)
1. **SignalR (`/robotHub` với `?access_token=<Mobile JWT>`)**:
   - Subscribe: `SubscribeRobot(robotId)` + `SubscribeMap(activeMapId)` (xóa `SubscribeRuntime("real")` và mọi `setInterval` polling).
   - Zod schema phẳng khớp 1-1 BE:
     - `RobotTelemetryUpdated`: `{ robotId, pose: { x, y, yaw }, twist, battery, localizationState, navigationState, activeGoalId, plannedPath, mappingActive, navigationActive, navigationReady, activeMapId, isCharging }`.
     - `RobotSessionUpdated`: `{ robotId, connectionState, localizationState, desiredActiveMapId, reportedActiveMapId, batteryPct, latestTelemetry }`.
     - `JobStepChanged` & `JobStatusChanged`: enum chuẩn viết hoa (`PENDING`, `RUNNING`, `CANCEL_REQUESTED`, `COMPLETED`, `FAILED`, `CANCELLED`, `STEP_STARTED`, `STEP_COMPLETED`, `STEP_FAILED`).
2. **Voice WebSocket (`/ws/voice` — Mobile ↔ `voice-agent`)**:
   - Mobile gửi khi kết nối: `{ "type": "hello", "device_id": "<mobileDeviceId>", "robot_id": "<robotId>" }`.
   - `voice-agent` trả `tool_result` (kèm `author`, `floorName`, `shelfName`, `levelNumber`, `guidanceStatus`, `canGuide`) và `guidance_started` (`{ type, jobId, workflowCode, startStatus, destinationId, destinationName, robotId }`).
3. **MCP (`/mcp/voice-tools` — `voice-agent` ↔ `Libbot_BE`)**:
   - `search_books(query, robotId)`, `search_locations(query, robotId)`, `start_book_guidance(bookId, robotId, query)`, `start_location_guidance(facilityId, robotId, query)` — dùng `IRobotSessionRegistry` + `JobController` chuẩn, bỏ `GuidanceRuntimeId = "real"` & không hardcode `GuidanceRobotId` trong `.env`.

### 2.4. Luồng Tích hợp E2E
1. **Khởi động Mobile**: Đọc `deviceId + deviceSecret` (`SecureStore`) → `POST /api/mobile/token` → `GET /api/mobile/context` → cache `GET /api/maps/{activeMapId}` → SignalR `SubscribeRobot(robotId)` + `SubscribeMap(activeMapId)`.
2. **Thủ công**: `GET /api/mobile/books` (hoặc `/facilities`) → xem chi tiết + bản đồ 2D highlight `Endpoint` → `POST /api/jobs` + `POST /api/jobs/{id}/start` → theo dõi `JobStepChanged` / `RobotTelemetryUpdated` qua SignalR → `COMPLETED` → `FeedbackScreen`.
3. **Voice ("Hey Bot")**: Wake-word → `/ws/voice` (gửi `robot_id`) → MCP `search_books`/`search_locations` → Card + TTS theo `guidanceStatus` → nếu `CAN_GUIDE` & user đồng ý → MCP `start_*_guidance` tạo & start `Job` → `guidance_started` → chuyển sang màn hình Bản đồ 2D theo dõi SignalR → `FeedbackScreen`.

### 2.5. Quản lý State & User Flow Ghép nối Realtime (Pairing State Machine)
Để tránh trạng thái chắp vá, kẹt màn hình hoặc lộ lỗi kỹ thuật trước độc giả, vòng đời ghép nối được quản lý bằng **1 State Machine duy nhất** trên Mobile (`pairingStatus` trong `useMobileStore`) kết hợp sự kiện SignalR **`MobileDeviceStatusChanged`** từ BE:

1. **Các trạng thái chuẩn trên Mobile (`PairingStatus`)**:
   - `"checking"`: Trạng thái khởi động ban đầu khi đọc `SecureStore` và kiểm tra token (`POST /api/mobile/token`).
   - `"unpaired"`: Chưa có credential trong `SecureStore` hoặc thủ thư bấm ngắt kết nối thủ công trên Mobile. **Bắt buộc** khóa ở màn hình **Pairing Gate** (`/pairing`) — không cho vào `/(mobile)/idle`.
   - `"revoked"`: `POST /api/mobile/token` trả `401` hoặc nhận SignalR `MobileDeviceStatusChanged` (`isPaired: false` hoặc `deviceId` khác). Hệ thống tự xóa `SecureStore`, ngắt SignalR/Voice/session đang chạy và chuyển về `/pairing` kèm thông báo tự nhiên: *"Màn hình này đã được ngắt kết nối bởi quản trị viên. Vui lòng nhập mã kết nối mới."*
   - `"paired"`: Có credential hợp lệ và JWT đang hoạt động; kết nối SignalR `SubscribeRobot(robotId)` và mở giao diện phục vụ độc giả `/(mobile)/idle`.
   - *Lưu ý*: Khi mất mạng lúc khởi động (`checking`), **không** xóa `SecureStore` và **không** hạ về `"unpaired"` — giữ `"paired"` để màn hình Idle tự thử kết nối lại khi có mạng.

2. **Đồng bộ Realtime 2 chiều qua SignalR (`RobotHub`)**:
   - Khi `POST /api/mobile/pair` thành công → BE phát `MobileDeviceStatusChanged` vào group `robot:{robotId}` (`{ robotId, isPaired: true, deviceId, deviceName, pairedAtUtc }`).
   - Khi `DELETE /api/robots/{robotId}/mobile-device` thành công → BE phát `MobileDeviceStatusChanged` (`{ robotId, isPaired: false, deviceId: null, deviceName: null, pairedAtUtc: null }`).
   - **Web Admin (`RobotMobilePairingCard`)**: Lắng nghe `MobileDeviceStatusChanged` để tự chuyển ngay từ màn hình mã 6 số đếm ngược sang **"Đã kết nối"** mà không cần reload.
   - **Mobile (`/(mobile)/_layout.tsx`)**: Lắng nghe `MobileDeviceStatusChanged`; nếu bị thu hồi hoặc bị thiết bị mới thay thế thì chuyển ngay sang `"revoked"` → `/pairing`.

3. **Bảo vệ khu vực Cài đặt & Tinh gọn cấu hình**:
   - **Xóa hoàn toàn nút "Cài đặt"** khỏi menu công cộng của độc giả (`LiBotActionMenu` chỉ còn *Tìm sách* và *Tìm địa điểm*).
   - Lối vào Cài đặt cho kỹ thuật viên được ẩn bằng thao tác **nhấn giữ khuôn mặt robot trên màn hình chờ 3 giây** → nhập **mã PIN kỹ thuật** → mở `SettingsScreen` (chỉ còn: trạng thái ghép nối Robot, **1 ô `serverUrl` duy nhất** tự suy ra `/api`, `/robotHub`, `ws://<host>:8000/ws/voice`, và 4 ô thời gian chờ). Xóa bỏ `voiceKioskId`, `signalRUrl`, `voiceWsUrl` riêng lẻ.
   - Khi `"unpaired"` / `"revoked"`, màn hình `/pairing` hiện toàn màn hình với link nhỏ *"Cấu hình địa chỉ máy chủ"* ở góc dưới.

---

## 3. Lộ trình Triển khai (`P1 → P5`)

### Phase 1 (`P1`) — `Libbot_BE` + `docker/voice-agent`
- [x] Tạo entity `MobileDevice` + EF Core migration (`MOBILE_DEVICE`).
- [x] Cho phép `AuthRoles.Mobile` (có claim `robot_id`) gọi `GET /api/maps/{id}`, `POST/start/cancel/progress` trên `JobController` (validate chặt chỉ cho `SEARCH_AND_GUIDE_TO_BOOK` / `SEARCH_AND_GUIDE_TO_FACILITY` và đúng `robot_id`).
- [x] Viết `MobileController` (`GET/POST/DELETE` mobile-device/pairing, `/api/mobile/pair`, `/api/mobile/token`, `/api/mobile/context`, `/api/mobile/books`, `/api/mobile/facilities`).
- [x] Chuẩn hóa `LiBotVoiceTools.cs` (bỏ `IRobotRuntimeService` / `GuidanceRuntimeId`, nhận `robotId` động, `search_books` trả vị trí + `guidanceStatus`, `start_*_guidance` tạo Job chuẩn) và cập nhật `voice-agent` (`main.py`, `agent.py`, `protocol.py`).

### Phase 2 (`P2`) — `Libbot_FE` (Web Admin)
- [x] Trong `RobotDetailDrawer.tsx`, thêm thẻ **"Màn hình trên Robot"** (`RobotMobilePairingCard.tsx`) gọi `GET /api/robots/{robotId}/mobile-device` với 3 trạng thái dùng tiếng Việt tự nhiên (*Chưa kết nối* → *Tạo mã kết nối*, *Đang chờ kết nối 6 số + đếm ngược 5 phút*, *Đã kết nối* + *Cấp mã kết nối mới / Ngắt kết nối*).

### Phase 3 (`P3`) — `Libbot_Mobile` (Auth, API chuẩn & SignalR)
- [x] Thêm `mobileAuthService.ts` (`SecureStore` + `POST /api/mobile/pair` + `POST /api/mobile/token`), cập nhật `SettingsScreen.tsx` (nhập mã 6 số), gắn Bearer JWT vào `apiClient` & `accessTokenFactory` vào `signalRClient.ts`.
- [x] Tạo `mobileApi.ts` (`GET /api/mobile/context`, `/books`, `/facilities`), cập nhật `BookSearchScreen`, `BookDetailScreen`, `FacilitySearchScreen`, `FacilityDetailScreen` (highlight `Endpoint` trên map 2D).
- [x] Chuyển `GuidanceScreen`, `useGuidanceExecutionTracking`, `useRobotRuntimeTelemetry` sang `JobController` + thuần SignalR (`SubscribeRobot`, `SubscribeMap`), xóa polling `setInterval`.
- [x] Cập nhật `useVoiceAgentSession.ts` & `VoiceListeningModal.tsx` (gửi `robot_id` khi mở WS, hiển thị đủ tác giả + vị trí + `guidanceStatus` trên Card, xử lý `guidance_started` mới).

### Phase 4 (`P4`) — Refactor sạch thuật ngữ & Kiểm thử
- [x] Refactor `app/(kiosk)/` → `app/(mobile)/`, `useKioskStore` → `useMobileStore`, `kioskTimeoutConfig` → `mobileIdleConfig`, `features/catalog` → `features/books`, `GazeboMap2D` → `LibraryMap2D`.
- [x] Xóa toàn bộ code cũ không còn dùng và verify `npx tsc --noEmit` + `npx vitest run` (40/40 suites, 288/288 tests).

### Phase 5 (`P5`) — Hoàn thiện Pairing State Machine & Realtime Sync
- [ ] **BE**: Phát SignalR `MobileDeviceStatusChanged` trong `MobileController.Pair` và `RevokeMobileDevices` (và deploy VM).
- [ ] **FE**: `RobotMobilePairingCard.tsx` lắng nghe `MobileDeviceStatusChanged` qua SignalR để tự chuyển từ màn hình đếm ngược sang *"Đã kết nối"* ngay lập tức.
- [ ] **Mobile**: Thêm `pairingStatus` state machine (`checking` | `unpaired` | `revoked` | `paired`) trong `useMobileStore`, màn hình `PairingGate` (`/pairing`) ở `app/index.tsx`, tự chuyển về `/pairing` khi `401` hoặc nhận SignalR thu hồi.
