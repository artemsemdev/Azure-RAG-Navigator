---
classification: public
---

# Data Model

Last reviewed 2026-12-10 · Owner Architecture

[![Agent ownership, LangGraph checkpoint state, and the Knowledge search index](../diagrams/svg/data-model.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/data-model.html)

The local PostgreSQL instance has separate logical databases for Agent and Knowledge. Agent records each thread's owner in `agent_thread` and resolves the thread by owner before reading or writing checkpoints. `agent_run_trace` associates completed runs with Langfuse trace IDs and references the thread with a cascading foreign key. Feedback scores are written to Langfuse when enabled.

LangGraph uses `checkpoints`, `checkpoint_writes`, and `checkpoint_blobs` for conversation state. The diagram shows the checkpoint and write keys and their logical association with the application thread. The LangGraph tables use text thread IDs and have no foreign key to `agent_thread`.

Knowledge has its own indexed chunk rows. A chunk carries a stable ID, source metadata, text, access groups, terms, and an embedding. Citations use that chunk ID. [Search index schema](10-search-index-schema.md) describes the metadata and local retrieval fields.

The [query sequence](06-query-sequence.md) follows the chunk ID from retrieval to a citation.
