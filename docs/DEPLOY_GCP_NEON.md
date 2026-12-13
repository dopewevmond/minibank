# Deploying MiniBank with Terraform (Neon + GCP + Cloudflare Tunnel)

This guide deploys MiniBank using Infrastructure as Code ([infra/terraform/](../infra/terraform/)):

- **Neon PostgreSQL 16 (Free Tier)** — managed serverless Postgres with TLS (`SSL Mode=Require`).
- **GCP Always Free `e2-micro` (`us-east1`)** — runs **ActiveMQ Artemis** (heap tuned to `256m`), **MiniBank.Api** (`.NET 10`), and **Cloudflare Tunnel (`cloudflared`)** via [docker-compose.prod.yml](../docker-compose.prod.yml).
- **Cloudflare Zero Trust Tunnel + DNS** — exposes `https://<subdomain>.<yourdomain>` over HTTPS with **zero open public inbound firewall ports** on GCP.

> **Cost note**: Neon Free Tier, GCP `e2-micro` (`us-east1`/`us-central1`/`us-west1` + 30 GB `pd-standard`), and Cloudflare Tunnel are `$0/mo`. The VM uses an ephemeral IPv4 for outbound egress to Neon/GHCR/Cloudflare (~`$3.65/mo` on GCP, much cheaper than a `$32/mo` Cloud NAT).

---

## 1. Prerequisites

1. **Container image published**: Push this repo to GitHub so [.github/workflows/ci.yml](../.github/workflows/ci.yml) builds and pushes `ghcr.io/<user>/<repo>/minibank-api:latest` (set the GHCR package visibility to **Public** so the VM can pull it without credentials).
2. **Google Cloud**:
   - A GCP project with the **Compute Engine API** enabled (`gcloud services enable compute.googleapis.com`).
   - Authenticated locally: `gcloud auth application-default login`.
3. **Neon**:
   - Create an API key at [Neon Console → Account Settings → API Keys](https://console.neon.tech/app/settings/api-keys).
4. **Cloudflare**:
   - Your domain added to Cloudflare DNS.
   - Note your **Account ID** and **Zone ID** (visible on the domain overview page).
   - Create an API Token with **Account → Cloudflare Tunnel → Edit** and **Zone → DNS → Edit**.

---

## 2. Configure & Apply Terraform

```bash
cd infra/terraform
cp terraform.tfvars.example terraform.tfvars
# Edit terraform.tfvars with your GCP project, Cloudflare IDs, domain, GHCR image, and demo passwords

export NEON_API_KEY="your-neon-api-key"
export CLOUDFLARE_API_TOKEN="your-cloudflare-api-token"

terraform init
terraform plan
terraform apply
```

Terraform will output:
- `api_url` (`https://minibank.yourdomain.com`)
- `scalar_docs_url` (`https://minibank.yourdomain.com/scalar/v1`)
- `health_ready_url` (`https://minibank.yourdomain.com/health/ready`)
- `iap_ssh_command` and `artemis_console_tunnel_command`

Give the VM ~2 minutes after `terraform apply` to finish installing Docker and pulling images, then verify:

```bash
curl -s https://minibank.yourdomain.com/health/ready
```

---

## 3. Inspecting Logs & the Artemis DLQ Console

Port `22` is only reachable via Google Identity-Aware Proxy (IAP), and the Artemis web console binds strictly to `127.0.0.1:8161`:

```bash
# SSH into the VM and inspect Serilog JSON logs
$(terraform output -raw iap_ssh_command) -- "sudo docker compose -f /opt/minibank/docker-compose.prod.yml logs -f api"

# Tunnel ActiveMQ Artemis console to http://localhost:8161/console
$(terraform output -raw artemis_console_tunnel_command)
```

---

## 4. Updating the Deployed API Image

After pushing new code to `main` (and CI pushes a new GHCR image):

```bash
$(terraform output -raw iap_ssh_command) -- "cd /opt/minibank && sudo docker compose -f docker-compose.prod.yml pull api && sudo docker compose -f docker-compose.prod.yml up -d api"
```

---

## 5. Tear Down Everything

To delete the GCP VM, VPC, Neon database project, Cloudflare Tunnel, and DNS record cleanly:

```bash
cd infra/terraform
terraform destroy
```
