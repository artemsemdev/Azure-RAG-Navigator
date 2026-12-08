import json
from collections.abc import Awaitable, Callable

from langchain_core.language_models import BaseChatModel
from pydantic import BaseModel, Field

from rag_agent.api.contracts import Citation
from rag_agent.graph.reliability import BudgetExceeded, budget_exhausted
from rag_agent.graph.state import AgentState
from rag_agent.nodes.structured import ask, tally
from rag_agent.prompts.answer import ANSWER_PROMPT, evidence

INSUFFICIENT_CONTEXT = "I don't have enough evidence in the knowledge base to answer this question."


class Claim(BaseModel):
    text: str = Field(min_length=1, max_length=2000)
    chunk_ids: list[str] = Field(min_length=1, max_length=5)


class AnswerWithCitations(BaseModel):
    claims: list[Claim] = Field(max_length=12)


def generate_node(model: BaseChatModel) -> Callable[[AgentState], Awaitable[AgentState]]:
    async def generate(state: AgentState) -> AgentState:
        chunks = state.get("packed_chunks")
        if chunks is None:
            chunks = state.get("graded_chunks", state.get("retrieved_chunks", []))
        if not chunks:
            return {"answer": INSUFFICIENT_CONTEXT, "citations": []}
        if budget_exhausted(state):
            raise BudgetExceeded
        feedback = state.get("verification")
        messages = ANSWER_PROMPT.format_messages(
            question=json.dumps(state.get("question", ""), ensure_ascii=False),
            evidence=evidence(chunks),
            feedback=json.dumps(
                [claim.root for claim in feedback.unsupported_claims] if feedback else []
            ),
        )
        result = await ask(model, AnswerWithCitations, messages)
        hits = {chunk.chunk_id: chunk for chunk in chunks}
        citations: dict[str, Citation] = {}
        paragraphs: list[str] = []
        invalid_citations = 0
        for claim in result.value.claims:
            markers: list[str] = []
            for chunk_id in dict.fromkeys(claim.chunk_ids):
                hit = hits.get(chunk_id)
                if hit is None or not hit.content.strip():
                    invalid_citations += 1
                    continue
                if chunk_id not in citations:
                    if len(citations) >= 50:
                        break
                    citations[chunk_id] = Citation(
                        marker=len(citations) + 1,
                        chunk_id=hit.chunk_id,
                        source_id=hit.source_id,
                        file_name=hit.file_name,
                        title=hit.title,
                        section_path=hit.section_path,
                        quote=hit.content[:1000],
                    )
                markers.append(f"[{citations[chunk_id].marker}]")
            if markers:
                paragraphs.append(f"{claim.text} {''.join(markers)}")

        return {
            "answer": "\n\n".join(paragraphs) or INSUFFICIENT_CONTEXT,
            "citations": list(citations.values()),
            "invalid_citations": invalid_citations,
            "usage": tally(state.get("usage"), result.usage),
        }

    return generate
