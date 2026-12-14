# Runtime secrets for the VM live in GCP Secret Manager, not in instance metadata.
# The VM fetches them at boot using its own service account identity, so no
# credential or secret value is ever passed through the startup script.
# Note: the values are still recorded (as sensitive) in Terraform state, because
# Terraform generates them (Neon, random_password, Cloudflare tunnel token).

locals {
  minibank_env_file = templatefile("${path.module}/templates/minibank.env.tftpl", {
    minibank_image          = var.minibank_image
    neon_connection_string  = local.neon_npgsql_connection_string
    artemis_password        = random_password.artemis_password.result
    jwt_signing_key         = random_password.jwt_signing_key.result
    demo_customer_password  = var.demo_customer_password
    demo_admin_password     = var.demo_admin_password
    cloudflare_tunnel_token = data.cloudflare_zero_trust_tunnel_cloudflared_token.minibank.token
    openapi_enabled         = tostring(var.enable_open_api)
    database_auto_migrate   = tostring(var.enable_auto_migrate)
    database_seed_demo_data = tostring(var.enable_demo_seeding)
  })
}

resource "google_secret_manager_secret" "minibank_env" {
  secret_id = "${var.project_name}-runtime-env"

  replication {
    auto {}
  }
}

resource "google_secret_manager_secret_version" "minibank_env" {
  secret      = google_secret_manager_secret.minibank_env.id
  secret_data = local.minibank_env_file
}

# Only the VM's service account can read this one secret.
resource "google_secret_manager_secret_iam_member" "minibank_vm_env_access" {
  project   = google_secret_manager_secret.minibank_env.project
  secret_id = google_secret_manager_secret.minibank_env.secret_id
  role      = "roles/secretmanager.secretAccessor"
  member    = google_service_account.minibank_vm.member
}
