from langchain_core.messages import AIMessage, HumanMessage

from rag_agent.api.contracts import Disposition
from rag_agent.graph.state import AgentState
from rag_agent.nodes.generate import INSUFFICIENT_CONTEXT
from rag_agent.output_security import filter_answer


def finalize(state: AgentState) -> AgentState:
    answer, citations, blocked = filter_answer(
        state.get("answer") or INSUFFICIENT_CONTEXT, state.get("citations", [])
    )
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
        "disposition": Disposition.insufficient_context if blocked else state.get("disposition"),
        "messages": [HumanMessage(content=question), assistant],
    }
