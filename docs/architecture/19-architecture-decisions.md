---
classification: public
---

# Architecture Decisions

Last reviewed 2026-12-10 · Owner Architecture

## Decision Summary

| ADR | Status in v2 | Decision |
|---|---|---|
| [001](20-adr-001-modular-monolith.md) | Kept for the classic baseline and .NET module boundaries | Favor clear dependency direction and keep closely related Knowledge code together. |
| [002](21-adr-002-classic-rag.md) | Superseded as the primary path by ADR-005 | Retain classic RAG as the controlled evaluation baseline. |
| [003](22-adr-003-hybrid-retrieval.md) | Accepted, refined by ADR-009 | Keep hybrid retrieval and apply agent-side grading and verification to the returned evidence. |
| [004](23-adr-004-docs-as-corpus.md) | Kept | Index architecture documentation as a versioned corpus. |
| [005](27-adr-005-polyglot-agentic-architecture.md) | Accepted | Use .NET 11 for Web and Knowledge and LangGraph for Agent. |
| [006](28-adr-006-mcp-knowledge-contract.md) | Accepted | Expose Knowledge through typed, read-only MCP tools. |
| [007](29-adr-007-langsmith.md) | Superseded by ADR-011 | Original LLMOps tool choice. |
| [008](35-adr-008-defense-in-depth.md) | Accepted | Apply authorization, data screening, output checks and rate controls at service boundaries. |
| [009](34-adr-009-rag-reference-design.md) | Accepted | Measure retrieval and agent changes against paired, held-out evidence. |
| [010](36-adr-010-local-first-runtime.md) | Accepted | Run the application locally and keep Azure as a validated target. |
| [011](37-adr-011-langfuse.md) | Accepted | Use self-hosted Langfuse for tracing, evaluation, prompts and feedback. |

The [interactive architecture delta](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/v1-to-v2.html) shows how the v1 application became the v2 local stack.
