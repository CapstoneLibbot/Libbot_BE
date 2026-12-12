# Tổng quan triển khai hệ thống LiBot trên Azure VM

Tài liệu này tổng hợp bức tranh triển khai thực tế của toàn bộ hệ thống **LiBot** trên Azure VM (`20.239.60.50`), bao gồm **Backend (.NET 8)**, **MQTT Broker (Mosquitto TLS)**, **AI Voice Agent (FastAPI + DeepSeek + MCP)**, cũng như cách **Robot**, **Web Admin (`Libbot_FE`)** và **Mobile Kiosk (`Libbot_Mobile`)** kết nối vào VM.

Xem thêm tài liệu chi tiết từng phần:
- [DOCKER_DEPLOYMENT.md](DOCKER_DEPLOYMENT.md) — Quy trình build, biến môi trường, GitHub Actions/GHCR và deploy script trên VM.
- [MQTT.md](MQTT.md) — Hợp đồng topic MQTT, ACL, RPC operations và thiết lập Private CA.
- [architecture.md](architecture.md) — Kiến trúc Clean Architecture của `Libbot_BE`.

---

## 1. Sơ đồ kết nối tổng thể

```mermaid
flowchart LR
    FE["Web Admin (Libbot_FE)"] -->|HTTP / SignalR :5205| API
    Mobile["Mobile Kiosk (Libbot_Mobile)"] -->|HTTP / SignalR :5205| API
    Mobile -->|WebSocket :8000 /ws/voice| VA["voice-agent (FastAPI :8000)"]

    VA -->|MCP HTTP /mcp/voice-tools| API["libbot-api (.NET 8 :5205 -> 8080)"]
    VA -->|HTTPS| DeepSeek["DeepSeek API"]

    API <-->|MQTTS :8883 (user: backend)| MQTT["mqtt-broker (Mosquitto TLS :8883)"]
    Robot["Libbot_Robot (real / sim)"] <-->|MQTTS :8883 (user: real / sim)| MQTT
    Robot -->|HTTP :5205 (camera & evidence upload)| API

    API -->|host.docker.internal,1433| SQL["SQL Server (Host VM, private :1433)"]
```

---

## 2. Các dịch vụ chạy trên VM (`20.239.60.50`)

Stack Docker tập trung được định nghĩa tại `docker/docker-compose.yml` trên mạng Docker `libot-network`:

| Service | Container | Cổng public trên VM | Chức năng chính |
| :--- | :--- | :--- | :--- |
| **`libbot-api`** | `libbot-api` (hoặc `libot-api`) | `5205` (`-> 8080`) | REST API (`.NET 8`), Swagger, SignalR (`/robotHub`), MCP Server (`/mcp/voice-tools`). |
| **`mqtt-broker`** | `libot-mqtt` | `8883` | Mosquitto MQTT 3.1.1 over TLS, xác thực bằng `mosquitto.conf` & `acl.conf` cho 3 user: `backend`, `real`, `sim`. |
| **`voice-agent`** | `libot-voice-agent` | `8000` | FastAPI WebSocket server (`/ws/voice`) nhận STT text từ Mobile Kiosk, gọi DeepSeek + MCP tools của Backend, stream câu TTS trả về. |
| **SQL Server** | Chạy trực tiếp trên host VM | *Private (`1433`)* | Lưu trữ `LiBotDb`. Không public cổng `1433` ra ngoài; container truy cập qua `host.docker.internal,1433`. |

---

## 3. Endpoints & cấu hình client

### Backend (`http://20.239.60.50:5205`)
- **Liveness health check:** `GET http://20.239.60.50:5205/api/health` (liveness check, không query SQL Server).
- **Swagger UI / JSON:** `http://20.239.60.50:5205/swagger/index.html` và `/swagger/v1/swagger.json`.
- **SignalR Hub:** `http://20.239.60.50:5205/robotHub` (`POST /robotHub/negotiate?negotiateVersion=1`).
- **MCP Voice Tools:** `http://libbot-api:8080/mcp/voice-tools` (gọi nội bộ từ `voice-agent` qua `libot-network`, bảo vệ bằng Bearer token `VoiceTools__ApiToken`).

### AI Voice Agent (`http://20.239.60.50:8000`)
- **Health check:** `GET http://20.239.60.50:8000/health` (trả về trạng thái service, model DeepSeek và `mcp_ready`).
- **WebSocket:** `ws://20.239.60.50:8000/ws/voice` (yêu cầu header `device-id`, `client-id`).

### MQTT Broker (`20.239.60.50:8883`)
- **Giao thức:** MQTTS (TLS), chứng chỉ cấp bởi `LiBot MQTT Private CA` với SAN chứa IP VM `20.239.60.50` và DNS nội bộ `mqtt-broker`.
- **Client phía Robot (`Libbot_Robot`):**
  - Cần cấu hình `LIBOT_MQTT_HOST=20.239.60.50`, `LIBOT_MQTT_PORT=8883`, `LIBOT_MQTT_TLS=true`, `LIBOT_BACKEND_URL=http://20.239.60.50:5205`.
  - Dùng tài khoản `real` (robot thật) hoặc `sim` (mô phỏng) và file `mqtt-ca.crt` khớp với CA trên VM.

### Frontend & Mobile
- **`Libbot_FE/.env`:** `VITE_API_BASE_URL=http://20.239.60.50:5205/api`
- **`Libbot_Mobile/.env`:**
  - `EXPO_PUBLIC_API_BASE_URL=http://20.239.60.50:5205/api`
  - `EXPO_PUBLIC_SIGNALR_URL=http://20.239.60.50:5205/robotHub`
  - `EXPO_PUBLIC_VOICE_WS_URL=ws://20.239.60.50:8000/ws/voice`

---

## 4. Lệnh kiểm tra nhanh (Smoke Check)

### Kiểm tra từ máy ngoài (không cần SSH)
```bash
# 1. Backend API & Swagger
curl -i http://20.239.60.50:5205/api/health
curl -s -o /dev/null -w "%{http_code}\n" http://20.239.60.50:5205/swagger/index.html

# 2. SignalR negotiate
curl -s -X POST "http://20.239.60.50:5205/robotHub/negotiate?negotiateVersion=1"

# 3. AI Voice Agent health & MCP readiness
curl -i http://20.239.60.50:8000/health

# 4. MQTT TLS handshake & thông tin certificate
echo | openssl s_client -connect 20.239.60.50:8883 -servername 20.239.60.50 2>/dev/null \
  | openssl x509 -noout -subject -issuer -dates -ext subjectAltName
```

### Kiểm tra trực tiếp trên VM (sau khi SSH)
```bash
docker ps
docker logs --tail 100 libbot-api
docker logs --tail 100 libot-mqtt
docker logs --tail 100 libot-voice-agent
```

---

## 5. Lưu ý vận hành quan trọng

1. **Bắt buộc đồng bộ `ca.crt` từ VM cho Robot:**
   - Bộ chứng chỉ sinh trên VM (`/var/www/libbot-api/.mqtt/certs/ca.crt` hoặc thư mục `.mqtt/certs/ca.crt` của stack) là Private CA riêng của VM.
   - Không dùng file `.mqtt/certs/ca.crt` sinh ở máy local để kết nối lên VM; hãy copy đúng `ca.crt` từ VM sang `Libbot_Robot/mqtt-ca.crt` (nếu chạy Docker ở robot, `compose.yaml` mount `../mqtt-ca.crt:/mqtt-certs/ca.crt:ro`).
   - Tuyệt đối không copy `ca.key`, `server.key` hay `passwords` ra ngoài VM hoặc commit lên Git.
2. **Nguồn code `voice-agent` chuẩn:**
   - `Libbot_BE/docker/voice-agent` là bản được gắn trực tiếp trong stack `Libbot_BE/docker/docker-compose.yml` (có phần xử lý fallback `startStatus` và `destinationName` trong `app/protocol.py`). Khi cập nhật Voice Agent lên VM, cần build từ `Libbot_BE/docker/voice-agent` và giữ đồng bộ nếu còn bản tham chiếu ở `Libbot_Mobile/docker/voice-agent`.
3. **Database & Migration trên VM:**
   - Khi deploy qua Docker trên VM, `Database__ApplyMigrations` được giữ là `false` để tránh container tự ý thay đổi schema `LiBotDb`. Mọi migration (nếu có) cần backup DB và chạy chủ động trước khi khởi động bản API mới.
