---
classification: public
---

# Components and Agent Workflow

Last reviewed 2026-12-10 · Owner Architecture

[![LangGraph intake, retrieval, generation and verification](../diagrams/svg/agent-graph.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/agent-graph.html)

The browser-facing Web service owns authentication, access checks, quotas, and rendering. The Agent service owns the reasoning workflow and conversation checkpoints. Knowledge owns search, chunk access, and ingestion. See [the container view](04-container-diagram.md) for the service and storage boundaries.

## Agent workflow

The graph routes the question and resolves follow-ups using thread context. A complex question can fan out to multiple read-only MCP searches, and the graph fuses the results before grading. With insufficient evidence, the graph can rewrite the query and retry retrieval within its configured budget.

Once the retrieved evidence passes grading, the graph packs it into the configured context budget, generates an answer, and verifies claims and citations. Verification can request a bounded regeneration. Finalization emits the grounded answer or a refusal. [Agent design](32-agent-design.md) documents the model tiers and optional switches.

The classic RAG baseline in Knowledge uses the same retrieval store and is available for evaluation through its internal adapter. See [evaluation](26-rag-evaluation.md).

[Agent run lifecycle](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/agent-run.html) shows completion, cancellation, and failures at the run API boundary.
