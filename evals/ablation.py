"""Run and compare one-factor RAG ablations on a reviewed dataset."""

import argparse
import json
import os
import random
import subprocess
from pathlib import Path
from statistics import mean
from typing import Any

from evals.metrics import percentile
from evals.sync_dataset import ROOT, load_reviewed_examples

VARIANTS: dict[str, dict[str, str]] = {
    "current": {},
    "chunking-v2": {"Chunking__Strategy": "v2-structure-tokens"},
    "contextual-retrieval": {
        "Features__ContextualRetrieval": "true",
        "EVAL_INGESTION_TIMEOUT_SECONDS": "3600",
    },
    "embedding-768": {"Ollama__EmbeddingDimensions": "768"},
    "embedding-512": {"Ollama__EmbeddingDimensions": "512"},
    "binary": {"Postgres__VectorCompression": "binary"},
    "vector-only": {"Postgres__RetrievalMode": "vector"},
    "keyword-only": {"Postgres__RetrievalMode": "keyword"},
    "cross-encoder": {"Features__Reranker": "true"},
    "pool-25": {"Postgres__CandidatePool": "25", "Rag__CandidatePoolSize": "25"},
    "pool-100": {"Postgres__CandidatePool": "100"},
    "top-8": {"AGENT_QUERY_TOP_K": "8"},
    "top-12": {"AGENT_QUERY_TOP_K": "12"},
    "threshold-01": {"Features__Reranker": "true", "Rag__MinimumRerankerScore": "0.1"},
    "threshold-07": {"Features__Reranker": "true", "Rag__MinimumRerankerScore": "0.7"},
    "single-query": {"AGENT_QUERY_PLANNING": "false"},
    "multi-query": {"AGENT_QUERY_PARAPHRASE": "true"},
    "hyde": {"AGENT_QUERY_PLANNING": "false", "AGENT_QUERY_HYDE": "true"},
    "unpacked-context": {"AGENT_CONTEXT_ENGINEERING": "false"},
    "lifecycle-off": {"Postgres__RankLifecycle": "false"},
}

# Variants that change only what Knowledge returns. They are screened with the
# fast retrieval harness before any of them is run through the agent and judge.
RETRIEVAL_VARIANTS = {
    "chunking-v2",
    "contextual-retrieval",
    "embedding-768",
    "embedding-512",
    "binary",
    "vector-only",
    "keyword-only",
    "cross-encoder",
    "pool-25",
    "pool-100",
    "threshold-01",
    "threshold-07",
    "lifecycle-off",
}
RETRIEVAL_METRICS = ("ndcg_at_10", "recall_at_10", "mrr")


def bootstrap_delta(
    baseline: dict[str, float], candidate: dict[str, float], seed: int = 410
) -> dict[str, float]:
    if set(baseline) != set(candidate) or len(baseline) < 2:
        raise ValueError("A paired interval needs at least two matching examples")
    differences = [candidate[key] - baseline[key] for key in sorted(baseline)]
    rng = random.Random(seed)
    samples = [mean(rng.choices(differences, k=len(differences))) for _ in range(2000)]
    return {
        "delta": mean(differences),
        "ci_lower": percentile(samples, 0.025),
        "ci_upper": percentile(samples, 0.975),
    }


def scorecard(
    reports: dict[str, dict[str, Any]], input_rate: float, output_rate: float
) -> dict[str, Any]:
    def per_example(report: dict[str, Any]) -> dict[str, float]:
        return {row["id"]: row["scores"]["correctness"] for row in report["results"]}

    reference = per_example(reports["current"])
    rows = {}
    for name, report in reports.items():
        costs = [
            row["token_usage"]["input"] * input_rate
            + row["token_usage"]["output"] * output_rate
            for row in report["results"]
        ]
        rows[name] = {
            "correctness": report["scores"]["correctness"],
            "paired_correctness": bootstrap_delta(reference, per_example(report)),
            "p50_ms": report["scores"]["latency_p50"],
            "p95_ms": report["scores"]["latency_p95"],
            "estimated_chat_usd_per_1000": mean(costs) / 1000,
            "slices": report["slices"],
        }
    return rows


def retrieval_scorecard(reports: dict[str, dict[str, Any]]) -> dict[str, Any]:
    def per_example(report: dict[str, Any], metric: str) -> dict[str, float]:
        return {row["id"]: row["scores"][metric] for row in report["results"]}

    rows = {}
    for name, report in reports.items():
        rows[name] = {
            "index_version": report["index_version"],
            "metrics": report["metrics"],
            "paired": {
                metric: bootstrap_delta(
                    per_example(reports["current"], metric),
                    per_example(report, metric),
                )
                for metric in RETRIEVAL_METRICS
            },
        }
    return rows


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reviewed", type=Path)
    parser.add_argument("--split", choices=["dev", "test"], default="dev")
    parser.add_argument("--shortlist", nargs="+", choices=sorted(VARIANTS))
    parser.add_argument("--output", type=Path, default=Path("evals/results/ablation"))
    parser.add_argument(
        "--stage",
        choices=["retrieval", "full"],
        default="full",
        help="Screen retrieval variants with the IR harness, or run agent and judge",
    )
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()
    default = RETRIEVAL_VARIANTS if args.stage == "retrieval" else VARIANTS
    selected = list(dict.fromkeys(["current", *(args.shortlist or sorted(default))]))
    if args.stage == "retrieval" and not set(selected) <= RETRIEVAL_VARIANTS | {
        "current"
    }:
        parser.error("The retrieval stage only measures retrieval variants")
    if args.split == "test" and args.shortlist is None:
        parser.error(
            "Select candidates from dev results using --shortlist before measuring held-out test"
        )
    if args.dry_run:
        print(json.dumps({key: VARIANTS[key] for key in selected}, indent=2))
        return
    if args.reviewed is None:
        parser.error("--reviewed is required for a measured run")
    reviewed = args.reviewed.resolve()
    load_reviewed_examples(reviewed)
    reports = {}
    artifact = "retrieval.json" if args.stage == "retrieval" else "agentic.json"
    for variant in selected:
        folder = (args.output / variant).resolve()
        if (folder / artifact).exists():
            # Resume an interrupted matrix: each variant takes minutes to hours.
            print(f"Reusing {variant} from {folder / artifact}", flush=True)
            reports[variant] = json.loads(
                (folder / artifact).read_text(encoding="utf-8")
            )
            continue
        print(f"Running {variant} on {args.split}", flush=True)
        env = (
            os.environ
            | {
                "MODEL_CHAT_REASONING": "qwen3:4b",
                "MODEL_CHAT_FAST": "qwen3:4b",
                "EVAL_REVIEWED_DATASET": str(reviewed),
                "EVAL_SPLIT": args.split,
                "EVAL_WITH_JUDGE": os.environ.get("EVAL_WITH_JUDGE", "true"),
            }
            | VARIANTS[variant]
        )
        kind = "retrieval" if args.stage == "retrieval" else "full"
        subprocess.run(
            ["bash", "scripts/evals/run-ci.sh", kind, str(folder)],
            cwd=ROOT,
            env=env,
            check=True,
        )
        reports[variant] = json.loads((folder / artifact).read_text(encoding="utf-8"))
    if args.stage == "retrieval":
        (args.output / "retrieval-scorecard.json").write_text(
            json.dumps(
                {"split": args.split, "variants": retrieval_scorecard(reports)},
                indent=2,
            )
            + "\n",
            encoding="utf-8",
        )
        return
    unjudged = [
        name
        for name, report in reports.items()
        if any("correctness" not in row["scores"] for row in report["results"])
    ]
    if unjudged:
        print(
            "Score correctness with evals.apply_verdicts for "
            + ", ".join(unjudged)
            + ", then rerun to build the scorecard",
            flush=True,
        )
        return
    report = {
        "metadata": reports["current"]["metadata"],
        "variants": scorecard(reports, 0.4, 1.6),
        "rates_usd_per_million": {"input": 0.4, "output": 1.6},
    }
    (args.output / "scorecard.json").write_text(
        json.dumps(report, indent=2) + "\n", encoding="utf-8"
    )


if __name__ == "__main__":
    main()
