terraform {
  required_version = ">= 1.7, < 2.0"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 4.81"
    }
  }

  backend "azurerm" {
    # Configure via backend config file or CLI args:
    #   terraform init -backend-config=backend.tfvars
    #
    # resource_group_name  = "tfstate-rg"
    # storage_account_name = "tfstateragnavigator"
    # container_name       = "tfstate"
    # key                  = "ragnavigator.tfstate"
  }
}

provider "azurerm" {
  features {}
}

# ---------- Resource Group ----------

resource "azurerm_resource_group" "main" {
  name     = "rg-${var.project}-${var.environment}"
  location = var.location
  tags     = local.tags
}

# ---------- Modules ----------

module "openai" {
  source = "./modules/openai"

  resource_group_name     = azurerm_resource_group.main.name
  location                = azurerm_resource_group.main.location
  project                 = var.project
  environment             = var.environment
  chat_model_name         = var.chat_model_name
  chat_model_version      = var.chat_model_version
  embedding_model_name    = var.embedding_model_name
  embedding_model_version = var.embedding_model_version
  tags                    = local.tags
}

module "search" {
  source = "./modules/search"

  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  project             = var.project
  environment         = var.environment
  search_sku          = var.search_sku
  tags                = local.tags
}

# ---------- Diagnostics ----------

resource "azurerm_monitor_diagnostic_setting" "openai" {
  count = var.log_analytics_workspace_id == null ? 0 : 1

  name                       = "diag-${var.project}-${var.environment}-openai"
  target_resource_id         = module.openai.account_id
  log_analytics_workspace_id = var.log_analytics_workspace_id

  enabled_log {
    category_group = "allLogs"
  }

  enabled_metric {
    category = "AllMetrics"
  }
}

resource "azurerm_monitor_diagnostic_setting" "search" {
  count = var.log_analytics_workspace_id == null ? 0 : 1

  name                       = "diag-${var.project}-${var.environment}-search"
  target_resource_id         = module.search.service_id
  log_analytics_workspace_id = var.log_analytics_workspace_id

  enabled_log {
    category_group = "allLogs"
  }

  enabled_metric {
    category = "AllMetrics"
  }
}

# ---------- Locals ----------

locals {
  tags = {
    project     = var.project
    environment = var.environment
    managed_by  = "terraform"
  }
}
