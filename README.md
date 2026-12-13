# MiniBank API

A mini banking REST API built with **C# / .NET 10**, **ASP.NET Core**, **PostgreSQL 16 (EF Core)**, and **Apache ActiveMQ Artemis** via **Apache NMS (AMQP 1.0)**.

MiniBank demonstrates synchronous account operations (customers, accounts, deposits, withdrawals, transaction history) alongside **asynchronous, transacted, idempotent money transfers** with durable topic consumers, dead-letter queues (DLQ), optimistic + pessimistic concurrency controls, observability, and banking-oriented DevSecOps checks.

---

## Architecture

```mermaid
flowchart LR
    Client["Client / API Consumer"] -->|POST /api/v1/transfers + Idempotency-Key| Api["MiniBank.Api (ASP.NET Core)"]
    Api -->|1. Save PENDING Transfer| Pg[("PostgreSQL 16")]
    Api -->|2. Commit, then publish TransferRequested| ReqQ[("Artemis Queue\nbank.transfers.requested")]
    Api -->|202 Accepted + reference| Client

    ReqQ -->|3. Transacted NMS Session| Proc["TransferProcessor\n(BackgroundService)"]
    Proc -->|4. SELECT FOR UPDATE in ascending ID order\nApply rules, debit/credit, COMPLETED/FAILED| Pg
    Proc -->|5. Publish event + session.Commit()| EvtT[("Artemis Topic\nbank.transfers.events")]
    ReqQ -.->|3 failed technical deliveries\nbackoff 2s x 2| Dlq[("Artemis Queue\nDLQ")]

    EvtT -->|Durable sub: notification| Notif["NotificationConsumer\n(Mock SMS/Email logs)"]
    EvtT -->|Durable sub: audit| Audit["AuditConsumer"]
    Audit -->|Insert JSONB audit row| Pg
```

### Why Apache NMS on ActiveMQ Artemis instead of RabbitMQ?

RabbitMQ is common in .NET ecosystems, and MassTransit/RabbitMQ is a solid choice for many teams. **Apache NMS (`Apache.NMS.AMQP`) on ActiveMQ Artemis was chosen deliberately here** to model standard **JMS-style messaging semantics**—queues, topics, transacted sessions, durable subscribers, exponential redelivery backoff, and dead-letter queues—natively in C#/.NET 10 over AMQP 1.0.

---

## Tech Stack

| Area | Choice |
| --- | --- |
| Language & Runtime | C# on .NET 10 (LTS) |
| Web Framework | ASP.NET Core Web API (Controllers, RFC 7807 `ProblemDetails`) |
| Messaging | `Apache.NMS.AMQP` + ActiveMQ Artemis (Queue, Durable Topic, Transacted Sessions, DLQ) |
| Database | PostgreSQL 16, EF Core + Npgsql, committed EF Core migrations |
| Validation | FluentValidation |
| Auth & Security | JWT Bearer auth, `AdminOnly` policy, service-layer ownership checks, masked logs |
| API Docs | Built-in OpenAPI (`/openapi/v1.json`) + Scalar UI (`/scalar/v1`) |
| Observability | Serilog JSON logs with `CorrelationId`, Health Checks, OpenTelemetry Prometheus `/metrics` |
| Testing | xUnit, NSubstitute, Testcontainers (PostgreSQL & Artemis), `WebApplicationFactory`, Coverlet |
| Security & CI/CD | GitHub Actions, Semgrep (custom banking rules + `p/csharp` + `p/secrets`), Trivy, GHCR |

---

## Quick Start (Docker Compose)

Everything runs in one command (PostgreSQL 16, ActiveMQ Artemis, and MiniBank API):

```bash
docker compose up --build
```

Once healthy (typically under 60 seconds):

- **API Base URL**: `http://localhost:8080/api/v1`
- **Interactive API Docs (Scalar)**: `http://localhost:8080/scalar/v1`
- **OpenAPI Spec**: `http://localhost:8080/openapi/v1.json`
- **Health Checks**: `http://localhost:8080/health/live` and `http://localhost:8080/health/ready`
- **Prometheus Metrics**: `http://localhost:8080/metrics`
- **ActiveMQ Artemis Console**: `http://localhost:8161` (`artemis` / `artemis_dev_pw` by default)

### Demo Credentials (Development / Docker Compose)

In `Development` mode, EF Core migrations run on startup and seed a demo customer (`Ama Mensah`) with two GHS accounts (`1000000001` with `10,000.00 GHS` and `1000000002` with `500.00 GHS`).

| Role | Email | Default Compose Password |
| --- | --- | --- |
| Customer | `customer@minibank.local` | `CustomerPass123!` |
| Admin | `admin@minibank.local` | `AdminPass123!` |

> Override credentials and keys via a gitignored `.env` file based on [.env.example](.env.example).

---

## Local Development (.NET 10 Locally + Infra in Docker)

To develop locally with the `.NET 10` SDK while keeping PostgreSQL and ActiveMQ Artemis in Docker:

```bash
# 1. Start only the infrastructure containers
docker compose up -d postgres artemis

# 2. Configure local secrets with dotnet user-secrets (never commit secrets)
dotnet user-secrets --project src/MiniBank.Api init
dotnet user-secrets --project src/MiniBank.Api set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=minibank;Username=minibank;Password=minibank_dev_pw"
dotnet user-secrets --project src/MiniBank.Api set "Artemis:Password" "artemis_dev_pw"
dotnet user-secrets --project src/MiniBank.Api set "Jwt:SigningKey" "your-local-dev-signing-key-at-least-32-chars"
dotnet user-secrets --project src/MiniBank.Api set "DemoUsers:CustomerPassword" "CustomerPass123!"
dotnet user-secrets --project src/MiniBank.Api set "DemoUsers:AdminPassword" "AdminPass123!"

# 3. Run the API locally
dotnet run --project src/MiniBank.Api
```

### Running Tests, Coverage & Security Scans

```bash
# Restore local tools (dotnet-ef, reportgenerator)
dotnet tool restore

# Build with warnings as errors & verify formatting
dotnet build MiniBank.sln /warnaserror
dotnet format MiniBank.sln --verify-no-changes

# Run unit + Testcontainers integration tests (requires Docker)
dotnet test MiniBank.sln --collect:"XPlat Code Coverage" --results-directory ./TestResults

# Run custom banking Semgrep rules + Trivy scan
semgrep scan --config .semgrep/banking-rules.yml --error src/
trivy fs --severity HIGH,CRITICAL --exit-code 1 .
```

---

## API Endpoints (`/api/v1`)

| Method | Path | Auth | Success | Description |
| --- | --- | --- | --- | --- |
| `POST` | `/auth/login` | Anonymous | `200` | Authenticate demo user and receive a JWT |
| `POST` | `/customers` | Authenticated | `201` | Create a customer |
| `GET` | `/customers/{id}` | Owner or Admin | `200` | Get customer profile and accounts |
| `POST` | `/accounts` | Owner or Admin | `201` | Open a 10-digit account (`GHS`, `NGN`, `XOF`, `USD`, `EUR`, `GBP`) |
| `GET` | `/accounts/{accountNumber}` | Owner or Admin | `200` | Get account balance and status |
| `POST` | `/accounts/{accountNumber}/deposits` | Owner or Admin | `201` | Synchronous deposit |
| `POST` | `/accounts/{accountNumber}/withdrawals` | Owner or Admin | `201` | Synchronous withdrawal (enforces balance + daily limit) |
| `POST` | `/transfers` | Owner or Admin | `202` | Queue an async transfer (requires `Idempotency-Key` header) |
| `GET` | `/transfers/{reference}` | Participant or Admin | `200` | Poll transfer status (`PENDING`, `COMPLETED`, `FAILED`) |
| `GET` | `/accounts/{accountNumber}/transactions?page=0&size=20` | Owner or Admin | `200` | Paged transaction history, newest first |
| `PATCH` | `/accounts/{accountNumber}/status` | `AdminOnly` | `200` | Freeze, reactivate, or permanently close an account |

### Example Transfer Flow

```bash
# 1. Login
TOKEN=$(curl -s -X POST http://localhost:8080/api/v1/auth/login \
  -H "Content-Type: application/json" \
  -d '{"email":"customer@minibank.local","password":"CustomerPass123!"}' | jq -r '.accessToken')

# 2. Submit async transfer (idempotent)
curl -i -X POST http://localhost:8080/api/v1/transfers \
  -H "Authorization: Bearer $TOKEN" \
  -H "Idempotency-Key: 7f1c2a9e-4b1d-4c55-9d1e-2b3a4c5d6e7f" \
  -H "Content-Type: application/json" \
  -d '{"sourceAccount":"1000000001","targetAccount":"1000000002","amount":"250.00","currency":"GHS","narration":"Rent"}'

# 3. Poll transfer status
curl -s http://localhost:8080/api/v1/transfers/<REFERENCE> \
  -H "Authorization: Bearer $TOKEN" | jq
```

### Testing with Postman

A ready-to-run Postman v2.1 collection and two environments are included in `postman/`:
- `postman/MiniBank.postman_collection.json`
- `postman/MiniBank.Local.postman_environment.json` (`http://localhost:5244` for local `dotnet run`)
- `postman/MiniBank.Docker.postman_environment.json` (`http://localhost:8080` for Docker Compose)

Import the collection + environment in Postman, select the environment, and click **Run collection** to execute all 29 requests with automated assertions, automatic JWT extraction, `X-Correlation-Id` headers, idempotency replay, async transfer polling, and RBAC checks. Or run via CLI with Newman:

```bash
npx newman run postman/MiniBank.postman_collection.json -e postman/MiniBank.Local.postman_environment.json
```

---

## Banking Safeguards & Security

- **Exact Monetary Arithmetic**: All money fields use `decimal` in C# and `NUMERIC(19,2)` in PostgreSQL (enforced by custom Semgrep rule `minibank-no-floating-point-money`).
- **Business Rules**: `INVALID_AMOUNT`, `ACCOUNT_NOT_ACTIVE`, `SAME_ACCOUNT`, `CURRENCY_MISMATCH`, `INSUFFICIENT_FUNDS`, and `DAILY_LIMIT_EXCEEDED` (5,000.00/day UTC outgoing cap).
- **Concurrency & Deadlock Prevention**: `TransferProcessor` locks source and target rows using parameterized `SELECT ... FOR UPDATE` in deterministic ascending UUID order; accounts also carry an EF Core `version` concurrency token.
- **Data Protection**: Account numbers are masked as `******0002` in logs and audit event payloads; tokens, passwords, and raw request bodies are never logged (enforced by [.semgrep/banking-rules.yml](.semgrep/banking-rules.yml)).
- **Operations**: See [docs/RUNBOOK.md](docs/RUNBOOK.md) for DLQ inspection and stuck-transfer replay procedures.
- **Cloud Deployment (Terraform)**: See [docs/DEPLOY_GCP_NEON.md](docs/DEPLOY_GCP_NEON.md) to provision Neon PostgreSQL 16 + GCP Always Free `e2-micro` + Cloudflare Tunnel with zero open public inbound ports.
