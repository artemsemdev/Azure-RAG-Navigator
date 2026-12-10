---
classification: public
---

# Search Index Schema

Last reviewed 2026-12-10 · Owner Architecture

## Overview

The Azure AI Search index schema is defined programmatically using the `Azure.Search.Documents` SDK's `FieldBuilder` and attribute-based mapping. The index is created or updated at the start of each reindex operation.

[![Knowledge ingestion, retrieval interfaces, and MCP contracts](../diagrams/svg/knowledge-contracts.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/knowledge-contracts.html)

The local store is PostgreSQL with pgvector. MCP read tools use the scoped
retrieval backend and return typed Contracts records. The Azure AI Search
configuration below describes the Azure target and the origin of the classic
baseline.

## Azure target index configuration

| Setting | Value |
|---------|-------|
| Index name | `rag-navigator-index` (configurable) |
| Vector algorithm | HNSW (Hierarchical Navigable Small World) |
| Vector metric | Cosine similarity |
| Vector dimensions | 1536 (matches text-embedding-ada-002 / text-embedding-3-small) |
| Keyword analyzer | `en.lucene` (English-optimized) |
| Semantic configuration | `semantic-config` (title + content + keywords) |

## Azure target field definitions

| Field | Type | Key | Searchable | Filterable | Sortable | Facetable | Vector |
|-------|------|-----|------------|------------|----------|-----------|--------|
| `ChunkId` | `Edm.String` | Yes | No | Yes | No | No | No |
| `DocumentId` | `Edm.String` | No | No | Yes | No | No | No |
| `DocumentTitle` | `Edm.String` | No | Yes | No | No | No | No |
| `FileName` | `Edm.String` | No | No | Yes | No | Yes | No |
| `Section` | `Edm.String` | No | Yes | No | No | No | No |
| `ChunkIndex` | `Edm.Int32` | No | No | Yes | Yes | No | No |
| `Content` | `Edm.String` | No | Yes (en.lucene) | No | No | No | No |
| `ContentVector` | `Collection(Edm.Single)` | No | No | No | No | No | Yes |

| `DocType` | `Edm.String` | No | No | Yes | No | Yes | No |
| `Status` | `Edm.String` | No | No | Yes | No | Yes | No |
| `DocumentDate` | `Edm.DateTimeOffset` | No | No | Yes | Yes | No | No |
| `DocumentOwner` | `Edm.String` | No | No | Yes | No | Yes | No |

## Document metadata and local schema

Ingestion reads YAML frontmatter at the beginning of a Markdown file.
`docType`, `title`, `status`, `date` (`YYYY-MM-DD`) and `owner` apply to
every chunk. The parser removes frontmatter before chunking. Filename prefixes
provide a type when metadata is missing, while existing Markdown headings
and labeled metadata supply the fallback title, status, date and owner.
The stored `onboarding` type is returned as `guide` by the v1 MCP contract.
A `guide` filter matches both stored categories.

The local PostgreSQL adapter stores the same metadata on `chunk` and adds
an index on `doc_type`. Startup migrates the schema on existing local
databases. Reindex when you want the new metadata populated on existing
chunks. The Azure field definitions describe the target index.

## Candidate and relevance scores

PostgreSQL fuses 50 vector and 50 full-text candidates using RRF with
`k = 60`. When the reranker is enabled it scores the first
`Rag:CandidatePoolSize` fused candidates (50 by default). Apply
`Rag:MinimumRerankerScore` to that score, then take `Rag:TopK`.
The fused score stays available for diagnostics. With reranking disabled,
use the fused order without applying a score cutoff.

Start the optional CPU reranker with `Features__Reranker=true aspire run`.
Aspire pins the CPU Text Embeddings Inference image and the MiniLM
cross-encoder revision. The local adapter uses scores from 0 to 1.
The Azure target uses semantic-ranker scores from 0 to 4.

## Field Design Rationale

### ChunkId (Key)
Deterministic composite key: `{documentId}_chunk_{index}`. This makes reindexing idempotent — the same document produces the same chunk IDs.

### DocumentId (Filterable)
A SHA-256 hash of the file name, truncated to 12 hex characters. Used to group chunks belonging to the same source document. Filterable to support per-document queries (e.g., "show all chunks from this document").

### DocumentTitle (Searchable)
The title extracted from the first `#` heading in the document. Searchable so that queries like "onboarding guide" match the title even if the content chunk doesn't contain those exact words.

### FileName (Filterable, Facetable)
The original file name. Filterable for scoped queries. Facetable to support a document-count sidebar (not currently used but ready for future features).

### Section (Searchable)
The nearest `##` or `###` heading above the chunk. Searchable so that section names contribute to keyword relevance (e.g., searching for "failover" matches both content and section headings).

### ChunkIndex (Filterable, Sortable)
The sequential position of the chunk within its document. Sortable to enable ordered reconstruction of a document's content if needed. Filterable for range queries.

### Content (Searchable, en.lucene)
The main text of the chunk. Uses the `en.lucene` analyzer for English-optimized tokenization, stemming, and stop-word handling. This is the primary field for BM25 keyword search.

### ContentVector (Vector, 1536 dimensions)
The embedding vector generated by Azure OpenAI. Configured with:
- **HNSW algorithm:** Efficient approximate nearest-neighbor search, balancing speed and recall.
- **Cosine metric:** Standard for text embeddings; measures directional similarity regardless of vector magnitude.
- **HNSW parameters:** `M=4`, `efConstruction=400`, `efSearch=500`. These provide good recall for a small-to-medium index. For larger indexes, increasing `M` improves recall at the cost of memory and indexing time.

The application validates `AzureOpenAI:EmbeddingDimensions` at startup and validates chunk embedding length before upload. This prevents a changed embedding deployment from silently drifting away from the Azure AI Search vector schema.

## Vector Search Configuration

```json
{
  "vectorSearch": {
    "algorithms": [{
      "name": "hnsw-config",
      "kind": "hnsw",
      "hnswParameters": {
        "metric": "cosine",
        "m": 4,
        "efConstruction": 400,
        "efSearch": 500
      }
    }],
    "profiles": [{
      "name": "vector-profile",
      "algorithm": "hnsw-config"
    }]
  }
}
```

## Semantic Configuration

The index includes a semantic configuration that enables L2 re-ranking:

| Property | Field | Purpose |
|----------|-------|---------|
| Title | `DocumentTitle` | Helps the model understand what each chunk is about |
| Content | `Content` | Main text used for deep comprehension |
| Keywords | `Section` | Section headings provide topical signals |

The semantic ranker re-scores the top-50 hybrid results using a Microsoft-trained cross-encoder model, producing a `@search.rerankerScore` and extractive captions.

## Hybrid Search + Semantic Ranking Behavior

When a query is executed, Azure AI Search runs a three-stage retrieval pipeline:

1. **BM25 keyword search** on `Content`, `DocumentTitle`, and `Section` fields.
2. **HNSW vector search** on `ContentVector` using the query embedding.
3. **Semantic re-ranking** on the top-50 RRF-merged results using the semantic configuration.

Results are first merged using **Reciprocal Rank Fusion (RRF)**:
- Each method produces a ranked list.
- RRF score = Σ(1 / (k + rank_i)) across all methods where the document appears.
- This produces a single merged ranking without requiring score normalization.

Then the semantic ranker re-scores the top results for improved relevance.

## Schema Evolution

The current schema is designed for the demo's scope. Production enhancements:

| Enhancement | Change | Purpose |
|-------------|--------|---------|
| ~~Semantic ranker~~ | ~~Add `SemanticConfiguration`~~ | ~~L2 re-ranking for better relevance~~ ✅ Done |
| Access control | Add `AccessGroup` filterable field | Per-document RBAC filtering |
| Timestamps | Add `IndexedAt` field | Track freshness, enable incremental updates |
| Categories | Add `Category` facetable field | Filter by document type (ADR, runbook, etc.) |
| Scoring profile | Custom `ScoringProfile` | Boost recent documents or specific categories |

## Token-based chunking

The default `v1-heading-chars` strategy remains available for comparisons.
To use the structure-aware strategy, fetch the pinned tokenizer data with
`scripts/knowledge/fetch-qwen-tokenizer.sh /absolute/path/tokenizer.json`.
Start Aspire with `Chunking__Strategy=v2-structure-tokens` and
`Chunking__TokenizerPath=/absolute/path/tokenizer.json`. The defaults are
400 tokens per child with up to 50 tokens of overlap. Long fenced code and
table blocks remain intact, even when a block exceeds the target.

The indexed text begins with the document and heading path, while the
original passage is stored for display and citations. Each child records
its strategy, section parent and adjacent child IDs. MCP
`get_chunk` with `expand: "parent"` returns the parent section subject to
the MCP output limits. Use the profile rebuild below to index a different
chunking strategy and retain the previous version for comparison.


### Contextual retrieval

Set `Features__ContextualRetrieval=true` to prepend context to the text used for embeddings and PostgreSQL keyword search. Source excerpts and MCP citations still use the original content. The fast model receives the sanitized document before the chunk so a provider can reuse the prompt prefix. The local adapter skips enrichment for suspicious content or documents over 24,000 UTF-8 bytes.

PostgreSQL caches context by the document SHA-256, chunk SHA-256 and prompt version, which includes the fast model name. An unchanged ingestion makes no model calls. The ingestion log and trace record actual model calls and reported input and output tokens. Running with the feature disabled drops enrichment on the next ingestion. Offline mode uses a deterministic title-and-section context without a model.

The generated text goes through the same injection screening before indexing. Open-ended quality and cost comparisons on a larger corpus belong to #119.

### Embedding profiles

Set `Ollama__EmbeddingDimensions` to `1024`, `768` or `512`. The latter two use the prefix of the same Qwen3 vector for documents and queries. Set `Postgres__VectorCompression` to `halfvec` or `binary`, and optionally tune `Postgres__HnswEfSearch`. The active alias records the model, dimensions, chunking strategy and compression. Both hosts check this identity before serving requests. Legacy indexes are attributed to the original Qwen3/1024/heading-chars default. A new, empty database takes the profile of the ingestion host when it starts: it has no documents and no previous version, so there is nothing to rebuild. Once the index has content, a host with other settings fails at startup. If a local database was built using other settings, rebuild it explicitly.

From the repo root, run `dotnet run --project src/Knowledge.Service -- --Knowledge:RebuildProfile=true` with `ConnectionStrings__knowledge` and the desired embedding and chunking settings in the environment. The command embeds the full corpus before publishing a new version. It publishes only if every file succeeded and the active revision stayed the same. Switch both hosts to the new settings after the command succeeds. The existing authenticated rollback endpoint restores the previous physical index and its profile. Restore the corresponding runtime settings after rollback. For an index with an unchanged profile, the authenticated rebuild endpoint makes a new copy of the active index and retains its previous version.

For the Azure target adapter, configure `AzureOpenAI__EmbeddingModel=text-embedding-3-large` (or `text-embedding-3-small`) and match `AzureOpenAI__EmbeddingDimensions` to `AzureSearch__VectorDimensions` on a new Azure index. `AzureSearch__VectorCompression` accepts `none`, `scalar` or `binary`. Compressed profiles retain the original vectors and rescore after 3× oversampling. The M2 checks use SDK mocks.
