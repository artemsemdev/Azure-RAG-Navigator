---
classification: public
---

# CI/CD and Release Strategy

Last reviewed 2026-12-10 · Owner Platform and Operations

[![Pull request checks, signing and digest-based smoke tests](../diagrams/svg/release-delivery.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/release-delivery.html)

## Changes to master

The repository uses [trunk-based development](../../CONTRIBUTING.md). Short-lived
branches are reviewed in pull requests and squash-merged into `master`. A version
tag identifies a release. The published image tags identify the source commit,
and the signed image digests identify the actual artifacts.

| Check | What it verifies |
|---|---|
| [.NET and Terraform CI](../../.github/workflows/ci.yml) | Release builds, tests, coverage, formatting, provider validation, TFLint, Checkov, and Azure mock tests |
| [Agent CI](../../.github/workflows/agent.yml) | Python lint, types, tests, and dependency auditing |
| [Browser and release smoke](../../.github/workflows/browser.yml) | Browser workflows and service integration. [Separate image smoke](../../.github/workflows/release-smoke.yml) uses the release binaries |
| [Security checks](../../.github/workflows/security.yml) | Gitleaks, Trivy config and image scans. [CodeQL](../../.github/workflows/codeql.yml) and [Dependency Review](../../.github/workflows/dependency-review.yml) cover the change |
| [RAG evaluation](../../.github/workflows/evals.yml) | Retrieval quality against the baseline. The `run-evals` label selects an agentic smoke evaluation as well |

## Container release

The [release workflow](../../.github/workflows/release.yml) starts from a version
tag. Build images for Web, Agent, and Knowledge and check them for critical
vulnerabilities. Publish them to the GitHub Container Registry with the commit
SHA as the tag. Keyless Cosign signing uses the GitHub OIDC identity. SPDX SBOM
attestations and GitHub build provenance bind to the same image digests.

A separate job verifies the signatures and attestations, then pulls each image
by digest. The smoke suite starts the three images with read-only filesystems on
an isolated network. It verifies health, Web-to-Agent SSE, Agent-to-Knowledge
retrieval, and expected citations for three versioned golden questions. The
offline model and fixtures make this a deterministic integration test.

The [M7 release candidate](https://github.com/artemsemdev/Azure-RAG-Navigator/actions/runs/48423169824)
passed publication, signature, SBOM, provenance and digest-pulled smoke
verification. The publish job uses the workflow's package permissions. The verify
job has read permissions.

## Azure target

**Designed, not deployed.** The infrastructure job initializes Terraform with the
backend disabled and validates the Azure topology with mocked providers. Both
the [Terraform runbook](../../infra/README.md) and
[ADR-010](36-adr-010-local-first-runtime.md) describe that validation boundary.

A future, independently approved rollout would mirror verified digests into
private ACR, start a new Container Apps revision, and examine its health and
telemetry before shifting traffic. Revision traffic splitting is planned
operational behavior. The validated Terraform uses single-revision mode today.

The future operator would retain the previous verified image and revision as a
rollback point. If health or error rates regress during that rollout, traffic
would return to the last verified revision. Retrieval index publication uses
a separate version and rollback boundary. See
[Search Index Schema](10-search-index-schema.md) for the index lifecycle.

Measure model performance on the local Aspire stack. The
[capacity procedure](../../scripts/performance/README.md) records latency, token
usage, and the estimated cost under the Azure target rates.
