---
classification: public
---

# MCP Knowledge Server

Last reviewed 2026-12-10 · Owner Architecture

See the [architecture decision index](19-architecture-decisions.md) and the [documentation guide](../README.md).

The Knowledge Service exposes the v1 engineering corpus over MCP Streamable
HTTP at `/mcp`. The [MCP knowledge contract](28-adr-006-mcp-knowledge-contract.md)
defines the three read-only tools. The server advertises the repository’s
[input and output schemas](../../contracts/mcp-tools/) and validates tool calls
against them.

| Tool | Purpose |
| --- | --- |
| `search_knowledge_base` | Find relevant passages with hybrid keyword and vector retrieval. Pass a self-contained query, an optional `top` from 1 to 20, and optional source or document-type filters. |
| `get_chunk` | Read a result by chunk ID. Use `expand: "neighbors"` or `"parent"` when you need more context. |
| `list_documents` | Browse document metadata. Use the returned `nextCursor` for the next page. |

Local tool calls have public-corpus access. The MCP request schema has no ACL
argument. The caller-context identity work adds authenticated access to private
documents. Ingestion uses the separate Knowledge admin endpoints.

## Connect locally

1. Run `aspire run` from the repository root and use the Web **Reindex** action
   to populate the local corpus.
2. In the Aspire dashboard, copy the loopback HTTP address of
   `knowledge-service` and append `/mcp`.
3. Connect MCP Inspector over **Streamable HTTP**, then open **Tools** and run
   `search_knowledge_base` with a query such as
   `{"query":"database failover procedure"}`.

In VS Code, add the endpoint to `.vscode/mcp.json`. Replace the port in this
example with the port shown by Aspire.

```json
{
  "servers": {
    "rag-navigator": {
      "type": "http",
      "url": "http://127.0.0.1:5185/mcp"
    }
  }
}
```

With Claude Code, run
`claude mcp add --transport http rag-navigator http://127.0.0.1:5185/mcp`
using the same address.

## Local authentication and limits

Aspire generates the `local-mcp-token` secret in AppHost user secrets.
Send it as an `Authorization: Bearer …` header on every MCP request. MCP
Inspector’s connection form accepts this header. In VS Code, use a password
input variable for the header value. Configure the token in the client’s
local secret store.

The HTTP body limit is 16 KiB. Tool calls reject control characters in
queries, return stable error codes, and cap content at 2,000 UTF-16 code
units per chunk and 64 KiB of serialized tool result. The Aspire trace
contains an `mcp.tool` span with the tool, local caller, outcome and count.
