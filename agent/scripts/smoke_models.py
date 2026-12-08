"""Measure structured output and tool selection on each locally configured model."""

import asyncio
import statistics
import time

from langchain_core.messages import HumanMessage, SystemMessage
from pydantic import BaseModel

from rag_agent.models import create_models
from rag_agent.settings import Settings


class CatalogSearch(BaseModel):
    """Search the catalog for a named engineering document."""

    document: str


async def main() -> None:
    models = create_models(Settings(ragnav_mode="local"))
    topics = ("database failover", "API outages", "event architecture")
    for tier, model in (("fast", models.fast), ("reasoning", models.reasoning)):
        parsed = 0
        calls = 0
        observations: list[float] = []
        structured = model.with_structured_output(CatalogSearch)
        tools = model.bind_tools([CatalogSearch])
        await structured.ainvoke("Set document to exactly: warmup")
        for topic in topics:
            start = time.perf_counter()
            result = await structured.ainvoke(f"Set document to exactly: {topic}")
            observations.append(time.perf_counter() - start)
            parsed += isinstance(result, CatalogSearch) and result.document == topic
            start = time.perf_counter()
            response = await tools.ainvoke(
                [
                    SystemMessage(
                        content="When asked to search, immediately call the provided tool."
                    ),
                    HumanMessage(content=f"Search the catalog for {topic}."),
                ]
            )
            observations.append(time.perf_counter() - start)
            tool_calls = getattr(response, "tool_calls", [])
            calls += any(
                call.get("name") == "CatalogSearch"
                and call.get("args", {}).get("document") == topic
                for call in tool_calls
            )
        print(
            f"{tier} {getattr(model, 'model', '')}: structured={parsed}/{len(topics)}, "
            f"tool={calls}/{len(topics)}, median={statistics.median(observations):.2f}s"
        )


if __name__ == "__main__":
    asyncio.run(main())
