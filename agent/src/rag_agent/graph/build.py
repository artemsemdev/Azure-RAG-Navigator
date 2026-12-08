from typing import Literal

from langchain_core.language_models import BaseChatModel
from langchain_core.prompts import ChatPromptTemplate
from langgraph.checkpoint.base import BaseCheckpointSaver  # pyright: ignore[reportMissingTypeStubs]
from langgraph.graph import END, START, StateGraph  # pyright: ignore[reportMissingTypeStubs]
from langgraph.graph.state import CompiledStateGraph  # pyright: ignore[reportMissingTypeStubs]
from langgraph.types import Send  # pyright: ignore[reportMissingTypeStubs]

from rag_agent.api.contracts import Expand, Filters
from rag_agent.graph.reliability import retry_policy
from rag_agent.graph.state import AgentState
from rag_agent.nodes.contextualize import contextualize_node
from rag_agent.nodes.corrective import grade_node, rewrite_node
from rag_agent.nodes.finalize import finalize
from rag_agent.nodes.generate import generate_node
from rag_agent.nodes.pack import pack_node
from rag_agent.nodes.plan import fuse_node, plan_node, search_plan_node, should_plan
from rag_agent.nodes.retrieve import SearchKnowledge, retrieve_node
from rag_agent.nodes.route import route_node
from rag_agent.nodes.verify import verify_node
from rag_agent.prompts.answer import ANSWER_PROMPT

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
    plan_queries: bool = False,
    paraphrase: bool = False,
    hyde: bool = False,
    top: int = 5,
    context_budget: int | None = None,
    context_per_source: int = 2,
    context_expand: Expand = Expand.none,
    context_compress: bool = False,
    answer_prompt: ChatPromptTemplate = ANSWER_PROMPT,
) -> CompiledStateGraph[AgentState, None, AgentState, AgentState]:
    search = retrieve_node(knowledge, top)
    answer = generate_node(reasoning, answer_prompt)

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

    def choose_retrieval(state: AgentState) -> Literal["retrieve", "plan_queries"]:
        query = state.get("rewritten_query") or state.get("question", "")
        if fast is not None and (hyde or (plan_queries and should_plan(query, paraphrase))):
            return "plan_queries"
        return "retrieve"

    use_history = fast is not None and checkpointer is not None
    retrieval_paths = ["retrieve"]
    if fast is not None and (plan_queries or hyde):
        retrieval_paths.append("plan_queries")
        plan_search = plan_node(fast, plan_queries, paraphrase)
        retrieve_one = search_plan_node(knowledge, fast, hyde, top)

        async def plan(state: AgentState) -> AgentState:
            return await plan_search(state)

        async def retrieve_query(state: AgentState) -> AgentState:
            return await retrieve_one(state)

        def fan_out(state: AgentState) -> str | list[Send]:
            queries = state.get("query_plan", [])
            if len(queries) < 2 and not hyde:
                return "retrieve"
            filters = state.get("filters", Filters())
            return [
                Send("retrieve_query", {"rewritten_query": query, "filters": filters})
                for query in queries
            ]

        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "plan_queries", plan, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
        )
        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "retrieve_query",
            retrieve_query,
            input_schema=AgentState,
            retry_policy=retry,
            timeout=node_timeout,
        )
        fuse = fuse_node(top)

        def fuse_results(state: AgentState) -> AgentState:
            return fuse(state)

        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "fuse",
            fuse_results,
            input_schema=AgentState,
        )
        graph.add_conditional_edges("plan_queries", fan_out)
        graph.add_edge("retrieve_query", "fuse")
        graph.add_edge("fuse", "grade")
    if fast is not None and use_history:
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
        graph.add_conditional_edges("contextualize", choose_retrieval, retrieval_paths)

    if fast is not None and route_queries:
        classify = route_node(fast)

        async def route(state: AgentState) -> AgentState:
            return await classify(state)

        def after_route(
            state: AgentState,
        ) -> Literal["retrieve", "contextualize", "plan_queries", "finalize"]:
            if state.get("intent") != "knowledge_question":
                return "finalize"
            return "contextualize" if use_history else choose_retrieval(state)

        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "route", route, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
        )
        graph.add_edge(START, "route")
        graph.add_conditional_edges(
            "route",
            after_route,
            ["finalize", "contextualize"] if use_history else ["finalize", *retrieval_paths],
        )
    elif use_history:
        graph.add_edge(START, "contextualize")
    else:
        graph.add_conditional_edges(START, choose_retrieval, retrieval_paths)
    generate_start: Literal["pack_context", "generate"] = "generate"
    if context_budget is not None:
        pack_evidence = pack_node(
            knowledge, context_budget, context_per_source, context_expand, context_compress
        )

        async def pack_context(state: AgentState) -> AgentState:
            return await pack_evidence(state)

        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "pack_context",
            pack_context,
            input_schema=AgentState,
            retry_policy=retry,
            timeout=node_timeout,
        )
        graph.add_edge("pack_context", "generate")
        generate_start = "pack_context"

    if fast is None:
        graph.add_edge("retrieve", generate_start)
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

        def after_grading(
            state: AgentState,
        ) -> Literal["generate", "pack_context", "rewrite", "finalize"]:
            if state.get("relevant_count", 0) >= min_relevant:
                return generate_start
            return "rewrite" if state.get("attempts", 0) < max_attempts else "finalize"

        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "grade", grade, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
        )
        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "rewrite", rewrite, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
        )
        graph.add_edge("retrieve", "grade")
        graph.add_conditional_edges("grade", after_grading, [generate_start, "rewrite", "finalize"])
        graph.add_edge("rewrite", "retrieve")
        graph.add_node(  # pyright: ignore[reportUnknownMemberType]
            "verify", verify, input_schema=AgentState, retry_policy=retry, timeout=node_timeout
        )
        graph.add_edge("generate", "verify")
        graph.add_conditional_edges("verify", after_verification)
    graph.add_edge("finalize", END)
    return graph.compile(checkpointer=checkpointer)  # pyright: ignore[reportUnknownMemberType]
