---
classification: public
---

# Ingestion Dataflow

Last reviewed 2026-12-10 · Owner Architecture

[![Markdown passes ingestion controls and is split, embedded, and indexed in PostgreSQL](../diagrams/svg/ingestion.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/ingestion.html)

An authorized operator submits a reindex request through Web. Knowledge queues the job and records its status. The worker discovers supported files under configured roots and screens the input before extracting headings and document metadata.

Chunking produces stable identifiers and retains source metadata. Ingestion checks the resulting chunks before embedding them in batches. The local pipeline writes accepted text, vectors, classification, and permitted reader groups to the PostgreSQL index. Reindexing uses the existing index state to skip unchanged content and remove stale data where supported.

The diagram shows the local provider. [Deployment topology](08-deployment-topology.md) describes the Azure target and the separate query and ingestion roles.

For reindexing after a profile change, build the new index, validate it, and switch the retrieval alias. Keep the prior alias target available for rollback. [Index operations](18-operations-runbook.md#incremental-indexing-and-index-aliases).
