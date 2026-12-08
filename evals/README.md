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

## Ranked retrieval

Run `uv run --project agent --locked python -m evals.retrieval_eval --split all --output evals/results/retrieval-v1.json` with the local Knowledge endpoint and MCP token configured. The harness directly requests 50 ranked chunk identities via `search_knowledge_base` in metadata-only mode. It aggregates relevance by source and section, so repeated chunks from a section receive credit once. Follow-up queries use the previous user question plus the final question. `--suggest` includes ungraded candidate headings for a reviewer.

The qrels assign 2 to directly relevant sections and 1 to supporting sections. Review the labels against the corpus before using them as tuning targets. The PostgreSQL baseline used `qwen3-embedding:0.6b`, 1024 dimensions, v1 heading chunks and halfvec. On 33 answerable examples it measured recall@5/10/50 of 0.710/0.808/1.000, precision@5 of 0.188, MRR of 0.447 and nDCG@10 of 0.514. Request time at P95 was 306 ms. Corpus ingestion and the Ollama model pull are outside these timings.
