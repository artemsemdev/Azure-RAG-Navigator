from langchain_core.messages import AIMessage, HumanMessage

from rag_agent.graph.state import AgentState
from rag_agent.nodes.generate import INSUFFICIENT_CONTEXT


def finalize(state: AgentState) -> AgentState:
    answer = state.get("answer") or INSUFFICIENT_CONTEXT
    question = state.get("question", "")
    return {
        "answer": answer,
        "messages": [HumanMessage(content=question), AIMessage(content=answer)],
    }
