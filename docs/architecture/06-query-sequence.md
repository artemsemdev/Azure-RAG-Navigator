---
classification: public
---

# RAG Query Pipeline Sequence

Last reviewed 2026-12-10 · Owner Architecture

## Overview

The RAG query pipeline embeds an engineering question, runs hybrid retrieval,
and builds a grounded prompt from the retrieved chunks. The Agent verifies
answer claims and citations, or returns an insufficient-context response
when retrieval finds no usable context. The same document and chunk
identities are available to the classic evaluation baseline.

## Sequence Diagram

[![Browser, Web, Agent, Knowledge, PostgreSQL and Ollama on the local answer path](../diagrams/svg/query.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/query.html)

Blazor submits a question to Web over an authenticated circuit. Web enforces limits and calls the Agent run stream with signed caller context. Agent checks thread ownership, then calls the read-only Knowledge MCP tools with the authorized scope. Knowledge filters access before returning evidence.

Agent persists run checkpoints and streams node events, durations, and a terminal outcome. Web displays the timeline as it receives events. The answer shown to the reader has passed the final output checks. Citations link to indexed chunks that the signed-in user can access.

The diagram shows a successful local answer. See [Agent design](32-agent-design.md) for refusal and retry behavior and [performance and scale](15-performance-and-scale.md) for measured capacity.


## Latency Breakdown

The RAG query pipeline reports node durations for embedding and retrieval,
evidence grading, context packing, generation, and verification.
[Performance and scale](15-performance-and-scale.md) describes the measured
local serving profile.

[Measured query waterfall](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/query-latency.html).
