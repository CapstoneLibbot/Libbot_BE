# LiBot Centralized Docker Stack

Manages all 3 backend-side services in one place:
- `mqtt-broker` (Mosquitto TLS on `:8883`, users/ACL auto-synced from `docker/.env`)
- `libbot-api` (.NET 8 Backend API on `:5205`)
- `voice-agent` (MCP Client + WebSocket Voice Agent on `:8000`)

## Usage
```bash
cd docker
cp .env.example .env   # first time only, then edit secrets
docker compose up -d --build
```

After pulling new code or updating `docker/.env`:
```bash
cd docker
docker compose up -d --build
```
