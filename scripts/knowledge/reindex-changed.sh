#!/usr/bin/env bash
# Queue a local corpus refresh only when the indexed commit no longer matches the corpus.
set -euo pipefail

repo_root=$(git rev-parse --show-toplevel)
cd "$repo_root"

endpoint=${KNOWLEDGE_ENDPOINT:?Set KNOWLEDGE_ENDPOINT to the local Knowledge Service address}
admin_key=${ADMIN_API_KEY:?Set ADMIN_API_KEY to the local ingestion key}
if [[ ! "$endpoint" =~ ^http://127\.0\.0\.1:[0-9]+/?$ ]]; then
    echo "Expected a Knowledge Service URL on 127.0.0.1." >&2
    exit 2
fi
if [[ "$admin_key" == *$'\n'* || "$admin_key" == *$'\r'* || "$admin_key" == *'"'* || "$admin_key" == *'\'* ]]; then
    echo "The ingestion key has unsupported characters." >&2
    exit 2
fi
endpoint=${endpoint%/}
stamp=$(git rev-parse --git-path rag-navigator-indexed-commit)
current=$(git rev-parse HEAD)
paths=(sample-data docs/architecture)
if ! git diff --quiet HEAD -- "${paths[@]}" ||
    [[ -n $(git ls-files --others --exclude-standard -- "${paths[@]}") ]]; then
    echo "Index a clean corpus checkout so the commit matches its contents." >&2
    exit 2
fi

if [[ -f "$stamp" ]]; then
    previous=$(cat "$stamp")
    if git cat-file -e "$previous^{commit}" 2>/dev/null && git diff --quiet "$previous" "$current" -- "${paths[@]}"; then
        printf '%s\n' "$current" > "$stamp"
        echo "No corpus changes since the last indexed commit."
        exit 0
    fi
fi

request() {
    printf 'header = "X-Admin-Key: %s"\n' "$admin_key" |
        curl --config - --fail --silent --show-error --max-time 15 "$@"
}

job_id=$(request --request POST "$endpoint/admin/ingestions" | jq -er '.id | select(test("^[0-9a-fA-F-]{36}$"))')
for ((attempt=0; attempt<300; attempt++)); do
    job=$(request "$endpoint/admin/ingestions/$job_id")
    case $(jq -er '.state' <<<"$job") in
        completed)
            if jq -e '.summary.filesFailed == 0' >/dev/null <<<"$job"; then
                printf '%s\n' "$current" > "$stamp"
                jq '.summary' <<<"$job"
                exit 0
            fi
            echo "Some files failed. The indexed commit was not advanced." >&2
            exit 1
            ;;
        failed|cancelled)
            echo "Ingestion did not complete successfully." >&2
            exit 1
            ;;
        queued|running) sleep 2 ;;
        *) echo "Unexpected ingestion status." >&2; exit 1 ;;
    esac
done
echo "Timed out waiting for ingestion job $job_id." >&2
exit 1
