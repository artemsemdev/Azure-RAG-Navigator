---
classification: public
---

# CI/CD and Release Strategy

## v2 container releases

A version tag runs the [signed release workflow](../../.github/workflows/release.yml).
The workflow builds the Web, Agent and Knowledge images, blocks critical image
findings, and pushes commit-addressed tags to GHCR. Cosign signs the immutable
digests with GitHub OIDC and attaches SPDX SBOM attestations. GitHub attaches
build provenance to the same digests.

A separate job verifies signatures, SBOMs and provenance before starting the
images pulled by digest. It checks service health and three versioned golden
questions across Web, Agent and Knowledge. It uses the offline model and a
read-only fixture corpus. Model quality and capacity are measured separately.

The Azure rollout is designed and validated without deployment. A future rollout
would first mirror verified digests into private ACR, then start a new Container
Apps revision, check its health and telemetry, and shift traffic by policy. A
failed release returns traffic to the last verified revision.


## Overview

This document describes the build, test, and release strategy for RAG Navigator. The current demo does not include pipeline definitions, but the design is CI/CD-ready.

## Branching Strategy

**Trunk-based development** with short-lived feature branches:

```
main ─────●──────●──────●──────●──────── (always deployable)
           \    /        \    /
            feat/xyz      fix/abc
```

- `main` is the single source of truth.
- Feature branches are short-lived (1-3 days).
- No long-lived `develop` or `release` branches.
- Tags mark releases: `v1.0.0`, `v1.1.0`.

## Build Pipeline

```mermaid
graph LR
    A[Push to main] --> B[Restore + Build]
    B --> C[Run Unit Tests]
    C --> D[Code Analysis]
    D --> E[Build Container Image]
    E --> F[Push to ACR]

    style A fill:#f0f0f0
    style F fill:#0078D4,color:#fff
```

### Steps

1. **Restore:** `dotnet restore`
2. **Dependency security:** fail on vulnerable or deprecated NuGet packages.
3. **Build:** `dotnet build --configuration Release --no-restore`
4. **Test:** `dotnet test --solution RAGNavigator.slnx --no-build --configuration Release`
5. **Analyze:** Run `dotnet format --verify-no-changes` for style enforcement.
6. **Containerize:** Build Docker image from `src/Web`.
7. **Push:** Push image to Azure Container Registry (ACR).

### Security Gates

| Workflow | Gate | Behavior |
|----------|------|----------|
| `ci.yml` | NuGet vulnerable/deprecated package audit | Fails the build on vulnerable or deprecated packages |
| `ci.yml` | Terraform format/init/validate | Fails when infrastructure code is malformed or invalid |
| `codeql.yml` | CodeQL C# security and quality analysis | Publishes code scanning findings on push, PR, and weekly schedule |
| `security.yml` | Gitleaks secret scan | Fails on committed secrets in repository history |
| `security.yml` | Trivy Terraform config scan | Fails on HIGH or CRITICAL IaC misconfigurations |

### Dockerfile Concept

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Web/RAGNavigator.Web.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:9.0
WORKDIR /app
COPY --from=build /app .
COPY sample-data/ /app/sample-data/
COPY docs/architecture/ /app/docs/architecture/
ENTRYPOINT ["dotnet", "RAGNavigator.Web.dll"]
```

## Release Pipeline

```mermaid
graph LR
    A[Image in ACR] --> B[Deploy to Dev]
    B --> C[Smoke Tests]
    C --> D[Deploy to Staging]
    D --> E[Integration Tests]
    E --> F[Manual Approval]
    F --> G[Deploy to Production]

    style G fill:#059669,color:#fff
```

### Environment Promotion

| Environment | Trigger | Validation |
|-------------|---------|-----------|
| **Dev** | Automatic on merge to main | Smoke tests: health check, basic query, golden question catalog validation |
| **Staging** | Automatic after dev passes | Integration tests: reindex, query, verify citations and retrieval source recall |
| **Production** | Manual approval gate | Verified by staging results |

### RAG Evaluation Gate

Default CI runs the deterministic evaluation tests with the rest of the unit suite. Staging can additionally run the live Azure-backed retrieval evaluation:

```bash
export RAG_NAVIGATOR_RUN_LIVE_RETRIEVAL_EVAL=1
export RAG_EVAL_SEARCH_INDEX_NAME="rag-navigator-eval-staging"
dotnet test --project tests/RAGNavigator.IntegrationTests --configuration Release -- --filter-trait Category=LiveAzure
```

The live eval uses a dedicated search index whose name must start with `rag-navigator-eval` so the reindex step cannot accidentally delete a production or shared index.

### Smoke Test (Dev)

```bash
# Wait for deployment
curl --retry 5 --retry-delay 5 $APP_URL/health

# Loopback profile
thread=$(curl --fail --silent --cookie-jar cookies.txt --request POST "$APP_URL/api/threads" | jq --raw-output '.threadId')
curl --fail --silent --no-buffer --cookie cookies.txt \
  --header "Content-Type: application/json" \
  --data '{"question":"What is this system?"}' \
  "$APP_URL/api/threads/$thread/messages/stream"
```

## Environment Configuration

Each environment uses the same container image with different configuration:

| Setting | Dev | Staging | Production |
|---------|-----|---------|------------|
| `AzureOpenAI:Endpoint` | dev OpenAI endpoint | staging endpoint | prod endpoint |
| `AzureSearch:IndexName` | `rag-nav-dev` | `rag-nav-staging` | `rag-nav-prod` |
| Log level | Debug | Information | Information |
| Auth | API keys | Managed identity | Managed identity |

Configuration is injected via:
- Azure Container Apps environment variables
- Azure Key Vault references (for secrets)

## Rollback Strategy

### Application Rollback

Container Apps supports revision-based traffic splitting:
1. Deploy new revision (0% traffic initially).
2. Route 10% of traffic to new revision (canary).
3. If healthy, shift to 100%.
4. If unhealthy, route 100% back to the previous revision.

```bash
az containerapp revision set-mode --name ragnavigator --resource-group rg-prod --mode multiple
az containerapp ingress traffic set --name ragnavigator --resource-group rg-prod \
  --revision-weight latest=10 previous=90
```

### Index Rollback

If a reindex produces bad results:
1. The previous index data is lost (current delete-and-recreate approach).
2. Re-run indexing with the previous document set.

**Production improvement:** Use a blue-green index strategy:
- Reindex into a new index (`rag-nav-prod-v2`).
- Validate the new index.
- Switch the app configuration to the new index.
- Keep the old index for 24 hours as a rollback target.

## Infrastructure Evolution

| Phase | IaC Approach | Scope |
|-------|-------------|-------|
| Demo (current) | Manual Azure Portal setup | Minimal resources |
| V1 | Bicep templates | Core resources: OpenAI, Search, Container Apps |
| V2 | Bicep + GitHub Actions | Automated provisioning + deployment |
| V3 | Bicep modules + environments | Dev/staging/prod parity |

## Pipeline Tool Choices

| Tool | Rationale |
|------|-----------|
| **GitHub Actions** | Native to GitHub repos, good Azure integration |
| **Azure Container Registry** | Integrated with Container Apps, geo-replication |
| **Bicep** | First-class Azure IaC, simpler than ARM templates |

Alternative: Azure DevOps Pipelines if the team already uses Azure DevOps.
