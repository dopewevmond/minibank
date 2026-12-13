resource "random_password" "jwt_signing_key" {
  length  = 48
  special = false
}

resource "random_password" "artemis_password" {
  length  = 24
  special = false
}

resource "google_compute_network" "minibank" {
  name                    = "${var.project_name}-vpc"
  auto_create_subnetworks = false
}

resource "google_compute_subnetwork" "minibank" {
  name                     = "${var.project_name}-subnet"
  ip_cidr_range            = "10.10.0.0/24"
  region                   = var.gcp_region
  network                  = google_compute_network.minibank.id
  private_ip_google_access = true
}

# Zero public inbound HTTP/HTTPS/DB/Broker ports are opened.
# Only Google Identity-Aware Proxy (IAP) SSH is allowed for secure admin access.
resource "google_compute_firewall" "allow_iap_ssh" {
  name    = "${var.project_name}-allow-iap-ssh"
  network = google_compute_network.minibank.name

  direction = "INGRESS"
  priority  = 1000

  allow {
    protocol = "tcp"
    ports    = ["22"]
  }

  # Official Google Cloud IAP IPv4 range for TCP forwarding
  source_ranges = ["35.235.240.0/20"]
  target_tags   = ["${var.project_name}-vm"]
}

resource "google_service_account" "minibank_vm" {
  account_id   = "${var.project_name}-vm-sa"
  display_name = "MiniBank GCE VM Service Account (Least Privilege)"
}

resource "google_compute_instance" "minibank" {
  name         = "${var.project_name}-vm"
  machine_type = "e2-micro"
  zone         = local.gcp_zone
  tags         = ["${var.project_name}-vm"]

  allow_stopping_for_update = true

  boot_disk {
    initialize_params {
      image = "ubuntu-os-cloud/ubuntu-2404-lts-amd64"
      size  = 30
      type  = "pd-standard"
    }
  }

  network_interface {
    subnetwork = google_compute_subnetwork.minibank.id

    # Ephemeral IPv4 for outbound egress (Docker/GHCR/Neon/Cloudflare) without $32/mo Cloud NAT.
    # No inbound firewall rules are open on this IP; all HTTP traffic arrives via Cloudflare Tunnel.
    # trivy:ignore:AVD-GCP-0031
    access_config {
      network_tier = "STANDARD"
    }
  }

  shielded_instance_config {
    enable_secure_boot          = true
    enable_vtpm                 = true
    enable_integrity_monitoring = true
  }

  metadata = {
    enable-oslogin         = "TRUE"
    block-project-ssh-keys = "true"
  }

  metadata_startup_script = templatefile("${path.module}/templates/startup.sh.tftpl", {
    docker_compose_prod     = file("${path.module}/../../docker-compose.prod.yml")
    artemis_broker_xml      = file("${path.module}/../../artemis/broker.xml")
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

  service_account {
    email  = google_service_account.minibank_vm.email
    scopes = ["https://www.googleapis.com/auth/logging.write"]
  }
}
