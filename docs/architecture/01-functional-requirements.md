---
classification: public
---

# Functional Requirements

Last reviewed 2026-12-10 · Owner Architecture

| ID | Requirement | Design or verification |
|---|---|---|
| FR-01 | Readers can ask a question in a conversation and follow up within the same thread. | [Agent design](32-agent-design.md) |
| FR-02 | The chat streams run progress and shows a timeline with node outcomes, elapsed time, and final status. Users can cancel a running request. | [Query sequence](06-query-sequence.md) |
| FR-03 | Answers cite indexed chunks that the signed-in reader can open. The agent reports insufficient evidence when grounding fails. | [Security requirements](../security/security-requirements.md) |
| FR-04 | With development inspection enabled, Inspect shows retrieval candidates, scores, citations, and verification details for the run owner. | [Observability](14-observability.md) |
| FR-05 | Readers can browse, search and filter the indexed source list within their access scope. | [Index schema](10-search-index-schema.md) |
| FR-06 | Operators can start background ingestion on configured roots and track the job through completion or failure. | [Ingestion dataflow](07-ingestion-sequence.md) |
| FR-07 | The evaluation dashboard shows available Baseline and Agentic Langfuse results and per-example results. Chat feedback records a user score when Langfuse is enabled. | [Langfuse decision](37-adr-011-langfuse.md) |
| FR-08 | Engineering contributors can run retrieval-only and full evaluation tiers and reproduce the measured results. | [Evaluation guide](26-rag-evaluation.md) |
| FR-09 | Access to threads, citations, and administrative operations is enforced on the server. | [Identity and access](12-identity-and-access.md) |

The Azure target remains a validated design. Its first deployment and model, identity and datastore adapter exercises are tracked in the [operations runbook](18-operations-runbook.md).
