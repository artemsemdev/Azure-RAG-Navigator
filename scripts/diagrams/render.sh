#!/usr/bin/env bash
# Validates and renders every Archify diagram source in docs/diagrams/src.
#
#   scripts/diagrams/render.sh                  validate + render HTML, check SVG previews exist
#   scripts/diagrams/render.sh --export-svg     also (re)export SVG previews to docs/diagrams/svg
#   scripts/diagrams/render.sh <name> [...]     only the named diagrams (file name without .<type>.json)
#
# Sources are named <name>.<type>.json, where <type> is one of the Archify diagram types.
# Rendered HTML goes to docs/diagrams/html (git-ignored); SVG previews are committed.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
SRC_DIR="docs/diagrams/src"
HTML_DIR="docs/diagrams/html"
SVG_DIR="docs/diagrams/svg"
ARCHIFY="$ROOT/.cache/archify/archify"
TYPES="architecture workflow sequence dataflow lifecycle erd class tree timeline waterfall"
SVG_THEME="${DIAGRAM_SVG_THEME:-auto}"

export ARCHIFY_UPDATE_CHECK_DISABLED=1
export ARCHIFY_UPDATE_NOTICE_DISABLED=1

export_svg=false
names=()
for arg in "$@"; do
  case "$arg" in
    --export-svg) export_svg=true ;;
    -h|--help) sed -n '2,10p' "$0"; exit 0 ;;
    *) names+=("$arg") ;;
  esac
done

cd "$ROOT"
"$ROOT/scripts/diagrams/install-archify.sh" >/dev/null
mkdir -p "$HTML_DIR" "$SVG_DIR"

json_field() { # json_field <file> <dotted.path> <default>
  node -e 'const o=require(process.argv[1]);const v=process.argv[2].split(".").reduce((a,k)=>a&&a[k],o);process.stdout.write(v===undefined?process.argv[3]:String(v))' \
    "$ROOT/$1" "$2" "$3"
}

shopt -s nullglob
sources=("$SRC_DIR"/*.json)
if [[ ${#sources[@]} -eq 0 ]]; then
  echo "No diagram sources in $SRC_DIR"
  exit 0
fi

failed=0
rendered=0
for src in "${sources[@]}"; do
  file="$(basename "$src" .json)"
  name="${file%.*}"
  type="${file##*.}"

  if [[ ${#names[@]} -gt 0 ]] && [[ ! " ${names[*]} " =~ " $name " ]]; then
    continue
  fi
  if [[ " $TYPES " != *" $type "* ]] || [[ "$name" == "$type" ]]; then
    echo "✗ $src: name must be <name>.<type>.json with type in: $TYPES" >&2
    failed=1; continue
  fi

  expected_output="$HTML_DIR/$name.html"
  output="$(json_field "$src" meta.output "")"
  if [[ "$output" != "$expected_output" ]]; then
    echo "✗ $src: meta.output must be \"$expected_output\" (found \"$output\")" >&2
    failed=1; continue
  fi
  quality="$(json_field "$src" meta.quality_profile showcase)"

  # Archify refuses to overwrite evidence files from an earlier run, so start clean.
  rm -f "$HTML_DIR/$name.html" "$HTML_DIR/$name".*.json

  receipt="$(node "$ARCHIFY/bin/archify.mjs" finalize "$type" "$src" "$expected_output" --quality "$quality" --json 2>&1 || true)"
  status="$(printf '%s' "$receipt" | node -e 'let s="";process.stdin.on("data",d=>s+=d).on("end",()=>{try{const r=JSON.parse(s.slice(s.indexOf("{")));process.stdout.write(r.status||"error")}catch{process.stdout.write("error")}})')"

  if [[ "$status" != "pass" ]]; then
    echo "✗ $name ($type): finalize $status" >&2
    printf '%s\n' "$receipt" | node -e 'let s="";process.stdin.on("data",d=>s+=d).on("end",()=>{try{const r=JSON.parse(s.slice(s.indexOf("{")));console.error(JSON.stringify({gates:r.gates,diagnostics:r.diagnostics},null,2))}catch{console.error(s)}})' || true
    failed=1; continue
  fi

  if $export_svg; then
    # export-svg refuses to overwrite, so export to a temp file and move it into place.
    tmp_svg="$(mktemp -d)/$name.svg"
    if ! node "$ARCHIFY/bin/export-svg.mjs" "$expected_output" "$tmp_svg" "$SVG_THEME" >/dev/null; then
      echo "✗ $name ($type): SVG export failed" >&2
      failed=1; continue
    fi
    mv "$tmp_svg" "$SVG_DIR/$name.svg"
  fi
  echo "✓ $name ($type, $quality)"
  rendered=$((rendered + 1))
done

# Every source needs a committed SVG preview, and every preview needs a source.
for src in "${sources[@]}"; do
  file="$(basename "$src" .json)"; name="${file%.*}"
  if [[ ! -f "$SVG_DIR/$name.svg" ]]; then
    echo "✗ $SVG_DIR/$name.svg is missing; run scripts/diagrams/render.sh --export-svg $name" >&2
    failed=1
  fi
done
for svg in "$SVG_DIR"/*.svg; do
  name="$(basename "$svg" .svg)"
  matches=("$SRC_DIR/$name".*.json)
  if [[ ${#matches[@]} -eq 0 ]]; then
    echo "✗ $svg has no source in $SRC_DIR" >&2
    failed=1
  fi
done

echo "Rendered $rendered diagram(s) to $HTML_DIR"
exit "$failed"
