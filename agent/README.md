# RAG Navigator Agent

The FastAPI process hosts the Python agent. Aspire starts it with the locked
Python 3.13 environment using uv, connects it to Knowledge, and exports
OpenTelemetry traces to the dashboard. The process reports readiness at
`GET /health` and emits JSON application logs.

From this directory:

```bash
uv sync --locked
uv run uvicorn rag_agent.main:app
uv run ruff check
uv run ruff format --check
uv run pyright
uv run pytest
uv run python scripts/generate_contracts.py --check
```

Regenerate the Pydantic models after changing the shared schemas with
`uv run python scripts/generate_contracts.py`. The app uses environment
variables for its runtime profile, Knowledge endpoint and local service token.
Set `RAGNAV_MODE=offline` to match the Aspire offline profile.

The agent discovers the three Knowledge tools at startup when
`KNOWLEDGE_ENDPOINT` is set. To test against an offline Aspire instance, set
`RAGNAV_TEST_KNOWLEDGE_ENDPOINT` to the Knowledge HTTP URL and run
`uv run pytest tests/test_knowledge.py`.

To exercise the local model providers, pull `qwen3:4b` and `qwen3:8b` into
Ollama and run `uv run python scripts/smoke_models.py` from this directory.

## Local Langfuse

From the repository root, run `Features__LlmOps=true aspire run` to start the
self-hosted tracing project. The Langfuse UI binds to `127.0.0.1:34300`.
Aspire creates the project keys and the password for `langfuse@ragnavigator.invalid`
as local user secrets. `Langfuse__Profile=ci` uses a separate, disposable project.
Use `LANGFUSE_TRACING_ENABLED=false` to keep the resources up while disabling export.

Each Langfuse observation uses the W3C trace ID returned by the agent. The SDK
redacts recognized credentials and hashes contact details before exporting.
`LANGFUSE_HIDE_PAYLOADS=true` suppresses observation payloads. The Azure profile
always suppresses them. `LANGFUSE_SAMPLE_RATE` accepts a value from `0` to `1`.
