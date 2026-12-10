# RAG Navigator

[![CI](https://github.com/artemsemdev/Azure-RAG-Navigator/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/artemsemdev/Azure-RAG-Navigator/actions/workflows/ci.yml)
[![CodeQL](https://github.com/artemsemdev/Azure-RAG-Navigator/actions/workflows/codeql.yml/badge.svg?branch=master)](https://github.com/artemsemdev/Azure-RAG-Navigator/actions/workflows/codeql.yml)
[![Evaluation](https://github.com/artemsemdev/Azure-RAG-Navigator/actions/workflows/evals.yml/badge.svg?branch=master)](https://github.com/artemsemdev/Azure-RAG-Navigator/actions/workflows/evals.yml)
[![.NET 11](https://img.shields.io/badge/.NET-11-512BD4)](global.json)
[![Python 3.13](https://img.shields.io/badge/Python-3.13-3776AB)](agent/pyproject.toml)
[![License](https://img.shields.io/badge/license-MIT-0E7C66)](LICENSE)

**Ask questions across architecture decisions and runbooks, then open the source that supports the answer.**

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/chat-dark.png">
  <img src="docs/assets/chat-light.png" alt="RAG Navigator answers a question about database failover and links to the runbook.">
</picture>

[Try it locally](#quickstart) · [Watch the demo](#demo) · [Explore the architecture](#architecture) · [See the evaluation](#quality-and-evaluation)

## For leaders and hiring teams

- Engineering decisions are spread across documents. RAG Navigator lets readers ask in plain language and follow citations to the exact indexed chunk.
- Readers can see why a question was refused, and operators can examine a run's timeline, retrieval results and telemetry. [Security and evidence](docs/security/controls-matrix.md).
- A reviewed ablation compared changes to chunking, search, query planning, and evidence packing. No variant cleared the end-to-end adoption bar. The held-out scorecard shows 37.1% correctness for the current configuration and 40.3% for wider context, with an uncertainty interval that includes zero for the difference. [Ablation scorecard](evals/results/golden-v2-agentic-scorecard-test.json).
- The assistant runs locally. The Azure target is documented and validated with Terraform. GitHub Pages hosts the diagrams. [Azure topology](docs/architecture/08-deployment-topology.md) · [Diagram gallery](https://artemsemdev.github.io/Azure-RAG-Navigator/).

## Demo

![Local demo showing a failover question, a cited answer, and the Inspect drawer](docs/assets/ask-inspect.gif)

[Five-minute walkthrough](docs/architecture/25-demo-walkthrough.md) · [Archify Story video](docs/assets/portfolio-story.mp4) · [Interactive diagram gallery](https://artemsemdev.github.io/Azure-RAG-Navigator/)

## What this project demonstrates

| Area | Evidence |
|---|---|
| Solution architecture | [Architecture decisions](docs/architecture/19-architecture-decisions.md) · [v1 to v2 comparison](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/v1-to-v2.html) |
| AI engineering | [Hybrid retrieval and experiment design](docs/architecture/34-adr-009-rag-reference-design.md) |
| .NET platform | [Blazor and BFF](src/Web/) · [Aspire AppHost](src/RAGNavigator.AppHost/) · [Knowledge](src/Knowledge/) |
| Python and LangGraph | [Agent graph and service](agent/src/rag_agent/) |
| Evaluation and LLMOps | [Evaluation pipeline](evals/) · [Langfuse design](docs/architecture/37-adr-011-langfuse.md) |
| Security | [Threat model](docs/security/threat-model.md) · [Defensive control evidence](docs/security/defensive-regression-tests.md) |
| Cloud and IaC | [Validated Azure target](infra/) · [Signed release workflow](.github/workflows/release.yml) |
| Developer experience | [Versioned contracts](contracts/) · [Local profiles](docs/architecture/30-environments-and-secrets.md) · [Contribution guide](CONTRIBUTING.md) |

## Architecture

[![Browser, Web, Agent, Knowledge, PostgreSQL and optional local dependencies](docs/diagrams/png/containers.png)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/containers.html)

1. Blazor Web owns the browser session and streams Agent events through its BFF.
2. LangGraph routes the question, maintains thread context, and controls retrieval and generation.
3. Knowledge serves read-only MCP tools and owns access-scoped hybrid search and ingestion.
4. PostgreSQL with pgvector stores the local index and conversation checkpoints in separate databases.
5. Ollama provides models. Aspire and optional Langfuse expose infrastructure and model telemetry.

[System context](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/system-context.html) · [Azure target](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/deployment-azure.html) · [Architecture delta](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/v1-to-v2.html) · [Capability map](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/capabilities.html)

### Agent workflow

[![LangGraph workflow for routing, contextualization, retrieval, generation and verification](docs/diagrams/png/agent-graph.png)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/agent-graph.html)

| Stage | Responsibility |
|---|---|
| Route and contextualize | Classify intent and resolve references to earlier turns. |
| Plan, retrieve, and fuse | Search directly for simple questions or combine results from a bounded set of subqueries. |
| Grade and rewrite | Check relevance, then retry with a rewritten question if evidence is weak and budget remains. |
| Pack and generate | Fit relevant evidence into the context budget and generate supported claims. |
| Verify and finalize | Check claims and citations, then emit the grounded answer or a refusal. |

## Quality and evaluation

Both variants used the same PostgreSQL index and 19 held-out questions. Baseline, Agentic, and the local judge used Ollama `qwen3:4b`. The index used Ollama `qwen3-embedding:0.6b`. [Experiment conditions](docs/architecture/26-rag-evaluation.md#baseline-vs-agentic-on-the-local-held-out-split).

| Metric | Classic .NET baseline | LangGraph agent |
|---|---:|---:|
| Reference correctness | 3/19 | 7/19 |
| Expected source coverage at five | 0.800 | 0.567 |
| Citation validity | 0.889 | 1.000 |
| Correct refusal on four guard cases | 0/4 | 4/4 |
| p95 response latency in the sequential experiment | 37.40 s | 40.35 s |

[Baseline report](evals/results/golden-v1-qwen3-4b-baseline.json) · [Agentic report](evals/results/golden-v1-qwen3-4b-agentic.json)

A separate 20-reader load test recorded 16 completions across 238 attempts with
p95 first-token and full-answer latency of 82.21 s on the tested host. These
results missed the local benchmark thresholds. [Load test](evals/results/local-capacity-m7.json).

Use `make eval` with the local Aspire and Langfuse profile to reproduce the
comparison. [Evaluation instructions](evals/README.md).

<details>
<summary>Local evaluation dashboard and trace</summary>

The screenshots show a separate one-example run in each variant and a
local Agent trace. The table above comes from the held-out comparison.

![Blazor evaluation dashboard populated by two local Langfuse experiments](docs/assets/evaluations-light.png)

![Langfuse tree of agent and LangGraph observations](docs/assets/langfuse-trace.png)

</details>

## Tech stack

| Layer | Technology | Purpose |
|---|---|---|
| Web and Knowledge | .NET 11, ASP.NET Core, Blazor | Browser experience, typed APIs, ingestion and retrieval |
| Agent | Python 3.13, LangGraph, LangChain | Stateful workflows and model tiers |
| Local infrastructure | Aspire, PostgreSQL, pgvector, Ollama | Reproducible service orchestration, hybrid retrieval and models |
| Identity and telemetry | Keycloak, OpenTelemetry, Aspire dashboard, Langfuse | Optional local identity, tracing, prompt control and experiments |
| Azure target | Container Apps, Entra ID, Azure OpenAI, Azure AI Search, PostgreSQL Flexible Server | Terraform design with private data access and managed identities |

## Quickstart

Install [.NET 11](https://dotnet.microsoft.com/download/dotnet/11.0), the
[Aspire CLI](https://learn.microsoft.com/dotnet/aspire/cli/install), and
[uv](https://docs.astral.sh/uv/getting-started/installation/).

```bash
git clone https://github.com/artemsemdev/Azure-RAG-Navigator.git
cd Azure-RAG-Navigator
RAGNAV_MODE=offline Features__Demo=true aspire run
```

Open the **Web** resource in Aspire and choose a demo conversation. Offline
mode uses deterministic fixtures and runs without Docker, Ollama, or cloud
credentials.

<details>
<summary>Run with local models and Langfuse</summary>

Start Docker. On macOS, start Ollama and pull the models.

```bash
ollama pull qwen3:8b
ollama pull qwen3:4b
ollama pull qwen3-embedding:0.6b
Features__Inspect=true Features__LlmOps=true aspire run
```

On Linux the default Aspire profile starts Ollama. The local defaults are
`qwen3:8b` for reasoning, `qwen3:4b` for fast steps and
`qwen3-embedding:0.6b` for embeddings. Open **Web** and index the corpus using
the [local setup and ingestion instructions](docs/architecture/18-operations-runbook.md).
Use [ADR-010](docs/architecture/36-adr-010-local-first-runtime.md) for profile
details.

</details>

## Repository and documentation

| Path | Contents |
|---|---|
| [src/](src/) | .NET apps, Knowledge library, infrastructure adapters and shared records |
| [agent/](agent/) | Python agent and its tests |
| [contracts/](contracts/) | Cross-service OpenAPI and JSON Schema |
| [evals/](evals/) | Datasets, evaluators and reproducible reports |
| [infra/](infra/) | Azure target Terraform and offline validation |
| [docs/](docs/README.md) | Architecture, security, operations, and the documentation map by audience |

[Roadmap and milestones](https://github.com/artemsemdev/Azure-RAG-Navigator/issues/107) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [MIT license](LICENSE)

Maintained by [Artem Semenov](https://github.com/artemsemdev).
