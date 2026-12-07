#!/usr/bin/env bash
# Installs the pinned Archify release into .cache/archify and verifies its commit.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
# shellcheck source=archify.lock
source "$ROOT/scripts/diagrams/archify.lock"
DEST="$ROOT/.cache/archify"

if [[ -d "$DEST/.git" ]] && [[ "$(git -C "$DEST" rev-parse HEAD)" == "$ARCHIFY_COMMIT" ]]; then
  echo "Archify $ARCHIFY_REF already installed at $DEST"
  exit 0
fi

rm -rf "$DEST"
mkdir -p "$(dirname "$DEST")"
# Fetch the exact pinned commit (not the tag), so a moved tag cannot change what runs.
git init --quiet "$DEST"
git -C "$DEST" remote add origin "$ARCHIFY_REPO"
git -C "$DEST" fetch --quiet --depth 1 origin "$ARCHIFY_COMMIT"
git -C "$DEST" -c advice.detachedHead=false checkout --quiet FETCH_HEAD

ACTUAL="$(git -C "$DEST" rev-parse HEAD)"
if [[ "$ACTUAL" != "$ARCHIFY_COMMIT" ]]; then
  echo "Archify commit mismatch: expected $ARCHIFY_COMMIT, got $ACTUAL" >&2
  rm -rf "$DEST"
  exit 1
fi

node "$DEST/archify/bin/archify.mjs" doctor >/dev/null
echo "Installed Archify $ARCHIFY_REF ($ARCHIFY_COMMIT)"
