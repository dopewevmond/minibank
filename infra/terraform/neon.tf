resource "neon_project" "minibank" {
  name       = "${var.project_name}-pg16"
  pg_version = 16
  region_id  = var.neon_region_id

  # Provider default is 86400 (24h); the Neon Free plan caps point-in-time restore history at 6h.
  history_retention_seconds = 21600
  org_id                    = var.neon_org_id != "" ? var.neon_org_id : null

  branch {
    name          = "main"
    database_name = "minibank"
    role_name     = "minibank"
  }
}

locals {
  # Npgsql connection string with TLS enforced for Neon PostgreSQL
  neon_npgsql_connection_string = "Host=${neon_project.minibank.database_host};Port=5432;Database=${neon_project.minibank.database_name};Username=${neon_project.minibank.database_user};Password=${neon_project.minibank.database_password};SSL Mode=Require"
}
