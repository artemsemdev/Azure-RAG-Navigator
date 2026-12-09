---
classification: public
---

# RAG Query Pipeline Sequence

> v1 architecture before the Blazor cutover. The [v2 ADR](27-adr-005-polyglot-agentic-architecture.md) describes the current separation between Web, Agent, and Knowledge.

## Overview

The RAG query pipeline takes a question from the Web UI, embeds it for hybrid retrieval, then builds a prompt from the retrieved chunks. The baseline uses that prompt to generate an answer with citations or returns an insufficient-context response when retrieval finds no usable context. The sequence diagrams below show the original Azure target flow. Local retrieval now runs in PostgreSQL with pgvector.

## Sequence Diagram

```mermaid
sequenceDiagram
    actor User as Engineer
    participant UI as Web UI
    participant API as /api/chat
    participant RO as RagOrchestrator
    participant ES as EmbeddingService
    participant RS as RetrievalService
    participant PB as PromptBuilder
    participant CS as ChatCompletionService
    participant AOAI as Azure OpenAI
    participant AIS as Azure AI Search

    User->>UI: Types question
    UI->>API: POST /api/chat {question, debugMode}
    API->>RO: AskAsync(question, debugMode)

    Note over RO: Step 1: Embed the query
    RO->>ES: GenerateEmbeddingAsync(question)
    ES->>AOAI: POST /embeddings
    AOAI-->>ES: float[1536]
    ES-->>RO: queryEmbedding

    Note over RO: Step 2: Hybrid retrieval + semantic re-ranking
    RO->>RS: SearchAsync(question, queryEmbedding, topK=5)
    RS->>AIS: Hybrid query (text + vector + semantic)
    Note over AIS: BM25 keyword search<br/>+ HNSW vector search<br/>merged by RRF<br/>→ Semantic re-ranking (L2)
    AIS-->>RS: Re-ranked results + captions
    RS-->>RO: RetrievalResult[] (chunks + scores + rerankerScore)

    Note over RO: Step 3: Filter low-relevance results
    RO->>RO: Filter by minimum score threshold

    alt No relevant context
        RO-->>API: Deterministic "not enough information" response
    else Relevant context found
    Note over RO: Step 4: Build grounded prompt
    RO->>PB: BuildUserPrompt(question, relevantResults)
    PB-->>RO: Structured prompt with context + question

    Note over RO: Step 5: Generate answer
    RO->>CS: GenerateAnswerAsync(systemPrompt, userPrompt)
    CS->>AOAI: POST /chat/completions (temp=0.1)
    AOAI-->>CS: Answer text with [S1]-style citations
    CS-->>RO: answer string

    Note over RO: Step 6: Extract citations
    RO->>PB: ExtractCitations(answer, relevantResults)
    PB-->>RO: Citation[] (fileName, section, snippet)
    end

    RO-->>API: ChatResponse {answer, citations, debug?}
    API-->>UI: JSON response
    UI-->>User: Rendered answer + citations panel

    opt Debug Mode Enabled
        UI->>UI: Render debug panel with<br/>chunks, scores, reranker scores,<br/>captions, full prompt
    end
```

## Latency Breakdown

| Step | Typical Duration | Notes |
|------|-----------------|-------|
| Query embedding | 100-300ms | Single text → 1536-dim vector |
| Hybrid search + semantic ranking | 50-250ms | Includes L2 semantic re-ranking |
| Score filtering | < 1ms | In-memory filter |
| Prompt construction | < 1ms | String concatenation |
| LLM generation | 1.5-4s | Dominant latency; depends on answer length |
| Citation extraction | < 1ms | Regex parsing |
| **Total** | **~2-5s** | LLM call is 80-90% of total time |

## Error Handling

| Failure Point | Behavior |
|--------------|----------|
| Embedding call fails | Exception propagates → HTTP 500 → UI shows error message |
| Search call fails | Exception propagates → HTTP 500 → UI shows error message |
| LLM returns empty content | Graceful fallback message about content filtering |
| LLM does not include citations | PromptBuilder falls back to all retrieved chunks as citations |
| No relevant results found | Orchestrator returns deterministic "not enough information" without calling the LLM |

## Design Notes

- **Temperature 0.1** is deliberately low to maximize factual grounding. Higher temperatures would produce more creative but less reliable answers.
- **Top-K = 5 by default** balances context richness against prompt token budget. It is configurable via `Rag:TopK` / `RAG_TOP_K`.
- **Reranker cutoff** uses the cross-encoder score when reranking is enabled. Configure `Rag:MinimumRerankerScore`; with reranking disabled, the pipeline uses the fused order.
