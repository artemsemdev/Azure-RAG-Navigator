# Documentation

## For leaders and hiring teams

- [Solution overview](architecture/00-solution-overview.md) explains the problem and the working demo.
- [Five-minute walkthrough](architecture/25-demo-walkthrough.md) shows how a reader checks an answer.
- [Evaluation results](architecture/26-rag-evaluation.md) summarize quality, latency, and limitations.

## For architects

- [Context](architecture/03-context-diagram.md), [containers](architecture/04-container-diagram.md) and [agent workflow](architecture/05-component-diagram.md) cover the boundaries of the v2 design.
- [Data model](architecture/09-data-model.md), [MCP contract](architecture/31-mcp-knowledge-server.md) and [ADR index](architecture/19-architecture-decisions.md) map the design to implementation.
- [Azure target](architecture/08-deployment-topology.md) and [Well-Architected review](architecture/24-well-architected-review.md) cover the validated Terraform design. The Azure services have no deployed environment.
- [Interactive diagrams](https://artemsemdev.github.io/Azure-RAG-Navigator/) show runtime, ownership, security, and modernization views.

## For engineers and operators

- [Local setup](../README.md) starts the offline and Ollama profiles.
- [Agent design](architecture/32-agent-design.md), [prompt management](architecture/33-prompt-management.md) and [evaluations](../evals/README.md) explain implementation and reproduction.
- [Runbook](architecture/18-operations-runbook.md), [threat model](security/threat-model.md) and [release process](architecture/17-ci-cd-and-release-strategy.md) cover operations and verification.

`lychee --offline --include-fragments --root-dir "$PWD" README.md 'docs/**/*.md'` checks
repository paths. The documentation link workflow runs the same check in CI.
