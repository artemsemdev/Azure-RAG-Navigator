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

## Ranked retrieval

Run `uv run --project agent --locked python -m evals.retrieval_eval --split all --output evals/results/retrieval-v1.json` with the local Knowledge endpoint and MCP token configured. The harness directly requests 50 ranked chunk identities via `search_knowledge_base` in metadata-only mode. It aggregates relevance by source and section, so repeated chunks from a section receive credit once. Follow-up queries use the previous user question plus the final question. `--suggest` includes ungraded candidate headings for a reviewer.

The qrels assign 2 to directly relevant sections and 1 to supporting sections. Every label was reviewed against the corpus: the review added the sections in `docs/architecture` and `sample-data` that restate a reference fact, corrected one wrong label and three grades, and grew the set from 60 to 93 labels. The PostgreSQL baseline used `qwen3-embedding:0.6b`, 1024 dimensions, v1 heading chunks and halfvec. On 33 answerable examples it measured recall@5/10/50 of 0.684/0.778/0.966, precision@5 of 0.297, MRR of 0.559 and nDCG@10 of 0.577. Request time at P95 was 204 ms with host Ollama. Recall is lower than with the earlier labels because more sections now count as relevant, not because retrieval changed. Corpus ingestion and the Ollama model pull are outside these timings.

## Ablation study

`datasets/golden-v2.jsonl` holds 181 reviewed examples (119 dev, 62 held-out test) across eight slices, published to Langfuse as `rag-navigator-golden-v2`. Its [dataset card](datasets/golden-v2-card.md) gives the composition, origin, review checks, known biases and the commands that rebuild it. `python -m evals.retrieval_eval --reviewed datasets/golden-v2.jsonl --split dev` grades the cited sections of each reviewed example.

`make eval EVAL_ABLATION=--dry-run` prints the configuration matrix. After the reviewed v2 JSONL is published, run `make eval EVAL_ABLATION="--reviewed evals/datasets/golden-v2.jsonl --split dev"` on a machine with local Docker capacity for Ollama, Langfuse and, for the reranker rows, TEI. Run from a separate checkout with the Aspire dashboard and Langfuse ports available. The runner starts and cleans up a disposable Aspire stack for each variant and writes its experiment export. Use the dev results to choose a shortlist. Then rerun with `--split test --shortlist VARIANT ...` to compare against `current` on held-out examples.

Screen the retrieval-only variants first with `--stage retrieval`: it runs the ranked-retrieval harness for each variant without the agent or judge, and writes `retrieval-scorecard.json` with paired bootstrap intervals. Only variants whose intervals stay above zero need the full stage. An interrupted matrix resumes: a variant whose report already exists in the output folder is reused. On a Mac, `EVAL_HOST_OLLAMA=true` uses host Ollama with Metal instead of the CPU container; pull the models first. The v2 chunking variant fetches the pinned, checksum-verified Qwen3 tokenizer into `.cache/tokenizer`. [The dev retrieval screening results](../docs/architecture/26-rag-evaluation.md#retrieval-ablation-on-the-reviewed-dev-split) are published with the evaluation docs.

With `EVAL_WITH_JUDGE=false` the full stage skips the local judge and keeps each answer, its reference and its status in the report. Score those answers outside the run, one JSON line per example with `id`, `correctness` and `answer_relevance`, and merge them with `python -m evals.apply_verdicts --report REPORT --verdicts VERDICTS --judge NAME`. Then rerun the ablation to build the scorecard from the scored reports. `EVAL_CONCURRENCY` sets the number of parallel agent runs. A run that still fails after three attempts on a server error is recorded as a failed answer and listed under `errors`; the CI gate fails when that list is not empty.

The scorecard reports paired bootstrap confidence intervals for correctness changes, slice scores, P50 and P95, and estimated chat cost. Choose configurations with a positive lower bound and acceptable latency and spend before changing runtime defaults. Keep the report and the reviewed dataset revision with the decision.

## Feedback loop

`POST /v1/runs/{runId}/feedback` on the agent records the rating as a `user_score` on the run's trace. The comment is masked before it is stored, and each caller is limited to 12 submissions a minute. A rating of -1 also adds the trace to the `rag-navigator-negative-feedback` annotation queue. A reviewer opens the trace there, sets `feedback_reviewed` to true and writes the expected answer as the score comment, then completes the item. Declined traces get `feedback_reviewed` false.

`python -m evals.promote_feedback --output .cache/feedback-candidates.jsonl` exports every approved, completed item as a pending candidate. The candidate takes the question from the graph input, takes earlier turns from the thread as `history`, and records the source trace in `generation`. Add sources and cited sections to the candidates, then run them through the same review and publication steps as generated examples (`evals.generate_testset --record-review` and `--promote`).

![A negative-feedback trace in the local Langfuse, with the masked user comment and the reviewer's answer](../docs/architecture/images/langfuse-negative-feedback.png)
