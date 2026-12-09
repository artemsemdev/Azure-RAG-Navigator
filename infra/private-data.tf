variable "azure_tenant_id" {
  description = "Microsoft Entra tenant ID for the target services."
  type        = string
}

variable "postgres_admin_group" {
  description = "Entra group that bootstraps the target PostgreSQL roles."
  type = object({
    object_id = string
    name      = string
  })
}

resource "azurerm_subnet" "postgres" {
  name                 = "postgres"
  resource_group_name  = azurerm_resource_group.main.name
  virtual_network_name = azurerm_virtual_network.target.name
  address_prefixes     = ["10.42.2.0/24"]

  delegation {
    name = "postgres"
    service_delegation {
      name    = "Microsoft.DBforPostgreSQL/flexibleServers"
      actions = ["Microsoft.Network/virtualNetworks/subnets/join/action"]
    }
  }
}

resource "azurerm_private_dns_zone" "postgres" {
  name                = "${var.project}-${var.environment}.postgres.database.azure.com"
  resource_group_name = azurerm_resource_group.main.name
  tags                = local.tags
}

resource "azurerm_private_dns_zone_virtual_network_link" "postgres" {
  name                  = "postgres-target"
  resource_group_name   = azurerm_resource_group.main.name
  private_dns_zone_name = azurerm_private_dns_zone.postgres.name
  virtual_network_id    = azurerm_virtual_network.target.id
  registration_enabled  = false
  tags                  = local.tags
}

resource "azurerm_postgresql_flexible_server" "target" {
  #checkov:skip=CKV_AZURE_136: The single-region target uses a 14-day recovery window. Cross-region recovery is outside the target topology.
  #checkov:skip=CKV2_AZURE_57: VNet integration and delegated subnet provide private access. The server uses this supported mode instead of a separate private endpoint.
  name                          = "psql-${var.project}-${var.environment}"
  resource_group_name           = azurerm_resource_group.main.name
  location                      = azurerm_resource_group.main.location
  version                       = "17"
  sku_name                      = "GP_Standard_D2s_v3"
  storage_mb                    = 32768
  auto_grow_enabled             = true
  backup_retention_days         = 14
  public_network_access_enabled = false
  delegated_subnet_id           = azurerm_subnet.postgres.id
  private_dns_zone_id           = azurerm_private_dns_zone.postgres.id
  tags                          = local.tags

  authentication {
    active_directory_auth_enabled = true
    password_auth_enabled         = false
    tenant_id                     = var.azure_tenant_id
  }

  depends_on = [azurerm_private_dns_zone_virtual_network_link.postgres]
}

resource "azurerm_postgresql_flexible_server_active_directory_administrator" "operators" {
  server_name         = azurerm_postgresql_flexible_server.target.name
  resource_group_name = azurerm_resource_group.main.name
  tenant_id           = var.azure_tenant_id
  object_id           = var.postgres_admin_group.object_id
  principal_name      = var.postgres_admin_group.name
  principal_type      = "Group"
}

resource "azurerm_postgresql_flexible_server_database" "checkpoints" {
  name      = "checkpoints"
  server_id = azurerm_postgresql_flexible_server.target.id
  charset   = "UTF8"
  collation = "en_US.utf8"
}

resource "terraform_data" "agent_database_principal" {
  input = {
    database = azurerm_postgresql_flexible_server_database.checkpoints.name
    name     = azurerm_user_assigned_identity.container["agent"].name
    oid      = azurerm_user_assigned_identity.container["agent"].principal_id
    sql = templatefile("${path.module}/postgres-agent-principal.sql.tftpl", {
      role = azurerm_user_assigned_identity.container["agent"].name
      oid  = azurerm_user_assigned_identity.container["agent"].principal_id
    })
  }
}

resource "azurerm_key_vault" "runtime" {
  name                          = "kv-${substr(var.project, 0, 12)}-${var.environment}"
  resource_group_name           = azurerm_resource_group.main.name
  location                      = azurerm_resource_group.main.location
  tenant_id                     = var.azure_tenant_id
  sku_name                      = "premium"
  rbac_authorization_enabled    = true
  purge_protection_enabled      = true
  soft_delete_retention_days    = 90
  public_network_access_enabled = false
  tags                          = local.tags

  network_acls {
    bypass         = "None"
    default_action = "Deny"
  }
}

locals {
  data_private_endpoints = {
    vault = {
      resource = azurerm_key_vault.runtime.id
      group    = "vault"
      dns      = "privatelink.vaultcore.azure.net"
    }
    openai = {
      resource = module.openai.account_id
      group    = "account"
      dns      = "privatelink.openai.azure.com"
    }
    search = {
      resource = module.search.service_id
      group    = "searchService"
      dns      = "privatelink.search.windows.net"
    }
  }
}

resource "azurerm_private_dns_zone" "data" {
  for_each = local.data_private_endpoints

  name                = each.value.dns
  resource_group_name = azurerm_resource_group.main.name
  tags                = local.tags
}

resource "azurerm_private_dns_zone_virtual_network_link" "data" {
  for_each = local.data_private_endpoints

  name                  = "${each.key}-target"
  resource_group_name   = azurerm_resource_group.main.name
  private_dns_zone_name = azurerm_private_dns_zone.data[each.key].name
  virtual_network_id    = azurerm_virtual_network.target.id
  registration_enabled  = false
  tags                  = local.tags
}

resource "azurerm_private_endpoint" "data" {
  for_each = local.data_private_endpoints

  name                = "pe-${each.key}"
  location            = azurerm_resource_group.main.location
  resource_group_name = azurerm_resource_group.main.name
  subnet_id           = azurerm_subnet.private_endpoints.id
  tags                = local.tags

  private_service_connection {
    name                           = each.key
    private_connection_resource_id = each.value.resource
    subresource_names              = [each.value.group]
    is_manual_connection           = false
  }

  private_dns_zone_group {
    name                 = each.key
    private_dns_zone_ids = [azurerm_private_dns_zone.data[each.key].id]
  }
}

variable "caller_context_key_expires_at" {
  description = "RFC 3339 expiry for the initial signing key version. Key Vault sets a 90-day lifetime on rotations."
  type        = string

  validation {
    condition     = can(formatdate("YYYY-MM-DD", var.caller_context_key_expires_at))
    error_message = "Supply the expiration timestamp for the initial key version."
  }
}

resource "azurerm_key_vault_key" "caller_context" {
  name            = "caller-context"
  key_vault_id    = azurerm_key_vault.runtime.id
  key_type        = "EC-HSM"
  curve           = "P-256"
  key_opts        = ["sign", "verify"]
  expiration_date = var.caller_context_key_expires_at

  rotation_policy {
    expire_after         = "P90D"
    notify_before_expiry = "P30D"
    automatic {
      time_before_expiry = "P15D"
    }
  }
}

resource "azurerm_role_assignment" "caller_context_signer" {
  scope                = azurerm_key_vault_key.caller_context.resource_id
  role_definition_name = "Key Vault Crypto User"
  principal_id         = azurerm_user_assigned_identity.container["web"].principal_id
}

resource "azurerm_role_assignment" "agent_langfuse_secrets" {
  for_each = toset(["langfuse-public-key", "langfuse-secret-key", "langfuse-mask-salt"])

  scope                = "${azurerm_key_vault.runtime.id}/secrets/${each.key}"
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.container["agent"].principal_id
}


resource "azurerm_role_assignment" "web_monitoring_secret" {
  scope                = "${azurerm_key_vault.runtime.id}/secrets/appi-connection-string"
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.container["web"].principal_id
}
