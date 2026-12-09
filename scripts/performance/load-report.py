"""Summarize an Aspire k6 run without retaining questions or trace IDs."""

import argparse
import json
import statistics
from collections import Counter, defaultdict
from pathlib import Path


def percentile95(values: list[float]) -> float:
    return (
        round(statistics.quantiles(values, n=100, method="inclusive")[94], 2)
        if len(values) > 1
        else values[0]
    )


def generate_report(summary_path: Path, points_path: Path, price_path: Path) -> dict:
    summary = json.loads(summary_path.read_text())
    price = json.loads(price_path.read_text())
    nodes: dict[str, list[float]] = defaultdict(list)
    outcomes: Counter[str] = Counter()
    tier_tokens: dict[str, Counter[str]] = defaultdict(Counter)
    with points_path.open() as points:
        for line in points:
            entry = json.loads(line)
            if entry["type"] != "Point":
                continue
            data = entry["data"]
            if entry["metric"] == "chat_node_ms":
                nodes[data["tags"]["node"]].append(data["value"])
            elif entry["metric"] == "chat_outcome":
                outcomes[data["tags"]["result"]] += round(data["value"])
            elif entry["metric"] == "chat_tier_tokens":
                tier_tokens[data["tags"]["tier"]][data["tags"]["direction"]] += round(
                    data["value"]
                )

    metrics = {name: item["values"] for name, item in summary["metrics"].items()}
    completed = metrics.get("chat_full_answer_ms", {}).get("count", 0)
    input_total = metrics.get("chat_input_tokens", {}).get("count", 0)
    output_total = metrics.get("chat_output_tokens", {}).get("count", 0)
    estimated_cost = (
        input_total * price["input_per_million"]
        + output_total * price["output_per_million"]
    ) / 1_000_000
    return {
        "attempts": sum(outcomes.values()),
        "completed": completed,
        "duration_seconds": round(summary["state"]["testRunDurationMs"] / 1000, 3),
        "first_token": metrics.get("chat_first_token_ms", {}),
        "full_answer": metrics.get("chat_full_answer_ms", {}),
        "error_rate": metrics.get("chat_errors", {}).get("rate"),
        "outcomes": outcomes,
        "node_latency_ms": {
            name: {"count": len(values), "p95": percentile95(values)}
            for name, values in sorted(nodes.items())
        },
        "input_tokens": input_total,
        "output_tokens": output_total,
        "model_tier_tokens": dict(tier_tokens),
        "estimated_chat_cost_per_1000_completed": (
            round(1000 * estimated_cost / completed, 4) if completed else None
        ),
        "target_price": price,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("summary", type=Path)
    parser.add_argument("points", type=Path)
    parser.add_argument(
        "--prices", type=Path, default=Path(__file__).with_name("target-prices.json")
    )
    args = parser.parse_args()
    print(json.dumps(generate_report(args.summary, args.points, args.prices), indent=2))


if __name__ == "__main__":
    main()
