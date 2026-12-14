output "api_url" {
  description = "Public HTTPS base URL served through Cloudflare Tunnel."
  value       = "https://${local.api_hostname}"
}

output "scalar_docs_url" {
  description = "Interactive Scalar OpenAPI UI URL."
  value       = "https://${local.api_hostname}/scalar/v1"
}

output "health_ready_url" {
  description = "Readiness check URL (verifies Neon PostgreSQL + ActiveMQ Artemis)."
  value       = "https://${local.api_hostname}/health/ready"
}

output "neon_project_id" {
  description = "Provisioned Neon PostgreSQL 16 project ID."
  value       = neon_project.minibank.id
}

output "neon_database_host" {
  description = "Neon PostgreSQL host."
  value       = neon_project.minibank.database_host
}

output "neon_connection_string" {
  description = "Npgsql connection string for Neon (use for manual dotnet ef database update if AutoMigrate is disabled)."
  value       = local.neon_npgsql_connection_string
  sensitive   = true
}

output "gcp_instance_name" {
  description = "GCP Always Free e2-micro instance name."
  value       = google_compute_instance.minibank.name
}

output "gcp_zone" {
  description = "GCP zone where the VM is deployed."
  value       = local.gcp_zone
}

output "iap_ssh_command" {
  description = "Command to SSH into the VM securely via Google IAP (no public port 22)."
  value       = "gcloud compute ssh ${google_compute_instance.minibank.name} --zone=${local.gcp_zone} --project=${var.gcp_project_id} --tunnel-through-iap"
}

output "artemis_console_tunnel_command" {
  description = "Command to port-forward the private ActiveMQ Artemis DLQ console to http://localhost:8161/console."
  value       = "gcloud compute ssh ${google_compute_instance.minibank.name} --zone=${local.gcp_zone} --project=${var.gcp_project_id} --tunnel-through-iap -- -L 8161:127.0.0.1:8161"
}

output "runtime_env_secret" {
  description = "Secret Manager secret holding the VM's runtime .env (fetched by the VM at boot)."
  value       = google_secret_manager_secret.minibank_env.id
}

output "github_deploy_variables" {
  description = "Run these once (after the first apply) so the CI deploy job can reach the VM. None of the values are secret."
  value       = <<-EOT
    gh variable set GCP_WIF_PROVIDER --body "${google_iam_workload_identity_pool_provider.github.name}"
    gh variable set GCP_DEPLOYER_SA --body "${google_service_account.github_deployer.email}"
    gh variable set GCP_VM_NAME --body "${google_compute_instance.minibank.name}"
    gh variable set GCP_VM_ZONE --body "${local.gcp_zone}"
  EOT
}
