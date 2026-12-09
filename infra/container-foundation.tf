locals {
  container_apps = toset(["web", "agent", "knowledge", "knowledge-ingest"])
  model_users    = toset(["agent", "knowledge", "knowledge-ingest"])
  target_subnets = {
    container-apps    = azurerm_subnet.container_apps.id
    private-endpoints = azurerm_subnet.private_endpoints.id
    postgres          = azurerm_subnet.postgres.id
  }
  search_roles = {
    knowledge        = "Search Index Data Reader"
    knowledge-ingest = "Search Index Data Contributor"
  }
}

resource "azurerm_log_analytics_workspace" "containers" {
  name                = "log-${var.project}-${var.environment}"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  sku                 = "PerGB2018"
  retention_in_days   = 30
  tags                = local.tags
}

resource "azurerm_virtual_network" "target" {
  name                = "vnet-${var.project}-${var.environment}"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  address_space       = ["10.42.0.0/16"]
  tags                = local.tags
}

resource "azurerm_subnet" "container_apps" {
  name                 = "container-apps"
  resource_group_name  = azurerm_resource_group.main.name
  virtual_network_name = azurerm_virtual_network.target.name
  address_prefixes     = ["10.42.0.0/23"]

  delegation {
    name = "container-apps"
    service_delegation {
      name    = "Microsoft.App/environments"
      actions = ["Microsoft.Network/virtualNetworks/subnets/join/action"]
    }
  }
}

resource "azurerm_subnet" "private_endpoints" {
  name                 = "private-endpoints"
  resource_group_name  = azurerm_resource_group.main.name
  virtual_network_name = azurerm_virtual_network.target.name
  address_prefixes     = ["10.42.3.0/24"]
}

resource "azurerm_network_security_group" "target_subnet" {
  for_each = local.target_subnets

  name                = "nsg-${each.key}"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  tags                = local.tags
}

resource "azurerm_subnet_network_security_group_association" "target" {
  for_each = local.target_subnets

  subnet_id                 = each.value
  network_security_group_id = azurerm_network_security_group.target_subnet[each.key].id
}

resource "azurerm_container_app_environment" "target" {
  name                           = "cae-${var.project}-${var.environment}"
  resource_group_name            = azurerm_resource_group.main.name
  location                       = azurerm_resource_group.main.location
  infrastructure_subnet_id       = azurerm_subnet.container_apps.id
  log_analytics_workspace_id     = azurerm_log_analytics_workspace.containers.id
  logs_destination               = "log-analytics"
  internal_load_balancer_enabled = false
  tags                           = local.tags

  workload_profile {
    name                  = "Consumption"
    workload_profile_type = "Consumption"
  }
}

resource "azurerm_container_registry" "target" {
  #checkov:skip=CKV_AZURE_164: New registries cannot enable Docker Content Trust. Release verification uses Cosign in #82.
  #checkov:skip=CKV_AZURE_165: This target is single-region. No workloads rely on a replica region.
  #checkov:skip=CKV_AZURE_166: The signed release pipeline scans before promotion in #82. ACR quarantine is a separate preview workflow.
  name                          = "cr${replace(var.project, "-", "")}${var.environment}"
  resource_group_name           = azurerm_resource_group.main.name
  location                      = azurerm_resource_group.main.location
  sku                           = "Premium"
  admin_enabled                 = false
  anonymous_pull_enabled        = false
  public_network_access_enabled = false
  data_endpoint_enabled         = true
  retention_policy_in_days      = 14
  zone_redundancy_enabled       = true
  tags                          = local.tags
}

resource "azurerm_private_dns_zone" "registry" {
  name                = "privatelink.azurecr.io"
  resource_group_name = azurerm_resource_group.main.name
  tags                = local.tags
}

resource "azurerm_private_dns_zone_virtual_network_link" "registry" {
  name                  = "registry-target"
  resource_group_name   = azurerm_resource_group.main.name
  private_dns_zone_name = azurerm_private_dns_zone.registry.name
  virtual_network_id    = azurerm_virtual_network.target.id
  registration_enabled  = false
  tags                  = local.tags
}

resource "azurerm_private_endpoint" "registry" {
  name                = "pe-registry"
  location            = azurerm_resource_group.main.location
  resource_group_name = azurerm_resource_group.main.name
  subnet_id           = azurerm_subnet.private_endpoints.id
  tags                = local.tags

  private_service_connection {
    name                           = "registry"
    private_connection_resource_id = azurerm_container_registry.target.id
    subresource_names              = ["registry"]
    is_manual_connection           = false
  }

  private_dns_zone_group {
    name                 = "registry"
    private_dns_zone_ids = [azurerm_private_dns_zone.registry.id]
  }
}

resource "azurerm_user_assigned_identity" "container" {
  for_each = local.container_apps

  name                = "id-${var.project}-${var.environment}-${each.key}"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  tags                = local.tags
}

resource "azurerm_role_assignment" "container_pull" {
  for_each = azurerm_user_assigned_identity.container

  scope                = azurerm_container_registry.target.id
  role_definition_name = "AcrPull"
  principal_id         = each.value.principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "container_model_user" {
  for_each = local.model_users

  scope                = module.openai.account_id
  role_definition_name = "Cognitive Services OpenAI User"
  principal_id         = azurerm_user_assigned_identity.container[each.key].principal_id
  principal_type       = "ServicePrincipal"
}

resource "azurerm_role_assignment" "container_search" {
  for_each = local.search_roles

  scope                = module.search.service_id
  role_definition_name = each.value
  principal_id         = azurerm_user_assigned_identity.container[each.key].principal_id
  principal_type       = "ServicePrincipal"
}
