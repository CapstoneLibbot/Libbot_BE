# Tổng quan triển khai hệ thống LiBot (`LIBBOT`) trên VM

Tài liệu này mô tả kiến trúc triển khai thực tế của toàn bộ hệ thống **LiBot (`LIBBOT`)** trên VM (`103.72.96.219`, SSH port `24700`), đồng bộ theo [libbot_architecture_review.md](libbot_architecture_review.md) và `docker/docker-compose.yml`.

Xem thêm tài liệu liên quan:
- [libbot_architecture_review.md](libbot_architecture_review.md) — Single Source of Truth kiến trúc Production (`P1 → P5`).
- [DOCKER_DEPLOYMENT.md](DOCKER_DEPLOYMENT.md) — Quy trình build, biến môi trường và triển khai Docker.
- [MQTT.md](MQTT.md) — Hợp đồng topic MQTT `libot/v1/robots/{robot_id}/#` và command/telemetry.
- [architecture.md](architecture.md) — Kiến trúc Clean Architecture của `Libbot_BE`.

---

## 1. Sơ đồ kết nối tổng thể

```mermaid
flowchart LR
    FE["Web Admin (Libbot_FE)"] -->|HTTP / SignalR :5205| API
    FE -->|WebRTC WHEP :8889| MTX["libot-mediamtx (MediaMTX)"]
    Mobile["Mobile Kiosk (Libbot_Mobile)"] -->|HTTP / SignalR :5205| API
    Mobile -->|WebSocket :8000 /ws/voice| VA["libot-voice-agent (FastAPI :8000)"]

    VA -->|MCP HTTP /mcp/voice-tools| API["libbot-api (.NET 8 :5205 -> 8080)"]
    VA -->|HTTPS| DeepSeek["DeepSeek API"]

    API <-->|MQTT :1883/:8883| EMQX["libot-emqx (EMQX 5.8)"]
    EMQX -->|HTTP Auth/ACL /api/internal/mqtt/*| API
    MTX -->|HTTP Auth /api/internal/mediamtx/auth| API

    Robot["Libbot_Robot (robot_id)"] <-->|MQTT :1883/:8883| EMQX
    Robot -->|HTTP :5205 (device/config, maps, evidence)| API
    Robot -->|RTSP/H.264 :8554| MTX

    API -->|HTTP :8001 /inspect| IV["libot-inventory-vision (ONNX + QR)"]
    API -->|TCP :1433| SQL["libot-sqlserver (MSSQL 2025)"]
```

---

## 2. Các dịch vụ chạy trên VM (`103.72.96.219`)

Stack Docker tập trung đặt tại `/root/Libbot_BE/docker/docker-compose.yml` trên mạng Docker `libot-network`:

| Service | Container | Image | Cổng trên VM | Chức năng chính |
|---|---|---|---|---|
| **`libbot-api`** | `libbot-api` | `libbot-api:latest` | `5205` (`-> 8080`) | REST API (`.NET 8`), Swagger, SignalR (`/robotHub`), Internal Auth cho EMQX/MediaMTX, MCP Server (`/mcp/voice-tools`), lưu trữ file map `.pgm`/`.yaml`/`.png` tại volume `libbot_maps` (`/var/lib/libbot/maps`). |
| **`mqtt-broker`** | `libot-emqx` | `emqx/emqx:5.8` | `1883`, `8883`, `18083` | EMQX Open Source (`EMQX_NODE_NAME=emqx@emqx.local`). Xác thực động qua HTTP Auth/ACL (`POST /api/internal/mqtt/{auth,acl}`) đối chiếu `ROBOT_CREDENTIAL` và cô lập topic `libot/v1/robots/{robot_id}/#`. |
| **`mediamtx`** | `libot-mediamtx` | `bluenviron/mediamtx:latest` | `8554` (RTSP), `8889` (WHEP), `8189/udp` | MediaMTX WebRTC server tách luồng camera H.264 khỏi MQTT. Xác thực `publish` (Robot) & `read` (`stream_token` từ FE) qua `POST /api/internal/mediamtx/auth`. |
| **`inventory-vision`** | `libot-inventory-vision` | `libot-inventory-vision:latest` | `8001` | Sidecar AI kiểm kê local (`books_v1.onnx` + `qr_code_reader.py`), phân tầng kệ, phát hiện sách nghiêng (`is_tilted`) và đọc QR. |
| **`voice-agent`** | `libot-voice-agent` | `libot-voice-agent:latest` | `8000` | FastAPI WebSocket (`/ws/voice`) nhận STT từ Mobile Kiosk, gọi DeepSeek + MCP tools của `libbot-api`, trả TTS. |
| **`sqlserver`** | `libot-sqlserver` | `mcr.microsoft.com/mssql/server:2025-latest` | `1433` | SQL Server trong container (`sqlserver_data`), chứa `LiBotDb` (production stack) và `LiBotDb_Dev` (môi trường dev/refactor). |

---

## 3. Endpoints & Cấu hình kết nối

### Backend (`http://103.72.96.219:5205`)
- **Health check:** `GET http://103.72.96.219:5205/api/health`
- **Swagger UI:** `http://103.72.96.219:5205/swagger/index.html`
- **SignalR Hub:** `http://103.72.96.219:5205/robotHub`
- **Internal Auth APIs (nội bộ `libot-network`):**
  - `POST http://libbot-api:8080/api/internal/mqtt/auth` & `/acl`
  - `POST http://libbot-api:8080/api/internal/mediamtx/auth`

### EMQX & MediaMTX
- **EMQX Broker:** `103.72.96.219:1883` (MQTT) / `8883` (MQTTS), Dashboard `:18083`.
- **MediaMTX:** `8554` (RTSP push từ robot), `8889` (WebRTC WHEP từ trình duyệt FE qua `whepUrl` có `?token=...`).

### Client (`Libbot_Robot`, `Libbot_FE`, `Libbot_Mobile`)
- **`Libbot_Robot`:** Không dùng user tĩnh `real`/`sim`. Mỗi robot dùng file `/etc/libot/device.json` (`robot_id`, `serial_number`, `mqtt_secret`, `broker_host`, `broker_port`, `api_base_url`) cấp từ `POST /api/robots` hoặc `reissue-credentials`.
- **`Libbot_FE/.env`:** `VITE_API_BASE_URL=http://103.72.96.219:5205/api`
- **`Libbot_Mobile/.env`:**
  - `EXPO_PUBLIC_API_BASE_URL=http://103.72.96.219:5205/api`
  - `EXPO_PUBLIC_SIGNALR_URL=http://103.72.96.219:5205/robotHub`
  - `EXPO_PUBLIC_VOICE_WS_URL=ws://103.72.96.219:8000/ws/voice`

---

## 4. Lệnh kiểm tra & Cập nhật nhanh trên VM

### Kiểm tra từ máy ngoài (không cần SSH)
```bash
curl -i http://103.72.96.219:5205/api/health
curl -i http://103.72.96.219:8000/health
curl -i http://103.72.96.219:8001/health
curl -s -X POST "http://103.72.96.219:5205/robotHub/negotiate?negotiateVersion=1"
```

### SSH vào VM & Cập nhật `libbot-api`
```bash
ssh -i ~/.ssh/team-server.pem -p 24700 root@103.72.96.219

# Kiểm tra container & logs
docker ps
docker logs --tail 100 libbot-api
docker logs --tail 100 libot-emqx
docker logs --tail 100 libot-mediamtx

# Pull & rebuild libbot-api sau khi push code BE
git -C /root/Libbot_BE pull --ff-only origin fix/robot
cd /root/Libbot_BE/docker && docker compose up -d --build libbot-api
```

---

## 5. Lưu ý vận hành quan trọng

1. **Không tự seed dữ liệu mẫu:** `LiBotDatabaseInitializer` chỉ chạy `MigrateAsync()` và `EnsureDefaultRobotModelAsync()` (`LIBBOT-M1`); đã gỡ bỏ hoàn toàn `SeedLibraryReferenceDataAsync` để tránh đẻ lại dữ liệu mẫu (`Thư viện chính - Tầng 1`, `LIB-A3-*`).
2. **File cấu hình EMQX trên VM:** `/root/Libbot_BE/docker/emqx/emqx.conf` được cấu hình riêng trên VM (mount `:ro` vào `libot-emqx`); giữ nguyên khi `git pull`.
3. **Lưu trữ Map:** File `.pgm`/`.yaml`/`.png` lưu trên volume `libbot_maps` (`/var/lib/libbot/maps`), không lưu JSON grid trong SQL Server.
