# MiniBank Operations Runbook

Quick reference for monitoring MiniBank API, inspecting Dead-Letter Queue (DLQ) messages in ActiveMQ Artemis, and safely replaying stuck transfers.

---

## 1. Health & Metrics Checks

- **Liveness**: `GET /health/live` — confirms the ASP.NET Core process is responsive.
- **Readiness**: `GET /health/ready` — verifies live connectivity to **PostgreSQL** and **ActiveMQ Artemis**.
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
