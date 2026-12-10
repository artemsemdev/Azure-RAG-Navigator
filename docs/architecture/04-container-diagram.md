---
classification: public
---

# Container Diagram

Last reviewed 2026-12-10 · Owner Architecture

[![Local runtime containers and their connections](../diagrams/svg/containers.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/containers.html)

| Container | Responsibility |
|---|---|
| Web and BFF | Serve Blazor, establish the browser session, enforce request limits, and stream Agent events. |
| Agent | Run the LangGraph workflow, choose model tiers, apply grounding checks, and persist checkpoints. |
| Knowledge | Index configured documents and expose permission-aware read tools through MCP Streamable HTTP. |
| PostgreSQL with pgvector | Store the local search index and application state in separate logical databases. |
| Keycloak | Issue local OIDC identities with the demo roles. |
| Ollama | Provide chat and embedding models on the host. |
| Langfuse | Receive traces and run evaluations when the optional local LLMOps profile is enabled. |

Aspire starts the local services and provides health and telemetry views. The browser communicates with Web. Web calls Agent's HTTP API, and Agent queries Knowledge through read-only MCP. For the Azure target and private service boundaries, see [Deployment topology](08-deployment-topology.md).

[Agent component workflow](05-component-diagram.md) · [Query sequence](06-query-sequence.md).
