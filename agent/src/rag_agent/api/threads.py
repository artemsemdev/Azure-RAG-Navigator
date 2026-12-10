from __future__ import annotations

import re
from collections import OrderedDict
from collections.abc import AsyncIterator
from contextlib import asynccontextmanager
from datetime import UTC, datetime
from uuid import UUID, uuid4

from langgraph.checkpoint.memory import InMemorySaver
from langgraph.checkpoint.postgres.aio import AsyncPostgresSaver
from langgraph.checkpoint.serde.jsonplus import JsonPlusSerializer
from psycopg import AsyncConnection, conninfo
from psycopg.rows import DictRow, dict_row
from psycopg_pool import AsyncConnectionPool

from rag_agent.api import contracts
from rag_agent.api.contracts import Message, Role, Thread
from rag_agent.graph.state import RetrievalBatch

_KEYS = {
    "host": "host",
    "port": "port",
    "database": "dbname",
    "username": "user",
    "password": "password",
}
_PAIR = re.compile(r'\s*([^=;]+)=(?:"((?:[^"]|"")*)"|([^;]*))(?:;|$)')


def postgres_conninfo(value: str) -> str:
    if value.startswith(("postgresql://", "postgres://")):
        return value
    properties: dict[str, str] = {}
    position = 0
    while position < len(value):
        item = _PAIR.match(value, position)
        if item is None:
            raise ValueError("Invalid checkpoints connection configuration.")
        key = item.group(1).strip().lower()
        if key in _KEYS:
            quoted, plain = item.group(2, 3)
            properties[_KEYS[key]] = (
                quoted.replace('""', '"') if quoted is not None else plain.strip()
            )
        position = item.end()
    if not properties.get("dbname") or not properties.get("host"):
        raise ValueError("The checkpoints connection requires a host and database.")
    return conninfo.make_conninfo(**properties)


class ThreadStore:
    def __init__(
        self,
        pool: AsyncConnectionPool[AsyncConnection[DictRow]] | None = None,
        *,
        demo_threads: bool = False,
    ) -> None:
        self._pool = pool
        self._demo_threads = demo_threads
        self._threads: dict[UUID, tuple[str, Thread]] = {}
        self._traces: OrderedDict[UUID, tuple[str, str]] = OrderedDict()

    async def reserve_usage(
        self,
        owner: str,
        run_id: UUID,
        tokens: int,
        cost: int,
        daily_limit: int,
        hourly_limit: int,
        *,
        now: datetime | None = None,
    ) -> bool:
        if self._pool is None:
            return True

        timestamp = now or datetime.now(UTC)
        async with self._pool.connection() as conn, conn.transaction():
            # A common lock makes both budget checks and the reservation atomic across replicas.
            await conn.execute("SELECT pg_advisory_xact_lock(621108948)")
            await conn.execute(
                "DELETE FROM agent_usage WHERE started_at < %s - interval '2 days'", (timestamp,)
            )
            result = await conn.execute(
                """
                SELECT coalesce(sum(tokens) FILTER (WHERE owner = %s), 0) AS daily_tokens,
                       coalesce(sum(cost_micros) FILTER (
                           WHERE started_at >= date_trunc('hour', %s, 'UTC')), 0) AS hourly_cost
                FROM agent_usage
                WHERE started_at >= date_trunc('day', %s, 'UTC')
                """,
                (owner, timestamp, timestamp),
            )
            usage = await result.fetchone()
            assert usage is not None
            if (
                usage["daily_tokens"] + tokens > daily_limit
                or usage["hourly_cost"] + cost > hourly_limit
            ):
                return False
            await conn.execute(
                """
                INSERT INTO agent_usage (run_id, owner, started_at, tokens, cost_micros)
                VALUES (%s, %s, %s, %s, %s)
                """,
                (run_id, owner, timestamp, tokens, cost),
            )
        return True

    async def settle_usage(
        self,
        run_id: UUID,
        tokens: int,
        cost: int | None,
        *,
        tokens_complete: bool = True,
        cost_complete: bool = True,
    ) -> None:
        if self._pool is not None:
            async with self._pool.connection() as conn, conn.transaction():
                await conn.execute("SELECT pg_advisory_xact_lock(621108948)")
                await conn.execute(
                    """
                    UPDATE agent_usage
                    SET observed_tokens = %s,
                        observed_cost_micros = %s,
                        tokens = CASE WHEN %s THEN %s ELSE greatest(tokens, %s) END,
                        cost_micros = CASE WHEN %s THEN %s ELSE greatest(cost_micros, %s) END
                    WHERE run_id = %s
                    """,
                    (
                        tokens,
                        cost,
                        tokens_complete,
                        tokens,
                        tokens,
                        cost_complete and cost is not None,
                        cost,
                        cost,
                        run_id,
                    ),
                )

    async def create(self, owner: str) -> Thread:
        thread = Thread(thread_id=uuid4(), created_at=datetime.now(UTC), messages=[])
        if self._pool is None:
            self._threads[thread.thread_id] = (owner, thread)
        else:
            async with self._pool.connection() as conn:
                await conn.execute(
                    "INSERT INTO agent_thread (thread_id, owner, created_at) VALUES (%s, %s, %s)",
                    (thread.thread_id, owner, thread.created_at),
                )
        return thread

    async def get(self, owner: str, thread_id: UUID) -> Thread | None:
        if self._pool is None:
            saved = self._threads.get(thread_id)
            return (
                saved[1].model_copy(deep=True) if saved is not None and saved[0] == owner else None
            )
        async with self._pool.connection() as conn:
            result = await conn.execute(
                "SELECT thread_id, created_at, title FROM agent_thread "
                "WHERE thread_id=%s AND owner=%s",
                (thread_id, owner),
            )
            row = await result.fetchone()
        return Thread.model_validate({**row, "messages": []}) if row is not None else None

    async def list(self, owner: str) -> list[Thread]:
        if self._pool is None:
            own = [
                thread.model_copy(update={"messages": []})
                for key, thread in self._threads.values()
                if key == owner
            ]
            if self._demo_threads and not own:
                own = self._seed_demo_threads(owner)
            return sorted(own, key=lambda thread: thread.created_at, reverse=True)[:100]
        async with self._pool.connection() as conn:
            result = await conn.execute(
                "SELECT thread_id, created_at, title FROM agent_thread WHERE owner=%s "
                "ORDER BY created_at DESC, thread_id DESC LIMIT 100",
                (owner,),
            )
            rows = await result.fetchall()
        return [Thread.model_validate({**row, "messages": []}) for row in rows]

    def _seed_demo_threads(self, owner: str) -> list[Thread]:
        starters = (
            (
                "Demo · Database failover",
                "Try asking: What is the grace period configured for automatic failover "
                "in the database failover runbook?",
            ),
            (
                "Demo · Local architecture",
                "Try asking: How is the local Aspire stack configured?",
            ),
        )
        threads = []
        for title, prompt in starters:
            thread = Thread(
                thread_id=uuid4(),
                created_at=datetime.now(UTC),
                title=title,
                messages=[Message(role=Role.assistant, content=f"Offline demo. {prompt}")],
            )
            self._threads[thread.thread_id] = (owner, thread)
            threads.append(thread.model_copy(update={"messages": []}))
        return threads

    async def set_title(self, owner: str, thread_id: UUID, question: str) -> None:
        title = " ".join(question.split())[:200]
        if self._pool is None:
            saved = self._threads.get(thread_id)
            if saved is not None and saved[0] == owner and saved[1].title is None:
                saved[1].title = title
        else:
            async with self._pool.connection() as conn:
                await conn.execute(
                    "UPDATE agent_thread SET title=%s "
                    "WHERE thread_id=%s AND owner=%s AND title IS NULL",
                    (title, thread_id, owner),
                )

    async def save_trace(self, owner: str, thread_id: UUID, run_id: UUID, trace_id: str) -> None:
        if self._pool is None:
            self._traces[run_id] = (owner, trace_id)
            if len(self._traces) > 500:
                self._traces.popitem(last=False)
            return
        async with self._pool.connection() as conn:
            await conn.execute(
                "INSERT INTO agent_run_trace (run_id, thread_id, trace_id) VALUES (%s, %s, %s) "
                "ON CONFLICT (run_id) DO NOTHING",
                (run_id, thread_id, trace_id),
            )

    async def get_trace(self, owner: str, run_id: UUID) -> str | None:
        if self._pool is None:
            saved = self._traces.get(run_id)
            return saved[1] if saved is not None and saved[0] == owner else None
        async with self._pool.connection() as conn:
            result = await conn.execute(
                "SELECT trace_id FROM agent_run_trace JOIN agent_thread USING (thread_id) "
                "WHERE run_id=%s AND owner=%s",
                (run_id, owner),
            )
            row = await result.fetchone()
        return str(row["trace_id"]) if row else None


@asynccontextmanager
async def open_thread_store(
    connection: str | None,
    *,
    demo_threads: bool = False,
) -> AsyncIterator[tuple[ThreadStore, AsyncPostgresSaver | InMemorySaver]]:
    if connection is None:
        yield ThreadStore(demo_threads=demo_threads), InMemorySaver()
        return

    # Database content may select only known contract types during deserialization.
    allowed = [
        (value.__module__, value.__name__)
        for value in vars(contracts).values()
        if isinstance(value, type) and value.__module__ == contracts.__name__
    ]
    allowed.append((RetrievalBatch.__module__, RetrievalBatch.__name__))
    serializer = JsonPlusSerializer(allowed_msgpack_modules=allowed)
    async with AsyncConnectionPool[AsyncConnection[DictRow]](
        postgres_conninfo(connection),
        open=False,
        min_size=1,
        max_size=5,
        kwargs={"autocommit": True, "prepare_threshold": 0, "row_factory": dict_row},
    ) as pool:
        await pool.wait(timeout=10)
        checkpointer = AsyncPostgresSaver(pool, serde=serializer)
        async with pool.connection() as conn:
            await conn.execute("SELECT pg_advisory_lock(621108947)")
            try:
                await checkpointer.setup()
                await conn.execute("""
                    CREATE TABLE IF NOT EXISTS agent_thread (
                        thread_id uuid PRIMARY KEY,
                        owner text NOT NULL,
                        created_at timestamptz NOT NULL,
                        title text
                    )
                    """)
                await conn.execute("""
                    CREATE TABLE IF NOT EXISTS agent_run_trace (
                        run_id uuid PRIMARY KEY,
                        thread_id uuid NOT NULL
                            REFERENCES agent_thread(thread_id) ON DELETE CASCADE,
                        trace_id text NOT NULL
                    )
                    """)
                await conn.execute("""
                    CREATE TABLE IF NOT EXISTS agent_usage (
                        run_id uuid PRIMARY KEY,
                        owner text NOT NULL,
                        started_at timestamptz NOT NULL,
                        tokens integer NOT NULL CHECK (tokens >= 0),
                        cost_micros bigint NOT NULL CHECK (cost_micros >= 0)
                    )
                    """)
                await conn.execute("""
                    CREATE INDEX IF NOT EXISTS agent_usage_window ON agent_usage (started_at)
                    """)
                await conn.execute("""
                    ALTER TABLE agent_usage
                        ADD COLUMN IF NOT EXISTS observed_tokens integer,
                        ADD COLUMN IF NOT EXISTS observed_cost_micros bigint
                    """)
                await conn.execute("""
                    CREATE INDEX IF NOT EXISTS agent_thread_owner
                        ON agent_thread (owner, created_at DESC)
                    """)
            finally:
                await conn.execute("SELECT pg_advisory_unlock(621108947)")
        yield ThreadStore(pool), checkpointer
