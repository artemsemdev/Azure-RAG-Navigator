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

run "container_foundation" {
  command = plan

  assert {
    condition = (
      azurerm_container_registry.target.sku == "Premium" &&
      !azurerm_container_registry.target.admin_enabled &&
      !azurerm_container_registry.target.anonymous_pull_enabled &&
      !azurerm_container_registry.target.public_network_access_enabled &&
      one(azurerm_private_endpoint.registry.private_service_connection).subresource_names == tolist(["registry"])
    )
    error_message = "The registry must use a private endpoint and managed identities."
  }

  assert {
    condition = (
      one(azurerm_container_app_environment.target.workload_profile).workload_profile_type == "Consumption" &&
      one(azurerm_subnet.container_apps.delegation).service_delegation[0].name == "Microsoft.App/environments"
    )
    error_message = "The Container Apps environment must use a delegated workload profiles subnet."
  }

  assert {
    condition = (
      keys(azurerm_role_assignment.container_pull) == keys(azurerm_user_assigned_identity.container) &&
      alltrue([for role in azurerm_role_assignment.container_pull : role.role_definition_name == "AcrPull"])
    )
    error_message = "All container identities need the same pull-only registry role."
  }

  assert {
    condition = (
      toset(keys(azurerm_role_assignment.container_search)) == toset(["knowledge", "knowledge-ingest"]) &&
      azurerm_role_assignment.container_search["knowledge"].role_definition_name == "Search Index Data Reader" &&
      azurerm_role_assignment.container_search["knowledge-ingest"].role_definition_name == "Search Index Data Contributor"
    )
    error_message = "Only Knowledge may access Search, with query and ingestion roles separated."
  }

  assert {
    condition = (
      toset(keys(azurerm_role_assignment.container_model_user)) == toset(["agent", "knowledge", "knowledge-ingest"]) &&
      alltrue([for role in azurerm_role_assignment.container_model_user : role.role_definition_name == "Cognitive Services OpenAI User"])
    )
    error_message = "Only Agent and Knowledge may call Azure OpenAI."
  }
}
