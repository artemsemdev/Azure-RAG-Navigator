#!/usr/bin/env bash
# Generate the versioned architecture comparison for the Pages site.
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/../.."
scripts/diagrams/install-archify.sh >/dev/null
mkdir -p docs/diagrams/html
node .cache/archify/archify/bin/archify.mjs compare architecture \
  docs/diagrams/src/system-context-v1.architecture.json \
  docs/diagrams/src/containers.architecture.json \
  docs/diagrams/html/v1-to-v2.html --quality showcase --json
