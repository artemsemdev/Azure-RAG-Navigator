from langgraph.graph import END, START, StateGraph  # pyright: ignore[reportMissingTypeStubs]
from langgraph.graph.state import CompiledStateGraph  # pyright: ignore[reportMissingTypeStubs]

from rag_agent.graph.state import AgentState
from rag_agent.nodes.retrieve import SearchKnowledge, retrieve_node


def build_retrieval_graph(
    knowledge: SearchKnowledge,
) -> CompiledStateGraph[AgentState, None, AgentState, AgentState]:
    search = retrieve_node(knowledge)

    async def retrieve(state: AgentState) -> AgentState:
        return await search(state)

    graph = StateGraph[AgentState, None, AgentState, AgentState](AgentState)
    # LangGraph exposes untyped optional cache and checkpoint parameters.
    graph.add_node("retrieve", retrieve, input_schema=AgentState)  # pyright: ignore[reportUnknownMemberType]
    graph.add_edge(START, "retrieve")
    graph.add_edge("retrieve", END)
    return graph.compile()  # pyright: ignore[reportUnknownMemberType]
