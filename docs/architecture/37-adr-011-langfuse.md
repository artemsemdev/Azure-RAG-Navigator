---
classification: public
---

# ADR-011: Self-Hosted Langfuse for LLM Tracing, Evaluation, Prompt Management and Feedback

**Status:** Accepted
**Date:** 2026-12-07
**Context:** RAG Navigator v2: choosing the LLMOps platform under the local-first runtime
**Supersedes:** [ADR-007](29-adr-007-langsmith.md)
**Refines:** [ADR-005](27-adr-005-polyglot-agentic-architecture.md), [ADR-010](36-adr-010-local-first-runtime.md)

## Context

ADR-007 chose LangSmith for everything about LLM behavior. Its requirements still hold:

- debug every step of a graph run, not only the HTTP span;
- evaluate changes against a versioned dataset before merge and compare experiments;
- version and promote prompts separately from code;
- link user feedback to the exact run that produced the answer.

[ADR-010](36-adr-010-local-first-runtime.md) removed the precondition. The project has no accounts and no keys, so the LangSmith SaaS is out, and self-hosted LangSmith requires an enterprise license. The platform has to run in Docker on a laptop and in CI with no secrets.

## Decision

Use **Langfuse**, open source and **self-hosted**, as an optional Aspire resource (`Features:LlmOps`). Keep **OpenTelemetry → Aspire dashboard** for infrastructure telemetry (Azure Monitor in the target). Correlate the two on one trace id.

### Responsibilities

| Concern | Langfuse | OpenTelemetry → Aspire dashboard |
|---------|----------|----------------------------------|
| Graph runs, node inputs and outputs, token usage, cost estimate | ✅ | Span per node with duration only |
| Datasets, experiments (dataset runs), evaluators, CI gates | ✅ | — |
| Prompt versions and promotion by label | ✅ | — |
| User feedback (scores) and annotation queues | ✅ | Feedback count metric |
| HTTP, dependency calls, MCP spans, exceptions | — | ✅ |
| Service health, resource usage | — | ✅ |
| Security audit events (guard verdicts, auth failures) | Guard verdicts as trace metadata | ✅ (system of record) |

### Integration

- **Agent.** The Langfuse Python SDK is built on OpenTelemetry. Graph runs are traced through the LangChain callback handler (`langfuse.langchain.CallbackHandler`). Custom steps use `@observe` with typed observations (`retriever`, `generation`, `evaluator`).
- **One trace id.** A Langfuse trace id *is* the W3C trace id of the OpenTelemetry trace; the spike confirmed both are the same 32-hex value. The agent sends the same trace to the Aspire dashboard through OTLP and to Langfuse through the SDK. The `run.completed` event and `RunResult` carry only `traceId`; the vendor-specific `langsmithRunId` field is removed from the contracts. The UI builds "Open in Langfuse" links as `{LANGFUSE_HOST}/project/{projectId}/traces/{traceId}`.
- **.NET services** export to the Aspire dashboard only. The agent's MCP client span already records each tool call's typed input and output in Langfuse, so Knowledge spans are not duplicated there.

### Projects and naming

| Profile | Langfuse instance | Project | Tracing |
|---------|-------------------|---------|---------|
| local | Aspire resource, data in a named volume | `rag-navigator-local` | 100% when `Features:LlmOps` is on |
| ci | Throwaway instance started by the evaluation job, discarded at the end | `rag-navigator-ci` | Evaluation experiments only; results exported as job artifacts |
| azure (target, not deployed) | Self-hosted in the target environment | `rag-navigator-prod` | 10% sampling plus every run with feedback or a guard verdict |

Projects, their keys and the admin user are created on startup from `LANGFUSE_INIT_*` variables, which Aspire fills with generated values.

Conventions for #51 and the evaluation work:

- **Datasets:** `rag-navigator-<purpose>-v<N>`, for example `rag-navigator-golden-v1`. Each item has `split` metadata (`dev` or `test`). The source of truth is `evals/datasets/*.jsonl`; a sync script uploads items with stable ids, so re-running it is idempotent.
- **Experiments:** `<git-short-sha>-<variant>`, for example `3f9c2ab-baseline` and `3f9c2ab-agentic`. The results that a PR relies on are exported to `evals/results/`, because local and CI instances are disposable.
- **Prompts:** `rag-navigator-<prompt>`, with the labels `staging` and `production`. The repository (`agent/prompts/`) is the source of truth and a sync script publishes it. The agent resolves prompts by label and falls back to the repository copy.
- **Required trace attributes:**
  - as metadata: `environment`, `app_version`, `git_sha`, `graph_version`, `index_version`, `prompt_versions`, `route`;
  - `thread_id` as the Langfuse session id;
  - `user_hash` (salted SHA-256, never the raw user id) as the Langfuse user id.
- **Scores:** evaluator results and user feedback (`user_feedback`, with an optional comment) are Langfuse scores on the trace.

### Data handling

| Rule | Implementation |
|------|----------------|
| **No third-party processor** | Langfuse runs inside the environment. In the local profile no question, chunk or answer leaves the machine. |
| **No secrets in traces** | A client-side `mask` function on the Langfuse client redacts API keys, connection strings, bearer tokens and JWTs. A unit test feeds known secret formats through it. This keeps the control in place for the target, where traces are shared. |
| **PII minimization** | The same mask function hashes emails and phone numbers. Caller context (groups, roles) is never traced. |
| **Exposure** | Only the Langfuse web port is published, and only on `127.0.0.1`. ClickHouse, Redis, MinIO and PostgreSQL are not published. Default credentials from the upstream compose file are replaced by generated values. Product telemetry is off (`TELEMETRY_ENABLED=false`). |
| **Retention** | Local data lives in Docker volumes and is removed with them. |
| **Open-source features only** | Nothing depends on enterprise-licensed features: protected prompt labels, retention policies, server-side masking, audit logs or SCIM. Controls that would use them are implemented in the repository instead (SR-30, SR-32). |

### Failure isolation and kill switch

- **Tracing must never break a request.** The SDK exports from a background queue with bounded size and timeouts. A test runs the agent against an unreachable `LANGFUSE_HOST` and asserts that answers and latency are unaffected.
- **Off by default.** With `Features:LlmOps` off, the agent answers with prompts from the repository and no tracing. `LANGFUSE_TRACING_ENABLED=false` switches tracing off without a code change.
- **Evaluation gate.** When an evaluation job runs, it fails closed if Langfuse cannot start or a metric cannot be computed. It is never skipped silently.

### Footprint

The spike ran Langfuse 4.94 with web, worker, PostgreSQL, ClickHouse, Redis and MinIO. The upstream AI gateway service is not used. It became healthy 75 s after `up` and used about 2.8 GB of memory at idle, so it stays optional on laptops (ADR-010 laptop budget). GitHub-hosted runners have enough memory to start it for evaluation jobs.

## Options Considered

| Option | Verdict | Reason |
|--------|---------|--------|
| **A. LangSmith SaaS (ADR-007)** | Rejected | Needs an account and an API key, which ADR-010 rules out. |
| **B. LangSmith self-hosted** | Rejected | Requires an enterprise license. |
| **C. Langfuse self-hosted (chosen)** | Accepted | Open source, runs in Docker, and covers the same workflows: traces, datasets, experiments, evaluators, prompt management, scores and annotation queues. Uses OpenTelemetry trace ids. |
| **D. Arize Phoenix** | Rejected | A single, lighter container with good OpenTelemetry tracing and experiments. Its prompt management, feedback and annotation workflows are less complete than Langfuse's. |
| **E. OpenTelemetry and JSON reports only** | Rejected | No dataset browser, prompt versions, feedback or review queues. |

## Consequences

### Positive

- No third party sees prompts, chunks or answers. Tracing full content is safe in the local profile.
- The workflows of ADR-007 survive unchanged: trace → feedback → dataset → experiment → prompt promotion.
- Correlation is vendor-neutral: the contracts carry only the W3C trace id.

### Negative

- **Heavier local footprint**: six containers and about 2.8 GB. Mitigation: optional resource, off by default.
- **API churn.** The Langfuse v4 public API moved resources (for example `/api/public/v2/observations` and `/api/public/v3/scores`). Mitigation: the evaluation code reads Langfuse through the SDK and one small wrapper in `evals/`, pinned to a version.
- **Disposable data.** Local and CI instances are thrown away, so evidence must be exported to `evals/results/` to survive.
- **The portfolio shows Langfuse, not LangSmith.** The LangGraph and LangChain code is unchanged. LangChain's native LangSmith tracing could be re-enabled by configuration if an account ever exists.

## Related Decisions

- [ADR-007](29-adr-007-langsmith.md): superseded by this decision. Its requirements, naming and data rules are carried over.
- [ADR-010](36-adr-010-local-first-runtime.md): the local-first runtime and laptop budget that rule out a SaaS platform.
- [ADR-008](35-adr-008-defense-in-depth.md): guard verdicts and security telemetry.
- [ADR-009](34-adr-009-rag-reference-design.md): the experiment plan that uses these datasets and experiments.
