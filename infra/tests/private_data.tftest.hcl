mock_provider "azurerm" {}

override_resource {
  target          = azurerm_user_assigned_identity.container["agent"]
  override_during = plan
  values = {
    principal_id = "00000000-0000-4000-8000-000000000003"
    id           = "/subscriptions/00000000-0000-4000-8000-000000000001/resourceGroups/rg-fixture/providers/Microsoft.ManagedIdentity/userAssignedIdentities/id-fixture-agent"
  }
}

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

run "private_data_plane" {
  command = plan

  assert {
    condition = (
      one(azurerm_postgresql_flexible_server.target.authentication).active_directory_auth_enabled &&
      !one(azurerm_postgresql_flexible_server.target.authentication).password_auth_enabled &&
      !azurerm_postgresql_flexible_server.target.public_network_access_enabled &&
      azurerm_postgresql_flexible_server.target.backup_retention_days == 14
    )
    error_message = "PostgreSQL must be private, Entra-only, and have the target backup window."
  }

  assert {
    condition = (
      terraform_data.agent_database_principal.input.database == "checkpoints" &&
      terraform_data.agent_database_principal.input.name == azurerm_user_assigned_identity.container["agent"].name &&
      terraform_data.agent_database_principal.input.oid == "00000000-0000-4000-8000-000000000003" &&
      strcontains(terraform_data.agent_database_principal.input.sql, "'service', false, false") &&
      azurerm_postgresql_flexible_server_active_directory_administrator.operators.principal_type == "Group"
    )
    error_message = "Agent must have a non-admin Entra principal for the checkpoints database."
  }

  assert {
    condition = (
      azurerm_key_vault.runtime.rbac_authorization_enabled &&
      azurerm_key_vault.runtime.purge_protection_enabled &&
      !azurerm_key_vault.runtime.public_network_access_enabled &&
      azurerm_key_vault_key.caller_context.key_type == "EC-HSM"
    )
    error_message = "The signing key must stay in the private RBAC-protected vault."
  }

  assert {
    condition = (
      toset([for value in one(one(azurerm_container_app.target["agent"].template).container).env : value.secret_name if value.secret_name != null && value.secret_name != ""]) ==
      toset(["langfuse-public-key", "langfuse-secret-key", "langfuse-mask-salt"])
    )
    error_message = "Langfuse credential settings must use named Key Vault-backed secrets."
  }
}
