terraform {
  required_version = ">= 1.10.0"

  # Remote state stored in Neon Object Storage (S3-compatible, branch-aware, native S3 lockfile).
  # Supply bucket, region, and endpoints.s3 via -backend-config=backend.hcl or CI env vars.
  backend "s3" {
    key                         = "minibank/terraform.tfstate"
    use_path_style              = true
    use_lockfile                = true
    skip_credentials_validation = true
    skip_region_validation      = true
    skip_requesting_account_id  = true
    skip_metadata_api_check     = true
  }

  required_providers {
    google = {
      source  = "hashicorp/google"
      version = "~> 6.0"
    }
    neon = {
      source  = "kislerdm/neon"
      version = "~> 0.18.0"
    }
    cloudflare = {
      source  = "cloudflare/cloudflare"
      version = "~> 5.0"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.6"
    }
  }
}

provider "google" {
  project = var.gcp_project_id
  region  = var.gcp_region
  zone    = local.gcp_zone
}

# Reads NEON_API_KEY from environment variable (recommended) or var.neon_api_key
provider "neon" {
  api_key = var.neon_api_key != "" ? var.neon_api_key : null
}

# Reads CLOUDFLARE_API_TOKEN from environment variable (recommended) or var.cloudflare_api_token
provider "cloudflare" {
  api_token = var.cloudflare_api_token != "" ? var.cloudflare_api_token : null
}
