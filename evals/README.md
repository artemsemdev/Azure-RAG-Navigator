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

## Run the comparison locally

Start the local Aspire profile with `Features__LlmOps=true` and `AGENT_DEBUG=true`. Ingest the repository corpus in Knowledge and use the same local chat and embedding models for both targets. Set `EVAL_AGENT_ENDPOINT`, `AGENT_API_TOKEN`, `EVAL_KNOWLEDGE_ENDPOINT`, and `KNOWLEDGE_MCP_TOKEN` to the loopback services and their local tokens. Set `LANGFUSE_HOST`, `LANGFUSE_PUBLIC_KEY`, `LANGFUSE_SECRET_KEY`, `LANGFUSE_MASK_SALT`, `MODEL_CHAT_REASONING`, `MODEL_CHAT_FAST`, and `MODEL_EMBEDDINGS` to the values used by the local services. Run `make eval`. Set `EVAL_OPTIONS=--aspire-dev-tls` only for the loopback Aspire development certificate. `EVAL_SPLIT=dev` selects the development split.

The reports include the dataset checksum, model names, git revision, scalar scores, slice aggregates, and experiment trace IDs. The Baseline intentionally receives the final question alone. Agentic replays the prior user turns through its thread API. Token counts exclude judge calls and replayed prior turns. `uv run --project agent --locked python -m evals.calibrate_judge --output evals/results/qwen3-4b-judge-calibration.json` checks the local judge against the 15 reference-labelled cases.
