---
classification: public
---

# Five-Minute Demo Walkthrough

Last reviewed 2026-12-10 · Owner Architecture and Developer Experience

## Before the session

Install the tools in the [quickstart](../../README.md#quickstart). Use
`RAGNAV_MODE=offline Features__Demo=true aspire run` for the fastest start.
Each browser owner sees two seeded starter threads, and the offline mode
uses deterministic fixtures.

For the full demonstration, start the local Aspire profile with
`Features__Inspect=true Features__LlmOps=true`, index the repository corpus,
and prepare a small Baseline and Agentic Langfuse experiment. [Local
operations](18-operations-runbook.md) · [Evaluation procedure](../../evals/README.md).

## Live script

| Time | Show | Explain |
|---|---|---|
| 0:00–0:40 | Open Chat and ask “What is the grace period configured for automatic failover in the database failover runbook?” | The assistant finds the answer in versioned engineering documentation. |
| 0:40–1:20 | Open the agent timeline while it runs, and read the answer. | Progress events are streamed. The cited runbook states a 60-second threshold. |
| 1:20–2:10 | Open **Inspect answer**, show **Retrieval**, then open the runbook citation in **Source explorer**. | Inspect identifies which evidence was retrieved, used and cited. |
| 2:10–2:50 | Return to the same conversation and ask what happens to DNS records after promotion. | The Agent uses prior turns to resolve the follow-up. |
| 2:50–3:25 | Start a new conversation and ask about the shelf life of bottled moonlight in the engineering corpus. | With no supporting evidence, the answer is a refusal without a citation. |
| 3:25–4:05 | Open the **Trace** tab for the grounded answer and follow its Langfuse link. | The trace shows graph and model observations. The same trace ID can be used to find the runtime spans in Aspire. |
| 4:05–4:35 | Open **Evaluations** and expand one item in each experiment. | These demo experiments are small. The published held-out report covers the broader comparison. |
| 4:35–5:00 | Open the interactive container view or play the Archify Story. | The app runs on the laptop. The separate Azure view shows the validated target. |

## Assets

- [Ask and Inspect GIF](../assets/ask-inspect.gif) · [Light screenshot](../assets/chat-light.png) · [Dark screenshot](../assets/chat-dark.png) · [Inspect screenshot](../assets/inspect-light.png).
- [Langfuse trace excerpt](../assets/langfuse-trace.png) shows the observation tree from a local run.
- [Evaluation dashboard screenshot](../assets/evaluations-light.png) shows two real one-example local experiments with `qwen3:4b`. [Held-out evaluation report](26-rag-evaluation.md#baseline-vs-agentic-on-the-local-held-out-split).
- [1080p Archify Story](../assets/portfolio-story.mp4) · [Story source](../diagrams/portfolio-story.json) · [Interactive v1 to v2 comparison](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/v1-to-v2.html).

Archify can reproduce the Story from the source with
`node .cache/archify/archify/bin/archify.mjs story video docs/diagrams/portfolio-story.json docs/assets/portfolio-story.mp4 --fps 30 --theme light`.
