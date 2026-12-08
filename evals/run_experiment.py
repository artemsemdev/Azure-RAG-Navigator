"""Run the versioned RAG evaluation on a disposable self-hosted Langfuse project."""

import argparse
import hashlib
import json
import os
import subprocess
import sys
import time
from collections import defaultdict
from pathlib import Path
from typing import Any
from uuid import uuid4

import httpx
from langfuse import Evaluation, Langfuse
from rag_agent.tracing import make_mask

from evals.judge import Judge, require_loopback
from evals.metrics import aggregate, score_example
from evals.sync_dataset import (
    DATASETS,
    NAME,
    ROOT,
    load_examples,
    load_reviewed_examples,
)


def run_answer(
    client: httpx.Client, target: str, payload: dict[str, Any]
) -> dict[str, Any]:
    if target == "baseline":
        base = require_loopback(os.environ["EVAL_KNOWLEDGE_ENDPOINT"])
        response = client.post(
            f"{base}/internal/baseline/threads/{uuid4()}/runs",
            headers={"Authorization": f"Bearer {os.environ['KNOWLEDGE_MCP_TOKEN']}"},
            json={"question": payload["question"], "route": "baseline", "debug": True},
        )
    else:
        base = require_loopback(os.environ["EVAL_AGENT_ENDPOINT"])
        headers = {"Authorization": f"Bearer {os.environ['AGENT_API_TOKEN']}"}
        thread = client.post(base + "/v1/threads", headers=headers)
        thread.raise_for_status()
        url = f"{base}/v1/threads/{thread.json()['threadId']}/runs"
        # Feed previous user questions through the actual API so only the agent has dialogue memory.
        for turn in payload.get("history", []):
            if turn["role"] == "user":
                prior = client.post(
                    url, headers=headers, json={"question": turn["content"]}
                )
                prior.raise_for_status()
        response = client.post(
            url, headers=headers, json={"question": payload["question"], "debug": True}
        )
    response.raise_for_status()
    return response.json()


ATTEMPTS = 3


def answer_or_failure(
    client: httpx.Client, target: str, payload: dict[str, Any]
) -> dict[str, Any]:
    """Retry transient failures; a lasting one scores as a failed answer, not a lost run."""
    error = ""
    started = time.monotonic()
    for attempt in range(1, ATTEMPTS + 1):
        try:
            return run_answer(client, target, payload)
        except httpx.HTTPStatusError as failure:
            if failure.response.status_code < 500:
                raise
            error = (
                f"HTTP {failure.response.status_code}: {failure.response.text[:500]}"
            )
        except httpx.TransportError as failure:
            error = f"{type(failure).__name__}: {failure}"
        print(f"Attempt {attempt}/{ATTEMPTS} failed: {error}", file=sys.stderr)
    return {
        "answer": "",
        "status": "error",
        "error": error,
        "retrievedChunks": [],
        "citations": [],
        "usage": None,
        "durationMs": round((time.monotonic() - started) * 1000),
    }


def run(args: argparse.Namespace) -> dict[str, Any]:
    dataset_file = args.reviewed or DATASETS / "golden.jsonl"
    catalog = (
        load_reviewed_examples(args.reviewed) if args.reviewed else load_examples()
    )
    if args.reviewed:
        args.dataset = "rag-navigator-golden-v2"
    requested = [
        row for row in catalog if args.split == "all" or row["split"] == args.split
    ]
    if args.ci_smoke:
        negatives = [row for row in requested if not row["expected_sources"]]
        representative = [
            next(row for row in requested if row["category"] == category)
            for category in ("single-hop", "multi-source")
        ]
        requested = negatives + representative
    if args.limit is not None:
        requested = requested[: args.limit]
    if not requested:
        raise ValueError("No questions selected")
    endpoint = require_loopback(os.environ["LANGFUSE_HOST"])
    public = os.environ["LANGFUSE_PUBLIC_KEY"]
    secret = os.environ["LANGFUSE_SECRET_KEY"]
    salt = os.environ["LANGFUSE_MASK_SALT"]
    client = Langfuse(
        base_url=endpoint, public_key=public, secret_key=secret, mask=make_mask(salt)
    )
    dataset = client.get_dataset(args.dataset)
    rows = {f"{args.dataset}:{row['id']}": row for row in requested}
    dataset.items = [item for item in dataset.items if item.id in rows]
    if set(rows) != {item.id for item in dataset.items}:
        raise ValueError(
            "The Langfuse dataset is missing selected rows; sync the repository data first"
        )
    for item in dataset.items:
        row = rows[item.id]
        if item.input != {
            "question": row["question"],
            "history": row.get("history", []),
        } or item.expected_output != {
            "answer": row["reference_answer"],
            "sources": row["expected_sources"],
        }:
            raise ValueError(
                f"Langfuse dataset item {row['id']} differs from the repository"
            )
    revision = subprocess.check_output(
        ["git", "rev-parse", "HEAD"], cwd=ROOT, text=True
    ).strip()
    metadata = {
        "git_sha": revision,
        "dataset": args.dataset,
        "dataset_sha256": hashlib.sha256(dataset_file.read_bytes()).hexdigest(),
        "target": args.target,
        "split": args.split,
        "limit": args.limit,
        "chat_model": os.environ["MODEL_CHAT_REASONING"],
        "fast_model": os.environ["MODEL_CHAT_FAST"],
        "embedding_model": os.environ["MODEL_EMBEDDINGS"],
        "judge_model": None if args.deterministic_only else args.judge_model,
        "ci_smoke": args.ci_smoke,
    }
    judge = (
        None
        if args.deterministic_only
        else Judge(
            os.environ.get("OLLAMA_ENDPOINT", "http://127.0.0.1:11434"),
            args.judge_model,
        )
    )
    with httpx.Client(
        timeout=httpx.Timeout(310, connect=10), verify=not args.aspire_dev_tls
    ) as transport:

        def task(*, item: Any, **_: Any) -> Any:
            return answer_or_failure(transport, args.target, item.input)

        def evaluate(
            *, input: dict, output: dict, expected_output: dict, **_: Any
        ) -> list[Evaluation]:
            example = {"expected_sources": expected_output["sources"]}
            scores = score_example(example, output)
            if judge is not None:
                scores.update(
                    judge.evaluate(
                        {
                            "question": input["question"],
                            "history": input["history"],
                            "reference": expected_output["answer"],
                            "answer": output["answer"],
                            "should_refuse": not expected_output["sources"],
                            "evidence": [
                                row["content"] for row in output["retrievedChunks"]
                            ],
                        }
                    )
                )
            return [
                Evaluation(name=metric, value=score)
                for metric, score in scores.items()
                if score is not None
            ]

        result = dataset.run_experiment(
            name=f"{args.prefix}-{args.target}",
            task=task,
            evaluators=[evaluate],
            max_concurrency=args.concurrency,
            metadata=metadata,
        )
    client.flush()
    if len(result.item_results) != len(requested) or not result.dataset_run_id:
        raise RuntimeError("Langfuse did not record the complete experiment")
    report_rows = []
    slices: dict[str, list[dict[str, float]]] = defaultdict(list)
    for item in result.item_results:
        if not isinstance(item.output, dict) or not item.evaluations:
            raise RuntimeError(f"Missing result or scores for {item.item.id}")
        input_row = rows[item.item.id]
        scores = {
            evaluation.name: float(evaluation.value) for evaluation in item.evaluations
        }
        slices[input_row.get("slice", input_row["category"])].append(scores)
        report_rows.append(
            {
                "id": input_row["id"],
                "category": input_row["category"],
                "slice": input_row.get("slice", input_row["category"]),
                "trace_id": item.trace_id,
                "scores": scores,
                **({"error": item.output["error"]} if "error" in item.output else {}),
                "token_usage": {
                    "input": (item.output.get("usage") or {}).get("inputTokens", 0),
                    "output": (item.output.get("usage") or {}).get("outputTokens", 0),
                },
            }
        )
        if judge is None:
            # Without the local judge, keep what a reviewer needs to score the answer.
            report_rows[-1]["review_input"] = {
                "question": input_row["question"],
                "history": input_row.get("history", []),
                "reference": input_row["reference_answer"],
                "answer": item.output["answer"],
                "status": item.output.get("status"),
                "should_refuse": not input_row["expected_sources"],
            }
    return {
        "metadata": metadata,
        "experiment": result.run_name,
        "dataset_run_id": result.dataset_run_id,
        "errors": sorted(row["id"] for row in report_rows if "error" in row),
        "scores": aggregate(row["scores"] for row in report_rows),
        "slices": {name: aggregate(values) for name, values in sorted(slices.items())},
        "results": sorted(report_rows, key=lambda row: row["id"]),
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--target", choices=["agentic", "baseline"], required=True)
    parser.add_argument("--dataset", default=NAME)
    parser.add_argument("--reviewed", type=Path)
    parser.add_argument("--prefix", required=True)
    parser.add_argument("--judge-model", default="qwen3:4b")
    parser.add_argument("--split", choices=["dev", "test", "all"], default="test")
    parser.add_argument("--concurrency", type=int, choices=range(1, 5), default=1)
    parser.add_argument("--limit", type=int)
    parser.add_argument(
        "--ci-smoke",
        action="store_true",
        help="Use all selected refusal cases and two representative answerable questions",
    )
    parser.add_argument(
        "--deterministic-only", action="store_true", help="Skip LLM-based evaluators"
    )
    parser.add_argument(
        "--aspire-dev-tls",
        action="store_true",
        help="Accept the loopback Aspire development certificate",
    )
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.limit is not None and args.limit < 1:
        parser.error("--limit must be positive")
    report = run(args)
    args.output.parent.mkdir(exist_ok=True, parents=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(f"Recorded {len(report['results'])} examples in {report['experiment']}")


if __name__ == "__main__":
    main()
