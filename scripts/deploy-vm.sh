#!/usr/bin/env bash
set -Eeuo pipefail

IMAGE_REPOSITORY="ghcr.io/capstonelibbot/libbot-api"
IMAGE_TAG="${IMAGE_TAG:?IMAGE_TAG must be set to the published commit SHA}"
GHCR_USERNAME="${GHCR_USERNAME:-capstonelibbot}"
CONTAINER_NAME="${CONTAINER_NAME:-libbot-api}"
ENV_FILE="${ENV_FILE:-/root/Libbot_BE/docker/.env}"
NETWORK_NAME="${NETWORK_NAME:-libot-network}"
MQTT_CERTS_DIR="${MQTT_CERTS_DIR:-/root/Libbot_BE/.mqtt/certs}"
HEALTH_URL="http://127.0.0.1:5205/api/health"
BACKUP_NAME=""
DEPLOY_SUCCEEDED=0
PREVIOUS_CONTAINER_EXISTS=0
NEW_CONTAINER_CREATED=0
GHCR_TOKEN="${GHCR_TOKEN:-}"
if [[ ! -r "$ENV_FILE" ]]; then
    echo "Required environment file is missing or unreadable: $ENV_FILE" >&2
    exit 1
fi

DOCKER_CONFIG="$(mktemp -d)"
export DOCKER_CONFIG
trap 'status=$?; rm -rf "$DOCKER_CONFIG"; exit "$status"' EXIT
DEPLOY_ENV_FILE="$DOCKER_CONFIG/deploy.env"
awk -F= '$1 != "Database__ApplyMigrations" { print }' "$ENV_FILE" > "$DEPLOY_ENV_FILE"
chmod 600 "$DEPLOY_ENV_FILE"

if [[ -z "$GHCR_TOKEN" && ! -t 0 ]]; then
    IFS= read -r GHCR_TOKEN || true
fi

rollback() {
    local exit_code=$?

    if [[ "$DEPLOY_SUCCEEDED" -eq 1 ]]; then
        return
    fi

    echo "Deployment failed; preserving containers and restoring the previous API when available." >&2
    if [[ -n "$BACKUP_NAME" ]] && docker container inspect "$BACKUP_NAME" >/dev/null 2>&1; then
        if docker container inspect "$CONTAINER_NAME" >/dev/null 2>&1; then
            FAILED_CONTAINER_NAME="${CONTAINER_NAME}-failed-$(date +%s)-$$"
            docker stop "$CONTAINER_NAME" >/dev/null 2>&1 || true
            docker rename "$CONTAINER_NAME" "$FAILED_CONTAINER_NAME" || true
            echo "Failed replacement preserved as $FAILED_CONTAINER_NAME." >&2
        fi
        docker rename "$BACKUP_NAME" "$CONTAINER_NAME" || true
        docker start "$CONTAINER_NAME" || true
    elif [[ "$PREVIOUS_CONTAINER_EXISTS" -eq 1 ]] && docker container inspect "$CONTAINER_NAME" >/dev/null 2>&1; then
        docker start "$CONTAINER_NAME" || true
    elif [[ "$NEW_CONTAINER_CREATED" -eq 1 ]] && docker container inspect "$CONTAINER_NAME" >/dev/null 2>&1; then
        FAILED_CONTAINER_NAME="${CONTAINER_NAME}-failed-$(date +%s)-$$"
        docker stop "$CONTAINER_NAME" >/dev/null 2>&1 || true
        docker rename "$CONTAINER_NAME" "$FAILED_CONTAINER_NAME" || true
        echo "Failed replacement preserved as $FAILED_CONTAINER_NAME." >&2
    fi

    exit "$exit_code"
}

if [[ ! -d "$MQTT_CERTS_DIR" ]]; then
    echo "Required MQTT certificate directory is missing or unreadable: $MQTT_CERTS_DIR" >&2
    exit 1
fi
if ! docker network inspect "$NETWORK_NAME" >/dev/null 2>&1; then
    echo "Required Docker network is missing: $NETWORK_NAME" >&2
    exit 1
fi

if [[ -n "$GHCR_TOKEN" ]]; then
    printf '%s' "$GHCR_TOKEN" | docker login ghcr.io \
        --username "$GHCR_USERNAME" \
        --password-stdin >/dev/null
else
    echo "GHCR_TOKEN is required to pull the configured private image." >&2
    exit 1
fi
unset GHCR_TOKEN

IMAGE="$IMAGE_REPOSITORY:$IMAGE_TAG"
echo "Pulling $IMAGE"
docker pull "$IMAGE"

if docker container inspect "$CONTAINER_NAME" >/dev/null 2>&1; then
    PREVIOUS_CONTAINER_EXISTS=1
    BACKUP_NAME="${CONTAINER_NAME}-previous-$(date +%s)-$$"
    trap rollback ERR
    docker stop "$CONTAINER_NAME"
    docker rename "$CONTAINER_NAME" "$BACKUP_NAME"
fi

trap rollback ERR
docker run -d \
    --name "$CONTAINER_NAME" \
    --restart unless-stopped \
    --network "$NETWORK_NAME" \
    --add-host=host.docker.internal:host-gateway \
    --env-file "$DEPLOY_ENV_FILE" \
    --env ASPNETCORE_URLS=http://+:8080 \
    --env ASPNETCORE_ENVIRONMENT=Production \
    --env Swagger__Enabled=true \
    --env RobotMqtt__Host=mqtt-broker \
    --env RobotMqtt__Port=8883 \
    --env RobotMqtt__UseTls=true \
    --env RobotMqtt__CaCertificatePath=/mqtt-certs/ca.crt \
    --env RobotMqtt__InternalApiBaseUrl=http://127.0.0.1:8080 \
    --env Database__ApplyMigrations=false \
    --publish 5205:8080 \
    --volume "$MQTT_CERTS_DIR:/mqtt-certs:ro" \
    "$IMAGE" >/dev/null
NEW_CONTAINER_CREATED=1

migration_settings="$(docker inspect --format '{{range .Config.Env}}{{if eq (index (split . "=") 0) "Database__ApplyMigrations"}}{{println .}}{{end}}{{end}}' "$CONTAINER_NAME")"
if [[ "$migration_settings" != "Database__ApplyMigrations=false" ]]; then
    echo "API container must have exactly one Database__ApplyMigrations=false setting." >&2
    false
fi
echo "Verified Database__ApplyMigrations=false."

health_ok=0
for attempt in $(seq 1 18); do
    running="$(docker inspect --format '{{.State.Running}}' "$CONTAINER_NAME" 2>/dev/null || true)"
    if [[ "$running" != "true" ]]; then
        echo "New API container stopped during startup." >&2
        false
    fi

    if curl --fail --silent --show-error --max-time 3 "$HEALTH_URL" >/dev/null; then
        health_ok=1
        break
    fi

    echo "Waiting for API health endpoint (attempt $attempt/18)..."
    sleep 5
done

if [[ "$health_ok" -ne 1 ]]; then
    echo "New API container did not pass health check: $HEALTH_URL" >&2
    false
fi

deployed_image="$(docker inspect --format '{{.Config.Image}}' "$CONTAINER_NAME")"
if [[ "$deployed_image" != "$IMAGE" ]]; then
    echo "Deployed container image mismatch." >&2
    false
fi
DEPLOY_SUCCEEDED=1
trap - ERR
echo "Deployment succeeded: $CONTAINER_NAME uses $deployed_image; previous container kept as ${BACKUP_NAME:-none}"
