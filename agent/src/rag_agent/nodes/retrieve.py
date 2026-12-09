from collections.abc import Awaitable, Callable
from typing import Protocol

from rag_agent.api.contracts import Filters1, SearchKnowledgeBaseInput, SearchKnowledgeBaseOutput
from rag_agent.graph.state import AgentState
from rag_agent.input_security import screen_documents


class SearchKnowledge(Protocol):
    async def search(self, request: SearchKnowledgeBaseInput) -> SearchKnowledgeBaseOutput:
        raise NotImplementedError


def retrieve_node(
    knowledge: SearchKnowledge, top: int = 5
) -> Callable[[AgentState], Awaitable[AgentState]]:
    async def retrieve(state: AgentState) -> AgentState:
        filters = state.get("filters")
        search_filters = (
            Filters1(doc_types=filters.doc_types, include_superseded=filters.include_superseded)
            if filters is not None
            else None
        )
        query = state.get("rewritten_query") or state.get("question")
        if not query:
            raise ValueError("A retrieval query is required.")
        result = await knowledge.search(
            SearchKnowledgeBaseInput(
                query=" ".join(query.split())[:1000],
                top=top,
                filters=search_filters,
            )
        )
        allowed, rejected = screen_documents(result.results)
        return {
            "retrieved_chunks": allowed,
            "attempts": state.get("attempts", 0) + 1,
            "document_chunks_filtered": rejected,
        }

    return retrieve
