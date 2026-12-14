#!/usr/bin/env bash
# Runs on the VM as root, piped over IAP SSH by the `refresh-vm-env` job in
# .github/workflows/terraform.yml after an apply wrote a new version of the runtime secret.
# Fetches the latest version into /opt/minibank/.env and recreates only the containers whose
# settings changed; the API keeps the image it is running now. Puts the old .env back if the
# API does not become ready.
# Prints no secret values and no container logs: CI logs are public.
set -euo pipefail

secret="${1:?usage: refresh-env.sh projects/<project>/secrets/<secret-id>}"
if ! [[ "$secret" =~ ^projects/[a-z0-9-]+/secrets/[A-Za-z0-9_-]+$ ]]; then
  echo "::error::Not a Secret Manager secret name: $secret" >&2
  exit 1
fi
cd /opt/minibank

# One change to the stack at a time (shared with deploy-api.sh).
exec 9>/run/lock/minibank-deploy.lock
if ! flock -w 900 9; then
  echo "::error::Another deploy held the VM's deploy lock for 15 minutes; giving up." >&2
  exit 1
fi

# Right after a boot the startup script is still fetching secrets and starting the stack;
# wait for it, so the two never write .env or run Compose at the same time.
for _ in $(seq 1 120); do
  [ "$(systemctl show -p ActiveState --value google-startup-scripts.service)" = activating ] || break
  sleep 10
done

if [ ! -f .env ] || ! docker inspect minibank-api >/dev/null 2>&1; then
  echo "The stack is not running yet; the startup script loads the latest secrets when it starts it."
  exit 0
fi

# Fetch with the VM's own service account (metadata-server token), like the startup script.
umask 077
trap 'rm -f .env.new' EXIT
python3 - "$secret" > .env.new <<'EOF_PY'
import base64, json, sys, urllib.request

secret = sys.argv[1]
token_req = urllib.request.Request(
    "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token",
    headers={"Metadata-Flavor": "Google"},
)
token = json.load(urllib.request.urlopen(token_req, timeout=10))["access_token"]
secret_req = urllib.request.Request(
    "https://secretmanager.googleapis.com/v1/" + secret + "/versions/latest:access",
    headers={"Authorization": "Bearer " + token},
)
data = json.load(urllib.request.urlopen(secret_req, timeout=10))["payload"]["data"]
sys.stdout.write(base64.b64decode(data).decode("utf-8"))
EOF_PY
if [ ! -s .env.new ]; then
  echo "::error::Secret Manager returned an empty runtime .env; leaving the VM unchanged." >&2
  exit 1
fi

if cmp -s .env.new .env; then
  echo "The VM already has the latest runtime secrets; nothing to do."
  exit 0
fi

# The shell environment overrides MINIBANK_IMAGE from .env, so the API stays on the image
# the last deploy put there instead of falling back to .env's :latest.
image="$(docker inspect --format '{{.Config.Image}}' minibank-api)"
compose() {
  MINIBANK_IMAGE="$image" docker compose -f docker-compose.prod.yml "$@"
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

cp -p .env .env.previous
mv .env.new .env
echo "Loaded the new runtime secrets; recreating the containers whose settings changed (API stays on $image)."
compose up -d

if wait_ready; then
  rm -f .env.previous
  echo "The stack is ready with the new runtime secrets."
  exit 0
fi

echo "::error::The API did not become ready within 3 minutes with the new runtime secrets."
compose ps
echo "Putting the previous .env back."
mv .env.previous .env
compose up -d
if wait_ready; then
  echo "Rollback succeeded; the stack runs with the previous secrets. Fix the values in Doppler and apply again."
else
  echo "::error::Rollback did not become ready either; SSH in and check 'docker compose logs'."
fi
exit 1
