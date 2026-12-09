---
classification: public
---

# ADR-010: Local-First Runtime: Docker Is the Only Running Environment, Azure Is the Documented Target

**Status:** Accepted
**Date:** 2026-12-07
**Context:** RAG Navigator v2: the project is a demonstration and is never deployed
**Amends:** [ADR-005](27-adr-005-polyglot-agentic-architecture.md), [ADR-009](34-adr-009-rag-reference-design.md), [environments and secrets](30-environments-and-secrets.md)

## Context

RAG Navigator is a portfolio and demonstration project. The owner has decided that:

- nothing is deployed to Azure or any other cloud;
- no real keys or accounts are provisioned: no Azure OpenAI, AI Search, Entra ID or LangSmith;
- every claim that something works is proven by running it locally in Docker and showing the evidence (test output, logs, screenshots).

The decisions made before this one assumed shared Azure dev resources, Entra ID, Key Vault and a LangSmith SaaS workspace (ADR-005, ADR-007, ADR-009, #23). Code built on those assumptions could only be demonstrated by someone holding the keys. A demo has to run for anyone who clones the repository.

## Decision

**Two profiles.** Every external capability sits behind a port with two adapters:

- **`local`** is the only profile that runs. Aspire starts it on a laptop and CI starts it in containers. It needs no accounts and no secrets.
- **`azure`** is the documented target architecture. Its adapters and Terraform are written, compiled and checked by static analysis and mocked tests. **They are never deployed and never called against real Azure.** The documentation says so wherever they appear.

### Capability map

| Capability | Port (code) | `local` adapter (runs, tested) | `azure` target (documented, not deployed) |
|------------|-------------|--------------------------------|-------------------------------------------|
| Chat models, aliases `chat-reasoning` and `chat-fast` | `IChatClient` (.NET), `BaseChatModel` (Python) | **Ollama** on the host; 8B-class and 4B-class open models with tool calling, chosen by evaluation in #42 | Azure OpenAI deployments |
| Embeddings, alias `embeddings` | `IEmbeddingGenerator` | **Ollama** `qwen3-embedding:0.6b`, 1024 dimensions | Azure OpenAI `text-embedding-3-large` |
| Hybrid retrieval | `IRetrievalBackend` in Knowledge | **PostgreSQL 17 + pgvector 0.8**: `halfvec` HNSW index plus full-text GIN index, fused with RRF in SQL | Azure AI Search hybrid query |
| Reranking | `IReranker` | **Cross-encoder** served by Text Embeddings Inference (TEI) on CPU | Azure AI Search semantic ranker |
| LLM tracing, datasets, experiments, prompts, feedback | Langfuse SDK and OpenTelemetry | **Langfuse, self-hosted** in Docker ([ADR-011](37-adr-011-langfuse.md)) | Langfuse self-hosted on Azure |
| Sign-in, roles, groups | OpenID Connect | **Keycloak** container with a demo realm (users in different groups for the ACL demo) | Entra ID |
| Prompt-injection classifier | `IPromptAttackDetector` | Deterministic screening at ingestion and runtime, with a structured agent routing verdict (#70, #71) | Azure AI Content Safety Prompt Shields |
| Checkpoints, threads | PostgreSQL | PostgreSQL container (the same server as retrieval, separate database) | Azure Database for PostgreSQL |
| Telemetry | OpenTelemetry (OTLP) | Aspire dashboard | Azure Monitor |
| Secrets | Configuration | Values generated on first run into git-ignored user secrets; no real secret exists | Key Vault and managed identity |

The ports are what the services depend on. Domain code never references Ollama, pgvector, Keycloak or Azure SDK types directly.

[![RAG Navigator v2 local runtime: a browser on the developer machine reaches the Web UI on localhost; Web, Api, Agent, Knowledge, PostgreSQL with pgvector, Keycloak and the optional Langfuse and reranker run in Docker under Aspire; Ollama runs on the host for chat and embeddings; every service sends OpenTelemetry to the Aspire dashboard; published ports bind to 127.0.0.1](../diagrams/svg/local-runtime-v2.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/local-runtime-v2.html)

*Click the diagram for the interactive version. Source: [`local-runtime-v2.architecture.json`](../diagrams/src/local-runtime-v2.architecture.json). The Azure target is [`target-architecture-v2`](../diagrams/src/target-architecture-v2.architecture.json) in ADR-005.*

### Laptop budget

The default `aspire run` must work on a 16 GB laptop with Docker limited to 8 GB of memory. The spike below showed that Langfuse alone needs about 2.8 GB, that large cross-encoders do not fit at all, and that loading one next to Langfuse made the 8 GB Docker VM unresponsive. Therefore:

1. **Ollama runs on the host, not in Docker.** On macOS this gives the models the GPU through Metal and keeps several gigabytes out of the Docker VM. On Linux and in CI, Aspire starts the `ollama/ollama` container instead.
2. **Heavy resources are opt-in.** Langfuse and the reranker are optional AppHost resources, switched on with configuration (`Features:LlmOps`, `Features:Reranker`). The core demo (Web, Api, Agent, Knowledge, PostgreSQL, Keycloak) runs without them.
4. **Small reranker by default.** The default cross-encoder is a MiniLM-class model (about 0.6 GB). Larger rerankers can run natively on the host (TEI supports Apple Silicon through Homebrew), never inside the default Docker budget. The model and the candidate-pool size are chosen in #109.
3. **Models are pulled once** and cached in named volumes. The first run documents the download size.

### Three test tiers

| Tier | Where | Models | What it proves |
|------|-------|--------|----------------|
| **1. Unit and contract** | Every PR, GitHub-hosted runner | Deterministic fakes: scripted chat model, hash-based embeddings (#38) | Graph logic, contracts, guards, ACL filtering, error paths. Fast and stable. |
| **2. Integration** | Every PR for retrieval; nightly and on the `run-evals` label for the agent | Small real models in the Ollama container on CPU, pinned by digest | Retrieval quality metrics (recall@k, MRR, nDCG) and an end-to-end smoke run through all four services |
| **3. Full local evaluation** | A developer machine, `make eval` | The demo models through host Ollama, Langfuse on | Generation quality (RAG triad, LLM-as-judge) and the Baseline vs Agentic experiment. Results are exported to `evals/results/` and committed with the PR that changes behavior. |

CI needs **no secrets** in any tier. Forks can run every check.

### How the Azure target is kept honest without deploying it

- Terraform runs `fmt`, `validate`, `tflint` and `checkov` on every change, and `terraform test` with `mock_provider` blocks covers naming, RBAC assignments and network rules. `plan` and `apply` against a subscription are never run.
- Azure adapters compile in the same solution and are unit-tested against recorded HTTP responses and SDK mocks. Integration tests exist only for `local` adapters.
- Each Azure adapter and Terraform module carries the label **"designed, not deployed"** in its README, and the architecture docs keep the same wording.
- Behavior that cannot be proven locally (the semantic ranker's quality, Prompt Shields' detection rate, Entra token formats) is listed as an open assumption in the as-built security case (#79), not presented as verified.

### Spike evidence (2026-12-07)

Run on an Apple Silicon laptop with Docker limited to 8 GB, against this repository's `docs/architecture` and `docs/security` (237 heading-level chunks):

| Check | Result |
|-------|--------|
| pgvector | `pgvector/pgvector:pg17`: PostgreSQL 17.12 with pgvector 0.8.7 |
| Embeddings (host Ollama, `qwen3-embedding:0.6b`) | 237 chunks in 19.2 s (81 ms per chunk); query embedding 80–100 ms |
| Hybrid query (HNSW + GIN, RRF over two top-50 lists) | About 200 ms end to end, including `docker exec`. The expected document ranked first for all three test questions |
| Full-text side | `websearch_to_tsquery` joins every word of a natural-language question with AND and matched almost nothing. Knowledge must build an OR query from the terms and weight headings. Tracked in #147. |
| Langfuse 4.94 (web, worker, PostgreSQL, ClickHouse, Redis, MinIO) | Healthy 75 s after `up`; about 2.8 GB of memory at idle. Traces, generation and retriever observations, a dataset, an experiment and evaluator scores were written with the Python SDK and read back through the public API |
| Langfuse plus `BAAI/bge-reranker-v2-m3` on TEI CPU together | The 8 GB Docker VM became unresponsive while the model loaded and needed a Docker restart |
| Large rerankers alone (TEI `cpu-arm64-1.9`) | `BAAI/bge-reranker-v2-m3` was OOM-killed with a 6 GB container limit, `BAAI/bge-reranker-base` with 3 GB, both while fetching their ONNX weights |
| `cross-encoder/ms-marco-MiniLM-L-6-v2` on TEI CPU | About 0.6 GB. Reranked 40 hybrid candidates in about 2 s (50 ms per pair); the expected section moved to or stayed at rank 1 for all three questions. 2 s is too slow for 50 candidates on every query, so #109 sizes the pool |

## Options Considered

| Option | Verdict | Reason |
|--------|---------|--------|
| **A. Shared Azure dev environment with real keys** | Rejected | Costs money and needs accounts the owner will not provision. Nobody else could run the demo. |
| **B. Local only, remove Azure from the design** | Rejected | The portfolio goal is an Azure architecture. Removing it discards the identity, network and deployment design work. |
| **C. Local runtime, Azure as a validated paper target (chosen)** | Accepted | Anyone can run and verify the system. The Azure design stays reviewable and statically checked, and is honestly labeled as not deployed. |
| **D. Fakes and recorded responses only** | Rejected | Fast, but gives no real retrieval or generation quality signal. The RAG experiment plan (ADR-009) would be meaningless. |

## Consequences

### Positive

- Zero cloud cost and zero secrets. `git clone` and `aspire run` are enough to see the whole system work.
- CI is fully reproducible and works on forks.
- Data never leaves the machine, so tracing full prompts is safe by construction.

### Negative

- **Lower model quality.** Local 4–8B models are weaker than hosted GPT-class models. Evaluation results are valid for comparing variants on the same models, not as absolute quality claims. The README states the models used for every published number.
- **Azure adapters are unproven.** Mitigation: mocked tests, static analysis and the "designed, not deployed" label.
- **Heavier laptop footprint.** Mitigation: host Ollama, opt-in Langfuse and reranker, documented requirements.
- **Feature drift between profiles.** The local stack has no exact semantic-ranker or Prompt Shields equivalent. Mitigation: ports define behavior, not vendor features, and ADR-009 stages are described in terms of the port.

## Related Decisions

- [ADR-005](27-adr-005-polyglot-agentic-architecture.md): the four deployables are unchanged; the Azure Container Apps topology becomes the target, not a running environment.
- [ADR-007](29-adr-007-langsmith.md): superseded by [ADR-011](37-adr-011-langfuse.md), because LangSmith needs a SaaS account and key.
- [ADR-009](34-adr-009-rag-reference-design.md): its stages run on the `local` retrieval adapter; the semantic ranker stage becomes "cross-encoder reranker".
- [Environments and secrets](30-environments-and-secrets.md): rewritten for the `local` profile.
