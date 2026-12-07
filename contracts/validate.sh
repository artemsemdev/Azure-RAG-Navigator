#!/usr/bin/env bash
# Validates the cross-service contracts:
#   1. every *.schema.json is a valid JSON Schema 2020-12 document;
#   2. every example in examples/<schema>/ validates against <schema>.schema.json;
#   3. every example in examples/invalid/<schema>/ is REJECTED by <schema>.schema.json;
#   4. every *.openapi.yaml document passes Spectral.
#
# Requires check-jsonschema (pipx install check-jsonschema) and Node.js (for npx).
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")"
CHECK="${CHECK_JSONSCHEMA:-check-jsonschema}"
SPECTRAL_VERSION="6.17.1"
failed=0

if ! command -v "$CHECK" >/dev/null; then
  echo "check-jsonschema not found; install it with: pipx install check-jsonschema" >&2
  exit 2
fi

echo "→ schemas"
# shellcheck disable=SC2046 # schema paths contain no spaces
"$CHECK" --check-metaschema $(find . -name '*.schema.json' -not -path './examples/*' | sort) >/dev/null || failed=1

# Nested relative $refs resolve correctly only from an absolute base URI.
BASE_URI="file://${PWD// /%20}"
check() { # check <schema> <instance>
  "$CHECK" --base-uri "$BASE_URI/$1" --schemafile "$1" "$2"
}

validate_dir() { # validate_dir <examples root> <expect: valid|invalid>
  local dir="$1" expect="$2" rel schema example example_dir output
  while IFS= read -r example_dir; do
    rel="${example_dir#"$dir"/}"
    schema="$rel.schema.json"
    if [[ ! -f "$schema" ]]; then
      echo "✗ $example_dir: no schema at contracts/$schema" >&2; failed=1; continue
    fi
    for example in "$example_dir"/*.json; do
      if output="$(check "$schema" "$example" 2>&1)"; then
        [[ "$expect" == valid ]] || { echo "✗ $example: expected rejection by $schema" >&2; failed=1; }
      elif [[ "$expect" == valid ]]; then
        echo "✗ $example: does not match $schema" >&2; echo "$output" >&2; failed=1
      elif [[ "$output" != *"Schema validation errors were encountered"* ]]; then
        # A rejected example must fail validation, not schema loading or $ref resolution.
        echo "✗ $example: rejected for the wrong reason" >&2; echo "$output" >&2; failed=1
      fi
    done
  done < <(find "$dir" -name '*.json' -not -path "examples/invalid/*" -exec dirname {} \; | sort -u)
}

echo "→ examples"
validate_dir examples valid
echo "→ invalid examples"
validate_dir examples/invalid invalid

for api in *.openapi.yaml; do
  [[ -f "$api" ]] || continue
  echo "→ $api"
  npx --yes "@stoplight/spectral-cli@$SPECTRAL_VERSION" lint "$api" \
    --ruleset .spectral.yaml --fail-severity warn --quiet || failed=1
done

if [[ "$failed" -ne 0 ]]; then
  echo "Contract validation failed." >&2
  exit 1
fi
echo "Contracts OK."
