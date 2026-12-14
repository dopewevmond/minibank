# GitHub Actions deploys each new API image to the VM over IAP SSH (see the `deploy` job in
# .github/workflows/ci.yml). It runs as a dedicated service account that can do nothing but log
# in to this one VM, and it holds no key: GitHub's OIDC token is exchanged through Workload
# Identity Federation, and only the CI workflow running on this repository's main branch can
# use it.

locals {
  github_ci_workflow_ref = "${var.github_repository}/.github/workflows/ci.yml@refs/heads/main"
}

resource "google_service_account" "github_deployer" {
  account_id   = "${var.project_name}-deployer"
  display_name = "MiniBank GitHub Actions deployer (IAP SSH to the VM only)"
}

resource "google_iam_workload_identity_pool" "github" {
  workload_identity_pool_id = "${var.project_name}-github"
  display_name              = "GitHub Actions"
}

resource "google_iam_workload_identity_pool_provider" "github" {
  workload_identity_pool_id          = google_iam_workload_identity_pool.github.workload_identity_pool_id
  workload_identity_pool_provider_id = "github-oidc"
  display_name                       = "GitHub Actions OIDC"

  attribute_mapping = {
    "google.subject"          = "assertion.sub"
    "attribute.repository_id" = "assertion.repository_id"
  }

  # The numeric repository ID survives renames and can't be claimed by a look-alike repo.
  # PR runs carry a refs/pull/... ref, so they are rejected here as well.
  attribute_condition = "assertion.repository_id == '${var.github_repository_id}' && assertion.job_workflow_ref == '${local.github_ci_workflow_ref}'"

  oidc {
    issuer_uri = "https://token.actions.githubusercontent.com"
  }
}

resource "google_service_account_iam_member" "github_deployer_wif" {
  service_account_id = google_service_account.github_deployer.name
  role               = "roles/iam.workloadIdentityUser"
  member             = "principalSet://iam.googleapis.com/${google_iam_workload_identity_pool.github.name}/attribute.repository_id/${var.github_repository_id}"
}

# OS Login with sudo (Docker needs root) on this instance only; the role also carries the
# compute.instances.get that `gcloud compute start-iap-tunnel` needs.
resource "google_compute_instance_iam_member" "github_deployer_os_admin_login" {
  instance_name = google_compute_instance.minibank.name
  zone          = local.gcp_zone
  role          = "roles/compute.osAdminLogin"
  member        = google_service_account.github_deployer.member
}

# IAP TCP forwarding to port 22 of this instance only.
resource "google_iap_tunnel_instance_iam_member" "github_deployer_tunnel" {
  instance = google_compute_instance.minibank.name
  zone     = local.gcp_zone
  role     = "roles/iap.tunnelResourceAccessor"
  member   = google_service_account.github_deployer.member
}

# OS Login requires actAs on the service account the VM runs as.
resource "google_service_account_iam_member" "github_deployer_act_as_vm" {
  service_account_id = google_service_account.minibank_vm.name
  role               = "roles/iam.serviceAccountUser"
  member             = google_service_account.github_deployer.member
}
