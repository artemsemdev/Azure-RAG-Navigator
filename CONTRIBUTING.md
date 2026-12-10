# Contributing

This guide describes how work flows from an issue to `master`. The goal is a history that explains *how* the project was built: every commit on `master` maps to one pull request, one issue and one milestone of the [v2 roadmap](https://github.com/artemsemdev/Azure-RAG-Navigator/issues/107).

## Workflow at a Glance

1. Pick an issue from the [project board](https://github.com/users/artemsemdev/projects/5) whose blockers are done.
2. Create a short-lived branch from `master`.
3. Open a small pull request that closes the issue.
4. CI passes, review is complete, and the PR is **squash-merged**. The branch is deleted.
5. Release candidates use prerelease tags. The stable release uses a version tag and the signed container workflow.

## Local development

Start with the [offline Aspire profile](README.md#quickstart) for UI and
contract changes. Use the local Ollama profile when testing retrieval,
generation or Langfuse. Reserve disposable databases for ingestion and
evaluation. See [Environments and Secrets](docs/architecture/30-environments-and-secrets.md).

| Area | Verification |
|---|---|
| .NET Web and Knowledge | `dotnet build` and `dotnet test --solution RAGNavigator.slnx` |
| Python Agent | `uv sync --project agent --locked` and `uv run --project agent --locked pytest agent/tests` |
| AI quality | Run the [retrieval and evaluation procedures](evals/README.md) for pipeline changes. |
| Cross-service contracts | Update the [versioned schemas](contracts/), both consumers, and the contract checks together. |
| Architecture docs | Use [Archify sources](docs/diagrams/README.md) for diagrams and run the [link check](docs/README.md). |
| Azure target | Follow the [offline Terraform validation](infra/README.md). |

Participation is covered by the [code of conduct](CODE_OF_CONDUCT.md).
Report security issues via the [private reporting policy](SECURITY.md).

## Branching

We use **trunk-based development**. `master` is always releasable, and there are no long-lived `develop`, milestone or `v2` branches. Use focused issues and preserve the application and contract behavior expected by current consumers.

Branch names follow `<type>/<issue-number>-<short-slug>`. The type matches the Conventional Commit type of the change:

| Example branch | Change |
|---|---|
| `feat/25-upgrade-dotnet-11` | New capability for issue #25 |
| `fix/109-reranker-threshold` | Bug fix for issue #109 |
| `docs/16-adr-005-polyglot-architecture` | Documentation or ADR |
| `ci/20-archify-diagram-toolchain` | CI or tooling |
| `refactor/32-extract-knowledge-module` | Restructuring without behavior change |

Rules:

- One issue → one branch → one PR. An issue sized **L** is delivered as two sequential PRs on two branches, for example `feat/44-agent-v1-state` and `feat/44-agent-v1-generate`.
- Keep branches short-lived (ideally under 3 days). Rebase on `master` instead of merging `master` into your branch.
- Stacked PRs are allowed when one PR genuinely builds on another unmerged PR. Target the parent branch and say so in the description. After the parent is squash-merged, rebase the child onto `master` (`git rebase --onto master <parent-branch>`).

## Pull Request Size

Work through small pull requests. A PR should represent one focused, reviewable change.

- Ideal size: **100–400 lines changed**.
- Larger PRs are acceptable only when the scope cannot be split cleanly, for example a file move or a long design document. Explain why in the PR description.

Good PRs:

- Add query diagnostics contract
- Add MCP search tool
- Add retrieval playground page

Bad PR:

- Implemented everything

## Pull Request Description

The [PR template](.github/pull_request_template.md) is required. Every PR includes:

- `Closes #<issue>`, which closes the issue and moves its card to Done when the PR merges.
- **Summary:** what changed.
- **Why:** why the change is needed (issue, ADR, security requirement).
- **Testing:** how it was tested.
- **Screenshots:** required for UI and diagram changes, otherwise `N/A`.

## Conventional Commits

Use Conventional Commits for commit messages and PR titles. The `PR title` workflow enforces the title format, because the squash commit on `master` uses the PR title.

| Type | Use for | Example |
|---|---|---|
| `feat` | New capability | `feat: expose knowledge base as mcp server` |
| `fix` | Bug fix | `fix: threshold retrieval on reranker score` |
| `docs` | Documentation, ADRs, diagrams | `docs: add ADR-005 polyglot agentic architecture` |
| `test` | Tests only | `test: add playwright e2e suite` |
| `refactor` | No behavior change | `refactor: extract knowledge module and contracts` |
| `perf` | Performance | `perf: cache contextual chunk enrichment` |
| `build` | Build system, dependencies | `build: upgrade solution to .NET 11` |
| `ci` | CI/CD and tooling | `ci: add archify diagram validation` |
| `chore` | Maintenance | `chore: add engineering baseline` |

Subjects start with a lowercase letter and use the imperative mood.

## Merging

- **Squash merge only.** The PR title becomes the commit subject and the PR number is appended, e.g. `feat: add mcp search tool (#57)`. `master` keeps a linear history where each commit is one reviewed change.
- Delete the branch after merge.
- Resolve all review conversations before merging.

## Releases and Tags

- The [v1 baseline](https://github.com/artemsemdev/Azure-RAG-Navigator/tree/a6517e2) records the original .NET 9 modular monolith before v2 delivery.
- The end of each milestone is tagged as a pre-release (`v2.0.0-alpha.1` after M0, `v2.0.0-alpha.2` after M1, and so on), with generated release notes listing the merged PRs.
- `v2.0.0` is tagged when milestone M8 is complete.

## Authorship and Commit Signing

- Commits are authored with the contributor's own GitHub identity.
- Commits carry no co-author trailers or tool-attribution footers, and PR descriptions carry no generated-by footers.
- Sign commits so GitHub shows them as **Verified**. SSH signing is the simplest option:

  ```bash
  git config --global gpg.format ssh
  git config --global user.signingkey ~/.ssh/id_ed25519.pub
  git config --global commit.gpgsign true
  ```

  Then add the same public key on GitHub as a **Signing key** (Settings → SSH and GPG keys).

## Branch Protection (master)

The maintainer keeps these repository settings in place:

- [ ] Require a pull request before merging, with all conversations resolved.
- [ ] Require status checks: `build-and-test`, `terraform-validate`, `Conventional Commit title`, plus new checks as they land (diagrams, contracts, agent, e2e, evals).
- [ ] Require linear history; allow **squash merge** only.
- [ ] Automatically delete head branches after merge.
- [ ] Block force pushes and branch deletion.
- [ ] Require signed commits, once all contributors sign.
- [ ] Require code owner review, once the team has more than one owner per area.

## Ownership

[`CODEOWNERS`](.github/CODEOWNERS) maps each area (platform, agent, contracts, infrastructure, documentation) to its owners. Changes under `contracts/` need approval from both a .NET and a Python owner, because they are the interface between the services.
