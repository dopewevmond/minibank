#!/usr/bin/env bash
# Runs on the VM as root, piped over IAP SSH by the `deploy` job in .github/workflows/ci.yml.
# Rolls only the API container to the given image, waits for /health/ready, and puts the
# previous image back if the new one never becomes ready. Artemis and cloudflared keep running.
# Prints no container logs: CI logs are public, and app logs are for the VM only.
set -euo pipefail

image="${1:?usage: deploy-api.sh <image-ref>}"
cd /opt/minibank

if [ ! -f .env ]; then
  echo "::error::/opt/minibank/.env is missing: the VM's startup script has not finished (or failed)." >&2
  exit 1
fi

# The shell environment overrides MINIBANK_IMAGE from .env (which stays :latest for reboots).
compose() {
  MINIBANK_IMAGE="$1" docker compose -f docker-compose.prod.yml "${@:2}"
}

wait_ready() {
  for _ in $(seq 1 36); do
    if curl -fsS -o /dev/null --max-time 5 http://127.0.0.1:8080/health/ready; then
      return 0
    fi
    sleep 5
  done
  return 1
}

previous="$(docker inspect --format '{{.Config.Image}}' minibank-api 2>/dev/null || true)"
echo "Current API image: ${previous:-none}"
echo "Deploying:         $image"

compose "$image" pull api
compose "$image" up -d --no-deps api

if wait_ready; then
  echo "API is ready on $image"
  # Drop images no container uses any more (old API builds), so the 30 GB disk doesn't fill up.
  docker image prune -af >/dev/null
  exit 0
fi

echo "::error::$image did not report ready within 3 minutes."
docker compose -f docker-compose.prod.yml ps api
if [ -n "$previous" ] && [ "$previous" != "$image" ]; then
  echo "Rolling back to $previous"
  compose "$previous" up -d --no-deps api
  if wait_ready; then
    echo "Rollback succeeded; the API is serving $previous again."
  else
    echo "::error::Rollback did not become ready either; SSH in and check 'docker compose logs api'."
  fi
fi
exit 1
