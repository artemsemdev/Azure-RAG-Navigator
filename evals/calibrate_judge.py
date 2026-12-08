"""Measure judge agreement against the checked-in calibration labels."""

import argparse
import json
import os
from pathlib import Path

from evals.judge import Judge


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--model", default="qwen3:4b")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    judge = Judge(
        os.environ.get("OLLAMA_ENDPOINT", "http://127.0.0.1:11434"), args.model
    )
    source = Path(__file__).with_name("calibration.jsonl")
    results = []
    for line in source.read_text(encoding="utf-8").splitlines():
        data = json.loads(line)
        verdict = judge.evaluate(data["sample"])
        results.append({"id": data["id"], "label": data["labels"], "judge": verdict})
    metrics = {
        key: sum(row["label"][key] == row["judge"][key] for row in results)
        / len(results)
        for key in results[0]["label"]
    }
    report = {
        "judge_model": args.model,
        "examples": len(results),
        "agreement": metrics,
        "results": results,
    }
    args.output.parent.mkdir(exist_ok=True, parents=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"examples": len(results), "agreement": metrics}))


if __name__ == "__main__":
    main()
