---
classification: public
---

# Prompt management

Last reviewed 2026-12-10 · Owner Architecture

See the [architecture decision index](19-architecture-decisions.md) and the [documentation guide](../README.md).

## Langfuse generation prompt

`agent/src/rag_agent/prompts/generate.yaml` holds the editable generation template. With the optional Langfuse stack running, set the three local `LANGFUSE_*` connection variables and run `uv run --project agent --locked python -m evals.push_prompts`. The upload assigns `dev` and records the git revision.

Restart only the evaluation agent with `LANGFUSE_PROMPT_LABEL=dev` and run the evaluation on its development split. Review the report and compare it with the current production version. Promote the passing version using `uv run --project agent --locked python -m evals.push_prompts --promote VERSION`, then restart the regular agent. `LANGFUSE_PROMPT_VERSION` pins a specific version for reproducible evaluations or rollback. The process loads one immutable template at startup and falls back to the bundled file if the local service is disabled, missing, unavailable, or returns an invalid template.
