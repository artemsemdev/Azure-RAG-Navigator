---
classification: public
---

# Non-Functional Requirements

Last reviewed 2026-12-10 · Owner Architecture

## Local serving capacity

The M7 run used 20 signed-in Reader sessions, one second of think time and a ten-minute load phase. It recorded 238 attempts with 16 completed answers. The targets are benchmark thresholds. The measurements describe this host and configuration. [Capacity report](../../evals/results/local-capacity-m7.json) · [Benchmark procedure](../../scripts/performance/README.md).

| Metric | Benchmark target | Observed |
|---|---:|---:|
| Time to first answer token, p95 | ≤ 2 s | 82.21 s across 16 first-token samples |
| Time to full answer, p95 | ≤ 8 s | 82.21 s across 16 completed responses |
| Request or run failure rate | ≤ 1% | 93.28% across 238 attempts |

See [Performance and scale](15-performance-and-scale.md) for the node breakdown, environment, and bottleneck. Scaling and SLO validation remain open for the Azure target.

## Quality gates

| Tier | Gate |
|---|---|
| Retrieval | Recall@5 ≥ 0.67 and nDCG@10 ≥ 0.48. Baseline comparison tolerance is 0.04 per metric. |
| Agentic | Refusal accuracy ≥ 0.80 with a baseline comparison tolerance of 0.10. |

The gate reads the [versioned thresholds](../../evals/thresholds.yaml) and [evaluation procedure](../../evals/README.md). [Evaluation results](26-rag-evaluation.md) document experiment configuration and observed outcomes.

## Runtime requirements

- Enforce thread and document authorization within the service that owns the data. Use bounded run times, request quotas, and output limits. [Identity and access](12-identity-and-access.md) · [Reliability](13-reliability-and-resilience.md).
- Record latency, failures, and traces without exposing corpus text or credentials in ordinary telemetry. [Observability](14-observability.md).
- Keep versioned schemas for cross-service boundaries and require contract, build, security, and evaluation checks before release. [CI/CD](17-ci-cd-and-release-strategy.md).
- Validate the Azure target with Terraform and record separate criteria for deployment and rollback. [Azure topology](08-deployment-topology.md) · [Runbook](18-operations-runbook.md).
