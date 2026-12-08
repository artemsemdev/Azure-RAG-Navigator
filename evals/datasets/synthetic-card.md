# Synthetic evaluation candidates

The generator uses version `synthetic-v1`, local `qwen3:4b` by default, temperature zero, and seed `410`. It samples pairs of distinct source documents from the indexed corpus and records the source chunk IDs. The six slices are factoid, multi-hop, comparative, temporal, unanswerable, and ambiguous. Candidate hashes determine a stable dev/test assignment before review. Source text and expected answers are English and reflect the repository's internal engineering examples. Candidate synthesis favors passages found by the current retriever and can put closely related questions in both splits. Reviewers should reject paraphrases and inspect cross-split overlap before publication.

## Review and publish

Run `uv run --project agent --locked python -m evals.generate_testset --count 108 --output candidates.jsonl --queue` with local Knowledge, Ollama and Langfuse configured. Use `--queue-existing candidates.jsonl` to reuse a completed generation run. Both commands enqueue the original v1 examples as well. If a reviewer rejects examples, generate more candidates, combine and deduplicate the candidate files by ID, and queue the combined file before promotion. The queue is named `rag-navigator-synthetic-v1-review`.

Open each candidate trace, check that its cited chunks support the answer, and check its slice and split. Choose true or false on `synthetic_example_approved` and complete the queue item. Record the reviewer reference in the publication command. Keep corrections in version control before publishing so the comparison uses a fixed release of the dataset.

Run `uv run --project agent --locked python -m evals.generate_testset --promote candidates.jsonl --reviewer REVIEW_REFERENCE --output evals/datasets/golden-v2.jsonl`. Publication requires completed positive reviews, at least 150 individually approved items, and both splits. It creates `rag-navigator-golden-v2` with stable item IDs, preserving the existing version. Run tuning only on `dev`, then use `test` to compare the shortlisted configurations.
