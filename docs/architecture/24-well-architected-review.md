---
classification: public
---

# Well-Architected Review

Last reviewed 2026-12-10 · Owner Architecture

This review assesses the Azure target design and cites local measurements
where available. Terraform was validated offline. Cloud operating evidence
requires a deployed environment.

| Pillar | Validated design or local evidence | Open validation |
|---|---|---|
| Reliability | Health probes, workload separation, PostgreSQL state, release digests and rollback procedure. [Runbook](18-operations-runbook.md). | Exercise backup/restore, workload restart, adapter failover and revision rollback in Azure. |
| Security | Entra target identities, scoped Knowledge roles, Private Link, isolated ingestion and read-only MCP. [Controls and evidence](../security/controls-matrix.md). | Verify workload identities, secrets, private DNS and egress with runtime traffic. |
| Cost Optimization | Token tiers, budgets and an illustrative Azure chat projection using local usage. [Cost evidence](16-cost-considerations.md). | Measure real Azure usage, baseline resource costs and spending under normal and peak load. |
| Operational Excellence | Reproducible Aspire stack, required CI, signed GHCR images, operational rules and incident response. [CI/CD](17-ci-cd-and-release-strategy.md). | Verify alert delivery and restore an earlier verified revision in a deployment exercise. |
| Performance Efficiency | Horizontal scaling rules for serving workloads and separate ingestion. The M7 local capacity test documents saturation. [Performance](15-performance-and-scale.md). | Rerun a stepped benchmark against a deployed topology and measure first-token and full-answer latency with failure rates. |
| AI workload guidance | Source ACLs, citations, bounded corrective retrieval, prompt versioning, evaluation and refusal testing. [Evaluation](26-rag-evaluation.md) · [Threat model](../security/threat-model.md). | Evaluate model quality, latency, cost and abuse control with the actual deployment and workloads. |

The [Azure target](../../infra/README.md) contains the validation commands and
current runtime-adapter constraints.
