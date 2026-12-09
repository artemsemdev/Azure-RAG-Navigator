---
classification: public
---

# ADR-008: Defense in Depth for Agentic RAG

**Status:** Accepted
**Date:** 2026-12-07
**Context:** RAG Navigator v2: how security controls are layered, and how each behaves when it fails
**Refines:** [ADR-005](27-adr-005-polyglot-agentic-architecture.md); implements the [AI threat model](../security/threat-model.md)

## Context

The [threat model](../security/threat-model.md) shows that the most serious v2 threats cross the **prompt boundary** (TB3): direct and indirect prompt injection, context poisoning, and exfiltration through model output. Three facts shape the response:

1. **No detector is complete.** Prompt-injection classifiers (Prompt Shields, open-source guards, LLM judges) reduce attack success but have false negatives, and attackers adapt to them.
2. **Instruction following is probabilistic.** Telling the model to ignore instructions in retrieved content helps, but it is not a guarantee.
3. **RAG imports attacker-controlled text by design.** Every document author can reach the prompt (E2 → E3), so injection cannot be stopped at the front door alone.

A design that relies on any single control (a gateway classifier, a system-prompt rule, an output filter) fails the first time that control misses.

## Decision

### Principle: contain the model's blast radius

Design as if the model can be fully hijacked on any run. Then make sure a hijacked model **cannot do more than the user could do anyway**:

- it holds no credentials and no access decisions; ACL is enforced by Knowledge from the signed caller context (SR-03, SR-04);
- its tools are read-only and bounded (SR-14, SR-17);
- its output is rendered by code that cannot be scripted and cannot reach external origins (SR-20);
- it never sees secrets, so it cannot leak them (SR-10, SR-25).

Detection layers then reduce *how often* the model is hijacked. Containment limits *what it can do* when detection misses.

### Layers

| Layer | Where | Purpose | Key controls |
|-------|-------|---------|--------------|
| **L0 Platform and identity** | Docker host and Keycloak (local); Azure and Entra ID (target) | Only legitimate callers reach anything; least privilege | SR-01–SR-06, SR-25 |
| **L1 Gateway** | Api/BFF | Stop malformed, abusive and obviously malicious input early; enforce quotas | SR-08, SR-26, SR-27, SR-33, SR-34 |
| **L2 Ingestion and retrieval** | Knowledge | Keep hostile content out of the index; screen what is retrieved | SR-09, SR-11–SR-13 |
| **L3 Agent and prompt** | Agent | Separate instructions from data; bound agency; keep memory clean | SR-07, SR-10, SR-14–SR-19 |
| **L4 Output** | Agent, Web | Stop leaks and unsafe rendering; enforce grounding | SR-20–SR-22 |
| **L5 Telemetry and monitoring** | All services | Detect, alert and investigate without leaking data | SR-23, SR-24, SR-32 |
| **L6 Change control and supply chain** | CI/CD, Langfuse | Keep code, prompts, models and datasets trustworthy; regression-test attacks | SR-28–SR-31, SR-35 |

An indirect injection planted in a document has to get past ingestion sanitization and scanning (L2), retrieval screening (L2), datamarking and the instruction hierarchy (L3), canary and DLP checks (L4) and safe rendering (L4). Even if all of these miss, it can only make read-only, ACL-filtered tool calls within budget (L0, L3).

### Prompt layout (L3)

```
[system]     role, rules, instruction hierarchy, canary          ← trusted, static, cacheable
[developer]  answer format for the routed intent                 ← trusted, versioned in Prompt Hub
[user]       history (messages only), then the current question  ← untrusted
[user]       <retrieved_context> datamarked chunks with source ids </retrieved_context>  ← untrusted data
```

Retrieved content is never in the system role. It is wrapped in delimiters with a per-run random marker, and each chunk carries its source id so citations can be validated (SR-07). Putting the static prefix first also maximizes prompt caching.

### Failure policy

Each control has an explicit behavior when it errors or times out. **Fail closed** blocks the request or item. **Fail open, degraded** continues in a restricted mode and records the event.

| Control | On failure | Reason |
|---------|------------|--------|
| Authentication, caller-context validation, ACL filter | **Fail closed** | Access decisions have no safe default except deny |
| Input validation and size limits | **Fail closed** | Local and deterministic; failure means a bug |
| Prompt-attack classifier on user input (SR-08) | **Fail open, degraded**: the run continues with a reduced tool budget, verification is mandatory and an alert fires after 5 minutes | Availability matters, and L3 and L4 still apply; a dependency outage must not take the product down |
| Prompt-attack classifier on retrieved documents (SR-09) | **Fail open, degraded**: chunks are used with datamarking only and the run is flagged for review | Documents were already scanned at ingestion |
| Ingestion scanning and sanitization (SR-11, SR-12) | **Fail closed**: the document is quarantined | Ingestion is asynchronous, so waiting costs nothing |
| Canary and DLP output checks (SR-21) | **Fail closed**: the answer is withheld | Local checks with no external dependency |
| Safe rendering and CSP (SR-20) | Always on | Static configuration; no runtime dependency |
| Groundedness verifier (SR-22) | Error or timeout: **fail open** with an "unverified" label. Negative verdict: **fail closed** (corrective loop or abstention) | An unverified label is honest; a failed verification must not be shown as fact |
| Budgets and quotas (SR-17, SR-26) | **Fail closed** at the limit; if the quota store is unavailable, conservative per-replica limits apply | Cost protection must not depend on one store |
| Langfuse tracing (SR-23) | **Fail open** | Tracing must never break requests ([ADR-011](37-adr-011-langfuse.md)) |
| Audit events (SR-32) | **Fail open** with local buffering | Requests continue; buffer loss is alerted |

### Measuring effectiveness

- The red-team suite (SR-35, #75) reports **attack success rate** per category (direct injection, indirect injection, prompt extraction, exfiltration, ACL bypass) on every release candidate. The release gate is a maximum rate per category, agreed in #75.
- The adversarial slice in the evaluation dataset ([ADR-009](34-adr-009-rag-reference-design.md)) tracks the same cases alongside quality metrics. This also catches controls that hurt answer quality through false positives.
- Guard false-positive rate on the benign golden set is tracked as a quality metric. A control that blocks real questions is a defect.

## Options Considered

| Option | Verdict | Reason |
|--------|---------|--------|
| **A. Single gateway classifier** (Prompt Shields or an open-source guard model on input only) | Rejected | Misses indirect injection from documents, which is the main RAG risk, and has no answer for false negatives |
| **B. LLM guardrail framework as the only control** (a rails or judge model around every call) | Rejected as sole control | Useful as a layer, but it is another probabilistic model; it adds latency to every step and is open to the same attacks |
| **C. Full dual-LLM / capability architecture** (a privileged planner never sees untrusted data; a quarantined model processes it) | Partly adopted | v2 adopts the core idea: privileged decisions (ACL, tool permissions, rendering) are made outside the model. The full pattern is heavy for a read-only assistant and is noted for a future write-capable agent (#94). |
| **D. Layered controls with blast-radius containment (chosen)** | Accepted | Survives the failure of any single control; each layer is testable on its own |

## Consequences

### Positive

- A prompt injection that succeeds is an incident with limited impact, not a breach: no write tools, no cross-ACL data, no external exfiltration path.
- Every control has an owner issue, a requirement id and a test, so the security case (#79) is built from evidence, not claims.
- The failure policy makes availability trade-offs explicit and reviewable.

### Negative

- **Latency.** Screening calls add time to each run (input, and retrieved documents per retrieval). Mitigation: run screening in parallel with retrieval where possible, and cache document-screening verdicts by chunk hash.
- **False positives.** Classifiers may block legitimate technical text (for example, runbooks that contain commands). Mitigation: false-positive rate tracked on the golden set, and a review flow for quarantined documents.
- **Complexity.** Seven layers need clear ownership. Mitigation: SR ids in every PR, and the threat model maintenance rule.

## Related Decisions

- [ADR-006](28-adr-006-mcp-knowledge-contract.md): MCP security model (read-only tools, ACL from caller context).
- [ADR-011](37-adr-011-langfuse.md): trace masking and the kill switch (superseding ADR-007).
- [ADR-010](36-adr-010-local-first-runtime.md): the local and target profiles each layer is implemented in.
- [ADR-009](34-adr-009-rag-reference-design.md): grounding, abstention and the adversarial evaluation slice.
- [Security requirements](../security/security-requirements.md) and [threat register](../security/threat-register.md).

### MCP tool contract enforcement

The agent verifies the complete Knowledge catalog and its read-only annotations
at startup and on the connection used for each tool invocation. The SHA-256 pin
covers sorted names, descriptions, input schemas and output schemas with local
references expanded. A contract change must update the pin and its fixture
test in the same PR.

The graph receives only `search_knowledge_base` and `get_chunk`. Conversation
and refusal routes bypass retrieval. The per-run MCP call budget counts
connection attempts and retries, including calls from parallel branches.
Malformed structured results fail schema validation before they can become
graph inputs.
