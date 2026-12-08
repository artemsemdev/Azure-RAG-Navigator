from langchain_core.messages import AIMessage, HumanMessage

from rag_agent.graph.state import AgentState
from rag_agent.nodes.generate import INSUFFICIENT_CONTEXT


def finalize(state: AgentState) -> AgentState:
    answer = state.get("answer") or INSUFFICIENT_CONTEXT
    question = state.get("question", "")
    assistant = AIMessage(
        content=answer,
        additional_kwargs={
            "runId": state.get("run_id"),
            "citations": [
                item.model_dump(mode="json", by_alias=True, exclude_none=True)
                for item in state.get("citations", [])
            ],
        },
    )
    return {
        "answer": answer,
        "messages": [HumanMessage(content=question), assistant],
    }
