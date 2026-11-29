#!/bin/bash
# Runs ON the API host (as root, via SSM Run Command). Deploys one API image with health check and rollback.
#
#   deploy-api.sh <image-uri:tag> [ssm-parameter-path] [log-group]
#
# Configuration comes from SSM Parameter Store (non-secret, written by Terraform); the CloudFront
# private key is read by the API itself from Secrets Manager. Nothing secret is written to disk here.
set -euo pipefail

IMAGE="${1:?usage: deploy-api.sh <image-uri:tag> [parameter-path] [log-group]}"
PARAM_PATH="${2:-/files-io/dev/api}"
LOG_GROUP="${3:-/files-io/dev/api}"
NAME=files-io-api
ENV_FILE=/opt/files-io/api.env
DATA_DIR=/opt/files-io/data
HEALTH_URL=http://127.0.0.1:8080/health/ready

log() { echo "[deploy] $(date -u +%FT%TZ) $*"; }

imds() {
  local token
  token=$(curl -sf -X PUT http://169.254.169.254/latest/api/token -H 'X-aws-ec2-metadata-token-ttl-seconds: 60')
  curl -sf -H "X-aws-ec2-metadata-token: ${token}" "http://169.254.169.254/latest/meta-data/$1"
}

REGION="$(imds placement/region)"
REGISTRY="${IMAGE%%/*}"

log "rendering configuration from ${PARAM_PATH}"
umask 077
aws ssm get-parameters-by-path --region "$REGION" --path "$PARAM_PATH" --recursive \
  --query 'Parameters[].[Name,Value]' --output text |
  while IFS=$'\t' read -r name value; do printf '%s=%s\n' "${name##*/}" "$value"; done > "${ENV_FILE}.new"
if [ ! -s "${ENV_FILE}.new" ]; then
  log "no parameters found under ${PARAM_PATH}"; exit 1
fi
mv "${ENV_FILE}.new" "$ENV_FILE"

install -d -m 0750 -o 1654 -g 1654 "$DATA_DIR"

log "pulling ${IMAGE}"
aws ecr get-login-password --region "$REGION" | docker login --username AWS --password-stdin "$REGISTRY" >/dev/null
docker pull --quiet "$IMAGE"

start_container() {
  # Host networking: the API listens on 127.0.0.1:8080 (ASPNETCORE_URLS) and Nginx proxies from loopback,
  # so the only trusted proxy is 127.0.0.1. Port 8080 is never reachable from outside.
  docker run -d --name "$NAME" \
    --restart unless-stopped \
    --network host \
    --env-file "$ENV_FILE" \
    -v "${DATA_DIR}:/data" \
    --read-only --tmpfs /tmp:rw,noexec,nosuid,size=64m \
    --cap-drop ALL --security-opt no-new-privileges \
    --memory 1g --pids-limit 256 \
    --log-driver awslogs \
    --log-opt "awslogs-region=${REGION}" \
    --log-opt "awslogs-group=${LOG_GROUP}" \
    "$1" >/dev/null
}

healthy() {
  for _ in $(seq 1 30); do
    if curl -sf -o /dev/null "$HEALTH_URL"; then return 0; fi
    sleep 2
  done
  return 1
}

PREVIOUS_IMAGE=""
if docker inspect "$NAME" >/dev/null 2>&1; then
  PREVIOUS_IMAGE="$(docker inspect --format '{{.Config.Image}}' "$NAME")"
  if [ "$PREVIOUS_IMAGE" = "$IMAGE" ] && docker inspect --format '{{.State.Running}}' "$NAME" | grep -q true && healthy; then
    log "${IMAGE} is already running and healthy"; exit 0
  fi
  docker rm -f "${NAME}-previous" >/dev/null 2>&1 || true
  docker stop "$NAME" >/dev/null
  docker rename "$NAME" "${NAME}-previous"
fi

log "starting ${IMAGE}"
if start_container "$IMAGE" && healthy; then
  log "healthy; removing previous container"
  docker rm -f "${NAME}-previous" >/dev/null 2>&1 || true
  # Keep recent images on disk for fast manual rollback; drop the rest.
  docker image prune -af --filter "until=168h" >/dev/null || true
  echo "$IMAGE" > /opt/files-io/current-image
  log "deployed ${IMAGE}"
  exit 0
fi

log "start or health check failed; last log lines:"
docker logs --tail 50 "$NAME" 2>&1 | grep -viE 'signature|token|x-amz' || true
docker rm -f "$NAME" >/dev/null 2>&1 || true

if [ -n "$PREVIOUS_IMAGE" ]; then
  log "rolling back to ${PREVIOUS_IMAGE}"
  docker rename "${NAME}-previous" "$NAME"
  docker start "$NAME" >/dev/null
  if healthy; then log "rollback healthy"; else log "rollback is NOT healthy"; fi
fi
exit 1
