terraform {
  required_version = ">= 1.7, < 2.0"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = ">= 4.81.0, < 5.0"
    }
  }
}

resource "azurerm_cognitive_account" "openai" {
  #checkov:skip=CKV_AZURE_247: Outbound restriction is enabled with no external destinations. This rule also requires a nonempty allowlist.
  #checkov:skip=CKV2_AZURE_22: The target uses Azure-managed encryption. Customer-managed encryption needs a separate key-access policy and recovery procedure.
  name                  = "oai-${var.project}-${var.environment}"
  resource_group_name   = var.resource_group_name
  location              = var.location
  kind                  = "OpenAI"
  sku_name              = "S0"
  custom_subdomain_name = "oai-${var.project}-${var.environment}"

  public_network_access_enabled      = false
  local_auth_enabled                 = false
  outbound_network_access_restricted = true

  identity {
    type = "SystemAssigned"
  }

  network_acls {
    default_action = "Deny"
  }

  tags = var.tags
}

resource "azurerm_cognitive_account_rai_policy" "chat" {
  name                 = "ragnav-chat-blocking"
  cognitive_account_id = azurerm_cognitive_account.openai.id
  base_policy_name     = "Microsoft.Default"

  dynamic "content_filter" {
    for_each = setproduct(["Hate", "SelfHarm", "Sexual", "Violence"], ["Prompt", "Completion"])
    content {
      name               = content_filter.value[0]
      source             = content_filter.value[1]
      severity_threshold = "Medium"
      filter_enabled     = true
      block_enabled      = true
    }
  }
}

resource "azurerm_cognitive_deployment" "chat" {
  name                 = "chat"
  cognitive_account_id = azurerm_cognitive_account.openai.id
  rai_policy_name      = azurerm_cognitive_account_rai_policy.chat.name

  model {
    format  = "OpenAI"
    name    = var.chat_model_name
    version = var.chat_model_version
  }

  sku {
    name     = "Standard"
    capacity = 10
  }
}

resource "azurerm_cognitive_deployment" "embedding" {
  name                 = "embedding"
  cognitive_account_id = azurerm_cognitive_account.openai.id

  model {
    format  = "OpenAI"
    name    = var.embedding_model_name
    version = var.embedding_model_version
  }

  sku {
    name     = "Standard"
    capacity = 10
  }
}
