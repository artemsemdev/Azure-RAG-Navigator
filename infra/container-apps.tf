locals {
  app_ports = {
    web              = 8080
    agent            = 8000
    knowledge        = 8080
    knowledge-ingest = 8080
  }
  app_image = {
    web              = "web"
    agent            = "agent"
    knowledge        = "knowledge"
    knowledge-ingest = "knowledge"
  }
  internal_app_domain = "internal.${azurerm_container_app_environment.target.default_domain}"
  knowledge_azure_env = {
    AzureOpenAI__Endpoint            = module.openai.endpoint
    AzureOpenAI__EmbeddingDeployment = module.openai.embedding_deployment_name
    AzureOpenAI__EmbeddingModel      = var.embedding_model_name
    AzureOpenAI__EmbeddingDimensions = tostring(var.embedding_dimensions)
    AzureSearch__Endpoint            = module.search.endpoint
    AzureSearch__IndexName           = var.search_index_name
    AzureSearch__VectorDimensions    = tostring(var.embedding_dimensions)
  }
  agent_secret_env = {
    LANGFUSE_PUBLIC_KEY = "langfuse-public-key"
    LANGFUSE_SECRET_KEY = "langfuse-secret-key"
    LANGFUSE_MASK_SALT  = "langfuse-mask-salt"
  }
  app_secret_env = {
    agent = local.agent_secret_env
    web   = { APPLICATIONINSIGHTS_CONNECTION_STRING = "appi-connection-string" }
  }
  container_env = {
    web = {
      RAGNAV_MODE                         = "azure"
      Security__CallerContextSigningKeyId = azurerm_key_vault_key.caller_context.versionless_id
      Agent__Endpoint                     = "https://agent.${local.internal_app_domain}"
      Knowledge__Endpoint                 = "https://knowledge.${local.internal_app_domain}"
      Knowledge__IngestionEndpoint        = "https://knowledge-ingest.${local.internal_app_domain}"
    }
    agent = {
      CHECKPOINTS_DSN                   = "host=${azurerm_postgresql_flexible_server.target.fqdn} dbname=checkpoints user=${azurerm_user_assigned_identity.container["agent"].name} sslmode=verify-full"
      KNOWLEDGE_ENDPOINT                = "https://knowledge.${local.internal_app_domain}"
      RAGNAV_MODE                       = "azure"
      AZURE_OPENAI_ENDPOINT             = module.openai.endpoint
      AZURE_OPENAI_REASONING_DEPLOYMENT = module.openai.chat_deployment_name
      AZURE_OPENAI_FAST_DEPLOYMENT      = module.openai.chat_deployment_name
    }
    knowledge = merge(local.knowledge_azure_env, {
      Knowledge__Workload = "query"
    })
    knowledge-ingest = merge(local.knowledge_azure_env, {
      Knowledge__Workload = "ingestion"
    })
  }
}

resource "azurerm_container_app" "target" {
  for_each = local.container_apps

  name                         = each.key
  resource_group_name          = azurerm_resource_group.main.name
  container_app_environment_id = azurerm_container_app_environment.target.id
  revision_mode                = "Single"
  workload_profile_name        = "Consumption"
  tags                         = local.tags

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.container[each.key].id]
  }

  registry {
    server   = azurerm_container_registry.target.login_server
    identity = azurerm_user_assigned_identity.container[each.key].id
  }

  dynamic "secret" {
    for_each = toset(values(lookup(local.app_secret_env, each.key, {})))
    content {
      name                = secret.value
      identity            = azurerm_user_assigned_identity.container[each.key].id
      key_vault_secret_id = "${azurerm_key_vault.runtime.vault_uri}secrets/${secret.value}"
    }
  }

  ingress {
    external_enabled           = each.key == "web"
    allow_insecure_connections = false
    target_port                = local.app_ports[each.key]
    transport                  = "auto"

    traffic_weight {
      percentage      = 100
      latest_revision = true
    }
  }

  template {
    # The ingestion queue is process-local, so keep its scale fixed until it is durable.
    min_replicas = each.key == "knowledge-ingest" ? 1 : (var.environment == "prod" ? 2 : 1)
    max_replicas = each.key == "knowledge-ingest" ? 1 : (var.environment == "prod" ? 8 : 3)

    dynamic "http_scale_rule" {
      for_each = each.key == "knowledge-ingest" ? [] : [1]
      content {
        name                = "http-concurrency"
        concurrent_requests = each.key == "agent" ? 8 : 30
      }
    }

    container {
      name   = each.key
      image  = "${azurerm_container_registry.target.login_server}/ragnavigator-${local.app_image[each.key]}@${var.release_image_digests[local.app_image[each.key]]}"
      cpu    = 0.5
      memory = "1Gi"

      dynamic "env" {
        for_each = merge(local.container_env[each.key], {
          AZURE_CLIENT_ID = azurerm_user_assigned_identity.container[each.key].client_id
        })
        content {
          name  = env.key
          value = env.value
        }
      }

      dynamic "env" {
        for_each = lookup(local.app_secret_env, each.key, {})
        content {
          name        = env.key
          secret_name = env.value
        }
      }

      liveness_probe {
        transport = "HTTP"
        port      = local.app_ports[each.key]
        path      = "/health"
      }

      readiness_probe {
        transport = "HTTP"
        port      = local.app_ports[each.key]
        path      = "/health"
      }
    }
  }

  depends_on = [azurerm_role_assignment.container_pull, azurerm_private_endpoint.registry, azurerm_role_assignment.agent_langfuse_secrets, azurerm_role_assignment.web_monitoring_secret]
}
