"""Compare evaluation artifacts with explicit quality floors and baseline tolerances."""

import argparse
import json
from pathlib import Path

import yaml

ROOT = Path(__file__).parent


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--artifacts", required=True, type=Path)
    parser.add_argument("--baseline", required=True, type=Path)
    parser.add_argument("--full", action="store_true")
    args = parser.parse_args()
    thresholds = yaml.safe_load((ROOT / "thresholds.yaml").read_text(encoding="utf-8"))
    lines = [
        "### RAG evaluation",
        "",
        "| Metric | Baseline | Observed | Minimum | Result |",
        "|---|---:|---:|---:|---|",
    ]
    failed = False
    targets = ["retrieval", "agentic"] if args.full else ["retrieval"]
    for target in targets:
        report = json.loads(
            (args.artifacts / f"{target}.json").read_text(encoding="utf-8")
        )
        baseline_path = args.baseline / f"{target}.json"
        baseline = (
            json.loads(baseline_path.read_text(encoding="utf-8"))
            if baseline_path.exists()
            else {}
        )
        if report.get("errors"):
            failed = True
            lines.append(f"| {target}.errors | | {len(report['errors'])} | 0 | Fail |")
        values = report["metrics"] if target == "retrieval" else report["scores"]
        prior = baseline.get("metrics", baseline.get("scores", {}))
        for metric, rule in thresholds[target].items():
            value = values.get(metric)
            previous = prior.get(metric)
            floor = (
                rule["minimum"]
                if previous is None
                else max(rule["minimum"], previous - rule["tolerance"])
            )
            passed = value is not None and value >= floor
            failed |= not passed
            format_value = lambda number: (
                f"{number:.3f}" if number is not None else "unavailable"
            )
            lines.append(
                f"| {target}.{metric} | {format_value(previous)} | {format_value(value)} | {floor:.3f} | {'Pass' if passed else 'Fail'} |"
            )
    summary = "\n".join(lines) + "\n"
    (args.artifacts / "summary.md").write_text(summary, encoding="utf-8")
    print(summary)
    if failed:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
