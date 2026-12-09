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

## Correlate Agent, Knowledge and Langfuse

Copy its trace ID from the completed answer's Inspect view. Search the Aspire dashboard for the request, then open the same trace in the local Langfuse project. Agent propagates W3C context to Knowledge MCP so HTTP and PostgreSQL spans can be correlated with the model and graph observations. [Langfuse integration](37-adr-011-langfuse.md) · [Local tracing and release runbook](18-operations-runbook.md).

Debug inspection is local and opt-in. Standard application telemetry records only sanitized metadata. Langfuse applies configured masking and sampling before storage. Evidence from Langfuse and Aspire should carry a trace ID or an experiment identifier and the profile used for collection. [Security controls and evidence](../security/controls-matrix.md).

## Baseline metric catalogue

These are the v1 controller and baseline metric names. For the v2 Agent, start with the run timeline and Langfuse spans.

### Request Metrics

| Metric | Type | Description |
|--------|------|-------------|
| `ragnavigator.query.duration` | Histogram | End-to-end query latency |
| `ragnavigator.query.count` | Counter | Total queries processed |
| `ragnavigator.query.error_count` | Counter | Failed queries |
| `ragnavigator.embedding.duration` | Histogram | Embedding generation latency |
| `ragnavigator.search.duration` | Histogram | Hybrid search latency |
| `ragnavigator.llm.duration` | Histogram | LLM completion latency |
| `ragnavigator.llm.tokens` | Counter | Tokens consumed (prompt + completion) |

### Indexing Metrics

| Metric | Type | Description |
|--------|------|-------------|
| `ragnavigator.index.duration` | Histogram | Full reindex duration |
| `ragnavigator.index.chunks_total` | Gauge | Total chunks in the index |
| `ragnavigator.index.documents_total` | Gauge | Total documents indexed |
| `ragnavigator.index.errors` | Counter | Indexing failures |

### Quality Metrics

| Metric | Type | Description |
|--------|------|-------------|
| `ragnavigator.retrieval.chunks_returned` | Histogram | Chunks returned per query |
| `ragnavigator.retrieval.chunks_relevant` | Histogram | Chunks remaining after relevance filtering |
| `ragnavigator.citations.count` | Histogram | Citations per answer |
| `ragnavigator.answer.no_info_count` | Counter | Queries that returned the deterministic insufficient-context answer |

## Azure target and triage

The Azure Monitor design includes application errors, ingress and dependency latency, replica health, and security events. The definitions and their constraints are in Terraform. Azure validation was offline. [Operations rules](../../infra/operations-alerts.tf) · [Security rules](../../infra/security-alerts.tf).

Start with the time window and affected operation. Compare observed durations and errors against the measured local report for the matching profile. Use the incident playbook to preserve evidence and contain the affected service. [Local capacity report](../../evals/results/local-capacity-m7.json) · [Incident playbook](../security/ai-incident-response.md).
