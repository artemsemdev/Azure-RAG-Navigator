---
classification: public
---

# Architecture Decisions

## Decision Summary

| ID | Decision | Status | Rationale |
|----|----------|--------|-----------|
| ADR-001 | [Modular monolith over microservices](20-adr-001-modular-monolith.md) | Accepted | Right-sized for demo scope; clean internal boundaries without distributed system complexity |
| ADR-002 | [Code-first classic RAG over orchestration frameworks](21-adr-002-classic-rag.md) | Superseded by ADR-005 | Makes the RAG pipeline fully visible and explainable; kept as the v2 evaluation baseline |
| ADR-003 | [Hybrid retrieval (keyword + vector)](22-adr-003-hybrid-retrieval.md) | Accepted, refined by ADR-009 | Combines exact term matching with semantic understanding; RRF fusion requires no tuning |
| ADR-004 | [Architecture docs as part of the RAG corpus](23-adr-004-docs-as-corpus.md) | Accepted | Demonstrates the system's value on its own design artifacts; enables architecture Q&A |
| ADR-005 | [Polyglot agentic architecture: .NET 11 platform + Python LangGraph agent](27-adr-005-polyglot-agentic-architecture.md) | Accepted | Uses the official LangChain stack for reasoning and evaluation while .NET owns the platform and data plane |
| ADR-006 | [MCP as the contract between the agent and the knowledge service](28-adr-006-mcp-knowledge-contract.md) | Accepted | One owner for retrieval and ACL; read-only typed tools reusable by any MCP client |
| ADR-007 | [LangSmith for LLM tracing, evaluation, prompt management and feedback](29-adr-007-langsmith.md) | Superseded by ADR-011 | Native LangGraph observability and pre-merge evaluation; OpenTelemetry keeps infrastructure telemetry |
| ADR-008 | [Defense in depth for agentic RAG](35-adr-008-defense-in-depth.md) | Accepted | Contain the blast radius of a hijacked model; no single control is trusted alone |
| ADR-009 | [RAG reference design v2 and evidence-based experiment plan](34-adr-009-rag-reference-design.md) | Accepted, amended by ADR-010 | Fix retrieval defects now; adopt each new technique only with measured gains on a held-out test set |
| ADR-010 | [Local-first runtime: Docker is the only running environment, Azure is the documented target](36-adr-010-local-first-runtime.md) | Accepted | A demo anyone can run with no accounts or keys; the Azure design stays statically checked and labeled "designed, not deployed" |
| ADR-011 | [Self-hosted Langfuse for LLM tracing, evaluation, prompt management and feedback](37-adr-011-langfuse.md) | Accepted | Keeps the ADR-007 workflows with no account or key; correlates on the W3C trace id |

Related v2 documents: [environments and secrets](30-environments-and-secrets.md), [AI threat model](../security/threat-model.md), [threat register](../security/threat-register.md), [security requirements](../security/security-requirements.md) and [cross-service contracts](../../contracts/README.md).

## Decision Principles

These principles guided the architectural choices:

1. **Clarity over cleverness.** Code and architecture should be immediately understandable by someone reading it for the first time.
2. **Right-sized for scope.** Each decision matches the current needs — not hypothetical future requirements.
3. **Honest about trade-offs.** Every simplification is documented, and the production path is described.
4. **Interview-ready.** Every decision should withstand a "why did you choose this?" question from an experienced architect.

## Decisions Not Taken

| Decision | Reason Not Taken |
|----------|-----------------|
| Use Semantic Kernel for orchestration | Would hide the RAG pipeline behind framework abstractions; less demonstrative of actual understanding |
| Use Azure Cosmos DB for document storage | No need for a separate document store when Azure AI Search holds all indexed data |
| Use Azure Functions for ingestion | Adds an additional compute service; synchronous ingestion in-process is sufficient for demo corpus size |
| Use Azure Event Grid for reindex triggers | Over-engineered for a manual reindex button; would be appropriate if documents changed automatically |
| Use multiple indexes (per document type) | Adds operational complexity; a single index with metadata fields is sufficient and simpler to manage |
| Use LangChain / LlamaIndex (.NET equivalents) | Community ports lag upstream and lack LangGraph; v2 uses the official Python libraries instead (ADR-005) |
