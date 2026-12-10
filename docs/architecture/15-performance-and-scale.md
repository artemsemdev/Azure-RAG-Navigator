---
classification: public
---

# Performance and Scale

Last reviewed 2026-12-10 · Owner Platform and Operations

## Measured single-request latency

[![Measured Agent node durations from a successful local answer](../diagrams/svg/query-latency.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/query-latency.html)

This request asked about the automatic failover grace period in the sample
database runbook. Local Aspire and Ollama used Qwen3 4B for both chat tiers.
The client received the first answer token at 25.46 seconds and the terminal
event roughly 0.1 ms later. The graph's axis starts at the server's first
run event. The client clock starts before the Web request. The [event
measurements](../diagrams/evidence/local-query-m8.json) record client elapsed time and the eight observed node durations. This is one
successful local request. The load-test percentiles are reported separately below.

## M7 capacity run

The local Aspire stack ran on a MacBook Pro with an Apple M1 Max, 64 GB RAM,
and about 7.7 GiB allocated to Docker. The corpus contained 443 indexed fixture
chunks. Ollama served `qwen3:4b` in both chat tiers and
`qwen3-embedding:0.6b` for retrieval. The k6 scenario scheduled 20 authenticated
Keycloak Readers for 600 seconds. The collector ran for
650.3 seconds including graceful stop.
The normal Web and Agent quotas were active. The run started on 2026-12-09.
[Reproduction](../../scripts/performance/README.md) · [Aggregated data](../../evals/results/local-capacity-m7.json)

| SLO | Target | Observed | Samples |
|---|---:|---:|---:|
| p95 time to first emitted token | < 2 s | 82.21 s | 16 |
| p95 time to full SSE response | < 8 s | 82.21 s | 16 |
| Request and run error rate | < 1% | 93.28% | 238 |

The local stack missed all three targets. 222 attempts failed and
16 returned a completed event. The latency percentiles describe
the small set of completed responses. A run without a token event contributes
no TTFT sample. Total request time includes the full SSE response. TTFT uses
the first token event's server emission time and the local client's request
start. Outcomes were `answered` (13), `completed` (2), `partially_answered` (1), `run_failed_internal_error` (39), `run_failed_upstream_unavailable` (10), `stream_http_429` (145), `stream_http_503` (5), `thread_http_0` (23).

| Agent node | p95 reported duration | Completed node events |
|---|---:|---:|
| grade | 40.00 s | 52 |
| route | 40.00 s | 65 |
| generate | 26.56 s | 23 |
| verify | 3.95 s | 21 |
| retrieve | 0.38 s | 52 |
| pack_context | 0.10 s | 25 |

Agent logged model-node and upstream timeouts. The budget ledger reached its
configured $5 hourly ceiling. Failed runs with unknown usage kept 50 reservations
at $0.10 each, so the breaker rejected further work. These are local reservations.
The follow-ups cover model admission and timeout reporting, and accurate
reservation settlement when a run fails.
[Inference timeouts](https://github.com/artemsemdev/Azure-RAG-Navigator/issues/260) · [Reservation settlement](https://github.com/artemsemdev/Azure-RAG-Navigator/issues/262)

## Next capacity validation

Use the versioned workload and preserve the failed-attempt count when
comparing runs. Start with one signed-in reader, then increase concurrency.
Record the first-token and full-response distributions, model-node timeouts,
and capacity rejected at admission. Use separate cohorts for cache and model
settings. [Benchmark procedure](../../scripts/performance/README.md).

The Azure target has Container Apps scaling rules and isolated ingestion. Its
replica, model deployment and Search capacity require workload measurements in
an Azure environment. [Validated target](08-deployment-topology.md).
