"""Validate the repository dataset and sync it to a self-hosted Langfuse project."""

import argparse
import json
import os
import subprocess
from collections import Counter
from pathlib import Path
from urllib.parse import urlparse

from jsonschema import Draft202012Validator
from langfuse import Langfuse

ROOT = Path(__file__).resolve().parents[1]
DATASETS = ROOT / "evals" / "datasets"
NAME = "rag-navigator-golden-v1"
# Fields the v2 review adds to v1 examples without changing them.
REVIEW_FIELDS = {
    "review_status",
    "reviewer",
    "slice",
    "source_chunk_ids",
    "source_sections",
}


def load_examples() -> list[dict]:
    schema = json.loads((DATASETS / "golden.schema.json").read_text(encoding="utf-8"))
    Draft202012Validator.check_schema(schema)
    validate = Draft202012Validator(schema).validate
    corpus = {
        path.name
        for root in ("sample-data", "docs/architecture")
        for path in (ROOT / root).rglob("*.md")
    }
    examples = []
    ids = set()
    for number, line in enumerate(
        (DATASETS / "golden.jsonl").read_text(encoding="utf-8").splitlines(), 1
    ):
        row = json.loads(line)
        validate(row)
        if row["id"] in ids or not corpus.issuperset(row["expected_sources"]):
            raise ValueError(f"Duplicate ID or missing corpus source on line {number}")
        if row.get("history") and any(
            turn["role"] != ("user" if i % 2 == 0 else "assistant")
            for i, turn in enumerate(row["history"])
        ):
            raise ValueError(f"Conversation roles must alternate on line {number}")
        ids.add(row["id"])
        examples.append(row)
    required_splits = {"dev", "test"}
    for category in schema["properties"]["category"]["enum"]:
        if {
            row["split"] for row in examples if row["category"] == category
        } != required_splits:
            raise ValueError(f"Both splits must include {category}")
    if (
        len(examples) < 40
        or sum(row.get("legacy_retrieval", False) for row in examples) != 5
    ):
        raise ValueError(
            "The dataset must have at least 40 rows and all five legacy questions"
        )
    return examples


def load_reviewed_examples(path: Path) -> list[dict]:
    examples = [
        json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()
    ]
    originals = {row["id"]: row for row in load_examples()}
    seen = set()
    for row in examples:
        identifier = row["id"]
        if identifier in seen or row["split"] not in {"dev", "test"}:
            raise ValueError(f"Invalid or repeated reviewed item {identifier}")
        seen.add(identifier)
        if row.get("review_status") != "approved" or not row.get("reviewer"):
            raise ValueError(f"Example {identifier} is missing review provenance")
        if identifier in originals:
            original_fields = {
                key: value for key, value in row.items() if key not in REVIEW_FIELDS
            }
            if original_fields != originals[identifier]:
                raise ValueError(
                    f"Legacy example changed in the reviewed set: {identifier}"
                )
        else:
            row.setdefault("category", row["slice"])
    if len(examples) < 150 or {row["split"] for row in examples} != {"dev", "test"}:
        raise ValueError(
            "The reviewed dataset needs 150 approved examples across both splits"
        )
    return examples


def sync(examples: list[dict], dataset: str = NAME) -> None:
    endpoint = os.environ["LANGFUSE_HOST"]
    parsed = urlparse(endpoint)
    if parsed.scheme not in {"http", "https"} or parsed.hostname not in {
        "127.0.0.1",
        "localhost",
        "::1",
    }:
        raise ValueError("Dataset sync requires a loopback Langfuse endpoint")
    client = Langfuse(
        base_url=endpoint.rstrip("/"),
        public_key=os.environ["LANGFUSE_PUBLIC_KEY"],
        secret_key=os.environ["LANGFUSE_SECRET_KEY"],
        tracing_enabled=False,
    )
    git_sha = subprocess.check_output(
        ["git", "rev-parse", "HEAD"], cwd=ROOT, text=True
    ).strip()
    client.create_dataset(
        name=dataset,
        description="Reviewed RAG Navigator evaluation questions",
        metadata={"git_sha": git_sha},
    )
    for row in examples:
        client.create_dataset_item(
            dataset_name=dataset,
            id=f"{dataset}:{row['id']}",
            input={"question": row["question"], "history": row.get("history", [])},
            expected_output={
                "answer": row["reference_answer"],
                "sources": row["expected_sources"],
            },
            metadata={
                "git_sha": git_sha,
                "split": row["split"],
                "category": row["category"],
                "slice": row.get("slice", row["category"]),
                **{
                    key: row[key]
                    for key in ("review_status", "reviewer", "generation")
                    if key in row
                },
            },
        )
    print(f"Synced {len(examples)} examples to {dataset} at {git_sha[:7]}")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--validate",
        action="store_true",
        help="Validate locally without contacting Langfuse",
    )
    parser.add_argument("--reviewed", type=Path)
    args = parser.parse_args()
    examples = (
        load_reviewed_examples(args.reviewed) if args.reviewed else load_examples()
    )
    print(
        f"Validated {len(examples)} rows: {dict(sorted(Counter(row['category'] for row in examples).items()))}"
    )
    if not args.validate:
        sync(examples, "rag-navigator-golden-v2" if args.reviewed else NAME)


if __name__ == "__main__":
    main()
