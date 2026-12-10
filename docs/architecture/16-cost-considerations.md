---
classification: public
---

# Cost Considerations

Last reviewed 2026-12-10 · Owner Platform and Operations

## M7 Azure chat cost projection

The capacity run recorded 48,393 input and
14,365 output tokens across 16 completed
responses. Failed attempts can consume tokens. Their consumption is outside
this projection because their usage was unavailable at completion.
[Aggregated data](../../evals/results/local-capacity-m7.json)

| Local model tier | Measured input tokens | Measured output tokens |
|---|---:|---:|
| fast | 32,749 | 7,964 |
| reasoning | 15,644 | 6,401 |

The Terraform target specifies GPT-4o (2024-11-20) Regional Standard in
Sweden Central. The estimate applies the same target rate to both local chat
tiers and uses uncached input rates.

| Azure target meter | USD per million tokens |
|---|---:|
| GPT-4o input | $3.025 |
| GPT-4o output | $12.10 |

The projection is **$20.01 per 1,000 completed questions**, calculated as
`1000 × (input_tokens × 3.025 + output_tokens × 12.10) / (completed × 1,000,000)`.
It excludes embedding, Search, hosting, storage, and telemetry. The small
successful sample makes this an indicative estimate. The local run incurred no
Azure charges. The Langfuse dashboard stores the figure as an explicitly named
estimated-cost score. Aspire exposes request and trace timings.
[Regional price table](https://www.azurespeed.com/AzureAiModelPricing/Models/openai-gpt-4-o-1120) · [Dashboard procedure](../../scripts/performance/README.md)

## Model tiers and cost

The fast tier handles routing and grading. The reasoning tier produces the
grounded answer. The default local tiers use `qwen3:4b` and `qwen3:8b`,
respectively. The M7 capacity run intentionally used `qwen3:4b` for both
tiers. [Local settings](30-environments-and-secrets.md) ·
[Measured profile](../../evals/results/local-capacity-m7.json).

Open a matching Langfuse experiment before changing a model, candidate pool,
or token cap. Compare token consumption by tier, citation quality, refusal
accuracy and latency. [Agentic ablation](26-rag-evaluation.md#rag-techniques-scorecard).

The Azure target would also incur charges for model embeddings, AI Search,
Container Apps, registry, PostgreSQL and telemetry. Compute them separately
using the provisioned sizes, usage, retention and deployment region. The
chat projection above covers the model calls recorded by the local run.
[Target configuration](../../infra/README.md).
