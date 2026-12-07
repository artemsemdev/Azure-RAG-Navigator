# Environments and Secrets

**Status:** v2 baseline (M0, #23)
**Related:** [ADR-005](27-adr-005-polyglot-agentic-architecture.md), [ADR-007](29-adr-007-langsmith.md), [security requirements](../security/security-requirements.md) SR-02, SR-03, SR-25

This document lists every environment, every setting and every secret v2 needs: where each value lives, who owns it and how it is rotated. **It contains no values.**

## Principles

1. **Identity over secrets.** Services authenticate to Azure with managed identity and to each other with Entra ID tokens (SR-02). A v2 deployment needs exactly one third-party secret per environment: the LangSmith service key.
2. **Configuration is not secret.** Endpoints, deployment names and project names are plain configuration, kept in app settings or GitHub environment variables, never in secret stores.
3. **One source per environment.** Local: `dotnet user-secrets` and a git-ignored `.env`. CI: GitHub environment secrets and variables. Azure: Key Vault references and Container Apps settings from Terraform.
4. **Deployment aliases, not model names.** Code refers to `chat-reasoning`, `chat-fast` and `embeddings`. Which model backs each alias is decided per environment in infrastructure code (SR-29).

## Environments

| Environment | Purpose | Azure | LangSmith project | GitHub environment | Deployed from |
|-------------|---------|-------|-------------------|--------------------|---------------|
| **local** | Developer machines through Aspire (`aspire run`) | Shared dev resources via `az login`, or offline mode (#38) | `rag-navigator-dev` | — | Working tree |
| **ci** | PR checks and evaluation experiments | Shared dev resources via OIDC (data-plane access only) | `rag-navigator-ci` | `ci` | Pull requests from branches in this repository |
| **dev** | Integration environment, always on `master` | Dev subscription, resource group `rg-ragnav-dev` | `rag-navigator-dev` | `dev` | `master`, automatic |
| **prod** | Public demo | Prod resource group `rg-ragnav-prod` | `rag-navigator-prod` | `prod` (required reviewer) | Release tags, manual approval |

## Settings Inventory

### Shared configuration (not secret)

| Name | Used by | Description | Local | CI / Azure | Owner |
|------|---------|-------------|-------|------------|-------|
| `AZURE_TENANT_ID` | CI, all services | Entra tenant | `az login` | GitHub env variable; Container Apps setting | DevOps |
| `AZURE_SUBSCRIPTION_ID` | CI | Target subscription for OIDC | — | GitHub env variable | DevOps |
| `AZURE_CLIENT_ID` | CI; each service | OIDC app registration (CI) or user-assigned managed identity (services) | — | GitHub env variable; Terraform output | DevOps |
| `AZURE_OPENAI_ENDPOINT` | Agent, Knowledge | Azure OpenAI / Foundry endpoint | user-secrets / `.env` | Terraform output | DevOps |
| `AZURE_OPENAI_CHAT_REASONING_DEPLOYMENT` | Agent | Alias `chat-reasoning`: generation and verification | default `chat-reasoning` | Terraform | AI Engineer |
| `AZURE_OPENAI_CHAT_FAST_DEPLOYMENT` | Agent | Alias `chat-fast`: routing, grading, rewriting | default `chat-fast` | Terraform | AI Engineer |
| `AZURE_OPENAI_EMBEDDING_DEPLOYMENT` | Knowledge | Alias `embeddings` (`text-embedding-3-large`, ADR-009) | default `embeddings` | Terraform | AI Engineer |
| `AZURE_SEARCH_ENDPOINT` | Knowledge | Azure AI Search endpoint | user-secrets | Terraform output | DevOps |
| `AZURE_SEARCH_INDEX_ALIAS` | Knowledge | Index alias swapped on reindex (#37) | `rag-navigator` | Terraform | Knowledge Engineer |
| `CONTENT_SAFETY_ENDPOINT` | Api, Knowledge | Prompt Shields (SR-08, SR-09) | user-secrets | Terraform output | Security |
| `POSTGRES_HOST`, `POSTGRES_DATABASE` | Agent | Checkpointer database; Entra authentication, no password | Aspire container | Terraform output | DevOps |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | All services | Telemetry sink (an ingestion key, not an access secret) | empty (Aspire dashboard) | Terraform output | DevOps |
| `LANGSMITH_TRACING` | Agent | Kill switch (`true` / `false`) | `true` | Container Apps setting | LLMOps |
| `LANGSMITH_PROJECT` | Agent | Project for the environment (see above) | `rag-navigator-dev` | GitHub env variable; Container Apps setting | LLMOps |
| `LANGSMITH_ENDPOINT` | Agent | Data region endpoint (ADR-007) | default | Container Apps setting | LLMOps |
| `LANGSMITH_TRACING_SAMPLING_RATE` | Agent | `1.0` in dev and CI, `0.1` in prod | `1.0` | Container Apps setting | LLMOps |
| `ENTRA_WEB_CLIENT_ID` | Web | App registration for user sign-in | user-secrets | Terraform output | Security |
| `ENTRA_AGENT_AUDIENCE`, `ENTRA_KNOWLEDGE_AUDIENCE` | Api, Agent, Knowledge | Token audiences for service-to-service calls (SR-02) | Aspire parameters | Terraform output | Security |

### Secrets and keys

| Name | Used by | Kind | Local | CI | Azure | Owner | Rotation |
|------|---------|------|-------|----|-------|-------|----------|
| `LANGSMITH_API_KEY` | Agent, evaluation jobs | LangSmith **service key**, one per environment; personal keys are never used in CI or Azure | `.env` (personal dev key) | `ci` environment secret | Key Vault → Container Apps secret reference | LLMOps | 90 days, and immediately on staff change or leak |
| Caller-context signing key | Api (sign), Agent and Knowledge (verify) | Key Vault **key** (non-exportable, sign operation only); verifiers read the public JWKS | Development key generated by Aspire | — | Key Vault key | Security | 90 days, by key version; old version kept until tokens expire (5 min) |
| Web sign-in credential | Web | **None.** The app registration trusts the Web managed identity as a federated credential, so there is no client secret | Developer's `az login` | — | Federated credential | Security | — |
| PostgreSQL credentials | Agent | **None.** Entra authentication with the Agent's managed identity | Aspire container password (local only) | — | — | DevOps | — |
| Azure OpenAI and Search keys | — | **None in v2.** Local auth is disabled on both resources; managed identity only | — | — | Disabled | DevOps | — |

### Retired at cutover (v1 only)

`AZURE_OPENAI_API_KEY`, `AZURE_SEARCH_API_KEY`, `ADMIN_API_KEY` and `CHAT_API_KEY` are used only by the v1 application. They are removed from configuration and code at cutover (#67), then revoked. Until then they stay in the existing v1 Key Vault references.

## Access (RBAC)

| Principal | Role | Scope |
|-----------|------|-------|
| Developers (Entra group `ragnav-developers`) | Cognitive Services OpenAI User, Search Index Data Reader, Key Vault Secrets User | Dev resource group |
| CI (OIDC, `ci` environment) | Same as developers, plus Search Index Data Contributor for evaluation indexes | Dev resource group |
| CD (OIDC, `dev` environment) | Contributor for deployment only, no data-plane roles | Dev resource group |
| CD (OIDC, `prod` environment) | Contributor for deployment only, no data-plane roles | Prod resource group |
| Knowledge query identity | Search Index Data Reader, Cognitive Services OpenAI User | Its environment |
| Knowledge ingestion identity | Search Index Data Contributor, Cognitive Services OpenAI User | Its environment |
| Agent identity | Cognitive Services OpenAI User; **no Search role** (SR-06) | Its environment |

OIDC federated credentials use the subjects `repo:artemsemdev/Azure-RAG-Navigator:environment:ci`, `…:environment:dev` and `…:environment:prod`. A credential scoped to an environment can only be used by jobs that target it, and `prod` requires a reviewer's approval.

## Provisioning Checklist

Done once by the repository owner. Items marked ✅ are in place.

- [x] ✅ GitHub environment `ci` (PR checks and evaluation experiments; secrets are not available to fork PRs).
- [x] ✅ GitHub environment `dev` (deployments from `master` only).
- [x] ✅ GitHub environment `prod` (required reviewer, deployments from `master` only, admins cannot bypass the approval).
- [ ] LangSmith: create the workspace and the projects `rag-navigator-dev`, `rag-navigator-ci` and `rag-navigator-prod`. Create one service key per environment and store the CI key as the `LANGSMITH_API_KEY` secret of the GitHub `ci` environment.
- [ ] Azure: dev subscription and resource group `rg-ragnav-dev`. Create Azure OpenAI / Foundry deployments `chat-reasoning`, `chat-fast` and `embeddings`, and assign the developer RBAC roles above.
- [ ] Entra: app registration for CI/CD with federated credentials for the `ci`, `dev` and `prod` environments. Set `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID` as environment variables.
- [ ] Verify: a developer runs the v1 app against dev Azure with `az login`, and a test run appears in the `rag-navigator-dev` LangSmith project.

Prod resources are created by Terraform in M7 (#80, #81), not by hand.

## Local Developer Setup

```bash
az login                                   # DefaultAzureCredential picks this up
dotnet user-secrets set AzureOpenAI:Endpoint "<endpoint>" --project src/Web   # v1 app
cp agent/.env.example agent/.env           # from M3; fill LANGSMITH_API_KEY with a personal dev key
aspire run                                 # from M1; starts every service with its configuration
```

`.env` and `appsettings.*.local.json` are git-ignored, and Gitleaks blocks committed secrets in CI (SR-25).
