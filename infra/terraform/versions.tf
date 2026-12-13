terraform {
  required_version = ">= 1.6.0"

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
