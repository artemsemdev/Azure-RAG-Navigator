import os

import pytest
from langchain_core.language_models.fake_chat_models import GenericFakeChatModel
from langchain_core.runnables import RunnableConfig
from psycopg.conninfo import conninfo_to_dict

from rag_agent.api.contracts import ChunkHit, SearchKnowledgeBaseInput, SearchKnowledgeBaseOutput
from rag_agent.api.threads import open_thread_store, postgres_conninfo
from rag_agent.graph.build import build_agent_graph


class Knowledge:
    def __init__(self) -> None:
        self.queries: list[str] = []

    async def search(self, request: SearchKnowledgeBaseInput) -> SearchKnowledgeBaseOutput:
        self.queries.append(request.query)
        chunk = ChunkHit.model_validate(
            {
                "chunkId": "c1",
                "sourceId": "failover",
                "fileName": "runbook-database-failover.md",
                "sectionPath": [],
                "docType": "runbook",
                "content": "The database SRE is on call.",
                "score": 0.02,
            }
        )
        return SearchKnowledgeBaseOutput(results=[chunk], index_version="test", candidate_count=1)


def test_aspire_connection_string_conversion() -> None:
    raw = 'Host=127.0.0.1;Port=5432;Database=checkpoints;Username=postgres;Password="hello;world"'
    assert conninfo_to_dict(postgres_conninfo(raw))["password"] == "hello;world"


@pytest.mark.parametrize("postgres", [False, True])
async def test_follow_up_uses_thread_history_after_reopening_storage(postgres: bool) -> None:
    dsn = os.environ.get("RAGNAV_TEST_CHECKPOINTS_DSN") if postgres else None
    if postgres and not dsn:
        pytest.skip("Set RAGNAV_TEST_CHECKPOINTS_DSN for the PostgreSQL persistence test.")

    knowledge = Knowledge()
    async with open_thread_store(dsn) as (store, saver):
        thread = await store.create("alice")
        assert await store.get("bob", thread.thread_id) is None
        await store.set_title("alice", thread.thread_id, "How do we fail over the DB?")
        config: RunnableConfig = {"configurable": {"thread_id": str(thread.thread_id)}}
        grade = '{"relevant":true,"reason":"match"}'
        verify = '{"grounded":true,"unsupported_claims":[]}'
        answer = (
            '{"claims":[{"text":"Database SRE", '
            '"supports":[{"chunk_id":"c1","source_id":"failover","quote":"database SRE"}]}]}'
        )
        graph = build_agent_graph(
            knowledge,
            GenericFakeChatModel(messages=iter([answer])),
            GenericFakeChatModel(messages=iter([grade, verify])),
            checkpointer=saver,
        )
        await graph.ainvoke({"question": "How do we fail over the DB?"}, config)
        if not postgres:
            checkpoint = await graph.aget_state(config)
            assert "fail over" in checkpoint.values["messages"][0].text
            return

    async with open_thread_store(dsn) as (store, saver):
        saved = await store.get("alice", thread.thread_id)
        assert saved is not None
        assert saved.title == "How do we fail over the DB?"
        assert any(item.thread_id == thread.thread_id for item in await store.list("alice"))
        graph = build_agent_graph(
            knowledge,
            GenericFakeChatModel(messages=iter([answer])),
            GenericFakeChatModel(
                messages=iter(
                    [
                        '{"query":"Who is on call for database failover?"}',
                        grade,
                        verify,
                    ]
                )
            ),
            checkpointer=saver,
        )
        result = await graph.ainvoke(
            {"question": "and who is on call for it?", "attempts": 0, "verify_attempts": 0}, config
        )
        assert knowledge.queries[-1] == "Who is on call for database failover?"
        assert result["citations"][0].file_name == "runbook-database-failover.md"
        assert len(result["messages"]) == 4


async def test_offline_demo_threads_are_seeded_once_and_remain_owner_scoped() -> None:
    async with open_thread_store(None) as (store, _):
        assert await store.list("alice") == []

    async with open_thread_store(None, demo_threads=True) as (store, _):
        seeds = await store.list("alice")
        assert len(seeds) == 2
        assert all(thread.title and not thread.messages for thread in seeds)
        assert [thread.thread_id for thread in seeds] == [
            thread.thread_id for thread in await store.list("alice")
        ]
        first = await store.get("alice", seeds[0].thread_id)
        assert first is not None
        assert first.messages[0].content.startswith("Offline demo.")
        first.messages.clear()
        reread = await store.get("alice", seeds[0].thread_id)
        assert reread is not None and len(reread.messages) == 1
        assert await store.get("bob", seeds[0].thread_id) is None
        assert {thread.thread_id for thread in await store.list("bob")}.isdisjoint(
            thread.thread_id for thread in seeds
        )
