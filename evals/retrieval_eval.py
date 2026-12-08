"""Measure ranked section retrieval over the live Knowledge MCP endpoint."""

import argparse
import asyncio
import json
import math
import os
import subprocess
from collections.abc import Sequence
from pathlib import Path
from time import perf_counter
from typing import Any

from pydantic import AnyHttpUrl, SecretStr
from rag_agent.api.contracts import ChunkHit, SearchKnowledgeBaseInput
from rag_agent.settings import Settings
from rag_agent.tools.knowledge import KnowledgeTools

from evals.metrics import aggregate
from evals.sync_dataset import DATASETS, ROOT, load_examples, load_reviewed_examples

Section = tuple[str, str]


def retrieval_scores(
    ranking: Sequence[Section], grades: dict[Section, int]
) -> dict[str, float]:
    seen: set[Section] = set()
    relevance = []
    for key in ranking:
        relevance.append(grades.get(key, 0) if key not in seen else 0)
        seen.add(key)
    positives = sum(grade > 0 for grade in grades.values())
    if not positives:
        raise ValueError(
            "An answerable example must have at least one relevant section"
        )
    dcg = sum(
        (2**grade - 1) / math.log2(rank + 2)
        for rank, grade in enumerate(relevance[:10])
    )
    ideal = sorted(grades.values(), reverse=True)[:10]
    ideal_dcg = sum(
        (2**grade - 1) / math.log2(rank + 2) for rank, grade in enumerate(ideal)
    )
    return {
        **{
            f"recall_at_{k}": sum(grade > 0 for grade in relevance[:k]) / positives
            for k in (5, 10, 50)
        },
        "precision_at_5": sum(grade > 0 for grade in relevance[:5]) / 5,
        "mrr": next(
            (1 / rank for rank, grade in enumerate(relevance, 1) if grade > 0), 0.0
        ),
        "ndcg_at_10": dcg / ideal_dcg,
    }


def section(hit: ChunkHit) -> Section:
    return hit.file_name, hit.section_path[-1].root if hit.section_path else ""


def reviewed_qrels(
    examples: list[dict[str, Any]], graded: dict[str, list[dict[str, Any]]]
) -> dict[str, list[dict[str, Any]]]:
    """Keep graded v1 labels and grade the cited sections of other reviewed rows as 2."""
    qrels = {}
    for row in examples:
        if not row["expected_sources"]:
            continue
        if row["id"] in graded:
            qrels[row["id"]] = graded[row["id"]]
            continue
        sections = {
            (item["file"], item["section"]) for item in row.get("source_sections", [])
        }
        if not sections:
            raise ValueError(f"Reviewed example {row['id']} has no cited sections")
        qrels[row["id"]] = [
            {"file": file, "section": heading, "grade": 2}
            for file, heading in sorted(sections)
        ]
    return qrels


async def evaluate(args: argparse.Namespace) -> dict[str, Any]:
    endpoint = AnyHttpUrl(os.environ["EVAL_KNOWLEDGE_ENDPOINT"])
    token = os.environ.get("KNOWLEDGE_MCP_TOKEN")
    tools = await KnowledgeTools.connect(
        Settings(
            ragnav_mode="local" if token else "offline",
            knowledge_endpoint=endpoint,
            knowledge_mcp_token=SecretStr(token) if token else None,
        )
    )
    qrels = json.loads((DATASETS / "golden-qrels-v1.json").read_text(encoding="utf-8"))
    if args.reviewed:
        examples = load_reviewed_examples(args.reviewed)
        qrels = reviewed_qrels(examples, qrels)
    else:
        examples = load_examples()
    labels = {row["id"]: row for row in examples if row["expected_sources"]}
    if set(qrels) != set(labels):
        raise ValueError("Qrels must cover every answerable example exactly once")
    selected = [
        example
        for example in labels.values()
        if args.split == "all" or example["split"] == args.split
    ]

    async def rank(example: dict[str, Any]) -> dict[str, Any]:
        query = " ".join(
            [
                *(
                    turn["content"]
                    for turn in example.get("history", [])
                    if turn["role"] == "user"
                ),
                example["question"],
            ]
        )
        started = perf_counter()
        response = await tools.search(
            SearchKnowledgeBaseInput(query=query, metadata_top=50)
        )
        elapsed = (perf_counter() - started) * 1000
        ranking = [section(hit) for hit in response.results]
        if any(hit.content for hit in response.results):
            raise ValueError("Knowledge did not honor metadataTop")
        grades = {
            (label["file"], label["section"]): label["grade"]
            for label in qrels[example["id"]]
        }
        if len(grades) != len(qrels[example["id"]]) or not set(grades.values()) <= {
            0,
            1,
            2,
        }:
            raise ValueError(f"Invalid qrels for {example['id']}")
        row: dict[str, Any] = {
            "id": example["id"],
            "index_version": response.index_version,
            "scores": retrieval_scores(ranking, grades) | {"latency_ms": elapsed},
        }
        if args.suggest:
            expected = set(example["expected_sources"])
            row["proposed_sections"] = [
                {"file": file, "section": heading, "grade": 0}
                for file, heading in dict.fromkeys(ranking)
                if file in expected
            ]
        return row

    started = perf_counter()
    semaphore = asyncio.Semaphore(3)

    async def bounded(example: dict[str, Any]) -> dict[str, Any]:
        async with semaphore:
            return await rank(example)

    results = await asyncio.gather(*(bounded(row) for row in selected))
    versions = sorted({row["index_version"] for row in results})
    if len(versions) != 1:
        raise ValueError("A retrieval run must use a single index version")
    return {
        "split": args.split,
        "index_version": versions[0],
        "duration_seconds": perf_counter() - started,
        "metrics": aggregate(row["scores"] for row in results),
        "results": results,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--split", choices=["all", "dev", "test"], default="test")
    parser.add_argument(
        "--suggest",
        action="store_true",
        help="Include candidate headings for manual labelling",
    )
    parser.add_argument(
        "--reviewed",
        type=Path,
        help="Evaluate a reviewed dataset, grading its cited sections",
    )
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    report = asyncio.run(evaluate(args))
    report["git_sha"] = subprocess.check_output(
        ["git", "rev-parse", "HEAD"], cwd=ROOT, text=True
    ).strip()
    args.output.parent.mkdir(exist_ok=True, parents=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(
        json.dumps({"examples": len(report["results"]), "metrics": report["metrics"]})
    )


if __name__ == "__main__":
    main()
