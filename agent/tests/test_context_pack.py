from rag_agent.api.contracts import ChunkHit, Expand, GetChunkInput, GetChunkOutput
from rag_agent.nodes.pack import pack_chunks, pack_node


def _chunk(identifier: str, source: str, score: float, content: str) -> ChunkHit:
    return ChunkHit.model_validate(
        {
            "chunkId": identifier,
            "sourceId": source,
            "fileName": f"{source}.md",
            "sectionPath": ["Recovery"],
            "docType": "runbook",
            "content": content,
            "score": score,
        }
    )


def test_packing_is_bounded_and_places_second_best_last() -> None:
    items = [
        _chunk("a", "dep", 0.9, "Inspect primary replica state and capacity."),
        _chunk("duplicate", "other", 0.8, "Inspect primary replica state and capacity."),
        _chunk("b", "cache", 0.7, "Invalidate the cache only after verifying the sequence."),
        _chunk("c", "network", 0.6, "Check the route table and load balancer."),
    ]
    first, cost, truncated = pack_chunks(items, "replica", 1500, 1, False)
    second, _, _ = pack_chunks(list(reversed(items)), "replica", 1500, 1, False)
    assert cost <= 1500
    assert [item.chunk_id for item in first] == ["a", "c", "b"]
    assert first == second
    assert not truncated


def test_packing_caps_per_source_and_preserves_a_contiguous_excerpt() -> None:
    source = "Répliquer." * 500
    items = [
        _chunk("a", "primary", 0.9, source),
        _chunk("b", "primary", 0.8, "Different evidence."),
    ]
    packed, used, truncated = pack_chunks(items, "question", 400, 1, False)
    assert truncated and used <= 400
    assert len(packed) == 1
    assert source.startswith(packed[0].content)


async def test_context_can_expand_the_highest_ranked_child() -> None:
    child = _chunk("child", "runbook", 0.9, "Check health.")
    expanded = _chunk("section", "runbook", 0.1, "Pause traffic. Check health. Restore service.")

    class Knowledge:
        async def get_chunk(self, request: GetChunkInput) -> GetChunkOutput:
            assert request.expand == Expand.parent
            return GetChunkOutput(chunk=child, expanded=[expanded])

    result = await pack_node(Knowledge(), 1000, 2, Expand.parent, False)(
        {
            "question": "How do I restore service?",
            "retrieved_chunks": [child],
        }
    )
    assert any(hit.chunk_id == "section" for hit in result.get("packed_chunks") or [])
