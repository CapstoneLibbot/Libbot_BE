# Libbot Virtual Robot Simulator (`sim_robot.py`)

Thư mục này chứa mã nguồn robot giả lập (`sim_robot.py`) và file cấu hình mẫu (`device-libbot-m1-p.json`) để team test toàn bộ luồng vận hành trên UI mà không cần phần cứng thật.

## 1. Cấu trúc thư mục
- `sim_robot.py`: Giả lập kết nối MQTT/EMQX, gửi telemetry (`pose`, `twist`, `battery`, `localizationState`, `navigationState`), thực thi các bước workflow (`MOVE`, `WAIT`, `NOTIFY`, `SCAN`, `EVALUATE`, `PROCESS_DATA`, `END`), hỗ trợ lái tay (`manual_velocity`), tự động về trạm sạc / điểm đỗ (`idle_return`).
- `device-libbot-m1-p.json`: File chứng thực thiết bị (`robot_id`, `serial_number`, `mqtt_secret`, `broker_host`, `broker_port`, `api_base_url`).

## 2. Yêu cầu cài đặt
```bash
pip3 install paho-mqtt
```

## 3. Cách chạy
```bash
cd /root/Libbot_BE   # hoặc thư mục repo Libbot_BE trên máy local
python3 tools/sim-robot/sim_robot.py tools/sim-robot/device-libbot-m1-p.json
```

> **Lưu ý:** Một file `device-*.json` chỉ đại diện cho **1 robot duy nhất**. Không chạy cùng lúc 2 tiến trình (trên máy local và trên VM) dùng chung 1 file `device-libbot-m1-p.json`, nếu không EMQX sẽ đá kết nối qua lại liên tục.
