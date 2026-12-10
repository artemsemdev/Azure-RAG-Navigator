import asyncio
import os
from datetime import UTC, datetime, timedelta
from uuid import uuid4

import pytest
from psycopg import AsyncConnection

from rag_agent.api.threads import open_thread_store


async def test_postgres_budgets_are_isolated_atomic_and_recover() -> None:
    dsn = os.getenv("RAGNAV_TEST_CHECKPOINTS_DSN")
    if not dsn:
        pytest.skip("Set RAGNAV_TEST_CHECKPOINTS_DSN to an empty fixture database.")

    owner = uuid4().hex
    peer = uuid4().hex
    now = datetime.now(UTC).replace(minute=0, second=0, microsecond=0)
    async with open_thread_store(dsn) as (store, _), open_thread_store(dsn) as (replica, _):
        first, second = uuid4(), uuid4()
        arrivals = await asyncio.gather(
            store.reserve_usage(owner, first, 80, 10, 100, 25, now=now),
            replica.reserve_usage(owner, second, 80, 10, 100, 25, now=now),
        )
        assert sum(arrivals) == 1
        run = first if arrivals[0] else second
        await replica.settle_usage(run, 20, 10, tokens_complete=False)
        async with await AsyncConnection.connect(dsn) as conn:
            row = await conn.execute(
                "SELECT tokens, observed_tokens, cost_micros FROM agent_usage WHERE run_id = %s",
                (run,),
            )
            assert await row.fetchone() == (80, 20, 10)
        assert not await store.reserve_usage(owner, uuid4(), 21, 0, 100, 25, now=now)
        await replica.settle_usage(run, 20, 10)
        assert await store.reserve_usage(owner, uuid4(), 80, 5, 100, 25, now=now)
        assert await store.reserve_usage(peer, uuid4(), 80, 5, 100, 25, now=now)
        assert not await store.reserve_usage(peer, uuid4(), 1, 6, 100, 25, now=now)
        assert await store.reserve_usage(peer, uuid4(), 1, 6, 100, 25, now=now + timedelta(hours=1))
        assert not await store.reserve_usage(owner, uuid4(), 1, 0, 100, 25, now=now)
        assert await store.reserve_usage(owner, uuid4(), 1, 0, 100, 25, now=now + timedelta(days=1))
