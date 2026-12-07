#!/bin/sh
set -eu

BROKER_HOST="${MQTT_BROKER_HOST:-127.0.0.1}"
CERT_REGEN="${MQTT_CERT_REGEN:-false}"

BACKEND_USER="${RobotMqtt__Username:-backend}"
BACKEND_PASS="${RobotMqtt__Password:-}"
REAL_USER="${MQTT_REAL_USERNAME:-real}"
REAL_PASS="${MQTT_REAL_PASSWORD:-}"
SIM_USER="${MQTT_SIM_USERNAME:-sim}"
SIM_PASS="${MQTT_SIM_PASSWORD:-}"

CERT_DIR="/mosquitto/certs"
PASS_FILE="/mosquitto/config/passwords"
ACL_FILE="/mosquitto/config/acl.conf"

mkdir -p "$CERT_DIR" /mosquitto/data /mosquitto/config

# 1. Auto-generate TLS CA + server cert if missing or forced
if [ "$CERT_REGEN" = "true" ] || [ ! -f "$CERT_DIR/ca.crt" ] || [ ! -f "$CERT_DIR/server.crt" ] || [ ! -f "$CERT_DIR/server.key" ]; then
    echo "[mqtt-init] Generating TLS certificates for host '$BROKER_HOST'..."
    TMP_DIR="$(mktemp -d)"
    openssl genrsa -out "$TMP_DIR/ca.key" 4096 2>/dev/null
    openssl req -x509 -new -nodes -key "$TMP_DIR/ca.key" \
        -sha256 -days 3650 -out "$CERT_DIR/ca.crt" \
        -subj "/CN=LiBot MQTT Private CA" 2>/dev/null

    openssl genrsa -out "$CERT_DIR/server.key" 2048 2>/dev/null
    openssl req -new -key "$CERT_DIR/server.key" \
        -out "$TMP_DIR/server.csr" -subj "/CN=$BROKER_HOST" 2>/dev/null

    if echo "$BROKER_HOST" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$'; then
        SAN_ENTRY="IP:$BROKER_HOST"
    else
        SAN_ENTRY="DNS:$BROKER_HOST"
    fi

    cat > "$TMP_DIR/server.ext" <<EOF
subjectAltName=$SAN_ENTRY,DNS:mqtt-broker,DNS:host.docker.internal,IP:127.0.0.1
extendedKeyUsage=serverAuth
keyUsage=digitalSignature,keyEncipherment
EOF

    openssl x509 -req -in "$TMP_DIR/server.csr" \
        -CA "$CERT_DIR/ca.crt" -CAkey "$TMP_DIR/ca.key" \
        -CAcreateserial -out "$CERT_DIR/server.crt" -days 825 -sha256 \
        -extfile "$TMP_DIR/server.ext" 2>/dev/null

    rm -rf "$TMP_DIR"
    echo "[mqtt-init] TLS certificates generated at $CERT_DIR."
fi

# 2. Sync Mosquitto password file from .env on every start
if [ -z "$BACKEND_PASS" ] || [ -z "$REAL_PASS" ] || [ -z "$SIM_PASS" ]; then
    echo "[mqtt-init] ERROR: RobotMqtt__Password, MQTT_REAL_PASSWORD, and MQTT_SIM_PASSWORD must be set in .env" >&2
    exit 1
fi

rm -f "$PASS_FILE"
mosquitto_passwd -c -b "$PASS_FILE" "$BACKEND_USER" "$BACKEND_PASS"
mosquitto_passwd -b "$PASS_FILE" "$REAL_USER" "$REAL_PASS"
mosquitto_passwd -b "$PASS_FILE" "$SIM_USER" "$SIM_PASS"

# 3. Sync ACL file with configured usernames
cat > "$ACL_FILE" <<EOF
user $BACKEND_USER
topic read libot/v1/+/robot/#
topic write libot/v1/+/backend/#

user $REAL_USER
topic read libot/v1/real/backend/#
topic write libot/v1/real/robot/#

user $SIM_USER
topic read libot/v1/sim/backend/#
topic write libot/v1/sim/robot/#
EOF

chown -R mosquitto:mosquitto "$CERT_DIR" /mosquitto/data
chown mosquitto:mosquitto "$PASS_FILE" "$ACL_FILE"
chmod 640 "$PASS_FILE" "$CERT_DIR/server.key"
chmod 644 "$CERT_DIR/ca.crt" "$CERT_DIR/server.crt" "$ACL_FILE"

echo "[mqtt-init] Synced MQTT users ($BACKEND_USER, $REAL_USER, $SIM_USER) and ACL."
exec /docker-entrypoint.sh mosquitto -c /mosquitto/config/mosquitto.conf
