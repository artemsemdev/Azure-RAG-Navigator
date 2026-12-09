---
classification: public
---

# Security and Threat Model

Last reviewed 2026-12-10 · Owner AppSec and AI Security

RAG Navigator treats questions, retrieved passages, model output, and tool
metadata as inputs to a trust decision. The local runtime uses the browser,
Web gateway, Agent, Knowledge, and PostgreSQL. Azure services are a separate
target described in [ADR-010](36-adr-010-local-first-runtime.md).

- [Threat model](../security/threat-model.md) describes the assets, trust boundaries, and attack surfaces.
- [Threat register](../security/threat-register.md) lists individual risks, requirements, and owners.
- [Security requirements](../security/security-requirements.md) records the control behavior.
- [Controls and evidence](../security/controls-matrix.md) links implementations to tests and tracks open assumptions.
- [Security policy](../../SECURITY.md) explains how to report a security issue privately.

The [security layers diagram](../diagrams/svg/security-layers.svg) locates the
control points by component. The [retrieved content screening sequence](../diagrams/svg/indirect-injection-blocked.svg)
shows where access filters and document checks act during an answer run.


## Verification

The local design checks access at the Web session, Agent thread, and
Knowledge retrieval boundaries. MCP exposes a pinned set of read-only
tools. The threat model maps controls to the OWASP LLM and Agentic
Applications Top 10. The control matrix records the evidence and residual
risks for each control. [OWASP mapping](../security/threat-model.md#framework-coverage).

The defensive suite checks trusted test fixtures for ownership, source ACLs,
output handling, service authentication, quotas, and telemetry. The offline
Security Lab presents six synthetic walkthroughs and their expected control
decisions. [Regression evidence](../security/defensive-regression-tests.md).
