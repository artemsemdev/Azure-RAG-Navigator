import asyncio
import re
from collections import Counter
from collections.abc import Awaitable, Callable
from typing import Protocol, runtime_checkable

from rag_agent.api.contracts import ChunkHit, Expand, GetChunkInput, GetChunkOutput, Usage
from rag_agent.graph.state import AgentState
from rag_agent.input_security import screen_documents
from rag_agent.nodes.structured import tally
from rag_agent.prompts.answer import evidence

_WORDS = re.compile(r"\w+", re.UNICODE)
_SENTENCES = re.compile(r"(?<=[.!?])\s+")


@runtime_checkable
class ExpandKnowledge(Protocol):
    async def get_chunk(self, request: GetChunkInput) -> GetChunkOutput:
        raise NotImplementedError


def _terms(text: str) -> set[str]:
    return set(_WORDS.findall(text.casefold()))


def _similarity(left: set[str], right: set[str]) -> float:
    return len(left & right) / max(1, len(left | right))


def _rank(chunks: list[ChunkHit]) -> list[ChunkHit]:
    ordered = sorted(chunks, key=lambda hit: (-hit.score, hit.chunk_id))
    remaining: list[tuple[ChunkHit, set[str], float]] = []
    best = ordered[0].score if ordered and ordered[0].score > 0 else 1
    for hit in ordered:
        terms = _terms(hit.content)
        if all(_similarity(terms, candidate_terms) < 0.85 for _, candidate_terms, _ in remaining):
            remaining.append((hit, terms, hit.score / best))

    chosen: list[tuple[ChunkHit, set[str], float]] = []
    while remaining:
        index = max(
            range(len(remaining)),
            key=lambda index: (
                0.65 * remaining[index][2]
                - 0.35
                * max((_similarity(remaining[index][1], item[1]) for item in chosen), default=0.0),
                -index,
            ),
        )
        chosen.append(remaining.pop(index))
    return [hit for hit, _, _ in chosen]


def _size(chunks: list[ChunkHit]) -> int:
    # Byte count is a conservative upper bound for byte-level BPE input tokens.
    return len(evidence(chunks).encode("utf-8"))


def pack_chunks(
    candidates: list[ChunkHit],
    question: str,
    budget: int,
    per_source: int,
    compress: bool,
) -> tuple[list[ChunkHit], int, bool]:
    selected: list[ChunkHit] = []
    counts: Counter[str] = Counter()
    truncated = False
    query_terms = _terms(question)
    for hit in _rank(candidates):
        if counts[hit.source_id] >= per_source:
            truncated = True
            continue
        if compress:
            sentences = _SENTENCES.split(hit.content)
            best = max(sentences, key=lambda text: len(_terms(text) & query_terms))
            if best != hit.content:
                hit = hit.model_copy(update={"content": best})
                truncated = True
        if _size([*selected, hit]) > budget:
            truncated = True
            low, high = 0, len(hit.content)
            while low < high:
                middle = (low + high + 1) // 2
                shortened = hit.model_copy(update={"content": hit.content[:middle]})
                if _size([*selected, shortened]) <= budget:
                    low = middle
                else:
                    high = middle - 1
            if low == 0:
                continue
            hit = hit.model_copy(update={"content": hit.content[:low]})
        selected.append(hit)
        counts[hit.source_id] += 1
    if len(selected) > 2:
        second = max(range(1, len(selected)), key=lambda index: selected[index].score)
        selected.append(selected.pop(second))
    return selected, _size(selected) if selected else 0, truncated


def pack_node(
    knowledge: object,
    budget: int,
    per_source: int,
    expand: Expand,
    compress: bool,
) -> Callable[[AgentState], Awaitable[AgentState]]:
    async def pack(state: AgentState) -> AgentState:
        chunks = state.get("graded_chunks", state.get("retrieved_chunks", []))
        calls = 0
        if isinstance(knowledge, ExpandKnowledge) and expand != Expand.none:
            candidates = _rank(chunks)[:2]
            expansions = await asyncio.gather(
                *(
                    knowledge.get_chunk(GetChunkInput(chunk_id=hit.chunk_id, expand=expand))
                    for hit in candidates
                )
            )
            calls = len(expansions)
            merged = {hit.chunk_id: hit for hit in chunks}
            for hit, expansion in zip(candidates, expansions, strict=True):
                for expanded in expansion.expanded:
                    if expanded.source_id == hit.source_id:
                        merged[expanded.chunk_id] = expanded.model_copy(update={"score": hit.score})
            chunks = list(merged.values())
        chunks, rejected = screen_documents(chunks)
        packed, tokens, truncated = pack_chunks(
            chunks, state.get("question", ""), budget, per_source, compress
        )
        if calls:
            usage = tally(
                state.get("usage"),
                Usage(tool_calls=calls, input_tokens=0, output_tokens=0, model_calls=0),
            )
        else:
            usage = tally(state.get("usage"))
        return {
            "packed_chunks": packed,
            "document_chunks_filtered": rejected,
            "context_tokens": tokens,
            "context_truncated": truncated,
            "usage": usage,
        }

    return pack
