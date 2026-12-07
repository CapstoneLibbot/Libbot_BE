#!/usr/bin/env bash
set -Eeuo pipefail

repo_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
mqtt_dir="${1:-$repo_dir/.mqtt}"
broker_host="${2:-mqtt.example.com}"

if [[ ! "$broker_host" =~ ^[A-Za-z0-9.-]+$ ]]; then
    echo "Broker host must be a DNS name." >&2
    exit 2
fi
if ! command -v openssl >/dev/null 2>&1; then
    echo "openssl is required." >&2
    exit 2
fi
if ! command -v docker >/dev/null 2>&1; then
    echo "Docker is required to create Mosquitto password hashes and file ownership." >&2
    exit 2
fi

mkdir -p "$mqtt_dir/private" "$mqtt_dir/certs" "$mqtt_dir/data"
chmod 755 "$mqtt_dir" "$mqtt_dir/certs" "$mqtt_dir/data"

openssl genrsa -out "$mqtt_dir/private/ca.key" 4096
openssl req -x509 -new -nodes -key "$mqtt_dir/private/ca.key" \
    -sha256 -days 3650 -out "$mqtt_dir/certs/ca.crt" \
    -subj "/CN=LiBot MQTT Private CA"
openssl genrsa -out "$mqtt_dir/certs/server.key" 2048
openssl req -new -key "$mqtt_dir/certs/server.key" \
    -out "$mqtt_dir/private/server.csr" -subj "/CN=$broker_host"
if [[ "$broker_host" =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ ]]; then
    broker_san="IP:$broker_host"
else
    broker_san="DNS:$broker_host"
fi
cat > "$mqtt_dir/private/server.ext" <<EOF
subjectAltName=$broker_san,DNS:mqtt-broker,DNS:host.docker.internal,IP:127.0.0.1
extendedKeyUsage=serverAuth
keyUsage=digitalSignature,keyEncipherment
EOF
openssl x509 -req -in "$mqtt_dir/private/server.csr" \
    -CA "$mqtt_dir/certs/ca.crt" -CAkey "$mqtt_dir/private/ca.key" \
    -CAcreateserial -out "$mqtt_dir/certs/server.crt" -days 825 -sha256 \
    -extfile "$mqtt_dir/private/server.ext"

echo "Choose and save each password; prompts are hidden. The API and robot .env files need the same values."
docker run --rm -it --user 0:0 -v "$mqtt_dir:/work" eclipse-mosquitto:2 \
    mosquitto_passwd -c /work/passwords backend
docker run --rm -it --user 0:0 -v "$mqtt_dir:/work" eclipse-mosquitto:2 \
    mosquitto_passwd /work/passwords real
docker run --rm -it --user 0:0 -v "$mqtt_dir:/work" eclipse-mosquitto:2 \
    mosquitto_passwd /work/passwords sim

docker run --rm --user 0:0 -v "$mqtt_dir:/work" eclipse-mosquitto:2 sh -c \
    'chown 1883:1883 /work/passwords /work/certs/server.key /work/data && chmod 640 /work/passwords /work/certs/server.key && chmod 644 /work/certs/ca.crt /work/certs/server.crt'
chmod 700 "$mqtt_dir/private"

cat <<EOF
MQTT broker material created in: $mqtt_dir
Broker certificate host: $broker_host

Copy only certs/ca.crt to the robot. Keep private/ca.key, passwords, and server.key on the backend host.
Configure the backend client with username 'backend', the password entered above, and the CA certificate path.
Configure the physical robot with username 'real'; simulator uses 'sim'.
EOF
