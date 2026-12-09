---
classification: public
---

# Agent design

Last reviewed 2026-12-10 · Owner Architecture

See the [architecture decision index](19-architecture-decisions.md) and the [documentation guide](../README.md).

The Python agent hosts a LangGraph state machine. Web is the API gateway and
Knowledge owns retrieval and document lifecycle. The agent calls the three
Knowledge MCP tools with the Aspire-configured service identity.

## Retrieval and state

The retrieve node prefers a standalone rewritten query when available and
passes document types and the superseded-document filter to Knowledge. It
keeps the typed hits, citation slots and attempt count in run state. Knowledge
applies visibility rules before sending hits to the agent. The graph source
can be inspected in LangGraph with `get_graph()`; the published diagrams live
under `docs/diagrams`.

A tool transport timeout or transient status is retried by the MCP adapter.
A missing tool or invalid structured response is reported as a service failure,
so it does not turn into a plausible answer from an empty corpus.

## Structured generation

The reasoning tier emits claims with the IDs of supporting chunks. Generation
converts the chunk IDs to numbered citations using Knowledge metadata and
renders each supported claim. Finalization appends the turn to message state.
An empty context or an answer without usable citations produces the fixed
insufficient-evidence response.


## Corrective retrieval

With a fast model configured, the graph grades retrieved hits in parallel. When
fewer than the required hits support the question, it rewrites the standalone
query once and retrieves again. The default allows two retrieval attempts.
After the final unsuccessful grade it finalizes an insufficient-evidence
response. Run state records the number of attempts and the count of relevant
hits.

## Verification

The verifier checks citation identity against the graded chunks, confirms
quotes occur in the corresponding excerpt, and uses the fast model to judge
the surviving evidence. The graph regenerates once after a failed verification
when evidence was cited or an invalid citation was attempted. The additive
`verification` field records the verdict, unsupported claims, invalid citation
count and low confidence when the second verification fails.

## Routing

The route node uses a bounded classifier and a fast path for suspicious
instruction overrides. A knowledge question continues to retrieval. Greetings
receive a short scope reminder, and out-of-scope or suspicious queries stop
before a tool call. Explicit request filters take precedence over classifier
hints. Router telemetry records the decision category and omits the input text.

## Thread memory

Aspire provisions a separate checkpoints database in local PostgreSQL. At agent
startup the async LangGraph saver applies migrations. Thread metadata has an
owner and takes its title from the first question. The contextualize node
gives the fast model up to six recent messages, limiting each excerpt to
400 characters. It runs only when a checkpointed graph has conversation history.
The offline profile uses an in-memory saver and thread store.

The checked-in local routing evaluation contains 24 labeled questions. The
Qwen3 4B classifier and deterministic guards matched 19 labels (79%) in
the recorded run. Most mismatches were unrelated questions sent to
retrieval. The retrieval and citation checks still constrain their answers.

## Query planning

A simple question bypasses the planner. Compound questions can produce up to
four standalone queries. LangGraph sends them to concurrent Knowledge calls
with the same filters and fuses results by reciprocal rank, deduplicating
by chunk ID. A later corrective rewrite still makes one bounded retrieval.

Set `AGENT_QUERY_PLANNING=false` for direct retrieval. Paraphrase expansion
(`AGENT_QUERY_PARAPHRASE`) and hypothetical embedding text (`AGENT_QUERY_HYDE`)
default to false. HyDE changes only the vector input; the lexical query and
citation evidence remain grounded in the original retrieval path.

## Context packing

Before generation the graph removes near duplicates, applies maximal marginal
relevance to balance rank and diversity, and caps chunks per source. It can
expand the top two chunks through Knowledge and can use one relevant sentence
per excerpt for ablation. The highest-ranked hit opens the context, and the
second-highest retained hit closes it.

The JSON evidence block is bounded using UTF-8 byte count as a conservative
estimate for the tokenizer. Model input also includes the prompt and question.
Debug SSE carries the actual packed chunks, the bound used and whether content
was truncated. Configure the budget, per-source cap, expansion mode and
compression through the `AGENT_CONTEXT_*` environment settings.

## Claim-level evidence

Each generated claim contains the cited chunk ID, source ID and an exact quote.
Generation validates those three values against the context and drops claims
without supporting evidence. The result reports `answered`,
`partially_answered` or `insufficient_context` in the additive disposition field.
Runbooks use ordered steps, ADRs show decision or rationale and lifecycle,
postmortems group timeline, impact and actions, and standards show rules.
Temporal answers include the dates provided by cited documents.
