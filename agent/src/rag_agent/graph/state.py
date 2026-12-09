from dataclasses import dataclass
from operator import add
from typing import Annotated, TypedDict

from langchain_core.messages import AnyMessage
from langgraph.graph.message import add_messages  # pyright: ignore[reportMissingTypeStubs]

from rag_agent.api.contracts import (
    ChunkHit,
    Citation,
    Disposition,
    Filters,
    Route1,
    Usage,
    VerificationReport,
)


@dataclass(frozen=True)
class RetrievalBatch:
    query: str
    chunks: list[ChunkHit]
    usage: Usage | None = None


class AgentState(TypedDict, total=False):
    messages: Annotated[list[AnyMessage], add_messages]
    question: str
    rewritten_query: str
    filters: Filters
    retrieved_chunks: list[ChunkHit]
    document_chunks_filtered: Annotated[int, add]
    graded_chunks: list[ChunkHit]
    answer: str
    citations: list[Citation]
    attempts: int
    relevant_count: int
    route: Route1
    intent: str
    usage: Usage
    invalid_citations: int
    verify_attempts: int
    verification: VerificationReport | None
    include_debug: bool
    run_id: str
    token_budget: int
    cost_budget_usd: float
    input_usd_per_million: float
    output_usd_per_million: float
    query_plan: list[str]
    retrieval_batches: Annotated[list[RetrievalBatch], add]
    packed_chunks: list[ChunkHit] | None
    context_tokens: int
    context_truncated: bool
    disposition: Disposition | None
