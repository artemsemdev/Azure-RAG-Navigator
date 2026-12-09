---
classification: public
---

# Reliability and Resilience

Last reviewed 2026-12-10 · Owner AppSec and AI Security

## Local runtime controls

The Agent enforces a per-run time, token, tool-call, and cost envelope. It also checks usage for the caller. The defaults are 40 seconds per protected graph node, 90 seconds per run, 32 tool calls, and 15,000 tokens. Evaluation and capacity configurations can override these limits. [Agent settings](../../agent/src/rag_agent/settings.py) · [Capacity procedure](../../scripts/performance/README.md).

The retry policy allows two attempts for retryable model and upstream errors with a bounded delay. Retrieval rewriting has its own budget. Claim verification can request one regeneration. Expired deadlines, exhausted budgets, cancellations, and unavailable upstreams surface as typed run outcomes. See [the agent graph](05-component-diagram.md) and [the query sequence](06-query-sequence.md). [Retry policy](../../agent/src/rag_agent/graph/reliability.py).

| Failure | Local behavior |
|---|---|
| Insufficient evidence | Finalize with a refusal and no unsupported citations. |
| Agent or Knowledge unavailable | Surface a failed run or a service-unavailable result. The browser remains available for a later retry. |
| Ingestion failure | Keep the worker available for later jobs and report the failed job through status. |
| Langfuse unavailable | Continue answering. Feedback and evaluation data can be unavailable until the service recovers. |
| Reader cancels | Request cancellation and end the run through the Agent lifetime controls. |

The local runtime uses Aspire health checks and its dashboard to identify unavailable dependencies. Saturation is tracked separately in [Performance and Scale](15-performance-and-scale.md).

## Azure target

Terraform defines health probes and scaling for the target Container Apps. The ingestion workload stays at one replica while its queue is process-local. Validate durable state, regional availability, failure recovery, and rollback in an Azure environment before accepting a service SLO. [Target topology](08-deployment-topology.md) · [Runbook](18-operations-runbook.md).
