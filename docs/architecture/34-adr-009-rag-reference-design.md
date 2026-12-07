# ADR-009: RAG Reference Design v2 and Evidence-Based Experiment Plan

**Status:** Accepted
**Date:** 2026-12-07
**Context:** RAG Navigator v2: how retrieval and generation are designed, and how each technique earns its place
**Updates:** [ADR-003](22-adr-003-hybrid-retrieval.md)

## Context

Retrieval quality is the product. A review of the v1 pipeline found four defects that cap answer quality whatever model sits on top:

| Defect in v1 | Effect |
|--------------|--------|
| Vector search uses `KNearestNeighborsCount = topK` (5) | The semantic ranker reranks at most a handful of candidates, so relevant chunks ranked 6–50 are never seen |
| `MinimumRelevanceScore = 0.01` is applied to the fused RRF score | RRF scores encode rank, not relevance. Almost everything passes, so the threshold filters nothing and cannot drive abstention |
| Chunks are sized at 1500 **characters** with 200 overlap | Chunk sizes in tokens vary widely with content type (prose vs tables vs code), and headings are lost from the chunk text |
| Embeddings use `text-embedding-ada-002` | Previous-generation model, weaker on technical text and no dimension reduction |

At the same time, the RAG field is full of techniques with impressive published gains on other corpora. Adopting them all would add latency, cost and complexity without proof that they help *this* corpus of ADRs, runbooks, standards and architecture docs.

## Decision

1. Adopt the **reference design** below as the v2 target, stage by stage.
2. Treat every technique beyond the bug fixes as a **candidate**. A candidate ships only if a LangSmith experiment on the **held-out test split** meets its decision rule at acceptable latency and cost (#119).
3. Keep the v1 pipeline, with its defects fixed, as the `baseline` route, so every result is reported against it ([ADR-005](27-adr-005-polyglot-agentic-architecture.md)).

### Reference design

| Stage | Baseline (v1 today) | v2 candidates | Decision rule (on the test split) | Issue |
|-------|---------------------|---------------|-----------------------------------|-------|
| Parsing and chunking | Heading split, 1500 chars, 200 overlap | Token-based sizing (~512 tokens, 10–15% overlap); heading path prepended as a context header; parent–child (small-to-big) indexing | nDCG@10 +3 pts, or equal nDCG@10 with ≥ 20% fewer context tokens | #110 |
| Chunk enrichment | — | Contextual retrieval: an LLM-written, document-aware sentence prepended to each chunk for both embeddings and BM25 | recall@20 +5 pts; one-off ingestion cost recorded | #111 |
| Embeddings and vector index | `ada-002`, 1536-d, float32 | `text-embedding-3-large` at reduced (Matryoshka) dimensions, e.g. 1024; scalar or binary quantization with oversampling and full-precision rescoring; `indexVersion` = model + dimensions + chunking config | nDCG@10 not worse than −1 pt vs full precision, with ≥ 50% smaller vector storage | #112 |
| Metadata and lifecycle | File name, section | `docType`, ADR status (accepted / superseded), dates, owner, ACL; scoring profile boosting current documents | **0** answers that present a superseded ADR as current on the temporal slice | #36, #113, #69 |
| Candidate retrieval | Hybrid BM25 + vector, k = 5, RRF | Hybrid with k = 50 for both legs, RRF fusion, semantic ranker over the top 50; per-route filters | recall@50 ≥ 0.95 on the candidate pool; nDCG@10 +3 pts | #109 |
| Relevance threshold | Fused RRF score ≥ 0.01 | Threshold on `rerankerScore` (0–4), tuned on the dev split; LLM grader as a second stage | Abstention F1 on the unanswerable slice ≥ 0.85 with answerable recall loss ≤ 2 pts | #109, #45 |
| Query understanding | Raw question | Router; history-aware rewrite; multi-query and decomposition with parallel retrieval for multi-hop; HyDE as an experiment | Multi-hop slice answer correctness +5 pts, p95 latency growth ≤ 20% | #47, #48, #114 |
| Context engineering | Top 5 chunks as returned | Deduplication, MMR diversity, parent or neighbor expansion, relevance-ordered packing (best chunks first and last, avoiding the lost-in-the-middle effect), a token budget, per-source caps | Groundedness +2 pts or context tokens −25% at equal groundedness | #115 |
| Generation | Prompt with regex-parsed citations | Structured output; claim-level citations with verbatim quotes; calibrated abstention; answer formats by intent (procedure, comparison, decision history); cache-friendly prompt layout (static prefix first) | Citation precision ≥ 0.95; answer correctness not worse than baseline | #44, #116 |
| Verification | — | Groundedness check, citation validation, corrective loop (rewrite and retrieve again at most twice) | Unsupported-claim rate halved vs no verification; p95 latency growth ≤ 25% | #45, #46 |
| Evaluation | 5 golden questions, file-level recall | Chunk-level qrels; recall@k, MRR, nDCG@10; RAG triad; slices by question type; synthetic set with human review; ablation matrix | — (this is the measuring instrument) | #52, #117, #118, #119 |
| Freshness and operations | Manual reindex | Content-hash incremental reindex; versioned index with alias swap; reindex on merge for the docs-as-corpus folders | Reindex of a changed doc visible in answers within 10 minutes of merge | #37, #113 |

The two v1 bug fixes (candidate pool of 50, threshold on `rerankerScore`) ship first in #109 without waiting for the ablation study. They correct defects and are not techniques to prove. They are still measured, to set the new baseline.

### Stage notes

**Chunking.** Token-based sizing makes chunk cost and embedding behavior predictable. The heading path ("Runbook: Database Failover › Promote the replica") restores the context that splitting removes, at almost no cost. Parent–child indexing retrieves small chunks for precision and expands to the parent section for generation. The trade-off is more index entries and a second lookup (`get_chunk` with `expand: parent`, [ADR-006](28-adr-006-mcp-knowledge-contract.md)).

**Contextual retrieval.** Published results on other corpora show large drops in retrieval failure when chunks carry document context. Our documents are short and well titled, so the gain may be smaller. The cost is one LLM call per chunk at ingestion, cached by content hash. It is adopted only if the measured recall gain justifies it.

**Embeddings.** `text-embedding-3-large` supports shortening vectors with little quality loss. Quantization cuts storage further, and oversampling with rescoring against full-precision vectors recovers most of the loss. Every index carries `indexVersion`, so evaluation results are always tied to an exact model and chunking configuration.

**Lifecycle.** An ADR corpus has a specific failure mode: answering from a superseded decision. Status metadata, a scoring profile and a rule in the prompt ("prefer accepted over superseded; mention supersession") address it. A dedicated temporal slice measures it.

**Threshold and abstention.** The semantic ranker's score is calibrated across queries (0–4), unlike RRF. Tuning the threshold on the dev split, plus an LLM grader for borderline chunks, turns "no good evidence" into an explicit abstention instead of a hallucinated answer.

**Query understanding.** Decomposition helps multi-hop questions ("which runbooks depend on the event-driven ADR?") and costs extra retrieval rounds. The router keeps simple lookups on the cheap path, so the cost is paid only where the slice shows a gain.

**Context engineering and generation.** Fewer, better-ordered, non-redundant chunks improve groundedness and reduce tokens. Claim-level quote citations make every statement checkable by the verifier and by the user.

## Experiment Plan

### Dataset

| Split | Size (target) | Source | Use |
|-------|---------------|--------|-----|
| `dev` | ≥ 120 questions | Golden set (#52) plus synthetic questions with human review (#118) | Tuning thresholds, prompts and parameters |
| `test` | ≥ 80 questions | Same sources, frozen per milestone, never used for tuning | Adoption decisions only |

Every question has chunk-level relevance judgments (qrels), a reference answer and a slice label. The slices are: factual lookup, procedural, comparison, multi-hop, temporal (current vs superseded), conversational follow-up, unanswerable and adversarial (prompt injection in the question or the corpus, owned by #24).

### Metrics

| Layer | Metrics |
|-------|---------|
| Retrieval | recall@5, recall@20, recall@50 (candidate pool), MRR, nDCG@10 |
| Generation | RAG triad (context relevance, groundedness, answer relevance), answer correctness vs reference, citation precision and recall, abstention F1 |
| Operations | p50 and p95 latency, input and output tokens, cost per question |

LLM-judged metrics use a fixed judge model and prompt version, calibrated against human labels on a 50-question sample (target agreement ≥ 0.8).

### Decision procedure

1. Run the candidate and the current configuration on `dev` and iterate there.
2. Freeze the configuration and run both on `test`, three repetitions for generation metrics.
3. Adopt the candidate only if it meets its decision rule. The gain must also hold under a paired bootstrap (95% interval excludes zero), and no slice may regress by more than 5 points.
4. Record the experiment ids, the decision and the reason in the ablation scorecard (#119). Rejected candidates stay documented.

Candidates are evaluated in pipeline order (chunking → enrichment → embeddings → retrieval → query → context → generation → verification), each on top of the previously adopted set, so effects are not double-counted.

## Rejected or Deferred Options

| Option | Status | Reason |
|--------|--------|--------|
| GraphRAG | Rejected for v2 | High ingestion cost and operational weight. Relationships in this corpus are mostly explicit (ADR links, "supersedes"), and metadata and decomposition cover them. Revisit if the multi-hop slice stays weak. |
| Fine-tuned embeddings | Rejected for v2 | Too little labeled data, and retraining on every corpus change. Revisit with more than 1,000 qrels. |
| Long-context "no RAG" | Rejected for production | The corpus would fit in a long context window today, but this gives no ACL trimming, high cost per question, weaker citations, and it does not scale. Kept as an **upper-bound reference** in one experiment. |
| Azure AI Search agentic retrieval | Deferred to backlog | Overlaps with query planning in the LangGraph agent. It will be compared as a backlog experiment once the agent baseline exists. |
| Self-hosted cross-encoder reranker | Deferred | The semantic ranker covers reranking. A hosted reranker model can be added as a candidate if nDCG@10 plateaus. |

## Consequences

### Positive

- Every RAG decision is backed by a number on data the system was not tuned on.
- Defects are fixed immediately; only techniques wait for evidence.
- The scorecard is a portfolio artifact in its own right: what was tried, what worked, and by how much.

### Negative

- Building the dataset and qrels is real work (#52, #117, #118) and sits on the critical path for adoption decisions.
- Experiments cost model tokens. Mitigated by small splits, caching and running only affected stages.
- A candidate may fail its rule and be dropped after implementation work. That is the intended outcome when it does not help.

## Related Decisions

- [ADR-003](22-adr-003-hybrid-retrieval.md): hybrid retrieval, refined here.
- [ADR-005](27-adr-005-polyglot-agentic-architecture.md): the baseline route and the agent.
- [ADR-006](28-adr-006-mcp-knowledge-contract.md): the retrieval tools that expose these stages.
- [ADR-007](29-adr-007-langsmith.md): LangSmith datasets and experiments used by the plan.
