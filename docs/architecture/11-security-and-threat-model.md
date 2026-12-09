---
classification: public
---

# Security and Threat Model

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
