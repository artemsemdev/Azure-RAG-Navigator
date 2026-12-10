# Local capacity measurement

Use a disposable Aspire stack and the versioned golden dataset. The script
only accepts an HTTP address on `127.0.0.1`. Its standard run is 20 constant
virtual users for ten minutes, with a one-second think time between questions.
Each virtual user needs its own Reader session so the normal per-user controls
apply.

The local Agent allows one active run per process by default, shared by
Agentic and Baseline. Additional runs receive a retryable 503 before a usage
reservation is created. For a capacity sweep, set
`AGENT_LOCAL_MAX_ACTIVE_RUNS` to the desired limit and record it with both
model names. Each replica has its own admission limit.

## Prepare a fixture stack

Seed a disposable Keycloak realm from the repository fixture.

```sh
python3 scripts/performance/bench-identities.py \
  src/RAGNavigator.AppHost/keycloak/ragnav-realm.json /tmp/ragnav-capacity/ragnav-realm.json
```

Set `Keycloak__RealmDirectory=/tmp/ragnav-capacity`, enable
`Features__Identity=true` and `Features__LlmOps=true`, and use
`Postgres__Persist=false` and `Langfuse__Profile=ci`. Start Aspire using the
local runtimes. Set `Keycloak__WebPort` and `Endpoints__KnowledgePort` if
the default Web or ephemeral Knowledge port needs to be overridden.
The benchmark Reader accounts use the disposable Reader password from the
fixture. Index the synthetic repository corpus via the signed-in Admin Web
endpoint. Wait for indexing to complete before collecting the measurement.

Export `RAGNAV_BENCH_READER_PASSWORD` for the disposable Reader accounts and
create the local-only cookie bundle with Playwright and Chromium. Install Playwright locally or set `PLAYWRIGHT_NODE_MODULE` to the package bundled by the browser tests. The tool writes the bundle with mode
`0600`. Keep the bundle outside source control and discard it after the run.

```sh
node scripts/performance/bench-sessions.cjs \
  http://127.0.0.1:5080 /tmp/ragnav-capacity-cookies.json
```

## Measure and publish

```sh
RAGNAV_BENCH_COOKIE_FILE=/tmp/ragnav-capacity-cookies.json \
  RAGNAV_SUMMARY=/tmp/ragnav-load-summary.json \
  k6 run --out json=/tmp/ragnav-load-points.json scripts/performance/chat-load.js
python3 scripts/performance/load-report.py \
  /tmp/ragnav-load-summary.json /tmp/ragnav-load-points.json > /tmp/ragnav-load-report.json
```

The k6 thresholds report misses against 2 s p95 from the local client request
start to the server's first-token event, 8 s p95 from request to full SSE
response, and a 1% transport or run error rate. Both clocks are on the same
host. Keep the two latency sample counts visible because failed or tokenless
runs have no valid first-token sample. The report retains aggregated counts,
node time and token tiers. The raw k6 stream can contain synthetic thread IDs.

In Aspire, use **Metrics** for request volume and duration and **Traces** to
inspect individual pipeline node spans. Set the disposable Langfuse project
credentials in `LANGFUSE_PUBLIC_KEY` and `LANGFUSE_SECRET_KEY` to configure the
dashboard and publish the projected chat cost as an explicitly named score.

```sh
python3 scripts/performance/langfuse-dashboard.py \
  --url http://127.0.0.1:34300 --report /tmp/ragnav-load-report.json
```

The cost projection uses the checked-in Azure target rate and token counts on
completed local requests. It excludes storage, compute, embedding, telemetry,
and the cost of unsuccessful attempts. The projection is not a cloud bill.
