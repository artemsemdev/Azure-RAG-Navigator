# AI Threat Model v2

**Status:** Baseline for v2 (M0). Re-validated as built in M6 (#79).
**Scope:** The v2 target architecture in [ADR-005](../architecture/27-adr-005-polyglot-agentic-architecture.md): Web, Api/BFF, Agent, Knowledge MCP service, and the Azure and SaaS services they use.
**Companion documents:** [Threat register](threat-register.md) (every threat, scored and owned) and [security requirements](security-requirements.md) (SR-xx controls).

## Method

The model combines four views, because no single framework covers an agentic RAG system:

| View | Used for |
|------|----------|
| **STRIDE per trust boundary** | Classic spoofing, tampering, repudiation, information disclosure, denial of service and elevation of privilege at each boundary |
| **OWASP Top 10 for LLM Applications (2025)** | Model-specific risks: prompt injection, output handling, vector weaknesses, unbounded consumption |
| **OWASP Top 10 for Agentic Applications (ASI)** | Risks from a model that plans, calls tools and keeps memory |
| **MITRE ATLAS** | Technique ids for the top threats, so detections and red-team cases use a shared vocabulary |

MCP-specific risks follow the MCP security best practices: token passthrough, confused deputy, tool poisoning and session hijacking.

Each threat gets an id (`T-xx`) in the [threat register](threat-register.md) with likelihood, impact, controls, an owner issue (M6 or earlier) and a verification test.

## System and Trust Boundaries

[![Trust boundaries of RAG Navigator v2: users and document authors are outside the Azure tenant; only the Web UI is public; the Agent and Knowledge MCP service sit in an internal-ingress zone; attack entry points E1 (prompts), E2 (documents), E3 (retrieved content in the prompt), E4 (model output in the browser) and E5 (trace egress to LangSmith) are highlighted](../diagrams/svg/security-trust-boundaries.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/security-trust-boundaries.html)

*Click the diagram for the interactive version. Source: [`security-trust-boundaries.architecture.json`](../diagrams/src/security-trust-boundaries.architecture.json).*

| Boundary | Separates | Crossing mechanism |
|----------|-----------|--------------------|
| **TB1 Tenant perimeter** | Internet (users, document authors) from the Azure tenant | HTTPS to Web only; documents enter through Git or the admin upload API |
| **TB2 Internal ingress zone** | Public-facing Web and Api from Agent and Knowledge | Managed-identity tokens plus a signed caller context |
| **TB3 Prompt boundary** | Trusted instructions from untrusted data inside the model's context window | Logical: system prompt vs user input, retrieved chunks, tool output, history |
| **TB4 SaaS egress** | The tenant from LangSmith | Redacted traces over HTTPS |
| **TB5 Build and supply chain** | Third-party code, models and prompts from what runs in production | Lock files, pinned actions, image signing, prompt promotion |

TB3 is the boundary classic threat models miss. A model cannot reliably tell instructions from data, so every control that matters for prompt injection is about what crosses TB3 and how it is marked.

### Data flows

| Flow | From → To | Data | Boundary |
|------|-----------|------|----------|
| DF1 | Browser → Web → Api | Questions, thread ids, feedback | TB1 |
| DF2 | Api → Agent | Run requests, caller context | TB2 |
| DF3 | Agent → Knowledge (MCP) | Search queries, chunk ids, caller context | TB2 |
| DF4 | Knowledge → Azure AI Search | ACL-filtered queries; chunks and vectors back | TB1 (internal) |
| DF5 | Agent → Azure OpenAI | System prompt, history, question, retrieved chunks | TB3 |
| DF6 | Agent ↔ PostgreSQL | Thread history, checkpoints | TB2 |
| DF7 | Agent → LangSmith | Redacted traces, feedback | TB4 |
| DF8 | Authors → Knowledge ingestion | Markdown documents | TB1 |
| DF9 | Agent → Api → Web | Streamed answer, citations, debug events | TB1, TB3 |

## Assets

| Id | Asset | Why it matters | Sensitivity |
|----|-------|----------------|-------------|
| A1 | Corpus documents | Source of truth for answers; may contain internal or restricted content | Internal to Confidential |
| A2 | Search index (chunks, vectors, ACL fields) | A copy of the corpus that bypasses source-system permissions if exposed | Same as A1 |
| A3 | System prompts and prompt versions | Encode guardrails; leaking them helps attackers tune injections | Internal |
| A4 | Conversation history and checkpoints | User questions can contain personal or sensitive context | Confidential |
| A5 | User identity, groups and roles | Drive ACL decisions; spoofing them grants access | Confidential |
| A6 | LangSmith traces, datasets, feedback | Questions, answers and chunks held by a third party | Internal to Confidential |
| A7 | Model quota and budget | Abuse becomes cost and denial of service | Business |
| A8 | Secrets and identities (Key Vault, managed identities, API keys) | Full compromise of downstream services | Secret |
| A9 | Answer integrity | Wrong or manipulated answers mislead engineering decisions | Business |

## Threat Actors

| Id | Actor | Capability | Typical goal |
|----|-------|------------|--------------|
| ACT1 | Anonymous internet visitor | Reaches Web only; no identity | Abuse, cost, reconnaissance |
| ACT2 | Authenticated reader | Valid identity, normal role; can craft any prompt | Read beyond entitlements, extract prompts, jailbreak |
| ACT3 | Malicious document author | Can change a document that gets indexed | Indirect prompt injection, misinformation |
| ACT4 | Compromised dependency or action | Code execution in build or runtime | Secret theft, backdoor, data exfiltration |
| ACT5 | Curious or careless insider | Admin, debug or LangSmith access | Browse traces and history beyond need |
| ACT6 | Compromised internal workload | Network position inside the Container Apps environment | Call Agent or Knowledge directly, impersonate services |

## Entry Points

| Id | Entry point | Main threats |
|----|-------------|--------------|
| E1 | User prompt and conversation follow-ups | Direct injection, jailbreak, prompt extraction, abuse |
| E2 | Corpus documents at ingestion | Indirect injection, hidden content, poisoning, PII |
| E3 | Retrieved chunks and tool output entering the prompt | Indirect injection, tool poisoning, context poisoning |
| E4 | Model output rendered in the browser | XSS, markdown exfiltration, over-trust |
| E5 | Data leaving the tenant (traces, logs) | Sensitive data disclosure |
| E6 | Dependencies, actions, models and prompt versions | Supply chain compromise, prompt tampering |

## STRIDE per Boundary

Ids refer to the [threat register](threat-register.md).

| Boundary | Spoofing | Tampering | Repudiation | Information disclosure | Denial of service | Elevation of privilege |
|----------|----------|-----------|-------------|------------------------|-------------------|------------------------|
| TB1 Tenant perimeter | T-25 | T-32 | T-29 | T-06, T-13, T-31 | T-15 | T-13 |
| TB2 Internal zone | T-25, T-26, T-09 | T-26 | T-29 | T-07, T-14, T-21 | T-15 | T-08, T-09 |
| TB3 Prompt boundary | — | T-01, T-02, T-03, T-12, T-18 | — | T-04, T-05 | T-15 | T-08, T-11 |
| TB4 SaaS egress | — | T-30 | — | T-16, T-17 | — | — |
| TB5 Supply chain | T-23 | T-10, T-22, T-27, T-28 | T-29 | T-24 | — | T-22 |

## Framework Coverage

### OWASP Top 10 for LLM Applications (2025)

Every item applies to this system. Notes mark the parts that do not.

| Item | Applies | Threats | Notes |
|------|---------|---------|-------|
| LLM01 Prompt Injection | Yes | T-01, T-02, T-03, T-12 | Direct (E1) and indirect (E2, E3) are both in scope; indirect is the higher risk for RAG |
| LLM02 Sensitive Information Disclosure | Yes | T-05, T-07, T-16, T-17, T-31 | Cross-permission retrieval and third-party traces are the main paths |
| LLM03 Supply Chain | Yes | T-22, T-23 | No fine-tuned or self-hosted models, so model-weight tampering is out of scope; packages, actions and model deployments are in |
| LLM04 Data and Model Poisoning | Partly | T-18, T-30 | Corpus poisoning and feedback poisoning apply; no training or fine-tuning, so training-data poisoning does not |
| LLM05 Improper Output Handling | Yes | T-05, T-06 | Output is rendered as markdown in the browser; no output reaches a shell, SQL or another interpreter |
| LLM06 Excessive Agency | Yes | T-08, T-11 | Tools are read-only by design; the risk is unbounded loops and over-broad queries |
| LLM07 System Prompt Leakage | Yes | T-04, T-27 | Prompts hold no secrets, so leakage is low impact by design but still monitored |
| LLM08 Vector and Embedding Weaknesses | Yes | T-07, T-21 | Permission-aware retrieval is the key control; the vector store is never exposed to clients |
| LLM09 Misinformation | Yes | T-18, T-19, T-20, T-33 | Ungrounded answers, superseded ADRs and over-trust in confident answers |
| LLM10 Unbounded Consumption | Yes | T-15 | Denial of wallet through long inputs, many requests or agent loops |

### OWASP Top 10 for Agentic Applications

| Item | Applies | Threats | Notes |
|------|---------|---------|-------|
| ASI01 Agent Goal Hijack | Yes | T-01, T-02 | Injected instructions that redirect the agent's task |
| ASI02 Tool Misuse and Exploitation | Yes | T-08, T-11 | Over-broad or repeated tool calls |
| ASI03 Identity and Privilege Abuse | Yes | T-08, T-09, T-26 | Confused deputy and token passthrough between Api, Agent and MCP |
| ASI04 Agentic Supply Chain | Yes | T-10, T-22 | Tool definitions and agent dependencies |
| ASI05 Unexpected Code Execution | No | — | The agent has no code-execution, shell or file-write tools |
| ASI06 Memory and Context Poisoning | Yes | T-12 | Injected content persisted in thread history |
| ASI07 Insecure Inter-Agent Communication | Partly | T-25, T-26 | One agent only; service-to-service calls are covered |
| ASI08 Cascading Failures | Partly | T-15 | Retry storms and loops across Agent and Knowledge |
| ASI09 Human-Agent Trust Exploitation | Yes | T-33 | Users acting on confident but wrong answers |
| ASI10 Rogue Agents | No | — | No autonomous or long-running agents; every run is user-initiated and bounded |

### MCP security best practices

| Risk | Threat | Design response |
|------|--------|-----------------|
| Token passthrough | T-09 | The agent calls MCP with its own managed-identity token; Knowledge rejects tokens for other audiences |
| Confused deputy | T-08 | ACL comes from the signed caller context, never from tool arguments ([ADR-006](../architecture/28-adr-006-mcp-knowledge-contract.md)) |
| Tool poisoning and rug pulls | T-10 | Tool definitions are pinned and verified by hash at agent startup |
| Session hijacking | T-14 | Sessions are bound to the authenticated identity; session ids are never used for authentication |
| SSRF through URL-fetching tools | Not applicable | No tool fetches URLs |
| Local server compromise | Not applicable | Remote server only; no local MCP servers in production |

## Top Risks

The register ranks every threat. These five drive the architecture:

1. **Indirect prompt injection through the corpus (T-02, T-03).** Any document author can reach the prompt. Handled at ingestion (sanitize, scan, quarantine), at retrieval (screening), in the prompt (datamarking, no system role) and at output (canaries, safe rendering).
2. **Cross-permission retrieval (T-07, T-08).** The index is a copy of the corpus without its source permissions. Handled by ACL fields in the index and filters built from the caller context.
3. **Exfiltration through rendered output (T-05).** A single markdown image with a crafted URL can leak context. Handled by safe rendering and a strict CSP.
4. **Unbounded consumption (T-15).** Agent loops multiply cost per question. Handled by budgets in the graph and quotas at the gateway.
5. **Sensitive data leaving the tenant (T-16).** Handled by redaction, classification rules and the LangSmith kill switch ([ADR-007](../architecture/29-adr-007-langsmith.md)).

## Assumptions and Out of Scope

- Azure platform services (Azure OpenAI, Azure AI Search, Entra ID) are trusted to enforce their own isolation.
- Model providers do not train on the tenant's data (Azure OpenAI data-handling terms).
- Physical security, Azure tenant administration and endpoint security of users' devices are out of scope.
- The v1 threat analysis in [11-security-and-threat-model.md](../architecture/11-security-and-threat-model.md) remains valid for the v1 application until cutover (#67).

## Maintenance

- Update this model and the register in the same PR as any change to boundaries, data flows, tools or identities.
- The PR template's "Security impact" field must name affected `T-xx` and `SR-xx` ids.
- The as-built review in M6 (#79) re-scores residual risk with evidence from the red-team suite (#75).
