# RAG Navigator

[![CI](https://github.com/artemsemdev/RAG-Navigator/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/artemsemdev/RAG-Navigator/actions/workflows/ci.yml)
[![CodeQL](https://github.com/artemsemdev/RAG-Navigator/actions/workflows/codeql.yml/badge.svg?branch=master)](https://github.com/artemsemdev/RAG-Navigator/actions/workflows/codeql.yml)

**Engineering Knowledge Assistant** — A code-first Retrieval-Augmented Generation (RAG) application built with .NET, Azure OpenAI, and Azure AI Search.

<!-- Screenshot or GIF of the running app goes here.
     Capture the chat interface answering a question with citations visible.
     Place the image in docs/images/ and uncomment the line below:
-->
<!-- ![RAG Navigator in action](docs/images/demo.gif) -->

This project demonstrates two capabilities:
1. **Azure GenAI / RAG implementation** — a complete, working RAG pipeline with direct Azure SDK usage
2. **Solution architecture** — comprehensive architecture documentation, design decisions, and production-readiness thinking

Every pipeline step (chunking, embedding, retrieval, prompt construction, answer generation, citation extraction) is fully visible in the code — no black-box orchestration frameworks.

## v2: Local-First Demo (in progress)

RAG Navigator v2 rebuilds the assistant as a .NET 11 platform with a Python LangGraph agent ([ADR-005](docs/architecture/27-adr-005-polyglot-agentic-architecture.md)). It is a **demonstration project**: nothing is deployed, and no cloud account or API key is needed. Everything runs on one machine in Docker, and every claim is backed by a local run ([ADR-010](docs/architecture/36-adr-010-local-first-runtime.md)).

[![RAG Navigator v2 local runtime: Web, Api, Agent, Knowledge, PostgreSQL with pgvector, Keycloak and optional Langfuse and reranker run in Docker under Aspire; Ollama runs on the host](docs/diagrams/svg/local-runtime-v2.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/local-runtime-v2.html)

| Capability | Runs locally | Azure target (designed, not deployed) |
|------------|--------------|----------------------------------------|
| Chat and embeddings | Ollama on the host | Azure OpenAI |
| Hybrid retrieval and reranking | PostgreSQL + pgvector, cross-encoder on TEI | Azure AI Search with the semantic ranker |
| LLM tracing, datasets, experiments, prompts | Self-hosted Langfuse ([ADR-011](docs/architecture/37-adr-011-langfuse.md)) | Self-hosted Langfuse |
| Sign-in and groups | Keycloak demo realm | Entra ID |
| Telemetry | Aspire dashboard | Azure Monitor |

Requirements once M1 lands: Docker with 8 GB of memory, Ollama, and `aspire run`. Progress is tracked in the [v2 roadmap](https://github.com/artemsemdev/Azure-RAG-Navigator/issues/107). The sections below describe the **v1** application, which still needs Azure OpenAI and Azure AI Search until v2 replaces it at cutover (#67).

## Architecture

```mermaid
graph TB
    subgraph "Web UI (Razor Pages)"
        UI[Chat Interface]
        AP[Architecture Pages]
        DB[Debug Panel]
    end

    subgraph "Application Layer"
        RO[RagOrchestrator]
        DP[DocumentProcessor]
        PB[PromptBuilder]
        CH[MarkdownDocumentChunker]
    end

    subgraph "Infrastructure Layer"
        ES[EmbeddingService]
        CS[ChatCompletionService]
        IS[SearchIndexService]
        RS[RetrievalService]
    end

    subgraph "Azure Services"
        AOAI[Azure OpenAI]
        AIS[Azure AI Search]
    end

    UI -->|question| RO
    RO --> ES
    RO --> RS
    RO --> CS
    RO --> PB

    AP -.-> UI
    DB -.->|debug info| RO

    DP --> CH
    DP --> ES
    DP --> IS

    ES --> AOAI
    CS --> AOAI
    IS --> AIS
    RS --> AIS

    style AOAI fill:#0078D4,color:#fff
    style AIS fill:#0078D4,color:#fff
```

### Data Flow

**Query Pipeline:**
```
User Question → Embed Query → Hybrid Search (keyword + vector, RRF fusion) → Semantic Re-Ranking (L2) → Grounded Prompt → LLM Answer → Citations
```

**Ingestion Pipeline:**
```
Files (.md/.txt) → Heading-aware Chunking → Batch Embedding → Index Schema Creation → Upload to Azure AI Search
```

## Key Design Decisions

| Decision | Rationale | ADR |
|----------|-----------|-----|
| **Modular monolith** | Right-sized for scope; clean internal boundaries without distributed system complexity | [ADR-001](docs/architecture/20-adr-001-modular-monolith.md) |
| **Code-first RAG** | Direct SDK usage makes every pipeline step visible and explainable | [ADR-002](docs/architecture/21-adr-002-classic-rag.md) |
| **Hybrid retrieval + semantic ranking** | BM25 keyword + HNSW vector, merged by RRF, re-ranked by semantic ranker (L2) | [ADR-003](docs/architecture/22-adr-003-hybrid-retrieval.md) |
| **Docs as corpus** | Architecture docs are indexed so the system can answer questions about its own design | [ADR-004](docs/architecture/23-adr-004-docs-as-corpus.md) |

## Features

- **Document ingestion** — markdown-aware semantic chunking (heading-split, 1500-char max, 200-char overlap)
- **Hybrid retrieval + semantic ranking** — BM25 keyword + HNSW vector search, merged by Reciprocal Rank Fusion, re-ranked by Azure AI Search semantic ranker
- **Grounded answers** — explicit citations with source file, section, and evidence snippets
- **Debug mode** — inspect retrieved chunks, relevance scores, and the full prompt
- **Architecture pages** — built-in UI for architecture overview, ADRs, and operational runbook
- **Self-documenting** — the system indexes and answers questions about its own architecture
- **Programmatic index** — search index schema created from code, not Azure Portal
- **Security hardening** — OWASP controls: input sanitization, prompt injection detection, rate limiting, security headers, CSRF protection, admin key auth
- **Clean architecture** — interfaces, dependency injection, three-layer separation

## Project Structure

```
RAGNavigator/
├── src/
│   ├── Application/          # BaselineRagPipeline, prompt assembly, chat results
│   ├── Contracts/            # Agent API, event and MCP records
│   ├── Knowledge/            # Chunking, ingestion, index and retrieval ports
│   │   └── Search/           # Azure AI Search target adapter
│   ├── Infrastructure/       # Ollama and Azure OpenAI model adapters
│   └── Web/                  # ASP.NET Core Razor Pages + Minimal API
│       ├── Configuration/     # Auth, telemetry, env mapping, rate limiting setup
│       ├── Endpoints/         # Chat and index Minimal API endpoint modules
│       ├── Middleware/        # SecurityHeadersMiddleware
│       ├── Services/          # Web-only helpers such as document folder resolution
│       └── Pages/            # Chat, Architecture, Decisions, Operations
├── tests/                    # xUnit tests (chunking, prompt assembly, integration)
├── infra/                    # Terraform IaC (Azure OpenAI + AI Search + App Service)
│   ├── modules/              # openai, search, app-service modules
│   └── environments/         # Per-environment tfvars (dev, staging, prod)
├── sample-data/              # Engineering documents (ADRs, runbooks, postmortems)
├── docs/architecture/        # 27 architecture documents (also indexed as corpus)
└── RAGNavigator.slnx
```

## Architecture Documentation

The `docs/architecture/` folder contains a complete solution architecture package:

| Document | Description |
|----------|-------------|
| [00 Solution Overview](docs/architecture/00-solution-overview.md) | Business context, goals, scope, trade-offs |
| [01 Functional Requirements](docs/architecture/01-functional-requirements.md) | Use cases, user journeys, data flows |
| [02 Non-Functional Requirements](docs/architecture/02-non-functional-requirements.md) | Availability, latency, security, scalability, cost |
| [03 Context Diagram](docs/architecture/03-context-diagram.md) | System context with actors and boundaries |
| [04 Container Diagram](docs/architecture/04-container-diagram.md) | Container-level architecture |
| [05 Component Diagram](docs/architecture/05-component-diagram.md) | Internal components and dependencies |
| [06 Query Sequence](docs/architecture/06-query-sequence.md) | End-to-end question answering flow |
| [07 Ingestion Sequence](docs/architecture/07-ingestion-sequence.md) | Document ingestion pipeline |
| [08 Deployment Topology](docs/architecture/08-deployment-topology.md) | Local dev, Azure target, network hardening |
| [09 Data Model](docs/architecture/09-data-model.md) | All domain models and their relationships |
| [10 Search Index Schema](docs/architecture/10-search-index-schema.md) | Azure AI Search field definitions and rationale |
| [11 Security & Threat Model](docs/architecture/11-security-and-threat-model.md) | Trust boundaries, threats, mitigations |
| [12 Identity & Access](docs/architecture/12-identity-and-access.md) | Auth strategy, RBAC, managed identity |
| [13 Reliability & Resilience](docs/architecture/13-reliability-and-resilience.md) | Retries, timeouts, failure handling |
| [14 Observability](docs/architecture/14-observability.md) | Logging, metrics, tracing, alerting |
| [15 Performance & Scale](docs/architecture/15-performance-and-scale.md) | Bottlenecks, latency breakdown, scaling path |
| [16 Cost Considerations](docs/architecture/16-cost-considerations.md) | Cost drivers, estimates, optimization |
| [17 CI/CD & Release](docs/architecture/17-ci-cd-and-release-strategy.md) | Pipeline design, environments, rollback |
| [18 Operations Runbook](docs/architecture/18-operations-runbook.md) | Reindexing, troubleshooting, validation |
| [19 Architecture Decisions](docs/architecture/19-architecture-decisions.md) | Decision summary and principles |
| [20-23 ADRs](docs/architecture/20-adr-001-modular-monolith.md) | Four detailed architecture decision records |
| [24 Well-Architected Review](docs/architecture/24-well-architected-review.md) | Azure WAF assessment across 5 pillars |
| [25 Demo Walkthrough](docs/architecture/25-demo-walkthrough.md) | 5-minute interview demo script |
| [26 RAG Evaluation](docs/architecture/26-rag-evaluation.md) | Golden questions and retrieval quality evaluation strategy |

All architecture documents are indexed as part of the RAG corpus — the assistant can answer questions about its own design.

## Azure Resource Requirements

| Resource | SKU | Purpose |
|----------|-----|---------|
| Azure OpenAI | Standard S0 | Chat completion + embeddings |
| Azure AI Search | Basic or Standard | Hybrid search index |

### Required Model Deployments

| Deployment | Model | Purpose |
|------------|-------|---------|
| Chat | `gpt-4o` (or `gpt-4o-mini`) | Answer generation |
| Embeddings | `text-embedding-ada-002` (or `text-embedding-3-small`) | Document + query embeddings |

## Run locally

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) (see `global.json`)
- [Aspire CLI](https://learn.microsoft.com/dotnet/aspire/cli/install)
- [uv](https://docs.astral.sh/uv/getting-started/installation/) for the Python agent (installs Python 3.13 when needed)

```bash
git clone https://github.com/artemsemdev/Azure-RAG-Navigator.git
cd Azure-RAG-Navigator
dotnet build
dotnet test --solution RAGNavigator.slnx
ASPIRE_CLI_TELEMETRY_OPTOUT=1 aspire run
```

Open the dashboard URL printed by Aspire and follow the Web resource's endpoint.
The dashboard collects OpenTelemetry logs, traces and metrics. The Web resource
reports readiness at `/health` and liveness at `/alive`. Aspire generates the
local indexing key in the AppHost user secrets on first run. The Agent resource
reports readiness at `/health`. See [agent development](agent/README.md).

For a run without Docker, Ollama or credentials, start
`RAGNAV_MODE=offline aspire run`. The two local services load the sample and
architecture documents into an in-memory BM25 index. MCP searches the local
corpus, and Web labels its canned answers with `mode: offline`.
The corpus is loaded at startup, so the reindex action is unavailable in
this profile.

The `local` profile uses Ollama for chat and embeddings. On macOS, start Ollama
on the host, run `ollama pull qwen3:4b` and `ollama pull qwen3-embedding:0.6b`,
and optionally set `OLLAMA_ENDPOINT` (default `http://127.0.0.1:11434`). On
Linux, Aspire starts Ollama and caches the models in a Docker volume.

`MODEL_CHAT_REASONING` and `MODEL_CHAT_FAST` both default to `qwen3:4b`
(2.5 GB, temporary until #42). Chat uses an 8192-token context to fit the demo laptop. `MODEL_EMBEDDINGS` defaults to
`qwen3-embedding:0.6b` (639 MB, 1024 dimensions). Aspire starts PostgreSQL 17 with
pgvector for local indexing and chat. The Knowledge Service applies schema migrations at startup.
The database persists in a Docker volume, and Aspire stores its generated password
in the AppHost user secrets. For a standalone runtime, supply the local
`ConnectionStrings__knowledge` connection string to both processes and set
`Knowledge__Endpoint` on Web to the Knowledge Service’s loopback HTTP address.

The Web **Reindex** action queues an ingestion job. Enter the local admin key
generated by Aspire. The dashboard identifies the Knowledge Service endpoint,
where `POST /admin/ingestions` returns the job ID and
`GET /admin/ingestions/{id}` returns progress and results. The service also
serves `GET /documents` and `GET /documents/{id}/chunks`. These routes require
`X-Admin-Key`. Jobs run one at a time and their status is kept in memory.
Run the model smoke in isolation with `RAG_NAVIGATOR_RUN_OLLAMA_SMOKE=1 dotnet test --project tests/RAGNavigator.IntegrationTests -- --filter-trait Category=LocalModel`.
The `azure` runtime profile is the documented target and is exercised only
with mocks, per [ADR-010](docs/architecture/36-adr-010-local-first-runtime.md).

The Web resource serves its OpenAPI 3.1 document at `/openapi/v1.json` and
the Scalar reference at `/scalar/v1` in Development. CI compares the built
document with `openapi/v1.json`. To refresh the checked-in document, run
`dotnet build -c Release` and copy `src/Web/bin/Release/net11.0/openapi/v1.json`
to `openapi/v1.json`.

### Test and coverage

The unit and integration suites use Microsoft.Testing.Platform. The integration
suite starts Aspire with test-only model and retrieval fixtures. To reproduce
the CI coverage run:

```bash
dotnet test --solution RAGNavigator.slnx -c Release \
  --results-directory TestResults --results-directory-layout per-module -- \
  --filter-not-trait Category=LiveAzure --filter-not-trait Category=LocalModel \
  --coverage --coverage-output-format cobertura --coverage-output coverage.cobertura.xml
dotnet tool restore
dotnet tool run reportgenerator '-reports:TestResults/**/coverage.cobertura.xml' \
  '-targetdir:coverage' '-reporttypes:Cobertura;MarkdownSummaryGithub' \
  '-assemblyfilters:+RAGNavigator.*;-RAGNavigator.SmokeFixtures;-RAGNavigator.*Tests' \
  '-filefilters:-**/obj/**'
```

CI attaches `Cobertura.xml` and shows coverage in the check summary.

### Run the Web container

The .NET SDK publishes the Web image to the local Docker daemon. The image
uses the .NET 11 Ubuntu 26.04 Resolute chiseled base and runs as UID 1654.

```bash
dotnet publish src/Web -c Release --os linux /t:PublishContainer
docker run --rm --publish 127.0.0.1:5183:8080 ragnavigator-web:latest
```

From another terminal, run `curl --fail http://127.0.0.1:5183/health`. The image
binds to port 8080 in the container. Docker exposes it only on local loopback.

## Authentication

| Mode | When | How |
|------|------|-----|
| **API Key** | Legacy Azure adapter configuration | `AZURE_OPENAI_API_KEY` and `AZURE_SEARCH_API_KEY` |
| **DefaultAzureCredential** | Azure / `az login` | Leave API key vars empty |
| **Managed Identity** | Production | Assign RBAC roles, no keys needed |

For endpoint access, `/api/chat` is anonymous by default for local demo use. Set `CHAT_API_KEY` to require `X-Chat-Key` on chat requests; set `REQUIRE_CHAT_API_KEY=true` to fail closed if the key is missing. Configure `ADMIN_API_KEY` for the Web BFF and the matching `Security__AdminApiKey` on Knowledge to enable local ingestion. Set `AUTH_MODE=Bearer`, `JWT_AUTHORITY`, and `JWT_AUDIENCE` to require Entra-compatible bearer tokens on chat and reindex endpoints; reindex also requires one of `Security:Jwt:AdminRoles`.

**Required RBAC roles (production):**
- **Cognitive Services OpenAI User** on the Azure OpenAI resource
- **Search Index Data Contributor** on the Azure AI Search resource

## Security (OWASP)

| Control | Implementation |
|---------|---------------|
| **Prompt injection** | `InputSanitizer` (13 pattern categories) + escaped `<user_question>` delimiters + system prompt hardening + low temperature |
| **Rate limiting** | Per-IP fixed-window: 20 req/min on chat, 3 req/hour on reindex |
| **Security headers** | CSP, X-Frame-Options, X-Content-Type-Options, Referrer-Policy, Permissions-Policy, HSTS |
| **CSRF protection** | Content-Type validation (JSON-only on POST endpoints) |
| **Chat protection** | Optional `X-Chat-Key` fixed-time validation via `CHAT_API_KEY` |
| **Admin protection** | `X-Admin-Key` header required for Knowledge ingestion and document endpoints; fixed-time validation |
| **Bearer auth mode** | Optional JWT bearer authentication for Entra-compatible production deployments |
| **Debug mode gating** | Disabled in production; system prompt stripped from debug output |
| **Input sanitization** | Control character stripping, invisible Unicode removal, whitespace normalization |
| **Error handling** | Generic error responses in production — no stack traces or Azure SDK details |
| **Path traversal** | `SampleDataPath` validated against repo root |
| **Corpus integrity** | Documents are operator-controlled (file system), no user uploads |
| **Secret management** | Environment variables for dev; Key Vault + managed identity for production |
| **Least privilege** | RBAC roles grant only the permissions the app needs |

See [Security & Threat Model](docs/architecture/11-security-and-threat-model.md) for the full threat analysis.

## Non-Functional Thinking

| Aspect | Current (Demo) | Production Path |
|--------|---------------|-----------------|
| **Availability** | Single instance | Container Apps with 2+ replicas |
| **Latency** | 2-5s (LLM-dominated) | SSE streaming for perceived latency |
| **Observability** | Structured logging + debug mode | Application Insights + Grafana dashboards |
| **Reliability** | SDK retries, cancellation tokens | Circuit breakers, health checks, blue-green indexing |
| **Cost** | ~$76/month (Basic Search + pay-as-you-go) | Cost alerts, caching, incremental indexing |
| **Scalability** | Stateless (ready for horizontal scaling) | Search replicas, OpenAI PTU, background ingestion |

See [Well-Architected Review](docs/architecture/24-well-architected-review.md) for the full WAF assessment.

## How It Works

### Chunking
Heading-aware markdown splitting: split on `##`/`###` boundaries, sub-split large sections on paragraphs, apply 200-char overlap. Each chunk retains source file, section heading, and sequence index.

### Hybrid Search + Semantic Ranking
BM25 keyword search + HNSW vector search, merged by Azure AI Search's Reciprocal Rank Fusion, then re-ranked by Azure AI Search's semantic ranker (L2). Keyword catches exact terms and acronyms; vector catches semantic similarity and paraphrasing; semantic ranking uses deep language understanding to promote the most relevant results. Extractive captions and reranker scores are available in the debug panel.

### Grounding
The system prompt restricts answers to provided context only. Temperature is set to 0.1. Each retrieved chunk is assigned a local source id such as `[S1]`, and the LLM is instructed to cite those source ids. If retrieval produces no relevant context, the orchestrator returns a deterministic "not enough information" response without calling the LLM.

### Citations
`PromptBuilder.ExtractCitations` parses source-id references such as `[S1]` from the LLM response and maps them back to retrieved chunks for source file, section, and evidence snippets. Unknown source ids are ignored.

## Sample Data

| File | Type |
|------|------|
| `adr-001-event-driven-architecture.md` | Architecture Decision Record |
| `adr-002-aks-multitenancy.md` | Architecture Decision Record |
| `runbook-database-failover.md` | Operations Runbook |
| `postmortem-2024-02-api-outage.md` | Incident Postmortem |
| `onboarding-platform-team.md` | Onboarding Guide |
| `standard-api-design-guidelines.md` | Platform Standard |
| `standard-observability.md` | Platform Standard |

Plus 27 architecture documents in `docs/architecture/` covering solution design, security, reliability, cost, operations, and RAG evaluation.

## Limitations & Honest Trade-offs

| Simplification | Why | Production Alternative |
|---------------|-----|----------------------|
| No individual user identity | Focus on RAG pipeline | Azure AD / Entra ID |
| Synchronous reindexing | Acceptable for ~33 docs | Background worker with progress |
| No streaming | Avoids async endpoint complexity | SSE token-by-token delivery |
| Environment variable secrets | Simpler local dev | Azure Key Vault |
| Full reindex only | Deterministic, idempotent | Incremental with change detection |
| No conversation memory | Keeps query pipeline simple | Sliding window of prior Q&A |

## Future Evolution

| Enhancement | Complexity | Value |
|-------------|-----------|-------|
| ~~Semantic ranker~~ | ~~Low~~ | ~~L2 re-ranking for better relevance~~ ✅ Done |
| Application Insights | Low | Automatic telemetry |
| Health check endpoints | Low | Orchestrator probes |
| SSE streaming | Medium | Better perceived latency |
| Azure AD authentication | Medium | User identity |
| Document upload | Medium | Self-service corpus management |
| Conversation memory | Medium | Multi-turn context |
| ~~Terraform IaC~~ | ~~Medium~~ | ~~Reproducible infrastructure~~ ✅ Done — see `infra/` |
| Agentic retrieval | High | Multi-step query decomposition |

## Tech Stack

- **.NET 11** / ASP.NET Core Razor Pages
- **Azure.AI.OpenAI** SDK (chat + embeddings)
- **Azure.Search.Documents** SDK (index management + hybrid search)
- **Azure.Identity** (DefaultAzureCredential)
- **xUnit** (unit tests)
- Vanilla CSS + JavaScript (no frontend framework)

### Local Baseline and Agentic comparison

On 19 held-out questions, the Agentic path returned valid citations on every scored run and refused all four unsupported or injection cases. The Baseline covered more expected sources. Both used the same local Qwen3 4B model and PostgreSQL index. [Results and reproduction](docs/architecture/26-rag-evaluation.md#baseline-vs-agentic-on-the-local-held-out-split)

### RAG techniques scorecard

The ablation compared each technique with the current configuration on 119 reviewed dev questions, then ran the best one on 62 held-out test questions. Both runs used local Qwen3 4B. Intervals are paired bootstrap 95% intervals.

| Technique | Δ correctness [95% CI] | Δ P50 latency | Δ cost per 1k questions | Adopted? |
|---|---:|---:|---:|---|
| Structure-aware chunking | dev +1.7 pts [−4.2, +7.6] (nDCG@10 +0.035, significant) | −1.8 s | −1% | No |
| Eight evidence chunks | test +3.2 pts [−3.2, +9.7] | +5.8 s | +26% | No |
| Multi-query paraphrases | dev +0.0 pts [−2.5, +2.5] | +0.9 s | +2% | No |
| No context engineering | dev +0.8 pts [−5.0, +6.7] | −4.5 s | +1% | No, kept on |
| Contextual retrieval, smaller or binary embeddings, cross-encoder | no retrieval gain | — | — | No |

No technique showed a significant end-to-end gain, so the production configuration is unchanged. The local generator refuses about 45% of answerable questions, and that limits every variant. [Scorecard and method](docs/architecture/26-rag-evaluation.md#rag-techniques-scorecard)
