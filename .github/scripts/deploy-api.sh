#!/usr/bin/env bash
# Runs on the VM as root, piped over IAP SSH by the `deploy` job in .github/workflows/ci.yml
# (through .github/actions/run-on-vm).
# Rolls only the API container to the given image, waits until /health/ready passes and /version
# reports the image's commit, and puts the previous image back if that never happens.
# Artemis and cloudflared keep running.
# Prints no container logs: CI logs are public, and app logs are for the VM only.
set -euo pipefail

image="${1:?usage: deploy-api.sh <image-ref>}"
cd /opt/minibank

# One change to the stack at a time (shared with refresh-env.sh).
exec 9>/run/lock/minibank-deploy.lock
if ! flock -w 900 9; then
  echo "::error::Another deploy held the VM's deploy lock for 15 minutes; giving up." >&2
  exit 1
fi

if [ ! -f .env ]; then
  echo "::error::/opt/minibank/.env is missing: the VM's startup script has not finished (or failed)." >&2
  exit 1
fi

# The shell environment overrides MINIBANK_IMAGE from .env (which stays :latest for reboots).
compose() {
  MINIBANK_IMAGE="$1" docker compose -f docker-compose.prod.yml "${@:2}"
}

# CI tags each image with its full commit SHA; other tags (e.g. :latest) skip the commit check.
expected_commit=""
if [[ "${image##*:}" =~ ^[0-9a-f]{40}$ ]]; then
  expected_commit="${image##*:}"
fi

# Usage: wait_ready [commit]. Ready means /health/ready passes and, if a commit is given,
# /version reports it, which proves the new build (not the old container) is answering.
wait_ready() {
  for _ in $(seq 1 36); do
    if curl -fsS -o /dev/null --max-time 5 http://127.0.0.1:8080/health/ready \
      && { [ -z "${1:-}" ] || grep -q "\"commit\":\"$1\"" <<<"$(curl -fsS --max-time 5 http://127.0.0.1:8080/version)"; }; then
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

if wait_ready "$expected_commit"; then
  echo "API is ready on $image${expected_commit:+ (/version reports commit $expected_commit)}"
  # Drop images no container uses any more (old API builds), so the 30 GB disk doesn't fill up.
  docker image prune -af >/dev/null
  exit 0
fi

echo "::error::$image did not become ready${expected_commit:+ with /version reporting commit $expected_commit} within 3 minutes."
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
