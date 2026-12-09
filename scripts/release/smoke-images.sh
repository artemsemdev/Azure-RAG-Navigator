#!/usr/bin/env bash
set -euo pipefail

export WEB_IMAGE=${1:?expected a Web image reference}
export AGENT_IMAGE=${2:?expected an Agent image reference}
export KNOWLEDGE_IMAGE=${3:?expected a Knowledge image reference}
export SMOKE_AGENT_TOKEN=$(openssl rand -hex 32)
if [[ ${GITHUB_ACTIONS:-false} == true ]]; then
    printf '::add-mask::%s\n' "$SMOKE_AGENT_TOKEN"
fi

project="ragnav-release-smoke-$$"
compose=(docker compose --project-name "$project" -f "$(dirname "$0")/compose.yml")
cleanup() {
    local status=$?
    if (( status != 0 )); then
        "${compose[@]}" logs --no-color web agent knowledge >&2 || true
    fi
    "${compose[@]}" down -v --remove-orphans >&2 || true
}
trap cleanup EXIT
for image in "$WEB_IMAGE" "$AGENT_IMAGE" "$KNOWLEDGE_IMAGE"; do
    user=$(docker image inspect --format '{{.Config.User}}' "$image")
    [[ $user =~ ^[1-9][0-9]*(:[0-9]+)?$ ]] || { printf 'Expected numeric non-root user for %s\n' "$image" >&2; exit 1; }
done
"${compose[@]}" up -d --wait --wait-timeout 60 knowledge agent web
"${compose[@]}" run --rm --no-deps probe
