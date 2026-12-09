---
classification: public
---

# ADR-007: LangSmith for LLM Tracing, Evaluation, Prompt Management and Feedback

Last reviewed 2026-12-10 · Owner Architecture

See the [architecture decision index](19-architecture-decisions.md) and the [documentation guide](../README.md).

**Status:** Superseded by [ADR-011](37-adr-011-langfuse.md)
**Date:** 2026-12-07
**Context:** RAG Navigator v2: choosing the LLM observability and evaluation platform
**Refines:** [ADR-005](27-adr-005-polyglot-agentic-architecture.md)

> **Superseded.** Under [ADR-010](36-adr-010-local-first-runtime.md) the project has no accounts or keys, so LangSmith is replaced by self-hosted Langfuse ([ADR-011](37-adr-011-langfuse.md)). This record is kept for history; its requirements, naming and data rules carry over.

## Context

v1 observability is structured logs plus OpenTelemetry for HTTP and dependency calls ([14-observability.md](14-observability.md)). Its quality evaluation is a hand-run script over five golden questions ([26-rag-evaluation.md](26-rag-evaluation.md)). That is not enough for an agentic system:

- One answer is now a **graph run** of 5–15 steps: routing, rewrites, several retrievals, grading, generation, verification. Debugging needs the inputs and outputs of every step, not only the HTTP span.
- Changes to prompts, chunking or models must be **evaluated before merge** against a versioned dataset, with results compared across experiments.
- Prompts need versioning and promotion separate from code deploys.
- User feedback (thumbs up/down, corrections) must link back to the exact run that produced the answer.

## Decision

Use **LangSmith** for everything about LLM behavior. Keep **OpenTelemetry → Azure Monitor** for everything about infrastructure. Correlate the two on every run.

### Responsibilities

| Concern | LangSmith | OpenTelemetry → Azure Monitor |
|---------|-----------|-------------------------------|
| Graph runs, node inputs and outputs, token usage, cost | ✅ | Span per node with duration only |
| Datasets, experiments, offline evaluators, CI gates | ✅ | — |
| Prompt versions and promotion (Prompt Hub) | ✅ | — |
| User feedback and annotation queues | ✅ | Feedback count metric |
| Online evaluators on sampled production runs | ✅ | — |
| HTTP, dependency calls, MCP spans, exceptions | — | ✅ |
| Infrastructure metrics, availability, SLO alerts | — | ✅ |
| Security audit events (guard verdicts, auth failures) | Guard verdicts as run metadata | ✅ (system of record) |

**Correlation:** the agent writes the W3C `trace_id` into LangSmith run metadata. It also adds the LangSmith run id to the root span as `langsmith.run_id` and returns it in the `run.completed` event (`langsmithRunId`). From an Azure Monitor trace you can open the LangSmith run, and back.

### Projects and naming

| Environment | LangSmith project | Tracing | Content |
|-------------|-------------------|---------|---------|
| Local / dev | `rag-navigator-dev` | 100% | Full, redacted |
| CI | `rag-navigator-ci` | 100%, evaluation experiments only | Full (synthetic and docs corpus) |
| Production | `rag-navigator-prod` | 10% sampling, plus 100% of runs that receive feedback or fail a guard | Redacted; see data handling |

Conventions used by #51 and the evaluation work:

- Datasets: `rag-navigator-<purpose>-v<N>`, for example `rag-navigator-golden-v1` with `dev` and `test` splits.
- Experiments: `<git-short-sha>-<variant>`, for example `3f9c2ab-baseline` and `3f9c2ab-agentic`.
- Prompts: `rag-navigator-<prompt>` in Prompt Hub, promoted with the `staging` and `prod` tags.
- Required run metadata: `environment`, `app_version`, `git_sha`, `graph_version`, `index_version`, `prompt_commits`, `route`, `thread_id`, `trace_id`, and `user_hash` (salted SHA-256, never the raw user id).

### Data handling

What is sent to LangSmith: the question, the rewritten queries, retrieved chunk ids and content, prompts as rendered, the model output, guard verdicts, token usage and the metadata above. Nothing else.

| Rule | Implementation |
|------|----------------|
| **No secrets** | API keys, connection strings, bearer tokens and JWTs are redacted by an anonymizer on the LangSmith client (`create_anonymizer` with regex rules). A unit test feeds known secret formats through the client and asserts that nothing leaks. |
| **PII minimization** | Emails, phone numbers and user identifiers are replaced or hashed by the same anonymizer. Caller context (groups, roles) is never traced. |
| **Corpus classification** | Corpora classified *Internal* or lower are traced with content. A corpus classified *Confidential* sets `LANGSMITH_HIDE_INPUTS=true` and `LANGSMITH_HIDE_OUTPUTS=true`, so only structure, timings and metadata leave the tenant. |
| **Retention** | Base traces expire after 14 days. Runs with feedback, or added to datasets or annotation queues, are upgraded to extended retention (400 days). No other data is kept long-term. |
| **Region** | The LangSmith data region (US or EU) is chosen to match the Azure deployment region. Self-hosted LangSmith is the documented enterprise path and is not used in v2. |
| **Access** | Separate API keys per environment, stored in Key Vault. The prod workspace is read-only for everyone except the LLMOps role. |

This extends threats 4 (*Secret exposure*) and 6 (*Logging of sensitive data*) in [11-security-and-threat-model.md](11-security-and-threat-model.md). LangSmith is a new trust boundary and data processor, recorded in the AI threat model (#24).

### Failure isolation and kill switch

- **Tracing must never break a request.** The SDK uploads traces from a background queue with bounded size and timeouts. Upload errors are logged and counted, never raised. A test runs the agent against an unreachable `LANGSMITH_ENDPOINT` and asserts that answers and latency are unaffected.
- **Kill switch:** `LANGSMITH_TRACING=false` disables tracing without a code change. In Azure Container Apps this is an environment variable on a new revision. `LANGSMITH_TRACING_SAMPLING_RATE` controls sampling.
- **Prompt Hub outage:** the agent loads prompts at startup and caches them. Each prompt has a version pinned in the repository as a fallback, so a LangSmith outage cannot stop the agent from answering.
- **CI evaluation gate outage:** the gate fails closed on `master`, so nothing merges unevaluated. Maintainers can re-run the job; it is never skipped silently.

### Cost and limits

- v2 runs on a single-seat plan. Trace volume is controlled by production sampling and by limiting CI experiments to changed graphs, prompts and retrieval settings.
- Monthly base-trace usage is checked at every milestone review. If usage nears the plan allowance, the production sampling rate is lowered first.
- Online evaluators that call an LLM run on a sample of production traces, and use the cheaper grader model.

## Options Considered

| Option | Verdict | Reason |
|--------|---------|--------|
| **A. LangSmith (chosen)** | Accepted | Native to LangGraph and LangChain: zero-config graph traces, `evaluate` and pytest integration, Prompt Hub, feedback and annotation queues in one place. Part of the portfolio goal. |
| **B. Langfuse (open source)** | Rejected | Strong alternative that can be self-hosted. It needs extra integration work for LangGraph evaluation flows and adds infrastructure to operate. Best fit if data residency rules out SaaS. |
| **C. Azure AI Foundry tracing and evaluation** | Rejected for the agent | Good for Azure-native agents. Its LangGraph support goes through OpenTelemetry only, without datasets and experiments tied to the graph. Still used indirectly through Azure Monitor. |
| **D. OpenTelemetry only (GenAI semantic conventions)** | Rejected | Good transport for spans, but no datasets, experiments, evaluators, prompt management or feedback workflows. |

## Consequences

### Positive

- Every answer can be traced from a user's thumbs-down to the exact prompt version, retrieved chunks and node outputs.
- Quality changes are measured before merge, not discovered in production.
- Prompts can be promoted or rolled back without a deploy.

### Negative

- A third-party SaaS processes question and answer content. Mitigated by redaction, classification rules, retention limits and the kill switch.
- Two observability tools. Mitigated by strict responsibility split and two-way correlation ids.
- Vendor lock-in for datasets and experiments. Mitigated by exporting datasets to `evals/datasets/` in the repository, which remains the source of truth.

## Related Decisions

- [ADR-005](27-adr-005-polyglot-agentic-architecture.md): where the agent runs.
- ADR-008: guard verdicts and security telemetry.
- ADR-009: the experiment plan that uses these datasets and experiments.
