resource "azurerm_application_insights" "target" {
  name                = "appi-${var.project}-${var.environment}"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  workspace_id        = azurerm_log_analytics_workspace.containers.id
  application_type    = "web"
  tags                = local.tags
}

locals {
  operations_alerts = {
    http-5xx-rate = {
      threshold = 1
      query     = <<-KQL
        AppRequests
        | summarize Requests=sum(ItemCount), Failed=sumif(ItemCount, toint(ResultCode) between (500 .. 599))
        | where Requests >= 20
        | project Value=100.0 * Failed / Requests
      KQL
    }
    chat-p95-duration = {
      threshold = 8000
      query     = <<-KQL
        AppRequests
        | where Url contains "/api/threads/" and Url endswith "/messages/stream"
        | summarize Requests=sum(ItemCount), Value=percentilew(DurationMs, ItemCount, 95)
        | where Requests >= 20
        | project Value
      KQL
    }
    agent-missed-runs = {
      threshold = 1
      query     = <<-KQL
        ContainerAppConsoleLogs_CL
        | where ContainerAppName_s == "agent"
        | summarize Starts=countif(Log_s contains "agent.run.started"),
                    Failures=countif(Log_s contains "agent.run.failed")
        | where Starts >= 20
        | project Value=100.0 * Failures / Starts
      KQL
    }
  }
}

resource "azurerm_monitor_scheduled_query_rules_alert_v2" "operations" {
  for_each = local.operations_alerts

  name                 = "${var.project}-${var.environment}-${each.key}"
  location             = azurerm_resource_group.main.location
  resource_group_name  = azurerm_resource_group.main.name
  scopes               = [azurerm_log_analytics_workspace.containers.id]
  severity             = 2
  evaluation_frequency = "PT5M"
  window_duration      = "PT15M"
  tags                 = local.tags

  criteria {
    query                   = each.value.query
    time_aggregation_method = "Maximum"
    metric_measure_column   = "Value"
    operator                = "GreaterThanOrEqual"
    threshold               = each.value.threshold
  }
}
