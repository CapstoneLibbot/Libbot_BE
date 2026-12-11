#!/usr/bin/env bash
set -Eeuo pipefail

IMAGE_REPOSITORY="ghcr.io/capstonelibbot/libbot-api"
IMAGE_TAG="${IMAGE_TAG:?IMAGE_TAG must be set to the published commit SHA}"
GHCR_USERNAME="${GHCR_USERNAME:-capstonelibbot}"
CONTAINER_NAME="libot-api"
ENV_FILE="/var/www/libbot-api/.env"
HEALTH_URL="http://127.0.0.1:5205/api/health"
BACKUP_NAME=""
DEPLOY_SUCCEEDED=0
PREVIOUS_CONTAINER_EXISTS=0
GHCR_TOKEN="${GHCR_TOKEN:-}"
DOCKER_CONFIG="$(mktemp -d)"
export DOCKER_CONFIG
trap 'status=$?; rm -rf "$DOCKER_CONFIG"; exit "$status"' EXIT

if [[ -z "$GHCR_TOKEN" && ! -t 0 ]]; then
    IFS= read -r GHCR_TOKEN || true
fi

rollback() {
    local exit_code=$?

    if [[ "$DEPLOY_SUCCEEDED" -eq 1 ]]; then
        return
    fi

    echo "Deployment failed; attempting to restore the previous API container." >&2
    if [[ -n "$BACKUP_NAME" ]] && docker container inspect "$BACKUP_NAME" >/dev/null 2>&1; then
        docker logs --tail 100 "$CONTAINER_NAME" >&2 2>/dev/null || true
        docker rm -f "$CONTAINER_NAME" >/dev/null 2>&1 || true
        docker rename "$BACKUP_NAME" "$CONTAINER_NAME" || true
        docker start "$CONTAINER_NAME" || true
        docker logs --tail 100 "$CONTAINER_NAME" >&2 || true
    elif [[ "$PREVIOUS_CONTAINER_EXISTS" -eq 1 ]]; then
        docker start "$CONTAINER_NAME" >/dev/null 2>&1 || true
        docker logs --tail 100 "$CONTAINER_NAME" >&2 2>/dev/null || true
    else
        docker logs --tail 100 "$CONTAINER_NAME" >&2 2>/dev/null || true
        docker rm -f "$CONTAINER_NAME" >/dev/null 2>&1 || true
    fi

    exit "$exit_code"
}

if [[ ! -r "$ENV_FILE" ]]; then
    echo "Required environment file is missing or unreadable: $ENV_FILE" >&2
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
    BACKUP_NAME="${CONTAINER_NAME}-previous-$(date +%s)"
    trap rollback ERR
    docker stop "$CONTAINER_NAME"
    docker rename "$CONTAINER_NAME" "$BACKUP_NAME"
fi

trap rollback ERR
docker run -d \
    --name "$CONTAINER_NAME" \
    --restart unless-stopped \
    --add-host=host.docker.internal:host-gateway \
    --env-file "$ENV_FILE" \
    --env ASPNETCORE_URLS=http://+:8080 \
    --env ASPNETCORE_ENVIRONMENT=Production \
    --env Database__ApplyMigrations=false \
    --publish 5205:8080 \
    "$IMAGE" >/dev/null

health_ok=0
for attempt in $(seq 1 18); do
    running="$(docker inspect --format '{{.State.Running}}' "$CONTAINER_NAME" 2>/dev/null || true)"
    if [[ "$running" != "true" ]]; then
        echo "New API container stopped during startup." >&2
        docker logs --tail 100 "$CONTAINER_NAME" >&2 || true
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
    docker logs --tail 100 "$CONTAINER_NAME" >&2 || true
    false
fi

if [[ -n "$BACKUP_NAME" ]]; then
    docker rm "$BACKUP_NAME" >/dev/null
    BACKUP_NAME=""
fi

DEPLOY_SUCCEEDED=1
trap - ERR
echo "Deployment succeeded: $CONTAINER_NAME uses $IMAGE"
