import asyncio
import os
from datetime import UTC, datetime, timedelta
from uuid import uuid4

import pytest

from rag_agent.api.threads import open_thread_store


async def test_postgres_budgets_are_isolated_atomic_and_recover() -> None:
    dsn = os.getenv("RAGNAV_TEST_CHECKPOINTS_DSN")
    if not dsn:
        pytest.skip("Set RAGNAV_TEST_CHECKPOINTS_DSN to an empty fixture database.")

    owner = uuid4().hex
    peer = uuid4().hex
    now = datetime.now(UTC).replace(minute=0, second=0, microsecond=0)
    async with open_thread_store(dsn) as (store, _):
        first, second = uuid4(), uuid4()
        arrivals = await asyncio.gather(
            store.reserve_usage(owner, first, 80, 10, 100, 25, now=now),
            store.reserve_usage(owner, second, 80, 10, 100, 25, now=now),
        )
        assert sum(arrivals) == 1
        await store.settle_usage(first if arrivals[0] else second, 20, 10)
        assert await store.reserve_usage(owner, uuid4(), 80, 5, 100, 25, now=now)
        assert await store.reserve_usage(peer, uuid4(), 80, 5, 100, 25, now=now)
        assert not await store.reserve_usage(peer, uuid4(), 1, 6, 100, 25, now=now)
        assert await store.reserve_usage(peer, uuid4(), 1, 6, 100, 25, now=now + timedelta(hours=1))
