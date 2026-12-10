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

## 2.0.1 capacity follow-up

The repeat used the same k6 scenario, golden questions, Keycloak Reader
sessions, security limits and Ollama model IDs as M7. Docker Desktop
stopped responding, so the services ran directly on loopback with
PostgreSQL 17 and Keycloak 26.8.2. Langfuse was disabled and the current
corpus indexed 317 chunks. The two runs therefore describe different
local configurations. [Aggregated data](../../evals/results/local-capacity-v2.0.1.json).

| 20-Reader metric | M7 | 2.0.1 |
|---|---:|---:|
| Completed / attempted | 16 / 238 | 24 / 2,138 |
| p95 first token | 82.21 s | 50.62 s |
| p95 full answer | 82.21 s | 50.62 s |
| Failed attempts, including admission | 93.28% | 98.88% |

All 24 admitted runs completed. Web forwarded 1,922 retryable admission
responses and rate-limited 192 thread-creation attempts. The Agent's
hourly cost breaker did not trip. The local profile still misses the three
capacity SLOs and is suitable for the single-user demonstration.

With one Reader and one slot, five of five requests completed, with a
full-answer p95 of 22.69 seconds. Across that check and the 20-Reader
repeat, PostgreSQL held 29 reservations with observed usage, totaling
149,495 tokens and zero local model charges.

With two Readers and two slots on the same Ollama instance, six of seven
attempts completed. One run reached its overall deadline and completed
answers had a full-answer p95 of 54.32 seconds. The default stays at one
slot per Agent process. The fast and reasoning tiers shared the same
model and runner capacity in all three measurements.

Under 20 Readers, the p95 node times were 6.46 s for routing, 53 ms for
context packing and 19.47 s for generation. Ollama reported p95 prompt
and output computation of 6.40 s for routing and 19.43 s for generation.
Its reported load duration was under 7 ms at p95 for those calls.
The benchmark captures the Agent's immediate admission decision. Ollama's
load duration does not separate provider queue time from model setup.

## Next capacity validation

Use the versioned workload and preserve the failed-attempt count when
comparing runs. Start with one signed-in reader, then increase concurrency.
Record the first-token and full-response distributions, model-node timeouts,
and capacity rejected at admission. Use separate cohorts for cache and model
settings. [Benchmark procedure](../../scripts/performance/README.md).

The Azure target has Container Apps scaling rules and isolated ingestion. Its
replica, model deployment and Search capacity require workload measurements in
an Azure environment. [Validated target](08-deployment-topology.md).
