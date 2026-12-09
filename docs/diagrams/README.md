# Diagrams

All architecture diagrams in this repository are **diagrams-as-code** authored with [Archify](https://github.com/tt-a1i/archify). Each diagram is a typed JSON source that is validated in CI and rendered three ways:

| Output | Where | Used for |
|---|---|---|
| JSON source | `docs/diagrams/src/<name>.<type>.json` (committed) | Review in PRs, the single source of truth |
| Interactive HTML | `docs/diagrams/html/` (generated, git-ignored) and GitHub Pages | Explore: focus a component, trace routes, switch theme, export |
| SVG preview | `docs/diagrams/svg/<name>.svg` (committed) | Embedding in README and docs. Adapts to light and dark mode. |

Mermaid is not used for architecture diagrams.

## Quick Start

Requirements: Node.js 18+ and Chrome or Chromium. Archify runs a real-browser check; set `ARCHIFY_CHROME` if the browser is not found.

```bash
scripts/diagrams/render.sh                     # validate all sources and render HTML
scripts/diagrams/render.sh --export-svg        # also refresh the SVG previews (commit them)
scripts/diagrams/render.sh system-context-v1   # one diagram only
open docs/diagrams/html/system-context-v1.html # explore locally
```

The Blazor Architecture page packages the local and target interactive diagrams when generated HTML is present at build time. Run `scripts/diagrams/render.sh local-runtime-v2 target-architecture-v2` before building or publishing Web to enable these views. A clean build serves the committed PNG previews.

The first run installs the pinned Archify release into `.cache/archify` (see `scripts/diagrams/archify.lock`). The installer fetches the exact pinned commit and verifies it.

## Conventions

- **One diagram answers one question.** Name it after the question, not the tool: `query-sequence`, not `diagram-3`.
- **File name:** `<name>.<type>.json`, where `<type>` is the Archify diagram type. `meta.output` must be `docs/diagrams/html/<name>.html`.
- **Version suffix** for diagrams of a specific architecture generation: `-v1` (current monolith) or `-v2` (target), e.g. `system-context-v1`.
- **Quality:** `meta.quality_profile: "showcase"` by default; `standard` only for dense maps such as large ERDs.
- **Layout:** start Architecture diagrams with `"layout": {"mode": "auto"}`. Pin positions only to fix a measured problem.
- **Language:** English (`meta.locale: "en"`), with exact product and protocol names.
- **Explanations:** put detail in a component `explanation` (shown in the interactive viewer), not in long labels.

## Which Type to Use

| Type | Use for | Planned diagrams |
|---|---|---|
| `architecture` | Components, services, trust boundaries, deployment | System context, containers, Azure deployment, security layers |
| `workflow` | Processes, agent graphs, CI/CD, runbooks | LangGraph agent graph, delivery pipeline, evaluation pipeline |
| `sequence` | Request and call chains over time | Query sequence, indirect-injection attack path |
| `dataflow` | Pipelines and lineage | Ingestion pipeline |
| `lifecycle` | States and transitions | Agent run lifecycle |
| `erd` | Tables and keys | Postgres + search index data model |
| `class` | Types and their relationships | Knowledge and MCP contracts |
| `tree` | Single-parent decomposition | Capability map |
| `timeline` | When things happened | Incident reviews |
| `waterfall` | Where time went in one request | Query latency (from **real** traces only) |

## Embedding a Diagram in Markdown

Embed the SVG and link it to the interactive version on GitHub Pages:

```markdown
[![System context of RAG Navigator v1](../diagrams/svg/system-context-v1.svg)](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/system-context-v1.html)

*Interactive version: click the image.*
```

Always describe the diagram in text next to the image. Documents in `docs/architecture/` are indexed into the RAG corpus. The JSON and HTML under `docs/diagrams/` are not, so the prose is what the assistant can answer from.

## Architecture Delta in Design PRs

To show how a design changes, compare two Architecture snapshots:

```bash
node .cache/archify/archify/bin/archify.mjs compare architecture base.json head.json docs/diagrams/html/<name>-delta.html --json
```

The v1 → v2 modernization delta is planned in the M8 documentation milestone.

## Updating Archify

1. Change `ARCHIFY_REF` and `ARCHIFY_COMMIT` in `scripts/diagrams/archify.lock`.
2. Run `scripts/diagrams/render.sh --export-svg` and review the visual diff of the SVG previews.
3. Open a `build:` PR with the lock change and the refreshed previews.

The site publishes [the v1 to v2 comparison](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/v1-to-v2.html).
Run `scripts/diagrams/compare.sh` after rendering the source diagrams to build the
comparison locally. The two snapshots preserve stable IDs for the engineer
and browser-facing app. The three v2 topology diagrams also have PNG downloads
from the [diagram gallery](https://artemsemdev.github.io/Azure-RAG-Navigator/).

The [Agent run lifecycle](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/agent-run.html)
documents the SSE terminal outcomes. The [measured waterfall](https://artemsemdev.github.io/Azure-RAG-Navigator/diagrams/query-latency.html)
uses a successful local request. [Event measurement](evidence/local-query-m8.json).
