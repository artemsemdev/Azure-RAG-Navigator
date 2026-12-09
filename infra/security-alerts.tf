locals {
  monitoring_workspace_id = coalesce(var.log_analytics_workspace_id, azurerm_log_analytics_workspace.containers.id)
  navigator_security_alerts = {
    prompt-attack = {
      events    = ["prompt_attack_detected", "document_attack_detected"]
      severity  = 2
      threshold = 5
    }
    canary = {
      events    = ["canary_triggered"]
      severity  = 1
      threshold = 1
    }
    tool-integrity = {
      events    = ["tool_integrity_failed"]
      severity  = 1
      threshold = 1
    }
    quota = {
      events    = ["quota_exceeded"]
      severity  = 2
      threshold = 10
    }
  }
}

resource "azurerm_monitor_scheduled_query_rules_alert_v2" "navigator_security" {
  for_each = local.navigator_security_alerts

  name                 = "${var.project}-${var.environment}-${each.key}"
  display_name         = "RAG Navigator ${each.key}"
  location             = azurerm_resource_group.main.location
  resource_group_name  = azurerm_resource_group.main.name
  scopes               = [local.monitoring_workspace_id]
  severity             = each.value.severity
  evaluation_frequency = "PT5M"
  window_duration      = "PT5M"

  criteria {
    query = <<-KQL
      AppTraces
      | extend security_event = coalesce(tostring(Properties["security.event"]), extract(@"^([a-z_]+)", 1, Message))
      | where security_event in (${join(", ", [for name in each.value.events : jsonencode(name)])})
      | extend caller_hash = tostring(Properties["security.subject_hash"])
      | summarize event_count = count() by security_event, caller_hash
    KQL

    time_aggregation_method = "Maximum"
    metric_measure_column   = "event_count"
    operator                = "GreaterThanOrEqual"
    threshold               = each.value.threshold
  }

  tags = local.tags
}
