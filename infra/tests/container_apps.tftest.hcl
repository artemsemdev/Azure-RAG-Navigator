mock_provider "azurerm" {}

variables {
  caller_context_key_expires_at = "2027-03-09T00:00:00Z"
  azure_tenant_id               = "00000000-0000-4000-8000-000000000002"
  postgres_admin_group = {
    name      = "Fixture database operators"
    object_id = "00000000-0000-4000-8000-000000000001"
  }
  release_image_digests = {
    web       = "sha256:0000000000000000000000000000000000000000000000000000000000000000"
    agent     = "sha256:1111111111111111111111111111111111111111111111111111111111111111"
    knowledge = "sha256:2222222222222222222222222222222222222222222222222222222222222222"
  }
}

run "only_web_is_public" {
  command = plan

  assert {
    condition = (
      toset(keys(azurerm_container_app.target)) == toset(["web", "agent", "knowledge", "knowledge-ingest"]) &&
      toset([for name, app in azurerm_container_app.target : name if one(app.ingress).external_enabled]) == toset(["web"]) &&
      alltrue([for app in azurerm_container_app.target : !one(app.ingress).allow_insecure_connections])
    )
    error_message = "Exactly Web may accept external traffic, and all ingress must enforce HTTPS."
  }

  assert {
    condition = alltrue([
      for app in azurerm_container_app.target : one(app.identity).type == "UserAssigned" &&
      one(one(app.template).container).liveness_probe[0].path == "/health" &&
      one(one(app.template).container).readiness_probe[0].path == "/health"
    ])
    error_message = "All apps need a dedicated identity and health probes."
  }
}
