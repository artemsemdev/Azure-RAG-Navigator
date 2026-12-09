---
classification: public
---

# Solution Overview

Last reviewed 2026-12-10 · Owner Architecture

RAG Navigator helps engineering teams find answers in architecture decisions, runbooks, and other Markdown documents. Readers can inspect where an answer came from, open the relevant source chunk, and see when the available evidence is insufficient.

## What runs locally

Blazor on .NET 11 serves the interface and browser session. Its BFF forwards chat requests to a Python LangGraph agent, which handles thread memory, retrieval decisions, evidence grading and verification. The .NET Knowledge service owns ingestion and exposes read-only retrieval through MCP. Keeping the index and its access checks in Knowledge allows the .NET baseline and Python agent to use the same corpus.

Aspire coordinates the local services, PostgreSQL with pgvector, and the optional Keycloak and Langfuse profiles. Ollama supplies local models. The offline profile uses deterministic test services for a quick walkthrough. [Local runtime](36-adr-010-local-first-runtime.md) · [Container view](04-container-diagram.md).

## Scope

- Show grounded answers, follow-ups, citations, timely progress events, and refusals.
- Compare the classic .NET baseline and LangGraph workflow on a fixed dataset, and measure retrieval changes independently of generation.
- Exercise local identity, scoped retrieval, incident triage and release-image verification.
- Validate a production-shaped Azure design with Terraform. The Azure target is designed and validated without deployment. [Azure topology](08-deployment-topology.md).

The [requirements](01-functional-requirements.md) map user surfaces to their architecture and evidence. The [evaluation guide](26-rag-evaluation.md) records the model configurations and observed results.
