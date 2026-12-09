resource "azurerm_application_insights_workbook" "navigator_security" {
  count = var.log_analytics_workspace_id == null ? 0 : 1

  name                = uuidv5("url", "ragnavigator:${azurerm_resource_group.main.name}:security")
  display_name        = "RAG Navigator Security"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  source_id           = lower(var.log_analytics_workspace_id)
  tags                = local.tags

  data_json = jsonencode({
    version             = "Notebook/1.0"
    isLocked            = true
    fallbackResourceIds = [lower(var.log_analytics_workspace_id)]
    items = [
      {
        type = 1
        name = "security-telemetry"
        content = {
          json = "## Security events\nReview the counts alongside the AI incident response runbook."
        }
      },
      {
        type = 3
        name = "events-by-control"
        content = {
          version      = "KqlItem/1.0"
          title        = "Security events by control"
          queryType    = 0
          resourceType = "microsoft.operationalinsights/workspaces"
          timeContext  = { durationMs = 86400000 }
          query        = <<-KQL
            AppTraces
            | extend event = coalesce(tostring(Properties["security.event"]), extract(@"^([a-z_]+)", 1, Message))
            | where event in ("prompt_attack_detected", "document_attack_detected", "tool_denied", "tool_integrity_failed", "canary_triggered", "output_redacted", "quota_exceeded", "doc_quarantined", "acl_filtered")
            | summarize Occurrences = count() by event
            | order by Occurrences desc
          KQL
        }
      },
      {
        type = 3
        name = "blocked-chat-requests"
        content = {
          version      = "KqlItem/1.0"
          title        = "Blocked chat requests"
          queryType    = 0
          resourceType = "microsoft.operationalinsights/workspaces"
          timeContext  = { durationMs = 86400000 }
          query        = <<-KQL
            AppRequests
            | where Url contains "/api/threads/" and Url endswith "/messages/stream"
            | summarize Requests = count(), Blocked = countif(ResultCode in ("403", "422", "429"))
            | extend BlockPercent = iff(Requests == 0, 0.0, 100.0 * Blocked / Requests)
          KQL
        }
      }
    ]
  })
}
