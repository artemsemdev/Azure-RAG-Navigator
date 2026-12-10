---
classification: public
---

# Deployment Topology

Last reviewed 2026-12-10 · Owner Architecture

## Local Aspire runtime

The [local container view](04-container-diagram.md) shows the default development setup. Aspire coordinates Web, Agent, Knowledge, PostgreSQL, and Keycloak. Ollama runs on the host. Langfuse is enabled through the optional LLMOps profile.

## Azure target

[![Validated Azure target with Container Apps workloads and a separate private data plane](../diagrams/svg/deployment-azure.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/deployment-azure.html)

The Azure Terraform target was validated without applying it. Web is the browser entry point, with Blazor and the BFF in the same Container App. Agent and the read-only Knowledge service have internal ingress. Knowledge Ingest runs with internal ingress and a single replica because its queue is process-local.

The data plane uses private PostgreSQL Flexible Server networking and private endpoints for Azure AI Search, Azure OpenAI, Container Registry, and Key Vault. Entra ID is the target for user sign-in. Managed identities are defined for workload image pulls and data-plane access. The target model configuration is documented in [Infrastructure](../../infra/README.md).

Runtime adapter and first-deployment requirements are tracked in the [operations runbook](18-operations-runbook.md).

[Dataset and query access](09-data-model.md) · [Target validation commands](../../infra/README.md).
