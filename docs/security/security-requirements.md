# Security Requirements

Numbered controls for RAG Navigator v2. Every security-relevant issue and PR cites the `SR-xx` ids it implements or affects. Threat ids refer to the [threat register](threat-register.md), and layers refer to [ADR-008](../architecture/35-adr-008-defense-in-depth.md).

**Profiles.** Requirements apply to both profiles of [ADR-010](../architecture/36-adr-010-local-first-runtime.md). Where the control differs, the text names the *local* control (implemented and tested) and the *target* control (designed, not deployed).

**Requirement wording:** *must* is mandatory for v2.0.0; a release with an unmet *must* needs a documented risk acceptance in the release issue.

## L0 · Platform and identity

| Id | Requirement | Threats | Implemented in |
|----|-------------|---------|----------------|
| SR-01 | Only Web is reachable by users. Agent, Knowledge, PostgreSQL and the retrieval store must not be reachable from outside the system. Local: no port is published beyond `127.0.0.1` (SR-36). Target: no public endpoint. | T-21, T-25 | #80, #35, #27 |
| SR-02 | Service-to-service calls must use identity-provider tokens with audience validation: Keycloak client-credentials tokens locally, Entra ID managed-identity tokens in the target. A service must never forward a token it received (no token passthrough), and must reject tokens issued for another audience. | T-09, T-25 | #68 |
| SR-03 | User identity crosses TB2 only as a caller-context JWT signed by the Api/BFF, valid for at most 5 minutes, bound to one run. Agent and Knowledge must validate signature, issuer, audience, expiry and token id (replay). | T-26 | #68 |
| SR-04 | The ACL filter must be built by Knowledge from the caller context, never from model-controlled input. Documents without ACL fields are denied by default. | T-07, T-08 | #69 |
| SR-05 | Every thread and run operation must check ownership against the caller context; foreign ids return 404. | T-13 | #57 |
| SR-06 | Least privilege: only the Knowledge query identity may read the retrieval store, the ingestion identity is separate, and the Agent has no access to it. Local: separate PostgreSQL roles (`knowledge_query` read-only, `knowledge_ingest` write) and no grant for the Agent's role on the knowledge database. Target: Search RBAC roles. | T-07, T-21 | #147, #80, #69 |
| SR-25 | No real secret may exist in the repository or CI. Local credential values are generated per machine and stored in git-ignored user secrets. Target: secrets live only in Key Vault or are replaced by managed identity. Secret scanning (Gitleaks and GitHub push protection) must block commits containing secrets. | T-24 | #78, #23 |
| SR-36 | The local runtime must be hardened: every published container port binds to `127.0.0.1`, and only ports a developer uses are published. No upstream default credential is used; all are generated per machine. Product telemetry is off. Demo-realm passwords are generated on first run, never committed. Host Ollama listens on loopback only. | T-34, T-35, T-36, T-16 | #27, #51, #68, #42 |

## L1 · Gateway (Api/BFF)

| Id | Requirement | Threats | Implemented in |
|----|-------------|---------|----------------|
| SR-08 | User input must be validated (length ≤ 2,000 characters, Unicode normalized, control and invisible characters removed). The local gateway must screen the normalized question before sending it to the agent. The agent also applies its structured routing guard. Azure AI Content Safety Prompt Shields is a target candidate. Blocked input returns the `input_blocked` problem code. | T-01 | #57, #71 |
| SR-26 | Per-user rate limits and daily token quotas must apply. A global cost circuit breaker must stop new runs when the budget is reached and return `budget_exceeded`. | T-15 | #74 |
| SR-27 | Size limits must apply at every hop: question 2,000 characters, MCP request 16 KB, at most 20 hits and 2,000 tokens per chunk, SSE response capped per run. | T-15 | #74, #35 |
| SR-33 | Feedback endpoints must require authentication and be rate-limited. Feedback must never change prompts or data automatically without human review. | T-30 | #61 |
| SR-34 | Debug data (rendered prompts, chunk content, node events) must be returned only to the Debug role and must not be cached by the browser. | T-31 | #57, #63 |

## L2 · Ingestion and retrieval

| Id | Requirement | Threats | Implemented in |
|----|-------------|---------|----------------|
| SR-09 | Retrieved chunks must be screened for document attacks (local deterministic screening, with Prompt Shields document mode as a target candidate) before they enter the context. Flagged chunks are dropped, and the security event records the number of affected chunks. | T-02 | #71 |
| SR-11 | Ingestion must normalize documents: remove HTML comments, hidden text, zero-width and Unicode tag characters. It must also record a content hash and provenance (path, commit, author). | T-02, T-03, T-18 | #70 |
| SR-12 | Ingestion must scan documents for injection patterns and PII. Suspicious documents are quarantined, not indexed, until an admin releases them. | T-02, T-03, T-18 | #70 |
| SR-13 | Ingestion must enforce a file-type allowlist, size limits and path canonicalization. | T-32 | #70, #33 |

### Retrieval disclosure

MCP resolves access groups on the server from the authenticated principal.
Tool arguments contain search filters and IDs only. PostgreSQL applies its
ACL predicate before ranking and while fetching chunks, neighbors, or
document listings. Anonymous and service-only calls see public records.

Mark new sources with frontmatter. Use `classification: public` for explicitly
public data, `classification: internal` for all signed-in app roles, and
`classification: restricted` plus an `allowed_groups` YAML sequence of absolute
group paths for a narrower audience. Access to restricted groups also requires
the SecurityReader or Admin role. Unclassified documents are internal. The PostgreSQL migration moves legacy
public rows to the staff group in both active and rollback indexes. Re-index
the corpus to restore explicitly public documents.

## L3 · Agent and prompt

| Id | Requirement | Threats | Implemented in |
|----|-------------|---------|----------------|
| SR-07 | Retrieved content and tool output must never be placed in the system role. They must always be delimited and datamarked (spotlighting) and carry provenance, and the system prompt must tell the model that this content is data, not instructions. | T-01, T-02, T-12 | #71, #44 |
| SR-10 | Prompts must follow an instruction hierarchy (system > developer > user > data), contain no secrets, and include a canary token. | T-01, T-04 | #71, #72 |
| SR-14 | Tools available to the agent must be read-only. Write and admin operations use a separate API and role. | T-08, T-11 | #34, #73 |
| SR-15 | Tool definitions (names, descriptions, schemas) must be pinned. The agent verifies the tool-list hash at startup and refuses changed tools. | T-10 | #73 |
| SR-16 | Tool output must be schema-validated, size-limited and treated as untrusted content under SR-07. | T-08 | #43, #73 |
| SR-17 | Agency must be bounded: recursion limit, at most N tool calls and two corrective loops per run, per-node timeouts, and a token and cost budget per run. | T-01, T-11, T-15 | #50 |
| SR-18 | Thread history must store only user and assistant messages and citation ids, never retrieved content. Replayed history is treated as untrusted input. | T-12 | #48 |
| SR-19 | MCP sessions must be bound to the authenticated caller identity. Session ids are random and are never used for authentication. | T-14 | #35 |

### Prompt and evidence boundaries

The chat gateway screens normalized questions. `Security:PromptAttackPolicy` defaults
to `block`. Setting it to `flag` records the decision and lets the agent guard
make its own decision. The agent also screens returned chunks and rechecks packed
evidence before generation. The generation system message cannot interpolate
runtime data. The human message wraps retrieved JSON in fresh markers and the
system policy treats this material as untrusted evidence. The offline checks use
heuristic detection and require no model download.

## L4 · Output

| Id | Requirement | Threats | Implemented in |
|----|-------------|---------|----------------|
| SR-20 | Model output must be rendered as sanitized markdown: no raw HTML, no external images, and only allowlisted link targets. A strict Content Security Policy (`img-src 'self'`, `connect-src 'self'`) backs this up. | T-05, T-06 | #60, #72 |
| SR-21 | Responses must be checked for the prompt canary and for secret and PII patterns before the run completes. On a hit, the answer is withheld and a security event is raised. | T-02, T-04, T-05 | #72 |
| SR-22 | Answers must cite verbatim quotes. Unsupported claims are removed, or the answer abstains. Superseded documents are labeled as such, and the UI always shows sources next to the answer. | T-18, T-19, T-20, T-33 | #46, #116, #113, #64 |

## L5 · Telemetry and monitoring

| Id | Requirement | Threats | Implemented in |
|----|-------------|---------|----------------|
| SR-23 | Traces to Langfuse must pass through the client-side mask function. Confidential corpora send structure only (inputs and outputs masked), and the kill switch must work without a code change ([ADR-011](../architecture/37-adr-011-langfuse.md)). | T-16 | #51 |
| SR-24 | Production logs and span attributes must never contain raw prompts, chunk content, tokens or secrets. User identifiers are hashed. | T-17 | #58 |
| SR-32 | Security events (guard blocks, document-attack hits, canary hits, ACL denials, budget trips, quarantines, admin actions) must be emitted as structured audit events with identity and trace id. They are alerted on thresholds and covered by an incident runbook. | T-29; detection for all Medium residual risks | #77 |

## L6 · Change control and supply chain

| Id | Requirement | Threats | Implemented in |
|----|-------------|---------|----------------|
| SR-28 | Dependencies must be locked (`uv.lock`, central NuGet versions), GitHub Actions pinned by SHA, and dependency review must run on PRs. Images are signed with SBOM and provenance. | T-22 | #78, #82 |
| SR-29 | Models must be pinned. Local: Ollama models and Hugging Face models by digest or revision in configuration, with safetensors or ONNX weights only; container images by digest. Target: deployments by name and version in infrastructure code. A model change goes through the evaluation gate. | T-23, T-35 | #42, #109, #80 |
| SR-30 | Promoting a prompt to production must require a passing evaluation experiment and must be audit-logged. The repository pins fallback versions. | T-27 | #56 |
| SR-31 | Evaluation datasets and gate thresholds must be versioned in the repository and protected by CODEOWNERS. The gate fails closed. | T-28 | #55 |
| SR-35 | The Defensive Security workflow must verify the documented security invariants on pull requests and on master using synthetic fixtures. A failing assertion fails the workflow. | T-01; regression for T-02, T-04, T-05, T-08, T-12 | #75 |

### Software dependencies

Use the checked-in Python lockfile and `uv sync --locked` for reproducible environments.
Deserialize incoming payloads as JSON validated against the shared contracts. LangChain's
object-loading APIs are reserved for trusted code and must never consume requests,
retrieved data, tool responses, or stored external inputs. Review GitHub security
advisories and the agent CI dependency audit before updating these libraries.

## Traceability

- Each SR above maps to at least one threat, and each of the 36 threats maps to at least one SR.
- The M6 security case (#79) adds an evidence column (test, screenshot or configuration) for every SR.

### Output filtering on the Azure target

The Azure OpenAI IaC assigns a blocking content policy to the chat deployment,
using Medium severity for hate, sexual, violence, and self-harm in prompts and
completions. Local Ollama has no corresponding provider filter. Local controls
include the Agent's output checks, the Blazor renderer, and the Web CSP.
The Azure settings are validated as Terraform configuration.

### Usage limits

The gateway partitions limits by authenticated subject or by connection IP in
offline mode. PostgreSQL-backed Agent reserves each run against the caller's
UTC daily token budget and the service's UTC hourly estimated cost budget.
`AGENT_MAX_TURNS`, `AGENT_DAILY_TOKENS`, and `AGENT_HOURLY_COST_USD` set
the caps. When either budget is exhausted, new runs return 429 with Retry-After.
Completed runs settle against recorded usage. Reservations without a recorded
result remain charged for the current budget window.

### Ingestion preprocessing

Both indexes screen documents before chunking or generating context. Ingestion reads
bounded UTF-8 Markdown and plain-text files from the configured corpus folders. Files
above 2 MiB, invalid UTF-8, and linked inputs are excluded. The processor strips HTML
comments, executable HTML blocks, HTML tags, and invisible Unicode formatting characters.
It redacts email addresses and recognizable international telephone numbers, and uses a heuristic scanner in the local and offline profiles.
Documents flagged by the scanner are excluded before generating context or embeddings.
Audit events record the reason, source name, and SHA-256
when available. The completed ingestion job shows the quarantine count and a bounded list of reasons.
Re-indexing removes a rejected document's previously indexed chunks.

Completed jobs also record a relative source path, SHA-256, ingestion time,
and the latest Git commit and author for tracked sources when Git is available.
The target Prompt Shields and PII services are adapter candidates. Local
screening and redaction run without network dependencies.
