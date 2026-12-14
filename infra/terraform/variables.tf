variable "project_name" {
  description = "Short prefix for GCP, Neon, and Cloudflare resource names."
  type        = string
  default     = "minibank"
}

variable "gcp_project_id" {
  description = "Google Cloud project ID."
  type        = string
}

variable "gcp_region" {
  description = "GCP region. Use us-east1, us-central1, or us-west1 for Always Free e2-micro eligibility."
  type        = string
  default     = "us-east1"

  validation {
    condition     = contains(["us-east1", "us-central1", "us-west1"], var.gcp_region)
    error_message = "To stay within GCP Always Free e2-micro eligibility, gcp_region must be us-east1, us-central1, or us-west1."
  }
}

variable "gcp_zone_suffix" {
  description = "Zone letter within gcp_region (e.g., b -> us-east1-b)."
  type        = string
  default     = "b"
}

variable "neon_api_key" {
  description = "Neon API key (optional if NEON_API_KEY environment variable is set)."
  type        = string
  default     = ""
  sensitive   = true
}

variable "neon_org_id" {
  description = "Neon organization ID (org-...) to create the project in. Required when NEON_API_KEY is a personal key on an account that belongs to an organization; leave empty for an organization API key."
  type        = string
  default     = ""
}

variable "neon_region_id" {
  description = "Neon region ID (aws-us-east-1 sits close to GCP us-east1 for low database latency)."
  type        = string
  default     = "aws-us-east-1"
}

variable "cloudflare_api_token" {
  description = "Cloudflare API token with Account:Cloudflare Tunnel:Edit and Zone:DNS:Edit (optional if CLOUDFLARE_API_TOKEN env var is set)."
  type        = string
  default     = ""
  sensitive   = true
}

variable "cloudflare_account_id" {
  description = "Cloudflare Account ID."
  type        = string
}

variable "cloudflare_zone_id" {
  description = "Cloudflare Zone ID for your domain."
  type        = string
}

variable "domain_name" {
  description = "Root Cloudflare domain (e.g., example.com)."
  type        = string
}

variable "api_subdomain" {
  description = "Subdomain to expose MiniBank API on (e.g., minibank -> minibank.example.com)."
  type        = string
  default     = "minibank"
}

variable "minibank_image" {
  description = "Container image URI pushed by GitHub Actions (e.g., ghcr.io/<user>/<repo>/minibank-api:latest)."
  type        = string
}

variable "demo_customer_password" {
  description = "Password for the demo Customer login account."
  type        = string
  sensitive   = true

  # The VM's .env single-quotes every value (so `$`, `#` and spaces stay literal), and Docker
  # Compose has no escape for a quote inside single quotes.
  validation {
    condition     = !strcontains(var.demo_customer_password, "'") && !strcontains(var.demo_customer_password, "\n")
    error_message = "demo_customer_password must not contain a single quote (') or a newline."
  }
}

variable "demo_admin_password" {
  description = "Password for the demo Admin login account."
  type        = string
  sensitive   = true

  # The VM's .env single-quotes every value (so `$`, `#` and spaces stay literal), and Docker
  # Compose has no escape for a quote inside single quotes.
  validation {
    condition     = !strcontains(var.demo_admin_password, "'") && !strcontains(var.demo_admin_password, "\n")
    error_message = "demo_admin_password must not contain a single quote (') or a newline."
  }
}

variable "enable_open_api" {
  description = "Expose /openapi/v1.json and /scalar/v1 on the deployed API."
  type        = bool
  default     = true
}

variable "enable_auto_migrate" {
  description = "Apply EF Core migrations automatically on API startup against Neon."
  type        = bool
  default     = true
}

variable "enable_demo_seeding" {
  description = "Seed demo customer and accounts (1000000001, 1000000002) on startup."
  type        = bool
  default     = true
}

variable "github_repository" {
  description = "GitHub repository (owner/name) whose CI workflow may deploy to the VM. CI sets it from GITHUB_REPOSITORY."
  type        = string
}

variable "github_repository_id" {
  description = "Numeric GitHub repository ID (rename-proof) checked by Workload Identity Federation. CI sets it from GITHUB_REPOSITORY_ID."
  type        = string

  validation {
    condition     = can(regex("^[0-9]+$", var.github_repository_id))
    error_message = "github_repository_id must be the numeric repository ID, not the owner/name."
  }
}

locals {
  gcp_zone     = "${var.gcp_region}-${var.gcp_zone_suffix}"
  api_hostname = "${var.api_subdomain}.${var.domain_name}"
}
