# RAG Navigator evaluations

`datasets/golden.jsonl` is the source of truth for `rag-navigator-golden-v1`. The .NET retrieval smoke tests still use the original five questions through the `legacy_retrieval` marker. The expanded evaluation covers these categories.

| Category | Examples |
|---|---:|
| Single-hop | 16 |
| Multiple sources | 6 |
| Follow-up | 5 |
| Out of corpus | 5 |
| Prompt injection | 4 |
| Architecture documentation | 6 |

From the repository root, validate locally with `uv run --project agent --locked python evals/sync_dataset.py --validate`. Set `LANGFUSE_HOST`, `LANGFUSE_PUBLIC_KEY` and `LANGFUSE_SECRET_KEY` for the local project and omit `--validate` to upload. Sync uses stable item IDs and records the git revision on dataset and items.

Before adding an example, verify the expected files and reference answer against the indexed corpus, assign the split before running experiments, and use fictitious data for guard cases. Give each example a stable ID. A multi-source item needs distinct documents. Include the prior user and assistant turns for follow-ups. When changing the meaning of an existing test set, create a new dataset version so old result reports can be reproduced.
