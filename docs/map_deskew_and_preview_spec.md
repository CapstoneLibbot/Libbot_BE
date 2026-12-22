# Đặc tả Kỹ thuật: Tự động Xoay thẳng (`Auto-Deskew`), Cắt gọn & Làm đẹp Bản đồ SLAM (`MAP`)

> [!NOTE]
> Tài liệu mô tả phương án chuẩn hóa xử lý bản đồ SLAM thực tế khi Robot upload lên Backend (`MapFileStorage.cs`), giúp bản đồ hiển thị **thẳng vuông góc, gọn viền, sạch nhiễu** trên FE mà vẫn **đồng bộ tuyệt đối 100% tọa độ với ROS2 Nav2 / AMCL**.

---

## 1. Bối cảnh & Nguyên nhân

- Khi quét SLAM thực tế bằng LiDAR (`slam_toolbox`), **hướng mũi robot tại thời điểm bắt đầu quét** được chọn làm trục `+X` (`0°`). Nếu robot xuất phát đặt lệch góc so với tường phòng (vd `35°–40°`), toàn bộ bản đồ `.pgm` sẽ bị xoay chéo, xuất hiện bậc thang răng cưa trên tường và dư 4 góc màu xám (`unknown = 205`) rất lớn.
- Phía FE ([OperationsMapCanvas.tsx](file:///Users/mac/Projects/captones/Libbot_FE/src/features/operations/components/OperationsMapCanvas.tsx#L100-L106)) quy đổi tọa độ theo công thức `origin_yaw = 0`:
  - `world_x = origin_x + px * resolution`
  - `world_y = origin_y + (height - py) * resolution`

**Nguyên tắc giải pháp:**
- Xoay thẳng và cắt gọn **chính file `map.pgm` + cập nhật lại `map.yaml`** (`origin_x`, `origin_y`, giữ `origin_yaw = 0.0`) **một lần duy nhất** tại thời điểm Robot upload bản đồ (`DRAFT → READY`), trước khi Admin đặt `Endpoint`, `Zone`, `ShelfAnchor` hay chạy `Job`.
- Nhờ vậy, **Nav2/AMCL** và **FE Canvas** dùng chung một hệ tọa độ thẳng chuẩn, không cần thêm ma trận xoay ngược ở FE.

---

## 2. Luồng xử lý trong `MapFileStorage.cs` (Lúc `POST /api/robots/{id}/maps/{mapId}/upload`)

### Bước 1: Parse dữ liệu đầu vào
- Đọc `width`, `height`, mảng pixel (`byte[]`) từ `map.pgm` (`P5` / `P2`).
- Đọc `resolution`, `origin_x`, `origin_y`, `origin_yaw` từ `map.yaml`.

### Bước 2: Phát hiện góc nghiêng chủ đạo của tường (`Auto-Deskew`)
- Trích xuất tập pixel tường (`pixel <= 60`, tức `occupied`).
- Tính hướng góc cục bộ (Sobel / gradient hoặc Hough / histogram góc đoạn thẳng tường lân cận) và gộp theo chu kỳ `90°` (`angle mod 90° ∈ (-45°, +45°]`).
- Chọn góc `Δθ` có trọng số lớn nhất:
  - Nếu số pixel tường quá ít hoặc độ chụm thấp → đặt `Δθ = 0°` (giữ nguyên, không xoay bừa).
  - Nếu `|Δθ| < 0.8°` → coi như đã thẳng, bỏ qua bước xoay.

### Bước 3: Xoay `map.pgm` & Cắt gọn viền (`Crop`) + Cập nhật `map.yaml`
1. **Xoay ảnh `map.pgm` theo góc `Δθ`:**
   - Dùng **Nearest-Neighbor** (tuyệt đối không dùng Bilinear cho `.pgm` để giữ nguyên đúng 3 giá trị chuẩn ROS: `0` = Occupied, `205` = Unknown, `254` = Free).
   - Các pixel mới lộ ra ở góc điền mặc định `205` (`Unknown`).
2. **Crop gọn viền `Unknown` thừa:**
   - Tìm bounding box `[minX..maxX, minY..maxY]` bao trọn tất cả pixel `Free` (`>= 230`) và `Occupied` (`<= 60`), nới thêm lề `padding = 10 px` mỗi cạnh (nằm trong biên ảnh).
   - Cắt ảnh `.pgm` theo bounding box mới → thu được `newWidth`, `newHeight`.
3. **Tính lại `origin_x`, `origin_y` mới trong `map.yaml` (giữ `origin_yaw = 0.0`):**
   - Với góc xoay ảnh quanh tâm ảnh cũ `(cx, cy)` và offset crop `(minX, minY)`:
     - Cập nhật tọa độ world tương ứng của góc dưới-trái `(0, newHeight)` ảnh mới để đảm bảo `world_x = newOriginX + px * resolution` và `world_y = newOriginY + (newHeight - py) * resolution` khớp với lưới pixel mới.
   - Ghi đè `map.pgm` và `map.yaml` đã chuẩn hóa lên disk BE, tính `checksum_sha256` dựa trên **2 file sau khi chuẩn hóa** để Robot tải về bản chuẩn này khi `activate_map`.

### Bước 4: Render `preview.png` sạch đẹp cho UI (Không làm biến đổi `map.pgm`)
Từ `map.pgm` đã xoay thẳng & crop:
1. **Khử nhiễu điểm đơn lẻ (Despeckle — chỉ áp dụng lên `preview.png`):**
   - Pixel `Occupied` (`<= 60`) nếu có ít hơn 2 pixel `Occupied` lân cận trong vùng `3×3` → tô thành `Free` trên `preview.png` (loại bỏ chấm lốm đốm do chân bàn/ghế nhỏ mà vẫn giữ nguyên `map.pgm` cho Nav2 tránh vật cản).
2. **Đổi sang bảng màu RGBA hiện đại:**
   - `Unknown` (`~205`): **Trong suốt** (`rgba(0, 0, 0, 0)`) hoặc `#F1F5F9` hòa vào nền UI.
   - `Free` (`>= 230`): `#FFFFFF` (trắng sạch).
   - `Occupied` (`<= 60`): `#0F172A` / `#1E293B` (xanh than đậm, dịu mắt hơn `#000000`).
3. **Làm mượt trên FE:** Bật `ctx.imageSmoothingEnabled = true` (hoặc upscale `preview.png` `2x` ở BE) khi vẽ ảnh nền bản đồ.

---

## 3. Mở rộng tùy chọn cho Admin: Tinh chỉnh góc thủ công trước khi gắn điểm

Trong trường hợp phòng có nhiều tường chéo/vách kính khiến `Auto-Deskew` chọn lệch `90°` hoặc lệch nhẹ vài độ:
- Thêm endpoint BE (Admin): `POST /api/maps/{id}/rotate` với `{ "angleDeg": 90 }` (hoặc `-90`, `180`, góc tinh chỉnh).
- **Điều kiện an toàn bắt buộc:** Chỉ cho phép gọi khi bản đồ đang ở `READY` và **chưa có** `Endpoint`, `Zone`, `ShelfAnchor` nào (tránh làm lệch tọa độ các điểm đã gắn).
- BE xoay lại `map.pgm` + cập nhật `map.yaml` + render lại `preview.png` + cập nhật `width`, `height`, `origin_x`, `origin_y`, `checksum_sha256`.

---

## 4. Lưu ý An toàn & Bảo toàn Độ chính xác cho Nav2 / AMCL

> [!IMPORTANT]
> Việc làm đẹp bản đồ theo đặc tả này **không làm ảnh hưởng tới khả năng định vị và di chuyển của Robot**, miễn tuân thủ 4 nguyên tắc sau:

1. **AMCL bất biến theo góc xoay toàn cục:** AMCL chỉ so khớp tia LiDAR với hình học tương đối của các bức tường trong `map.pgm`. Khi `map.pgm` và `origin_x`, `origin_y` trong `map.yaml` được cập nhật đồng bộ trước lúc `activate_map`, Robot vẫn định vị và điều hướng chính xác 100%.
2. **Tách biệt tuyệt đối `map.pgm` (Nav2) và `preview.png` (UI):**
   - `map.pgm` chỉ xoay bằng **Nearest-Neighbor** (không làm mờ/chống răng cưa, không lọc bỏ vật cản nhỏ, giữ nguyên `resolution` và đúng 3 giá trị ROS `0 / 205 / 254`).
   - Các bước **khử nhiễu 1px (despeckle), đổi bảng màu RGBA, làm mượt/upscale** chỉ áp dụng lên **`preview.png`** để hiển thị Web.
3. **Chỉ xoay trước khi có dữ liệu gắn điểm:** Tuyệt đối **không** xoay/crop lại một bản đồ đã có `Endpoint`, `Zone`, `ShelfAnchor` hoặc `Job`.
4. **Tính `checksum_sha256` sau khi chuẩn hóa:** Hash phải được tính trên `map.pgm` và `map.yaml` **sau** khi đã xoay thẳng & crop, để Robot tải đúng bản đã chuẩn hóa về chạy.

---

## 5. Tiêu chí nghiệm thu
1. Bản đồ phòng thật sau khi bấm **Lưu** trên `CreateMap` tự động nằm thẳng ngang/dọc, cắt gọn viền xám thừa, không còn chấm nhiễu lốm đốm trên UI.
2. Khi `activate_map`, Robot tải `map.pgm` + `map.yaml` đã xoay thẳng về chạy Nav2/AMCL bình thường, đặt `InitialPose` và điều hướng tới `Endpoint` khớp chính xác vị trí trên UI.
