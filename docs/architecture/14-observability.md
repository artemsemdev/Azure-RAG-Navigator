---
classification: public
---

# Observability

Last reviewed 2026-12-10 · Owner AppSec and AI Security

| Surface | Use |
|---|---|
| Blazor run timeline | See run state, node durations and terminal outcome while handling a question. |
| Aspire dashboard | Correlate request spans, Knowledge MCP calls, PostgreSQL and runtime health locally. |
| Langfuse | Analyze model tiers, tokens, tool and graph observations, evaluation runs, and user feedback. Enable the local LLMOps profile. |
| Azure Monitor | Review the Terraform-defined Azure target for infrastructure telemetry and operations and security alerts. |

## Correlate a local run

Copy its trace ID from the completed answer's Inspect view. Search the Aspire dashboard for the request, then open the same trace in the local Langfuse project. Agent propagates W3C context to Knowledge MCP so HTTP and PostgreSQL spans can be correlated with the model and graph observations. [Langfuse integration](37-adr-011-langfuse.md) · [Local tracing and release runbook](18-operations-runbook.md).

Debug inspection is local and opt-in. Standard application telemetry records only sanitized metadata. Langfuse applies configured masking and sampling before storage. Evidence from Langfuse and Aspire should carry a trace ID or an experiment identifier and the profile used for collection. [Security controls and evidence](../security/controls-matrix.md).

## Azure target and triage

The Azure Monitor design includes application errors, ingress and dependency latency, replica health, and security events. The definitions and their constraints are in Terraform. Azure validation was offline. [Operations rules](../../infra/operations-alerts.tf) · [Security rules](../../infra/security-alerts.tf).

Start with the time window and affected operation. Compare observed durations and errors against the measured local report for the matching profile. Use the incident playbook to preserve evidence and contain the affected service. [Local capacity report](../../evals/results/local-capacity-m7.json) · [Incident playbook](../security/ai-incident-response.md).
