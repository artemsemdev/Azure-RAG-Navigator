---
classification: public
---

# Performance and Scale

## Measured single-request latency

[![Measured Agent node durations from a successful local answer](../diagrams/svg/query-latency.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/query-latency.html)

This request asked about the automatic failover grace period in the sample
database runbook. Local Aspire and Ollama used Qwen3 4B for both chat tiers.
The client received the first answer token at 25.46 seconds and the terminal
event roughly 0.1 ms later. The graph's axis starts at the server's first
run event. The client clock starts before the Web request. The [event
measurements](../diagrams/evidence/local-query-m8.json) record client elapsed time and the eight observed node durations. This is one successful local
request. The load-test percentiles are reported separately below.

## M7 capacity run

The local Aspire stack ran on a MacBook Pro with an Apple M1 Max, 64 GB RAM,
and about 7.7 GiB allocated to Docker. The corpus contained 443 indexed fixture
chunks. Ollama served `qwen3:4b` in both chat tiers and
`qwen3-embedding:0.6b` for retrieval. The k6 scenario scheduled 20 authenticated
Keycloak Readers for 600 seconds. The collector ran for
650.3 seconds including graceful stop.
The normal Web and Agent quotas were active. The run started on 2026-12-09.
[Reproduction](../../scripts/performance/README.md) · [Aggregated data](../../evals/results/local-capacity-m7.json)

| SLO | Target | Observed | Samples |
|---|---:|---:|---:|
| p95 time to first emitted token | < 2 s | 82.21 s | 16 |
| p95 time to full SSE response | < 8 s | 82.21 s | 16 |
| Request and run error rate | < 1% | 93.28% | 238 |

The local stack missed all three targets. 222 attempts failed and
16 returned a completed event. The latency percentiles describe
the small set of completed responses. A run without a token event contributes
no TTFT sample. Total request time includes the full SSE response. TTFT uses
the first token event's server emission time and the local client's request
start. Outcomes were `answered` (13), `completed` (2), `partially_answered` (1), `run_failed_internal_error` (39), `run_failed_upstream_unavailable` (10), `stream_http_429` (145), `stream_http_503` (5), `thread_http_0` (23).

| Agent node | p95 reported duration | Completed node events |
|---|---:|---:|
| grade | 40.00 s | 52 |
| route | 40.00 s | 65 |
| generate | 26.56 s | 23 |
| verify | 3.95 s | 21 |
| retrieve | 0.38 s | 52 |
| pack_context | 0.10 s | 25 |

Agent logged model-node and upstream timeouts. The budget ledger reached its
configured $5 hourly ceiling. Failed runs with unknown usage kept 50 reservations
at $0.10 each, so the breaker rejected further work. These are local reservations.
The follow-ups cover model admission and timeout reporting, and accurate
reservation settlement when a run fails.
[Inference timeouts](https://github.com/artemsemdev/Azure-RAG-Navigator/issues/260) · [Reservation settlement](https://github.com/artemsemdev/Azure-RAG-Navigator/issues/262)

## Earlier sizing assumptions

## Query Latency Breakdown

End-to-end query latency is dominated by the LLM completion call:

| Stage | Typical Latency | % of Total | Scalable? |
|-------|----------------|------------|-----------|
| Query embedding | 100-300ms | 5-10% | Rate limit bound |
| Hybrid search + semantic ranking | 50-250ms | 3-8% | Index replicas |
| Score filtering | < 1ms | ~0% | N/A |
| Prompt construction | < 1ms | ~0% | N/A |
| LLM completion | 1.5-4s | 80-90% | PTU / model selection |
| Citation extraction | < 1ms | ~0% | N/A |
| **Total** | **~2-5s** | 100% | |

### Key Insight
Optimizing the search or chunking stages has minimal impact on user-perceived latency. The LLM call is the bottleneck.

## Likely Bottlenecks

### 1. Azure OpenAI Rate Limits (Primary)

Azure OpenAI enforces tokens-per-minute (TPM) and requests-per-minute (RPM) limits per deployment.

| Deployment | Typical Limit (Standard) | Impact |
|------------|-------------------------|--------|
| gpt-4o | 30K-150K TPM | ~15-75 concurrent queries |
| text-embedding-ada-002 | 120K-350K TPM | Rarely a bottleneck for queries |

**Mitigation:**
- Use provisioned throughput units (PTU) for predictable latency.
- Use gpt-4o-mini for lower cost and higher throughput.
- Implement request queuing with exponential backoff on 429 responses.

### 2. Azure AI Search Query Throughput

| SKU | Queries Per Second | Replicas |
|-----|-------------------|----------|
| Basic | ~15 QPS | 1-3 |
| Standard S1 | ~15 QPS per replica | 1-12 |

**Mitigation:** Add replicas to scale read throughput linearly.

### 3. Indexing Throughput

For reindexing, the bottleneck is embedding generation:
- 16 texts per embedding batch × ~200ms per batch = ~12.5 batches/second.
- 100 chunks ≈ 7 batches ≈ 1.5 seconds of embedding time.
- For 10,000 chunks: ~625 batches ≈ ~2 minutes.

**Mitigation:** Parallelize embedding batches (currently sequential). Use larger batch sizes where the API allows.

## Scaling Path

### Horizontal Scaling (Compute)

```
1 instance (demo)  →  2-3 instances (small team)  →  N instances behind load balancer
```

The application is stateless — all state is in Azure AI Search. Horizontal scaling requires no code changes, only deployment configuration.

### Vertical Scaling (Azure Services)

| Dimension | Current | Scale-Up Path |
|-----------|---------|---------------|
| Search throughput | Basic (1 replica) | Standard S1 with 3+ replicas |
| LLM throughput | Standard deployment | Provisioned throughput (PTU) |
| Index size | < 100 chunks | Standard S1 supports 15M documents |
| Embedding throughput | Sequential batches | Parallel batches with rate limiting |

## Caching Opportunities

| Cache Target | Hit Rate Potential | Implementation |
|-------------|-------------------|----------------|
| Query embeddings | Low (unique questions) | Redis / in-memory LRU |
| Search results | Low-medium (similar queries) | Redis with TTL |
| Full Q&A responses | Low (unique questions) | Redis with content hash key |
| Document list | High (changes only on reindex) | In-memory, invalidate on reindex |

**Assessment:** Caching provides limited value for unique queries but is useful for:
- The document list sidebar (changes rarely).
- Repeated identical questions (in a multi-user scenario).
- Embedding caching if the same text is re-embedded across operations.

## Top-K Tuning

The `topK` parameter defaults to 5 and controls how many chunks are included in the prompt. It is configured through `Rag:TopK` or `RAG_TOP_K`:

| topK | Pros | Cons |
|------|------|------|
| 3 | Lower cost, faster LLM response | May miss relevant context |
| 5 | Good balance for most queries | Moderate prompt size |
| 8 | Comprehensive context | Higher cost, longer responses |
| 10+ | Maximum coverage | Prompt too long, diminishing returns, higher cost |

**Recommendation:** 5 is the right default for a corpus of this size. Tune it per environment with `RAG_TOP_K` and pair it with `RAG_MINIMUM_RELEVANCE_SCORE` to prevent low-signal chunks from reaching the LLM. For larger corpora, consider adaptive top-k based on score distribution.

## Indexing Performance

### Current Corpus (~33 files, ~80 chunks)

| Phase | Duration |
|-------|----------|
| File reading + chunking | < 100ms |
| Embedding generation | 2-5s |
| Index delete + create | 1-2s |
| Chunk upload | 1-2s |
| **Total** | **~5-10s** |

### Projected at Scale

| Corpus Size | Estimated Index Time | Bottleneck |
|-------------|---------------------|------------|
| 100 documents, 500 chunks | 30-60 seconds | Embedding generation |
| 1,000 documents, 5,000 chunks | 5-10 minutes | Embedding generation |
| 10,000 documents, 50,000 chunks | 1-2 hours | Embedding API rate limits |

For large corpora, incremental indexing (only re-embed changed documents) is essential. The deterministic `DocumentId` based on file name enables change detection.


## M2 embedding and vector compression benchmark

On the local PostgreSQL 17 / pgvector 0.8.7 stack, Qwen3-Embedding-0.6B generated 1,024 coordinates per chunk. The same coordinates were truncated to compare Matryoshka sizes. The test used the repository's sample data and architecture docs, 463 chunks, and five golden queries. Each configuration ran ten timed repetitions of each query after warming up. Measurements include hybrid retrieval and exclude embedding generation. Recall@5 measures expected source files found in the first five results. Bytes measure the HNSW index alone via `pg_relation_size`.

| Dimensions | HNSW representation | Source recall@5 | Warm p95 | HNSW bytes |
|---:|---|---:|---:|---:|
| 1,024 | Half precision | 100% | 6.83 ms | 1,277,952 |
| 768 | Half precision | 100% | 5.12 ms | 958,464 |
| 512 | Half precision | 100% | 4.78 ms | 647,168 |
| 768 | Binary with full-precision rescoring | 100% | 13.16 ms | 196,608 |

The 768-dimension binary index used about 80% fewer HNSW bytes than 768 half precision. Its table also retains full-precision coordinates for rescoring. Five queries are insufficient to establish a quality trade-off, so 1,024-dimension half precision remains the default. The #119 ablation can extend this comparison.

The local HNSW index uses `m=16`, `ef_construction=96` and `ef_search=100` by default, with strict-order iterative scans for filtered queries. Binary mode searches 150 ACL-filtered Hamming candidates, ranks those candidates again by full-precision cosine distance, then fuses the best 50 with keyword results. Repeat the benchmark with the `CompareVectorProfilesOnGoldenQueries` integration test, using local Ollama and Docker.
