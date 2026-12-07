# Project Workflow Instructions

## Pull Requests

Work through small pull requests. Prefer one focused change per PR.

- Avoid broad PRs like "Implemented everything".
- Prefer focused PRs such as "Add query diagnostics model" or "Add evaluation dashboard page".
- Ideal PR size is 100-400 lines changed.
- If a PR is larger, explain why it could not be split cleanly.

Every PR must include:

- `Summary`: what changed.
- `Why`: why the change is needed.
- `Testing`: how it was tested.
- `Screenshots`: required when UI changed, otherwise `N/A`.

Every PR starts with `Closes #<issue>` so the linked issue and its project card close on merge.

## Branches

Trunk-based development: short-lived branches from `master`, squash-merged through a PR.

- Name branches `<type>/<issue-number>-<short-slug>`, e.g. `feat/25-upgrade-dotnet-11`.
- One issue per branch. Issues sized L are split into two sequential PRs.
- Never push directly to `master`, never force-push shared branches.

See `CONTRIBUTING.md` for stacked PRs, releases and branch protection.

## Authorship

All commits, pull requests, issues and comments are authored by the repository maintainer.

- Use the git identity configured in the repository; do not change `user.name` or `user.email`.
- Do not add `Co-Authored-By` trailers or any tool-attribution or "generated with" footers to commits, PR descriptions, issues or comments.

## Repository Layout

| Path | Contents | Status |
|---|---|---|
| `src/` | .NET solution: Web (Razor Pages, legacy UI), Application, Infrastructure | v1, migrating to .NET 11 |
| `tests/` | xUnit v3 tests, retrieval evaluation harness | v1 |
| `contracts/` | OpenAPI and JSON Schemas shared by .NET and Python services | v2 (M0) |
| `agent/` | Python LangGraph agent service (uv, FastAPI) | v2 (M3) |
| `evals/` | Langfuse datasets, evaluators and experiment runners (ADR-011) | v2 (M4) |
| `infra/` | Terraform for the Azure target: validated, never applied (ADR-010) | v1, moving to Container Apps (M7) |
| `docs/architecture/` | Architecture docs and ADRs; indexed into the RAG corpus | v1 + v2 ADRs |
| `docs/diagrams/` | Archify diagram sources (`src/*.json`) and SVG previews | v2 (M0) |
| `docs/security/` | Threat model, threat register, security requirements | v2 (M0) |

## Diagrams

All architecture diagrams are authored with Archify as JSON sources in `docs/diagrams/src/`. Do not add Mermaid diagrams to docs. Render and validate with `scripts/diagrams/render.sh`; see `docs/diagrams/README.md`.

## Commits

Use Conventional Commits for commit messages and PR titles.

Examples:

- `feat: expose knowledge base as mcp server`
- `fix: threshold retrieval on reranker score`
- `docs: add ADR-005 polyglot agentic architecture`
- `test: add playwright e2e suite`
- `refactor: extract knowledge module and contracts`
- `build: upgrade solution to .NET 11`
- `ci: add archify diagram validation`
