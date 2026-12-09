terraform {
  required_version = ">= 1.7, < 2.0"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = ">= 4.81.0, < 5.0"
    }
  }
}

resource "azurerm_search_service" "main" {
  name                          = "srch-${var.project}-${var.environment}"
  resource_group_name           = var.resource_group_name
  location                      = var.location
  sku                           = var.search_sku
  semantic_search_sku           = "free"
  public_network_access_enabled = false
  local_authentication_enabled  = false
  replica_count                 = 3

  identity {
    type = "SystemAssigned"
  }

  tags = var.tags
}
