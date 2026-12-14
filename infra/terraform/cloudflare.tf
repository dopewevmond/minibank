resource "cloudflare_zero_trust_tunnel_cloudflared" "minibank" {
  account_id = var.cloudflare_account_id
  name       = "${var.project_name}-gcp-tunnel"
  config_src = "cloudflare"
}

data "cloudflare_zero_trust_tunnel_cloudflared_token" "minibank" {
  account_id = var.cloudflare_account_id
  tunnel_id  = cloudflare_zero_trust_tunnel_cloudflared.minibank.id
}

resource "cloudflare_zero_trust_tunnel_cloudflared_config" "minibank" {
  account_id = var.cloudflare_account_id
  tunnel_id  = cloudflare_zero_trust_tunnel_cloudflared.minibank.id

  config = {
    ingress = [
      {
        hostname = local.api_hostname
        service  = "http://api:8080"
        origin_request = {
          connect_timeout = 30
        }
      },
      {
        service = "http_status:404"
      }
    ]
  }
}

resource "cloudflare_dns_record" "minibank_api" {
  zone_id = var.cloudflare_zone_id
  name    = local.api_hostname # fully qualified; Cloudflare stores the FQDN, so a relative name drifts
  type    = "CNAME"
  content = "${cloudflare_zero_trust_tunnel_cloudflared.minibank.id}.cfargotunnel.com"
  ttl     = 1
  proxied = true
  comment = "Managed by Terraform: MiniBank API via Cloudflare Tunnel"
}
