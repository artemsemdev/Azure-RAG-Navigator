from typing import Literal

from langchain_core.language_models import BaseChatModel
from langgraph.checkpoint.base import BaseCheckpointSaver  # pyright: ignore[reportMissingTypeStubs]
from langgraph.graph import END, START, StateGraph  # pyright: ignore[reportMissingTypeStubs]
from langgraph.graph.state import CompiledStateGraph  # pyright: ignore[reportMissingTypeStubs]

from rag_agent.graph.reliability import retry_policy
from rag_agent.graph.state import AgentState
from rag_agent.nodes.contextualize import contextualize_node
from rag_agent.nodes.corrective import grade_node, rewrite_node
from rag_agent.nodes.finalize import finalize
from rag_agent.nodes.generate import generate_node
from rag_agent.nodes.retrieve import SearchKnowledge, retrieve_node
from rag_agent.nodes.route import route_node
from rag_agent.nodes.verify import verify_node

type CompiledAgent = CompiledStateGraph[AgentState, None, AgentState, AgentState]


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


def build_agent_graph(
    knowledge: SearchKnowledge,
    reasoning: BaseChatModel,
    fast: BaseChatModel | None = None,
    *,
    min_relevant: int = 1,
    max_attempts: int = 2,
    route_queries: bool = False,
    checkpointer: BaseCheckpointSaver[str] | None = None,
    node_timeout: float = 40,
) -> CompiledStateGraph[AgentState, None, AgentState, AgentState]:
    search = retrieve_node(knowledge)
    answer = generate_node(reasoning)

    async def retrieve(state: AgentState) -> AgentState:
        return await search(state)

    async def generate(state: AgentState) -> AgentState:
        return await answer(state)

    graph = StateGraph[AgentState, None, AgentState, AgentState](AgentState)
    retry = retry_policy()
    graph.add_node(  # pyright: ignore[reportUnknownMemberType]
        "retrieve", retrieve, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
    )
    graph.add_node(  # pyright: ignore[reportUnknownMemberType]
        "generate", generate, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
    )
    graph.add_node("finalize", finalize, input_schema=AgentState)  # pyright: ignore[reportUnknownMemberType]
    retrieve_start: Literal["retrieve", "contextualize"] = "retrieve"
    if fast is not None and checkpointer is not None:
        rewrite_follow_up = contextualize_node(fast)

        async def contextualize(state: AgentState) -> AgentState:
            return await rewrite_follow_up(state)

        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "contextualize",
            contextualize,
            input_schema=AgentState,
            retry_policy=retry,
            timeout=node_timeout,
        )
        graph.add_edge("contextualize", "retrieve")
        retrieve_start = "contextualize"

    if fast is not None and route_queries:
        classify = route_node(fast)

        async def route(state: AgentState) -> AgentState:
            return await classify(state)

        def after_route(state: AgentState) -> Literal["retrieve", "contextualize", "finalize"]:
            return retrieve_start if state.get("intent") == "knowledge_question" else "finalize"

        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "route", route, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
        )
        graph.add_edge(START, "route")
        graph.add_conditional_edges("route", after_route)
    else:
        graph.add_edge(START, retrieve_start)
    if fast is None:
        graph.add_edge("retrieve", "generate")
        graph.add_edge("generate", "finalize")
    else:
        grade_documents = grade_node(fast)
        rewrite_query = rewrite_node(fast)
        verify_answer = verify_node(fast)

        async def grade(state: AgentState) -> AgentState:
            return await grade_documents(state)

        async def rewrite(state: AgentState) -> AgentState:
            return await rewrite_query(state)

        async def verify(state: AgentState) -> AgentState:
            return await verify_answer(state)

        def after_verification(state: AgentState) -> Literal["generate", "finalize"]:
            verification = state.get("verification")
            if (
                verification is not None
                and not verification.grounded
                and verification.skipped_reason is None
                and (state.get("citations") or verification.invalid_citations)
                and state.get("verify_attempts", 0) < 2
            ):
                return "generate"
            return "finalize"

        def after_grading(state: AgentState) -> Literal["generate", "rewrite", "finalize"]:
            if state.get("relevant_count", 0) >= min_relevant:
                return "generate"
            return "rewrite" if state.get("attempts", 0) < max_attempts else "finalize"

        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "grade", grade, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
        )
        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "rewrite", rewrite, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
        )
        graph.add_edge("retrieve", "grade")
        graph.add_conditional_edges("grade", after_grading)
        graph.add_edge("rewrite", "retrieve")
        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "verify", verify, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
        )
        graph.add_edge("generate", "verify")
        graph.add_conditional_edges("verify", after_verification)
    graph.add_edge("finalize", END)
    return graph.compile(checkpointer=checkpointer)  # pyright: ignore[reportUnknownMemberType]
