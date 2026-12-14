# MiniBank Operations Runbook

Quick reference for monitoring MiniBank API, inspecting Dead-Letter Queue (DLQ) messages in ActiveMQ Artemis, and safely replaying stuck transfers.

---

## 1. Health & Metrics Checks

- **Liveness**: `GET /health/live` — confirms the ASP.NET Core process is responsive.
- **Readiness**: `GET /health/ready` — verifies live connectivity to **PostgreSQL** and **ActiveMQ Artemis**, and (`topic-subscriptions`) that the audit and notification consumers have registered their durable subscriptions on the transfer events topic. A topic only delivers to subscriptions that already exist, so before that, transfer events could be missed.
- **Version**: `GET /version` — the running build, e.g. `{"version":"1.0.0","commit":"<git sha>"}`. Images built by CI carry their commit; local builds report `"unknown"`. Health checks pass on any version, so use this to confirm which build is live.
- **Prometheus Metrics**: `GET /metrics`
  - `minibank_transfers_completed_total`: Counter of successfully settled transfers (tagged by `currency`).
  - `minibank_transfers_failed_total`: Counter of transfers rejected by business rules (tagged by `currency`, `error_code`).
  - `minibank_transfers_processing_duration_milliseconds`: Histogram of settlement processing latency.

> **Important distinction**: Business rule failures (e.g. `INSUFFICIENT_FUNDS`, `DAILY_LIMIT_EXCEEDED`) settle as `FAILED` and commit the NMS session. Only **technical failures** (e.g. PostgreSQL outage, transient lock/network error) trigger session rollback, exponential redelivery (`max-delivery-attempts=3`, `redelivery-delay=2000ms`, `multiplier=2`), and eventual routing to `DLQ`.

---

## 2. Inspecting the DLQ in the ActiveMQ Artemis Console

1. Open the Artemis Management Console at `http://localhost:8161/console` (port `8161`).
2. Sign in with the configured `ARTEMIS_USER` / `ARTEMIS_PASSWORD` (default local compose: `artemis` / `artemis_dev_pw`).
3. In the left navigation tree, expand **Addresses -> DLQ -> Queues -> DLQ**.
4. Open the **Browse** tab to inspect dead-lettered messages without removing them.
5. Check each message's:
   - **Body** (JSON): `{"transferId": "...", "reference": "TRF-...", "correlationId": "..."}`
   - **Properties**: `CorrelationId`, `MessageType`, `_AMQ_ORIG_ADDRESS`, `_AMQ_ORIG_QUEUE`.

---

## 3. Tracing a Stuck Transfer Across Logs & Database

1. Copy the `correlationId` or `reference` from the DLQ message.
2. Search structured Serilog JSON logs for that `CorrelationId` or `TransferReference`:
   ```bash
   docker compose logs api | grep "TRF-20261213-000042"
   ```
3. Confirm the transfer state in PostgreSQL:
   ```sql
   SELECT id, reference, status, failure_code, failure_reason, created_at, processed_at
   FROM transfers
   WHERE reference = 'TRF-20261213-000042';
   ```
   - If `status = 'PENDING'`, the transfer has not been settled yet and is eligible for replay once the root cause (e.g. DB connectivity) is resolved.
   - If `status` is already `COMPLETED` or `FAILED`, the message can be discarded safely.

---

## 4. Replaying a Stuck Transfer from the DLQ

Before replaying, verify `/health/ready` reports `Healthy` for both `postgresql` and `artemis`.

### Option A: Artemis Web Console (Single Message or Batch)
1. Navigate to **Addresses -> DLQ -> Queues -> DLQ -> Operations**.
2. Locate `retryMessage(long messageID)` to replay a single message back to its original queue (`bank.transfers.requested`), or `retryMessages()` to replay all messages in `DLQ`.
3. Click **Execute**.

### Option B: Artemis CLI inside the Broker Container
```bash
docker compose exec artemis /var/lib/artemis-instance/bin/artemis queue stat --user artemis --password artemis_dev_pw
```

### Why Replay Is Safe (Idempotency)
`TransferProcessor` locks the `transfers` row (`SELECT ... FOR UPDATE`) and immediately checks `transfer.Status == TransferStatus.PENDING`. If a replayed message refers to a transfer that was already settled (`COMPLETED` or `FAILED`), the processor logs the duplicate delivery, skips balance changes, and commits the session — preventing double debits or double credits.

### Post-Replay Verification
1. Poll `GET /api/v1/transfers/{reference}` and confirm `status` transitions from `PENDING` to `COMPLETED` (or `FAILED` if a business rule now fails).
2. Confirm an `audit_events` row exists for the transfer's `id` and `correlation_id`.
3. Confirm `DLQ` message count returns to `0`.

---

## 5. Cloud Deployment & Terraform State (Neon + GCP + Cloudflare)

Infrastructure is defined in [infra/terraform/](../infra/terraform/) (Neon PostgreSQL 16 + GCP Always Free `e2-micro` running `artemis`, `api`, and `cloudflared` via [docker-compose.prod.yml](../docker-compose.prod.yml) + Cloudflare Zero Trust Tunnel & DNS).

### Remote State in Neon Object Storage & Secrets via Doppler
Secrets for local dev (`dde / dev`) and production Terraform (`dde / prd`) are managed in **Doppler** (project `dde`, configured in [doppler.yaml](../doppler.yaml)):
1. Create a small bootstrap Neon project/bucket (e.g., `tfstate`) in Neon Console → **Object Storage** and generate a scoped credential (`storage:read`, `storage:write`).
2. Populate the `prd` config in Doppler project `dde` with your Neon, GCP (`GOOGLE_CREDENTIALS`), Cloudflare, and demo user secrets. If `NEON_API_KEY` is a personal key and your Neon account belongs to an organization, also set `NEON_ORG_ID` (`org-...`, from Neon Console → Organization settings); an organization API key doesn't need it. This only affects creating the database project, not the state bucket, which uses its own `AWS_*` storage credentials.
3. Add a single GitHub Actions secret `DOPPLER_TOKEN` (a Doppler Service Token scoped to `dde / prd`).
4. To run Terraform locally with Doppler:
   ```bash
   cd infra/terraform
   doppler run --config prd -- bash -euo pipefail -c '
     printf "bucket = \"%s\"\nregion = \"%s\"\nendpoints = { s3 = \"%s\" }\n" \
       "$NEON_STATE_BUCKET" "$NEON_STATE_REGION" "$NEON_STATE_ENDPOINT" > backend.hcl
     terraform init -backend-config=backend.hcl
   '
   ```

### Runtime Secrets on the VM (GCP Secret Manager)
The VM's startup script contains no secrets. Terraform renders the runtime `.env` (Neon connection string, Artemis password, JWT signing key, demo passwords, Cloudflare tunnel token) into the Secret Manager secret `minibank-runtime-env` ([secrets.tf](../infra/terraform/secrets.tf)). Only the VM's service account (`minibank-vm-sa`) has `secretAccessor` on it. Every value in that file is single-quoted, so characters such as `$`, `#` and spaces reach the containers unchanged; the demo passwords in Doppler therefore must not contain a single quote or a newline (Terraform rejects them). At boot the VM gets a token from its metadata server, fetches the secret, and writes `/opt/minibank/.env` (mode `600`).

Prerequisites: the **Secret Manager API** is enabled, and the Terraform service account has **Secret Manager Admin** (plus the roles listed under *Automatic API Deploys* below).

After an apply that writes a new version of the secret, the **Load new runtime secrets on the VM** job in [terraform.yml](../.github/workflows/terraform.yml) loads it on the running VM, so no reboot is needed. It SSHes in the same way as the API deploy below and runs [.github/scripts/refresh-env.sh](../.github/scripts/refresh-env.sh). That script fetches the latest version into `/opt/minibank/.env` and runs `docker compose up -d`, which recreates only the containers whose settings changed. The API keeps the image it is running. If `/health/ready` does not pass within 3 minutes, the script puts the previous `.env` back and the job fails. The job is skipped when the same apply creates or replaces the VM, because a new VM fetches the latest version on its first boot. It holds a lock on the VM that it shares with the API deploy, so the two never change the stack at the same time.

Doppler changes do not start a workflow on their own. After changing a value in Doppler, run **Actions → Terraform Plan & Security Check → Run workflow** on `main` with action `apply`.

To reload by hand, re-run the startup script (or reboot the VM):
```bash
$(terraform output -raw iap_ssh_command) -- "sudo google_metadata_script_runner startup"
```
Note that this also moves the API to `:latest`.

The values are still stored (marked sensitive) in Terraform state, because Terraform generates them, so keep the Neon state bucket credentials restricted.

### Automatic API Deploys (CI → VM over IAP SSH)
Every push to `main` that rebuilds the image ends with the **Deploy API to VM** job in [ci.yml](../.github/workflows/ci.yml). It SSHes in through IAP (with the shared [run-on-vm](../.github/actions/run-on-vm/action.yml) action) and runs [.github/scripts/deploy-api.sh](../.github/scripts/deploy-api.sh). The script swaps only the `api` container to the image tagged with that commit's SHA, then waits up to 3 minutes for `/health/ready` to pass and `/version` to report that commit. If that never happens, it puts the previous image back and the job fails. If a repository variable is missing, the job fails at its first step and names it. Artemis and cloudflared keep running throughout. CI logs are public, so the job prints no container logs; SSH in to read them.

The job authenticates without any stored key. GitHub's OIDC token is exchanged through Workload Identity Federation for the `minibank-deployer` service account ([deploy.tf](../infra/terraform/deploy.tf)). Only `ci.yml` and `terraform.yml` running on `main` of this repository can use it. The account can only do OS Login (with sudo) and IAP tunnelling to `minibank-vm`. Each run adds a throwaway SSH key to its OS Login profile that expires after 15 minutes.

One-time setup:
1. Enable the **Security Token Service API** (`sts.googleapis.com`).
2. Grant the Terraform service account **IAM Workload Identity Pool Admin** and **IAP Policy Admin**.
3. After the apply that creates these resources, set the repository variables it prints (none are secret):
   ```bash
   terraform output -raw github_deploy_variables | bash
   ```
   Until `GCP_WIF_PROVIDER` is set, the deploy job is skipped.

The VM's `.env` keeps `MINIBANK_IMAGE=...:latest`, so a reboot starts the newest image published from `main`.

### Accessing the Deployed VM & Private Artemis Console
No public inbound ports are opened on GCP. Use Google IAP SSH (exact commands printed by `terraform output`):
```bash
# Tail API JSON logs
$(terraform output -raw iap_ssh_command) -- "sudo docker compose -f /opt/minibank/docker-compose.prod.yml logs -f api"

# Tunnel Artemis console to http://localhost:8161/console
$(terraform output -raw artemis_console_tunnel_command)
```

### Pull Request Plans and Applies
Opening a PR touching `infra/terraform/**`, `docker-compose.prod.yml`, or `artemis/broker.xml` automatically runs [.github/workflows/terraform.yml](../.github/workflows/terraform.yml) (`fmt`, `init`, `validate`, Trivy IaC scan, `terraform plan`) and posts a sticky plan summary comment on the PR.

Merging such a PR into `main` re-plans and **applies automatically**, as long as the plan only creates or updates resources. If it would delete or replace anything (for example a Neon project, which holds the database, or the VM, which means downtime), the run fails with the affected addresses instead of applying. Review the plan, then apply it manually via **Actions → Terraform Plan & Security Check → Run workflow** on `main` with action `apply`. That manual run applies whatever its fresh plan contains.

### Which CI jobs run
[.github/workflows/ci.yml](../.github/workflows/ci.yml) always runs the Semgrep and Trivy filesystem scans. The .NET build/test and the Docker image build/publish are skipped when a change only touches `docs/`, Markdown files, `infra/`, `docker-compose.prod.yml` or the Terraform workflow; skipped jobs count as passed for required checks. A new push to a PR cancels that PR's in-flight run.
