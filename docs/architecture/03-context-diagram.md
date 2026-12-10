---
classification: public
---

# System Context Diagram

Last reviewed 2026-12-10 · Owner Architecture

[![Users, corpus, identity, and model providers around RAG Navigator](../diagrams/svg/system-context.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/system-context.html)

Engineering teams ask architecture questions and open citations to inspect the exact indexed chunk. Operators index Markdown from configured corpus roots. The assistant treats questions and retrieved content as untrusted and checks a reader's access before passing retrieved chunks to the model.

The local system uses Keycloak for identity and Ollama for chat and embeddings. The Azure target uses Microsoft Entra ID and Azure OpenAI. Deployment and network boundaries are described in [Deployment topology](08-deployment-topology.md).

See the [v1 context](../diagrams/svg/system-context-v1.svg) and [interactive v1 to v2 comparison](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/v1-to-v2.html).

Use the [local container view](04-container-diagram.md) to trace how the system boundary maps to services.
