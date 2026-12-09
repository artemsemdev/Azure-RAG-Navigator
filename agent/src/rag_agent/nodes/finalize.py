from langchain_core.messages import AIMessage, HumanMessage

from rag_agent.api.contracts import Disposition
from rag_agent.graph.state import AgentState
from rag_agent.nodes.generate import INSUFFICIENT_CONTEXT
from rag_agent.output_security import filter_answer


def finalize(state: AgentState) -> AgentState:
    draft = state.get("answer")
    answer, citations, blocked = filter_answer(
        draft or INSUFFICIENT_CONTEXT, state.get("citations", [])
    )
    disposition = state.get("disposition")
    if blocked or not draft:
        disposition = Disposition.insufficient_context
    question = state.get("question", "")
    assistant = AIMessage(
        content=answer,
        additional_kwargs={
            "runId": state.get("run_id"),
            "citations": [
                item.model_dump(mode="json", by_alias=True, exclude_none=True) for item in citations
            ],
        },
    )
    return {
        "answer": answer,
        "citations": citations,
        "disposition": disposition,
        "messages": [HumanMessage(content=question), assistant],
    }
