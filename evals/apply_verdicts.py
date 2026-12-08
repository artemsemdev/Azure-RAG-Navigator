"""Merge correctness verdicts from an external reviewer into an experiment report.

`run_experiment --deterministic-only` keeps each answer under `review_input`. A
reviewer scores those answers outside the run and writes one JSON line per example:
`{"id": ..., "correctness": 0 or 1, "answer_relevance": 0 or 1}`. This script adds
the verdicts to the row scores, recomputes the aggregates and records the reviewer.
"""

import argparse
import json
from collections import defaultdict
from pathlib import Path
from typing import Any

from evals.metrics import aggregate

VERDICTS = ("correctness", "answer_relevance")


def apply(
    report: dict[str, Any], verdicts: dict[str, dict[str, Any]], judge: str
) -> None:
    rows = report["results"]
    if {row["id"] for row in rows} != set(verdicts):
        raise ValueError("Verdicts must cover every example in the report exactly once")
    slices: defaultdict[str, list[dict[str, float]]] = defaultdict(list)
    for row in rows:
        verdict = verdicts[row["id"]]
        for name in VERDICTS:
            if verdict[name] not in (0, 1):
                raise ValueError(f"{row['id']}: {name} must be 0 or 1")
            row["scores"][name] = float(verdict[name])
        slices[row.get("slice", row["category"])].append(row["scores"])
    report["scores"] = aggregate(row["scores"] for row in rows)
    report["slices"] = {
        name: aggregate(values) for name, values in sorted(slices.items())
    }
    report["metadata"]["judge_model"] = judge


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--report", type=Path, required=True)
    parser.add_argument("--verdicts", type=Path, required=True)
    parser.add_argument(
        "--judge", required=True, help="Reviewer recorded in the report"
    )
    args = parser.parse_args()
    report = json.loads(args.report.read_text(encoding="utf-8"))
    verdicts = {}
    for line in args.verdicts.read_text(encoding="utf-8").splitlines():
        if line.strip():
            verdict = json.loads(line)
            if verdict["id"] in verdicts:
                raise ValueError(f"Duplicate verdict for {verdict['id']}")
            verdicts[verdict["id"]] = verdict
    apply(report, verdicts, args.judge)
    args.report.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(f"Applied {len(verdicts)} verdicts to {args.report}")


if __name__ == "__main__":
    main()
