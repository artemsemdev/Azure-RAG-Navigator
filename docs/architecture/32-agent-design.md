# Agent design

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
