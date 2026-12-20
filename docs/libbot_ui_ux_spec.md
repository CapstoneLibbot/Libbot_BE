# LiBot: Đặc tả User Flow & UI/UX Chuẩn Sản phẩm

> **Mục tiêu tài liệu:** Làm chuẩn mực thiết kế giao diện (FE) và trải nghiệm người dùng cho hệ thống điều phối đội xe robot thư viện **LiBot**, đảm bảo giao diện tự nhiên, trực quan như một sản phẩm thương mại hoàn chỉnh — loại bỏ hoàn toàn cảm giác "tool kỹ thuật / AI tự sinh" (lộ tên file, tên bảng DB, thuật ngữ ROS, nhồi nhét nút bấm).

---

## 1. Các Nguyên tắc Thiết kế đã chốt (Design Principles)

1. **100% Tiếng Việt tự nhiên trên toàn bộ UI:**
   - Tuyệt đối **không** hiển thị tên file (`device.json`), tên bảng/cột DB (`SHELF_ANCHOR`, `desired_active_map_id`, `REGISTERED`), tên giao thức (`MQTT`, `SignalR`, `WebRTC WHEP`), hay thuật ngữ ROS (`initialpose`, `OccupancyGrid`, `UNLOCALIZED`, `Nav2`) lên nút bấm, tiêu đề, badge hay thông báo lỗi cho người dùng.
2. **Hiển thị đầy đủ 2 nhóm chức năng (Demo/Đồ án):**
   - Trong giai đoạn hiện tại, tài khoản đăng nhập nhìn thấy cả nhóm **Vận hành** và **Thiết lập hệ thống** trên thanh điều hướng (Sidebar), phân tách rõ ràng thành 2 cụm để không lẫn lộn luồng dùng hàng ngày với luồng cấu hình.
3. **Không gian làm việc lấy Bản đồ làm trung tâm (Map-First):**
   - Ở các màn hình không gian (Vận hành, Chỉnh sửa bản đồ, Quét bản đồ), **70–80% diện tích** là Bản đồ tương tác; **20–30% diện tích** là bảng điều khiển ngữ cảnh (chỉ hiện đúng những gì liên quan tới đối tượng đang chọn).
4. **Ẩn chi tiết kỹ thuật & thao tác nguy hiểm (Progressive Disclosure):**
   - Các nút hiếm dùng hoặc có rủi ro cao (*Tạo lại khóa kết nối*, *Đặt lại thiết bị gốc*, *Ngừng sử dụng*, *Xóa bản đồ*) đặt trong menu **`•••`** hoặc khu vực **Cài đặt nâng cao** kèm hộp thoại xác nhận.
   - Các thông số phục vụ lập trình viên kiểm thử (`robot_id`, `map_id`, `job_id`, telemetry thô, payload từng bước) được gom vào mục đóng/mở **"Thông số kỹ thuật"** (mặc định **thu gọn**) trong Pop-up Tiến độ Nhiệm vụ và Chi tiết Robot.
5. **Dẫn dắt hành động & Ngăn lỗi từ trước (Guided Flow & Pre-flight Checks):**
   - Không để người dùng bấm nút rồi mới nhận lỗi từ server. Nút nào chưa đủ điều kiện sẽ bị vô hiệu hóa kèm **giải thích ngắn bằng tiếng Việt** và **nút dẫn tới bước xử lý ngay tại chỗ**.

---

## 2. Từ điển Chuẩn hóa Thuật ngữ UI (100% Tiếng Việt)

Mọi màn hình, badge trạng thái, nút bấm và thông báo phải dùng thống nhất bảng quy đổi dưới đây:

### 2.1 Trạng thái & Vòng đời Robot
| Giá trị hệ thống (BE/DB) | Hiển thị trên UI | Màu sắc gợi ý |
|---|---|---|
| `provisioning_state = REGISTERED` | **Chờ kết nối lần đầu** | Vàng nhạt / Amber |
| `provisioning_state = ACTIVE` | **Đã kích hoạt** | Xanh lá nhạt / Emerald |
| `provisioning_state = DECOMMISSIONED` | **Ngừng sử dụng** | Xám / Neutral |
| `connection_state = ONLINE` | **Trực tuyến** | Chấm xanh lá |
| `connection_state = OFFLINE` | **Ngoại tuyến** | Chấm xám |
| `localization_state = LOCALIZED` | **Đã xác định vị trí** | Xanh lá |
| `localization_state = UNLOCALIZED` | **Chưa xác định vị trí** | Cam / Cảnh báo |

### 2.2 Hành động & Thành phần Hệ thống
| Thuật ngữ kỹ thuật cũ (Cấm hiện lên UI chính) | Nhãn / Nút bấm chuẩn trên UI |
|---|---|
| `Tải device.json` | **Tải tệp cấu hình kết nối** |
| `Cấp lại device.json` | **Tạo lại khóa kết nối** *(trong menu `•••`)* |
| `Factory Reset` | **Đặt lại thiết bị gốc** *(trong menu `•••` / Cài đặt nâng cao)* |
| `Decommission` | **Ngừng sử dụng robot** |
| `Chấm initialpose` | **Chỉ định vị trí trên bản đồ** / **Định vị lại** |
| `MAP: DRAFT / READY / ARCHIVED` | **Bản nháp (Chưa quét)** / **Sẵn sàng** / **Đã lưu trữ** |
| `CHARGER` / `PARK` / `WAYPOINT` | **Trạm sạc** / **Điểm đỗ (Chờ)** / **Điểm dừng** |
| `ZONE: KEEPOUT / SPEED_LIMIT` | **Vùng cấm vào** / **Vùng giới hạn tốc độ** |
| `SHELF_ANCHOR` | **Vị trí kệ trên bản đồ** |
| `E-Stop` | **Dừng khẩn cấp** |

---

## 3. Kiến trúc Điều hướng (Sidebar Navigation)

```text
┌───────────────────────────┐
│  LIBBOT                   │
├───────────────────────────┤
│  VẬN HÀNH                 │
│   • Trung tâm vận hành    │  (/operations — Màn hình mặc định)
│   • Nhiệm vụ & Báo cáo    │  (/reports — Kiểm kê, Tuần tra, Lịch sử)
├───────────────────────────┤
│  THIẾT LẬP HỆ THỐNG       │
│   • Đội xe Robot          │  (/robots — Hồ sơ, Kết nối, Gán bản đồ, Dòng xe)
│   • Bản đồ & Không gian   │  (/maps — Tầng, Quét bản đồ, Điểm & Vùng)
│   • Kệ & Đầu sách         │  (/library — Nghiệp vụ thư viện)
└───────────────────────────┘
```

---

## 4. Đặc tả Chi tiết Từng Màn hình & User Flow

### 4.1 Màn hình 1: Đội xe Robot (`/robots`) — Tạo, Kết nối & Gán Bản đồ

#### A. Danh sách Robot
- Hiển thị dạng bảng hoặc lưới thẻ gọn gàng: **Tên robot** (kèm số sê-ri nhỏ bên dưới), **Dòng xe**, **Trạng thái** (gộp thông minh: ví dụ `Chờ kết nối lần đầu`, `Trực tuyến • Đã xác định vị trí`, `Ngoại tuyến`), **Pin (%)**, **Bản đồ đang áp dụng**, và nút menu **`•••`**.
- Thanh trên có tab phụ chuyển sang **Quản lý dòng xe** (thay vì tách thành một trang rời gây loãng sidebar).

#### B. Luồng Thêm Robot & Hướng dẫn Kết nối (3 Bước)
1. Bấm **+ Thêm robot** → Mở hộp thoại nhập: **Tên hiển thị**, **Số sê-ri trên thân xe**, **Dòng xe**.
2. Bấm **Tạo hồ sơ** → Hệ thống chuyển thẳng sang **Cửa sổ Hướng dẫn Kết nối (3 bước)**:
   - **Bước 1 — Tải tệp cấu hình kết nối:** Nút chính **"Tải tệp cấu hình kết nối"** (trình duyệt tải về tệp `.json`), kèm dòng lưu ý ngắn: *"Tệp chứa khóa bảo mật riêng của robot và chỉ hiển thị 1 lần."*
   - **Bước 2 — Đưa cấu hình lên robot:** Có 2 tab hướng dẫn ngắn gọn:
     - *Tab 1: Qua Wi-Fi của robot (Khuyên dùng):* Kết nối Wi-Fi `LIBBOT-SETUP` → mở `192.168.4.1` → nhập mã PIN & tải tệp vừa tải lên → chọn Wi-Fi thư viện.
     - *Tab 2: Qua cáp / SSH (Kỹ thuật):* Hiển thị đoạn lệnh cài đặt kèm nút **Sao chép**.
   - **Bước 3 — Chờ robot kết nối:** Hiển thị trạng thái động *"Đang chờ tín hiệu từ robot..."*. Ngay khi robot kết nối thành công lần đầu (nhận qua SignalR), cửa sổ tự chuyển xanh: **"Kết nối thành công! Robot đã sẵn sàng hoạt động"** + nút **"Gán bản đồ ngay"**.

#### C. Xử lý khi làm mất tệp cấu hình (chỉ ở trạng thái *Chờ kết nối lần đầu*)
- Trong trang **Chi tiết Robot**, nếu robot vẫn ở trạng thái *Chờ kết nối lần đầu*, hiển thị một dải thông báo (Banner) màu vàng:
  - *"Robot này chưa hoàn tất kết nối lần đầu."* + nút **"Xem hướng dẫn kết nối"**.
- Trong menu **`•••`** ở góc phải thẻ/chi tiết robot có mục **"Tạo lại khóa kết nối"**:
  - Khi bấm, hiện hộp thoại xác nhận: *"Khóa kết nối cũ (nếu có) sẽ bị vô hiệu hóa ngay lập tức. Bạn có chắc muốn tạo khóa mới?"*
  - Xác nhận xong → mở lại **Cửa sổ Hướng dẫn Kết nối (3 bước)** ở trên để tải tệp mới.

#### D. Trang Chi tiết Robot (3 Tab + Accordion Kỹ thuật)
1. **Tab Tổng quan & Bản đồ:**
   - Chọn **Tầng** → chọn **Bản đồ (Sẵn sàng)** để gán cho robot (`PUT /api/robots/{id}/active-map`).
   - Hệ thống kiểm tra trước: nếu bản đồ thiếu *Trạm sạc* hoặc *Điểm đỗ*, khóa nút **Áp dụng bản đồ** và báo rõ: *"Bản đồ này cần có ít nhất 1 Trạm sạc và 1 Điểm đỗ trước khi gán."* Nếu số robot dùng chung bản đồ nhiều hơn số *Điểm đỗ*, hiện **cảnh báo vàng** (không chặn) kèm nút mở nhanh sang `/maps` để bổ sung Điểm đỗ.
   - Sau khi bấm **Áp dụng bản đồ**, hiển thị tiến trình đồng bộ: *Đang gửi bản đồ xuống robot → Robot đang tự định vị → Sẵn sàng*. Nếu tự định vị thất bại, hiện nút **"Chỉ định vị trí thủ công"** dẫn sang màn hình chấm vị trí.
2. **Tab Thông số vận hành (Ghi đè cấu hình):** Cho phép chỉnh tốc độ tối đa, ngưỡng pin yếu, thời gian tự về điểm đỗ khi rảnh (mặc định kế thừa từ Dòng xe).
3. **Tab Cài đặt nâng cao (Vùng nguy hiểm):**
   - **Đặt lại thiết bị gốc** (xác nhận 2 bước: gửi lệnh xóa cấu hình về trạng thái xuất xưởng, đưa robot về *Chờ kết nối lần đầu* và mở khóa tạo kết nối mới).
   - **Ngừng sử dụng robot** (chuyển sang *Ngừng sử dụng*, giữ nguyên lịch sử nhiệm vụ).
4. **Mục đóng/mở "Thông số kỹ thuật" (Mặc định thu gọn ở cuối trang):**
   - Khi mở ra mới hiển thị: `robot_id`, `serial_number`, `desired_active_map_id`, `reported_active_map_id`, `last_seen_at`, gói telemetry thô gần nhất.

---

### 4.2 Màn hình 2: Bản đồ & Không gian (`/maps`) — Quét & Thiết lập

#### A. Danh sách Tầng & Bản đồ
- Bên trái chọn **Tầng** (hoặc **+ Thêm tầng**).
- Bên phải là danh sách các bản đồ thuộc tầng đó, gắn nhãn rõ ràng: **Bản nháp (Chưa quét)**, **Sẵn sàng**, **Đã lưu trữ** + số điểm đã gắn (*1 Trạm sạc • 2 Điểm đỗ • 4/5 Kệ*). Nếu bấm *Lưu trữ* hoặc *Xóa* bản đồ đang có robot sử dụng, hệ thống chặn lại và hiển thị **danh sách các robot đang gắn bản đồ đó** kèm liên kết chuyển sang đổi bản đồ trước.

#### B. Luồng Quét Bản đồ (Khi tạo mới hoặc mở *Bản nháp*)
1. Bấm **+ Tạo bản đồ mới** → nhập tên (vd: *Tầng 1 - Khu đọc chính*) → chọn 1 robot đang **Trực tuyến & Rảnh** → bấm **Bắt đầu quét**.
2. Giao diện **Trình quét bản đồ (Full Workspace)**:
   - **80% Canvas trực tiếp:** Vẽ bản đồ quét mở rộng theo thời gian thực (trắng: vùng đi được, đen: tường/kệ, xám: vùng chưa quét) + vị trí robot đang di chuyển.
   - **Góc dưới bên phải (nổi):** Bảng điều khiển **Lái thủ công** (Joystick / phím mũi tên) + khung **Camera trực tiếp** thu nhỏ để người vận hành nhìn thực tế tránh va chạm.
   - Thanh trên: Nút **Hoàn tất & Lưu bản đồ** (chuyển sang *Sẵn sàng*) hoặc **Hủy quét** (giữ *Bản nháp* hoặc xóa).

#### C. Luồng Thiết lập Dữ liệu trên Bản đồ (*Sẵn sàng*)
```text
┌────────────────────────────────────────────────────┬─────────────────────────┐
│ [← Quay lại]  Tầng 1 - Khu đọc chính  [Sẵn sàng]    │ KIỂM TRA SẴN SÀNG (3/4) │
│                                                    │ [✓] Trạm sạc (1)        │
│   ┌────────────────────────────────────────────┐   │ [✓] Điểm đỗ (2)         │
│   │                                            │   │ [!] Kệ sách (3/5 kệ)    │
│   │         BẢN ĐỒ TƯƠNG TÁC 2D (75%)          │   │ [ ] Vùng cấm / Tốc độ   │
│   │    (Zoom, Pan, Kéo thả điểm, Vẽ vùng)      │   ├─────────────────────────┤
│   │                                            │   │ THÊM MỚI / CHỈNH SỬA    │
│   │     (Hiện vòng tròn thân xe 0.3m           │   │ • Đặt Trạm sạc          │
│   │      + cảnh báo đỏ nếu chạm tường)         │   │ • Đặt Điểm đỗ           │
│   │                                            │   │ • Đặt Điểm dừng         │
│   └────────────────────────────────────────────┘   │ • Gắn vị trí Kệ sách    │
│                                                    │ • Vẽ Vùng cấm / Tốc độ  │
│  Công cụ nhanh: [Lấy vị trí robot] [Chạy thử]      │                         │
└────────────────────────────────────────────────────┴─────────────────────────┘
```
- **UX đặt điểm chuẩn xác ngoài đời thực:**
  - Khi thêm/sửa điểm (*Trạm sạc*, *Điểm đỗ*, *Điểm dừng*, *Đầu/Cuối kệ*), người dùng có **2 cách**:
    1. **Chấm trên bản đồ:** Hiển thị **vòng tròn kích thước thật của robot (`0.3m`) + mũi tên hướng**. Nếu vòng tròn chạm tường đen, viền chuyển đỏ cảnh báo *"Vị trí quá sát tường, robot có thể bị kẹt"*.
    2. **Lấy tọa độ robot đang đứng:** Bật cửa sổ nổi **Lái thủ công + Camera**, lái robot ngoài đời vào đúng vị trí trước kệ/trạm sạc rồi bấm **"Lấy vị trí robot hiện tại"** → hệ thống điền chính xác tọa độ & góc quay.
  - Sau khi đặt, có nút **"Chạy thử tới điểm này"** (khi robot đang *Trực tuyến & Đã xác định vị trí*) để kiểm chứng ngoài thực tế trước khi lưu.

---

### 4.3 Màn hình 3: Trung tâm Vận hành (`/operations`) — Map-First

```text
┌──────────────────────────────────────────────────────────────────────────────┐
│ Tầng: [ Tầng 1 ▾ ]   Bản đồ: [ Khu đọc chính (Sẵn sàng) ▾ ]    2 Trực tuyến  │
├───────────────────────────────────────────────────────┬──────────────────────┤
│                                                       │ [Robot (2)] [Việc(1)]│
│                                                       ├──────────────────────┤
│              BẢN ĐỒ TRỰC TIẾP 2D (75%)                │ Robot đang chọn:     │
│                                                       │ ● Xe Tầng 1 - 01     │
│   • Hiện tất cả robot Trực tuyến trên bản đồ này      │   Pin 84% • Sẵn sàng   │
│   • Click chọn robot trên bản đồ ↔ đồng bộ danh sách  │                      │
│   • Vẽ đường đi dự kiến của robot đang chọn           │ [Xem Camera] [Lái]   │
│                                                       ├──────────────────────┤
│   ┌─────────────────────────┐                         │ GIAO NHIỆM VỤ        │
│   │ (Cửa sổ nổi khi bật)    │                         │ • Kiểm kê sách       │
│   │  Camera trực tiếp /     │                         │ • Tuần tra thư viện  │
│   │  Joystick + Dừng khẩn   │                         │ • Dẫn đến sách       │
│   └─────────────────────────┘                         │ • Dẫn đến khu vực    │
│                                                       │ • Về trạm sạc        │
│                                                       │ [ Bắt đầu nhiệm vụ ] │
└───────────────────────────────────────────────────────┴──────────────────────┘
```

1. **Bước 1 — Chọn Tầng & Bản đồ (`Sẵn sàng`):**
   - Tải nền bản đồ cùng *Trạm sạc*, *Điểm đỗ*, *Điểm dừng*, *Vị trí kệ*, *Vùng cấm/giới hạn tốc độ*.
   - Tự động hiển thị toàn bộ robot **Trực tuyến** đang áp dụng bản đồ này (lưu ý: việc gán bản đồ mới cho robot thực hiện ở trang *Đội xe Robot*, không nhồi vào đây).
2. **Bước 2 — Chọn Robot (Đồng bộ 2 chiều Bản đồ ↔ Danh sách):**
   - Click vào biểu tượng robot trên bản đồ hoặc chọn trong danh sách bên phải → cả 2 tự highlight đồng bộ, bản đồ vẽ thêm đường đi dự kiến của robot đó (nếu đang chạy).
3. **Bước 3 — Công cụ trực tiếp (Dạng cửa sổ nổi, chỉ mở khi bấm):**
   - **Xem Camera:** Mở khung Video nhỏ nổi (PiP) xem luồng trực tiếp, có thể phóng to hoặc đóng gọn.
   - **Lái thủ công:** Mở bảng Joystick/WASD + nút **Dừng khẩn cấp** nổi bật màu đỏ.
   - **Badge trạng thái vận hành thực tế:** Thẻ robot hiển thị rõ các trạng thái tự động của hệ thống nếu có: **Đang tự về điểm đỗ** (khi hết thời gian chờ rảnh), **Đang chờ trạm sạc (tại Điểm đỗ)**, **Đang sạc**, hoặc **Pin yếu (< 20%)**.
   - Nếu robot mới bật hoặc vừa chuyển bản đồ, hiển thị trạng thái trung gian **"Đang tự động định vị..."**; chỉ hiện hộp cảnh báo cam + nút **"Chỉ định vị trí trên bản đồ"** nếu vẫn **Chưa xác định vị trí** sau thời gian chờ (bấm rồi click lên bản đồ + kéo hướng là xong).
4. **Bước 4 — Giao nhiệm vụ bằng ngôn ngữ tự nhiên:**
   - Chọn 1 trong 5 loại nhiệm vụ (*Kiểm kê sách*, *Tuần tra thư viện*, *Dẫn đến sách*, *Dẫn đến khu vực*, *Về trạm sạc*) hoặc *Quy trình tùy chỉnh*.
   - Điền tham số đơn giản (chọn Kệ / Điểm đến). Nếu kệ chưa được gắn lên bản đồ này, hoặc robot thiếu phần cứng tương ứng (ví dụ thiếu loa/camera), hoặc đang *Chưa xác định vị trí*, khóa nút **Bắt đầu** kèm dòng giải thích cụ thể.
5. **Bước 5 — Theo dõi Nhiệm vụ đang chạy (Tab *Việc* → Pop-up Tiến độ):**
   - Danh sách hiển thị gọn: Tên nhiệm vụ, Robot thực hiện, Trạng thái (*Đang thực hiện bước 2/5*).
   - Click vào 1 nhiệm vụ → mở **Pop-up / Drawer Tiến độ**:
     - **Timeline từng bước bằng tiếng Việt:** (ví dụ: *1. Di chuyển tới Kệ A ✓ → 2. Quét hình ảnh kệ sách (Đang chạy) → 3. Đối chiếu dữ liệu sách*).
     - Nút **Hủy nhiệm vụ** và nút **Xem báo cáo** (khi hoàn thành).
     - **Mục đóng/mở "Thông số kỹ thuật" (mặc định thu gọn):** chứa `job_id`, `map_id`, `robot_id`, tên step nội bộ và dữ liệu JSON trả về của từng bước để dev debug khi cần.

---

### 4.4 Màn hình 4: Nhiệm vụ & Báo cáo (`/reports`)

1. **Báo cáo Kiểm kê sách:**
   - Hiển thị phân cấp **Kệ → Tầng kệ** (bỏ các thông số góc nghiêng kỹ thuật thừa), gom nhóm rõ ràng bằng badge màu:
     - **Đủ sách (`X/Y`)** • **Thiếu sách** • **Đặt sai vị trí** • **Có sách bị nghiêng**.
2. **Báo cáo Tuần tra:**
   - Hiển thị dòng thời gian theo từng **Điểm dừng**, kèm ảnh chụp thực tế tại điểm đó và mốc thời gian ghi nhận.
3. **Lịch sử nhiệm vụ:**
   - Lọc theo ngày, robot, tầng, trạng thái (*Hoàn thành*, *Đã hủy*, *Lỗi*); click vào từng dòng mở lại Pop-up Tiến độ tương tự ở màn hình Vận hành.

---

## 5. Hợp đồng Tích hợp API, SignalR & WebRTC chuẩn (Tuyệt đối không dùng API cũ)

> **Quy tắc cho Agent/Dev khi triển khai FE:**
> - Chỉ tích hợp đúng các đầu API mới theo `robot_id` / `map_id` / `floor_id` dưới đây. **Nghiêm cấm** gọi lại nhóm API legacy `/api/robot-runtimes/{execution_mode}/...` (`arm`, `disarm`, `leaseId`, `occupancyGrid`, `camera/stream` MJPEG) hay `/api/robot-runtimes/real/maps`.
> - **Chuẩn Envelope đồng nhất:** Toàn bộ API JSON phục vụ FE đều trả về định dạng chuẩn `BaseResponse<T>`:
>   ```json
>   { "success": true, "message": null, "data": { ... } }
>   ```
>   Khi lỗi (`4xx`), hệ thống trả `{ "success": false, "message": "Lý do...", "data": null }` *(ngoại trừ API tải ảnh nhị phân `GET /api/maps/{id}/preview`)*.

### 5.1 Nhóm Đội xe Robot & Dòng xe (`/robots`)
- **Dòng xe (`ROBOT_MODEL`):**
  - `GET /api/robot-models?includeInactive=false` | `GET /api/robot-models/{id}` | `POST /api/robot-models` | `PUT /api/robot-models/{id}`
- **Quản lý Robot & Onboarding:**
  - `GET /api/robots` *(hỗ trợ query: `provisioningState`, `connectionState`, `localizationState`, `floorId`, `activeMapId`, `search`)* | `GET /api/robots/{id}`
  - `POST /api/robots` → Tạo hồ sơ (`REGISTERED`), trả về payload tệp cấu hình kết nối (chỉ 1 lần).
  - `PUT /api/robots/{id}` → Cập nhật tên / thông số ghi đè (`param_overrides`).
  - `POST /api/robots/{id}/reissue-credentials` → **Tạo lại khóa kết nối** (chỉ khi `REGISTERED`).
  - `POST /api/robots/{id}/factory-reset` → **Đặt lại thiết bị gốc** (thu hồi khóa cũ, đưa về `REGISTERED`, cấp khóa mới).
  - `POST /api/robots/{id}/decommission` → **Ngừng sử dụng robot**.
- **Gán Bản đồ cho Robot:**
  - `PUT /api/robots/{id}/active-map` → Kiểm tra đủ Trạm sạc / Điểm đỗ & gửi `activate_map` xuống robot.

### 5.2 Nhóm Bản đồ & Không gian (`/maps`)
- **Tầng (`FLOOR`) & Danh sách Bản đồ:**
  - `GET /api/floors` | `POST /api/floors` | `PUT /api/floors/{id}` | `DELETE /api/floors/{id}`
  - `GET /api/floors/{floorId}/maps` *(lọc `status=READY` khi chọn vận hành hoặc gán map)*
  - `POST /api/floors/{floorId}/maps` → Tạo bản đồ **Bản nháp (`DRAFT`)**.
- **Quét Bản đồ (SLAM):**
  - `POST /api/robots/{id}/mapping/start` → Bắt đầu quét.
  - `POST /api/robots/{id}/mapping/finish` → Kết thúc quét, robot upload `.pgm`/`.yaml` lên BE để chuyển **`READY`**.
- **Thiết lập dữ liệu trên Bản đồ `READY`:**
  - `GET /api/maps/{id}` | `GET /api/maps/{id}/preview` *(ảnh nền PNG sắc nét)*
  - `GET /api/maps/{id}/readiness` → **Checklist mức độ sẵn sàng** (Trạm sạc, Điểm đỗ, Kệ sách).
  - `GET /api/maps/{id}/endpoints` + CRUD `/api/endpoints` (`CHARGER`, `PARK`, `WAYPOINT`).
  - `GET /api/maps/{id}/zones` + CRUD `/api/zones` (`KEEPOUT`, `SPEED_LIMIT`).
  - `GET /api/maps/{id}/shelf-anchors` | `PUT /api/maps/{id}/shelf-anchors/{shelfId}` | `DELETE /api/maps/{id}/shelf-anchors/{shelfId}`.
  - `POST /api/maps/{id}/archive` | `POST /api/maps/{id}/restore` | `DELETE /api/maps/{id}`.

### 5.3 Nhóm Trung tâm Vận hành (`/operations`)
- **Khởi tạo không gian bản đồ:**
  - `GET /api/floors/{floorId}/maps` → chọn `selectedMapId` (`READY`).
  - `GET /api/maps/{id}/operations-snapshot` → Tải trọn gói metadata bản đồ, danh sách điểm, vùng, vị trí kệ, các robot đang dùng bản đồ và nhiệm vụ đang chạy.
- **Realtime qua SignalR (`/robotHub`):**
  - *Quản lý nhóm:* `SubscribeMap(mapId)` / `UnsubscribeMap(mapId)`, `SubscribeRobot(robotId)` / `UnsubscribeRobot(robotId)`, `SubscribeLibrarian()`.
  - *Lái thủ công liên tục (Dead-man switch):* `SendManualVelocity(robotId, linearX, linearY, angularZ)`.
- **Camera trực tiếp WebRTC (MediaMTX):**
  - `POST /api/robots/{id}/stream-token` → Lấy token + WHEP URL để phát video trực tiếp độ trễ thấp (không dùng MJPEG).
- **Điều phối Nhiệm vụ:**
  - `GET /api/workflows` *(hoặc `GET /api/workflows/dispatch` lấy các quy trình đang hoạt động)*
  - `GET /api/jobs` *(hỗ trợ query: `page`, `pageSize`, `status`, `robotId`, `mapId`, `search`, `fromUtc`, `toUtc`)* | `GET /api/jobs/{id}` | `GET /api/jobs/{id}/steps` | `GET /api/jobs/{id}/execution`
  - `POST /api/jobs` → Tạo & khởi chạy nhiệm vụ (`POST /api/jobs/{id}/start`).
  - `POST /api/jobs/{id}/cancel` → **Hủy nhiệm vụ**.

### 5.4 Nhóm Báo cáo (`/reports`)
- `GET /api/reports/inventory` *(hỗ trợ query: `page`, `pageSize`, `robotId`, `mapId`, `floorId`, `fromUtc`, `toUtc`)* | `GET /api/reports/inventory/{reportId}` → Báo cáo Kiểm kê (Kệ → Tầng).
- `GET /api/reports/patrol` *(hỗ trợ query: `page`, `pageSize`, `robotId`, `mapId`, `floorId`, `fromUtc`, `toUtc`)* | `GET /api/reports/patrol/{reportId}` → Báo cáo Tuần tra (ảnh theo điểm dừng).

---

## 6. Kết quả Đối soát Backend (`fix/robot`)

Qua rà soát trực tiếp các Controller hiện có trên nhánh `fix/robot` của `Libbot_BE`, **100% đầu API chuẩn mới ở Mục 5 đã sẵn sàng** (tuyệt đối không để FE gọi ngược về `/api/robot-runtimes/...`), bao gồm 3 endpoint điều khiển tức thời vừa bổ sung vào `RobotsController`:

1. `[x]` **`POST /api/robots/{id}/initial-pose`** — Phục vụ nút **"Chỉ định vị trí trên bản đồ"** (khi robot đang *Chưa xác định vị trí*).
2. `[x]` **`POST /api/robots/{id}/manual-stop`** — Phục vụ nút **"Dừng khẩn cấp"** (gửi lệnh `manual_stop` ngay lập tức qua MQTT xuống robot).
3. `[x]` **`POST /api/robots/{id}/navigation-goals`** *(kèm `DELETE /api/robots/{id}/navigation-goals/{commandId}`)* — Phục vụ nút **"Chạy thử tới điểm này"** khi đặt *Trạm sạc* / *Điểm đỗ* / *Vị trí kệ* trên Trình chỉnh sửa Bản đồ.

---

## 7. Kế hoạch Triển khai Frontend & Tiêu chí Đối soát từng bước (FE-1 → FE-5)

> **Nguyên tắc thực thi:** Làm cuốn chiếu từng bước, **đối soát đạt 100% tiêu chí của bước hiện tại** (`npm run build` + kiểm tra thực tế trên `http://localhost:5173` nối VM `103.72.96.219:5205`) rồi mới chuyển sang bước tiếp theo. Không giữ hoặc chắp vá qua API legacy `/api/robot-runtimes/*`.

| Bước | Phạm vi & Deliverables | Tiêu chí Đối soát (Done Gate) |
|---|---|---|
| **[x] Bước FE-1: Nền tảng API (`BaseResponse<T>`), Từ điển Tiếng Việt & Sidebar 2 nhóm** | - Chuẩn hóa HTTP client tự động unwrap `BaseResponse<T>` (`{ success, message, data }`) và đọc `message` thống nhất khi lỗi.<br/>- Tạo bộ hằng số ánh xạ nhãn & màu tiếng Việt 100% theo Mục 2.<br/>- Dựng Sidebar 2 nhóm (**Vận hành**: `/operations`, `/reports`; **Thiết lập hệ thống**: `/robots`, `/maps`, `/library`), đặt `/operations` làm trang mặc định. | `npm run build` pass; Sidebar hiển thị đúng 2 nhóm 100% tiếng Việt; các API gọi lên VM unwrap `BaseResponse<T>` không lỗi. |
| **[x] Bước FE-2: Trang Đội xe Robot (`/robots`) — Onboarding 3 bước, Menu `•••` & Gán Bản đồ** | - Danh sách robot + bộ lọc (`search`, `provisioningState`, `connectionState`, `localizationState`, `floorId`, `activeMapId`) + Tab phụ **Dòng xe**.<br/>- Luồng **+ Thêm robot** → Modal Hướng dẫn Kết nối 3 bước (*Tải tệp cấu hình kết nối* → *Hotspot / SSH* → *Chờ kết nối SignalR*).<br/>- Chi tiết Robot: Banner nhắc khi *Chờ kết nối lần đầu*, menu `•••` **"Tạo lại khóa kết nối"**, Tab *Tổng quan & Bản đồ* (check đủ điểm + cảnh báo vàng nếu thiếu *Điểm đỗ* cho nhiều xe), Tab *Thông số vận hành*, Tab *Cài đặt nâng cao* (*Đặt lại thiết bị gốc*, *Ngừng sử dụng*), Accordion **"Thông số kỹ thuật"** thu gọn. | Tạo robot mới → tải tệp cấu hình → thử *"Tạo lại khóa kết nối"* trong `•••` → gán bản đồ; không còn chữ `device.json` hay thuật ngữ kỹ thuật trên UI chính; `npm run build` pass. |
| **[x] Bước FE-3: Trang Bản đồ & Không gian (`/maps`) + Liên kết từ `/library`** | - Danh sách Tầng & Bản đồ (*Bản nháp*, *Sẵn sàng*, *Đã lưu trữ*); khi chặn *Lưu trữ/Xóa* do còn robot dùng thì hiện danh sách robot liên quan.<br/>- **Trình quét bản đồ** (Canvas 80% + cửa sổ nổi Lái tay & Camera PiP).<br/>- **Trình chỉnh sửa Bản đồ (`Sẵn sàng`)**: Thanh *Kiểm tra sẵn sàng* (`/readiness`), đặt Điểm/Vùng với vòng tròn `0.3m` + cảnh báo đè tường + *"Lấy vị trí robot hiện tại"* + *"Chạy thử tới điểm này"* (`POST /api/robots/{id}/navigation-goals`).<br/>- Tại `/library`: hiện trạng thái gắn bản đồ trên mỗi Kệ + link mở nhanh sang `/maps`. | Tạo bản đồ nháp → xem checklist sẵn sàng → đặt điểm/vùng & chạy thử dùng 100% API mới; `npm run build` pass. |
| **[x] Bước FE-4: Trung tâm Vận hành (`/operations`) — Map-First 75/25** | - Chọn **Tầng → Bản đồ `Sẵn sàng`** (`/operations-snapshot` + SignalR `SubscribeMap` / `SubscribeRobot`).<br/>- Canvas 75% hiện mọi robot *Trực tuyến* + đường đi dự kiến; Panel phải 25% đồng bộ chọn 2 chiều Bản đồ ↔ Danh sách.<br/>- Cửa sổ nổi **Xem Camera** (WebRTC `stream-token`) & **Lái thủ công** (`SendManualVelocity` + **Dừng khẩn cấp** `manual-stop`).<br/>- Badge *Đang tự về điểm đỗ* / *Đang chờ trạm sạc* / *Đang sạc* / *Pin yếu*; trạng thái *"Đang tự động định vị..."* & nút **"Chỉ định vị trí trên bản đồ"** (`initial-pose`).<br/>- Khối **Giao nhiệm vụ** (5 luồng chuẩn + Tùy chỉnh) & Tab **Việc** → **Pop-up Tiến độ** (Timeline tiếng Việt + Accordion **"Thông số kỹ thuật"** thu gọn). | Chọn Tầng → Map → Robot đồng bộ 2 chiều; mở Camera & Lái tay nổi; giao Job & xem Pop-up tiến độ realtime; `npm run build` pass. |
| **[x] Bước FE-5: Nhiệm vụ & Báo cáo (`/reports`) + Quét sạch code legacy** | - Báo cáo **Kiểm kê** (Kệ → Tầng: Đủ/Thiếu/Sai/Nghiêng), **Tuần tra** (ảnh theo điểm dừng), **Lịch sử nhiệm vụ** (`GET /api/jobs`) với đầy đủ bộ lọc (`robotId`, `mapId`, `floorId`, `status`, `search`, `fromUtc`, `toUtc`).<br/>- Quét sạch toàn bộ `Libbot_FE/src`: đảm bảo không còn lời gọi `/api/robot-runtimes/*`, không còn route/file legacy, không lọt thuật ngữ kỹ thuật ra UI chính. | Toàn bộ bộ lọc `/reports` hoạt động đúng với VM; `npm run build` 0 lỗi; chạy thông luồng E2E cùng robot giả lập trên Mac. |
