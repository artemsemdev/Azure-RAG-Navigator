---
classification: public
---

# ADR-006: MCP as the Contract Between the Agent and the Knowledge Service

Last reviewed 2026-12-10 · Owner Architecture

See the [architecture decision index](19-architecture-decisions.md) and the [documentation guide](../README.md).

**Status:** Accepted
**Date:** 2026-12-07
**Context:** RAG Navigator v2: how the Python agent reaches the knowledge base
**Refines:** [ADR-005](27-adr-005-polyglot-agentic-architecture.md)

## Context

[ADR-005](27-adr-005-polyglot-agentic-architecture.md) puts reasoning in a Python LangGraph agent and keeps the data plane (ingestion, index lifecycle, permission-aware retrieval) in a .NET Knowledge service. The agent needs to search the knowledge base, fetch individual chunks and their neighbors, and list what is indexed. We need an interface that:

- keeps index knowledge (field names, filters, scoring profiles, ACL rules) in one place;
- lets LangGraph use retrieval as ordinary LangChain tools;
- is typed, versioned and testable from both languages;
- can be reused outside the agent, for example to demo the knowledge base in VS Code or Claude Code.

## Decision

The agent reaches the knowledge base **only through an MCP server hosted by the Knowledge service**.

- **Transport:** MCP Streamable HTTP at `/mcp`, implemented with the official MCP C# SDK (`ModelContextProtocol.AspNetCore`).
- **Client:** `langchain-mcp-adapters` in the agent, which turns MCP tools into LangChain tools for the graph.
- **Surface:** tools only, all **read-only**. No prompts or resources in v1. Ingestion and reindexing stay on the Knowledge admin API, which the agent cannot reach.
- **Schemas:** each tool's input and output JSON Schema lives in `contracts/mcp-tools/` (#19). The server advertises the same schemas in `tools/list`, and contract tests on both sides validate against the files.

### Tool catalogue v1

| Tool | Purpose | Input | Output |
|------|---------|-------|--------|
| `search_knowledge_base` | Hybrid retrieval with reranking (ADR-009) | `query` (1–1000 chars), `top` (1–20, default 8), optional `filters` (`docTypes`, `sourceIds`, `includeSuperseded`, default `false`) | `results[]` of chunk hits, `indexVersion`, `candidateCount` |
| `get_chunk` | Fetch one chunk, optionally expanded for context | `chunkId`, `expand` (`none` \| `parent` \| `neighbors`, default `none`) | `chunk`, `expanded[]` |
| `list_documents` | Browse the corpus, used for routing and "what do you know about" questions | optional `docTypes`, `limit` (1–100, default 50), `cursor` | `documents[]` (`sourceId`, `fileName`, `title`, `docType`, `status`, `chunkCount`, `lastIndexedAt`), `nextCursor` |

A **chunk hit** carries `chunkId`, `sourceId`, `fileName`, `sectionPath[]`, `docType`, `content`, optional `caption`, `score` (fused hybrid score) and optional `rerankerScore` (semantic ranker, 0–4). Relevance thresholds are applied to `rerankerScore`, not to the fused score (see ADR-009).

Tool descriptions are written for the model: one sentence on *when* to use the tool, one on what it returns. They are part of the contract and are reviewed like code, because a vague description is a routing bug.

### Security model

| Control | Rule |
|---------|------|
| Network | Knowledge is internal only: in the local profile its port binds to `127.0.0.1` (SR-36); in the Azure target it has internal ingress in Container Apps. `/mcp` is never exposed publicly. |
| Service identity | The agent calls `/mcp` with a service token: Keycloak client credentials locally, its managed identity's Entra ID token in the target. Knowledge accepts only the agent's and the Api's identities. |
| User context and ACL | The Api forwards a signed, short-lived **caller context** (user id, groups, roles) with each run. The agent passes it through on every MCP call. Knowledge builds the ACL filter from that context. **ACL is never a tool argument**, so a prompt-injected model cannot widen its own access. |
| Read-only | No tool writes, deletes or reindexes. Admin operations use a separate endpoint with a separate role. |
| Input limits | Schema-enforced lengths and ranges, `additionalProperties: false`, at most 20 `sourceIds` per call, request body at most 16 KB. Invalid input returns an MCP tool error, never a partial result. |
| Output limits | At most 20 hits and 2,000 tokens per chunk. Content is returned as **data** with source metadata so the agent can fence it as untrusted context (ADR-008). |
| Rate limits | Per-identity rate limit on `/mcp`. The agent's per-run tool-call budget is enforced in the graph. |
| Audit | Every call is logged with the tool name, caller identity, run id and trace id, plus result counts. Query text is logged only in dev. |

### Versioning rules

1. Changes to a tool are **additive only**: new optional input fields, new output fields. Clients ignore unknown output fields.
2. A breaking change ships as a **new tool name** with a `v2_` prefix (for example `v2_search_knowledge_base`). The old tool is kept for at least one milestone and marked deprecated in its description.
3. Every contract change updates `contracts/mcp-tools/`, the examples and both sides' contract tests in the same PR.
4. `indexVersion` in search results identifies the embedding model and chunking configuration, so evaluation runs can be tied to an exact index.

### Latency budget

| Segment | Target (p95) |
|---------|--------------|
| MCP overhead per call (agent client + transport + server, excluding search) | < 150 ms |
| `search_knowledge_base` end to end, including reranking | < 600 ms in the Azure target; set by #109 locally, where CPU reranking dominates |
| `get_chunk` and `list_documents` | < 200 ms |
| Client timeout per call | 5 s, one retry on transient errors |

The MCP session is long-lived per agent replica, so connection and initialization costs are not paid per call. Spans for every call (`mcp.tool.name`, duration, result count) make the budget visible in the Aspire dashboard (Azure Monitor in the target) and Langfuse.

## Options Considered

| Option | Verdict | Reason |
|--------|---------|--------|
| **A. MCP over Streamable HTTP (chosen)** | Accepted | Standard tool protocol with official SDKs in C# and Python and native LangChain adapters. Tool schemas are self-describing, and any MCP client can reuse the server. |
| **B. REST + OpenAPI tools** | Rejected | Works, but we would hand-write the tool wrapping in Python and lose reuse by other MCP clients. |
| **C. gRPC** | Rejected | Fast and typed, but adds code generation on both sides for a low-volume internal call, and it is not a tool protocol the model ecosystem understands. |
| **D. LangChain `AzureSearch` retriever in Python** | Rejected | Duplicates index knowledge and ACL logic in a second language, and gives the reasoning plane direct data-plane credentials. |

## Consequences

### Positive

- One owner for retrieval semantics and access control.
- Retrieval tools appear in Langfuse traces with typed inputs and outputs.
- The same server powers a portfolio demo: connect VS Code or Claude Code to the knowledge base over MCP.

### Negative

- An extra network hop per tool call. Mitigated by the latency budget and long-lived sessions.
- MCP is still evolving. Mitigated by pinning SDK versions on both sides and the conformance tests in M2.
- Chunk content crosses a service boundary. It is already untrusted data in the agent's threat model (ADR-008).

## Related Decisions

- [ADR-003](22-adr-003-hybrid-retrieval.md) and ADR-009: retrieval behavior behind `search_knowledge_base`.
- ADR-008: how the agent treats tool output as untrusted context.
- `contracts/README.md` (#19): schema files and validation.
