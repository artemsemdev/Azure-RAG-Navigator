# Changelog

Significant changes are recorded using the [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
structure.

## [Unreleased]

## [2.0.0]

### Added

- Blazor chat with Agent event streaming, thread history, citations, inspection, Source Explorer and an evaluation dashboard.
- Python LangGraph Agent and the .NET Knowledge service with a read-only MCP interface.
- Local Aspire profiles with PostgreSQL and pgvector, Ollama, optional Keycloak and Langfuse, and deterministic offline fixtures.
- Versioned quality evaluations, defensive control evidence, interactive architecture diagrams, and a recorded walkthrough.
- Signed Web, Agent and Knowledge images on GHCR with SPDX SBOMs, provenance, and digest-pulled smoke tests.
- Terraform-validated Azure Container Apps target with managed identities and private data services.

### Changed

- .NET 11 is the platform baseline. The classic .NET RAG path remains an evaluation baseline.
- Retrieval and indexing run in Knowledge. Ingestion uses an asynchronous job and progress endpoint.
- The browser entry point is Blazor. The local runtime uses its own index and model profile.

### Removed

- Legacy Razor Pages chat, the old Web `/api/chat` route, and the old Web reindex proxy.
- LangSmith from active LLMOps workflows. Local Langfuse now supplies the trace and experiment integrations.

See the [local setup](README.md#quickstart) and [release runbook](docs/architecture/18-operations-runbook.md)
for upgrade and validation steps.

## [v1 baseline]

- Introduced the modular ASP.NET Core RAG application with Azure OpenAI and Azure AI Search, citations, and a corpus of architecture documents.

[Unreleased]: https://github.com/artemsemdev/Azure-RAG-Navigator/compare/v2.0.0...master
[2.0.0]: https://github.com/artemsemdev/Azure-RAG-Navigator/compare/a6517e2...v2.0.0
[v1 baseline]: https://github.com/artemsemdev/Azure-RAG-Navigator/tree/a6517e2
