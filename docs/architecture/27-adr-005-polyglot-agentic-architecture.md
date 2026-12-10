---
classification: public
---

# ADR-005: Polyglot Agentic Architecture (.NET 11 Platform + Python LangGraph Agent)

Last reviewed 2026-12-10 · Owner Architecture

See the [architecture decision index](19-architecture-decisions.md) and the [documentation guide](../README.md).

**Status:** Accepted
**Date:** 2026-12-07
**Context:** RAG Navigator v2: choosing the target architecture for the rewrite
**Supersedes:** [ADR-002](21-adr-002-classic-rag.md)
**Amended by:** [ADR-010](36-adr-010-local-first-runtime.md): only the local Docker profile runs; the Azure topology below is the documented target


**v2 delivery update:** The browser and BFF now share the Web Container App
in the Azure target design and a single Web service locally. The Azure target
separates Knowledge query and ingestion workloads. Local Keycloak, Ollama,
PostgreSQL and optional Langfuse supersede the cloud-first runtime assumptions
recorded in this original decision. [Current containers](04-container-diagram.md) ·
[Validated target](08-deployment-topology.md).

## Context

RAG Navigator v1 is a .NET 9 modular monolith ([ADR-001](20-adr-001-modular-monolith.md)). It runs a single-pass RAG pipeline: hybrid search, then one grounded completion. It calls the Azure SDKs directly ([ADR-002](21-adr-002-classic-rag.md)). Three facts force a new decision:

1. **.NET 9 reached end of support on 2026-11-10.** The project must move to a supported runtime.
2. **Single-pass RAG is no longer the state of the art.** The v2 goals need multi-step reasoning:
   - query routing and contextualization;
   - grading retrieved chunks and rewriting the query when retrieval is weak;
   - checking that the answer is grounded before it is returned;
   - resumable conversations and human feedback.

   That is a stateful graph, not a linear service call.
3. **The LangChain ecosystem is first-class only in Python and JavaScript.** LangGraph (durable graphs, checkpointing, interrupts), LangChain (model and tool abstractions) and the LangSmith SDK (tracing, `evaluate`, pytest integration, Prompt Hub) ship there first. The .NET ports are community projects that trail the official releases by months and lack LangGraph entirely.

We want the strengths of both ecosystems: .NET for an enterprise-grade platform (typed APIs, Entra ID, Aspire, OpenTelemetry, a data plane we trust), and the real LangChain stack for reasoning, evaluation and LLMOps.

## Decision

The Python Agent runs the LangGraph reasoning graph and persists thread checkpoints in PostgreSQL. Web owns the browser session, and Knowledge performs scoped retrieval through its read-only MCP tools.

Split the system into **four deployables** with explicit ownership:

| Deployable | Stack | Owns | Exposes |
|------------|-------|------|---------|
| **Web** | Blazor, .NET 11 | Chat UI, citations, debug panel, feedback buttons | HTTPS to users (the only public ingress) |
| **Api / BFF** | ASP.NET Core 11 | Entra ID authentication, input guards, quotas, thread ownership, streaming to the UI | REST + Server-Sent Events (SSE) to Web |
| **Agent** | Python 3.13, LangGraph 1.x, LangChain 1.x | The reasoning graph: route, contextualize, retrieve, grade, rewrite, generate, verify; checkpoints in PostgreSQL; Langfuse tracing (ADR-011) | Agent API (HTTP + SSE run events), internal ingress only |
| **Knowledge** | ASP.NET Core 11, MCP C# SDK | Ingestion, chunking, embeddings, index lifecycle, permission-aware hybrid retrieval | MCP server (Streamable HTTP) with read-only tools, internal ingress only |

[![RAG Navigator v2 Azure target architecture (designed, not deployed; see ADR-010): users reach the Blazor Web UI over HTTPS; Web streams from the Api/BFF over SSE; the Api authenticates with Entra ID and starts runs on the Python LangGraph Agent; the Agent calls the .NET Knowledge service over MCP, Azure OpenAI for chat, PostgreSQL for checkpoints and self-hosted Langfuse for masked traces; Knowledge queries Azure AI Search and Azure OpenAI embeddings. Agent and Knowledge have internal ingress only](../diagrams/svg/target-architecture-v2.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/target-architecture-v2.html)

*Historical M0 design. Click the diagram for the interactive version. Source: [`target-architecture-v2.architecture.json`](../diagrams/src/target-architecture-v2.architecture.json).*

### Communication

| From → To | Protocol | Contract |
|-----------|----------|----------|
| Web → Api | HTTPS, SSE for streamed answers | Api OpenAPI document |
| Api → Agent | HTTP to start and resume runs, SSE for run events | `contracts/agent-api.openapi.yaml`, `contracts/run-events.schema.json` |
| Agent → Knowledge | MCP over Streamable HTTP | `contracts/mcp-tools/*.schema.json` (see ADR-006) |
| Knowledge → Azure AI Search | Azure SDK, Entra ID managed identity | Index schema (doc 10) |
| Agent and Knowledge → Azure OpenAI | Azure SDK / LangChain, managed identity | Model deployments per environment |
| Agent → Langfuse (self-hosted) | OpenTelemetry-based SDK, async batch export | Masked traces (see ADR-011) |
| All services → Azure Monitor | OpenTelemetry (OTLP) | W3C trace context propagated across every hop |

Contracts are versioned in `contracts/` and are the only coupling between the .NET and Python codebases. Both sides generate or validate their types from them in CI.

### Where RAG lives

Retrieval stays in .NET. The agent never talks to Azure AI Search directly; it calls Knowledge tools over MCP. This keeps index knowledge, ACL filtering and ingestion in one place, and lets any MCP client (VS Code, Claude Code) reuse the same retrieval. The agent decides *when* and *how often* to retrieve; Knowledge decides *what* is retrievable for the caller.

### The v1 pipeline stays as a baseline

The classic single-pass pipeline is kept as the `baseline` route of the agent graph. Every evaluation experiment runs both routes, so the agentic design has to prove its value with measured numbers (groundedness, answer correctness, latency, cost), not claims.

### Runtime version policy

| Option | Support ends | Notes |
|--------|--------------|-------|
| .NET 10 (LTS) | Nov 2028 | Released Nov 2025 |
| **.NET 11 (STS), chosen** | Nov 2028 | Released 2026-11-10; STS releases now get 24 months of support |
| .NET 12 (LTS) | Nov 2030 | Expected Nov 2027 |

.NET 11 has the same end-of-support date as .NET 10 and gives us C# 15 and the latest ASP.NET Core, Blazor and Aspire integrations. The upgrade path is **.NET 12 LTS within six months of its GA** (by May 2028). It is tracked as a backlog item, and the Dependabot `microsoft-extensions` group keeps minor versions current until then. Python is pinned to 3.13 with `uv` lock files.

### Non-goals

- **No microservice sprawl.** Four deployables is the ceiling for v2. New capabilities become modules inside an existing service unless a new ADR justifies a fifth.
- **No Kubernetes.** Azure Container Apps covers scale-to-zero, internal ingress, revisions and managed identity at a fraction of the operational cost.
- **No second retrieval path.** Python does not get its own Azure AI Search client.
- **No .NET LangChain port.** If the agent needs a capability, it is built in Python with the official libraries.

## Options Considered

| Option | Verdict | Reason |
|--------|---------|--------|
| **A. Stay .NET-only with Microsoft Agent Framework / Semantic Kernel** | Rejected | Strong for .NET shops, but we lose LangGraph checkpointing and interrupts, LangSmith-native evaluation and the Python evaluation ecosystem (RAGAS, PyRIT). The portfolio goal is to show the LangChain stack. |
| **B. LangChain.NET community port** | Rejected | Unofficial, lags upstream, no LangGraph or LangSmith evaluation APIs. High risk of dead ends. |
| **C. LangGraph.js agent** | Rejected | Official and capable, but the evaluation, red-teaming and data tooling we need (RAGAS, PyRIT, pytest-based LangSmith tests) is Python-first. A third language adds no value. |
| **D. Python agent + .NET platform (chosen)** | Accepted | Uses each ecosystem where it is strongest. The boundary is a small, versioned contract. |
| **E. Python everything** | Rejected | Throws away the .NET platform strengths (Entra ID integration, Aspire, typed BFF) and the existing tested ingestion code. |

## Consequences

### Positive

- The real LangGraph and LangChain libraries, with no wrappers to maintain.
- A clean security boundary: only Web is public; Agent and Knowledge accept internal traffic only, with service identity.
- The data plane (index, ACL, ingestion) is owned by one service and reusable by any MCP client.
- Aspire runs the whole polyglot system locally with one command (`AddUvicornApp().WithUv()` for the agent).

### Negative

- **Two toolchains.** CI, dependency updates, linting and container builds double. Mitigation: shared workflow templates, Dependabot for both ecosystems, one Aspire AppHost.
- **A network hop and a serialization boundary** between Agent and Knowledge. Mitigation: a latency budget per hop (ADR-006) and contract tests on both sides.
- **Distributed tracing is mandatory.** A request crosses four processes. Mitigation: OpenTelemetry everywhere; Langfuse traces share the W3C trace id (ADR-011).
- **Team skills.** Contributors need both C# and Python. Mitigation: ownership by service (see `.github/CODEOWNERS`) and contract-first work so each side can move independently.

### Risks

| Risk | Likelihood | Mitigation |
|------|------------|------------|
| LangGraph or LangChain breaking change | Medium | Pin versions with `uv.lock`, upgrade behind the evaluation gate |
| Contract drift between .NET and Python | Medium | Schemas in `contracts/` are validated in CI; generated clients on both sides |
| Agent latency higher than v1 | High | Baseline route for simple questions, router node, streaming of partial output, latency SLOs in evals |
| Cost of extra LLM calls (grading, verification) | Medium | Cheaper model for graders, cost per question tracked in Langfuse experiments |

## Related Decisions

- [ADR-001](20-adr-001-modular-monolith.md): still applies *inside* each deployable; every service is a modular monolith.
- [ADR-002](21-adr-002-classic-rag.md): superseded. Its pipeline becomes the evaluation baseline.
- ADR-006 (MCP knowledge contract), ADR-007 (LangSmith, superseded by ADR-011 Langfuse), ADR-008 (AI security defense in depth) and ADR-009 (RAG reference design) refine this decision.
