#!/usr/bin/env bash
set -euo pipefail

kind=${1:?expected retrieval, smoke or full}
output=${2:?expected artifact directory}
case "$kind" in retrieval|smoke|full) ;; *) exit 2 ;; esac
mkdir -p "$output"
output=$(cd "$output" && pwd)
apphost=src/RAGNavigator.AppHost/RAGNavigator.AppHost.csproj
export ASPIRE_CLI_TELEMETRY_OPTOUT=1 RAGNAV_MODE=local
export Postgres__Persist=false Langfuse__Profile=ci
# CI pulls the models into the Ollama container. A laptop can reuse host Ollama
# (Metal on macOS) with EVAL_HOST_OLLAMA=true; the models must already be pulled.
if [[ ${EVAL_HOST_OLLAMA:-false} == true ]]; then
    export Ollama__UseContainer=false OLLAMA_ENDPOINT=${OLLAMA_ENDPOINT:-http://127.0.0.1:11434}
else
    export Ollama__UseContainer=true
fi
export MODEL_EMBEDDINGS=qwen3-embedding:0.6b MODEL_TEMPERATURE=0 AGENT_DEBUG=true
chat_model=qwen3:1.7b
export Features__LlmOps=false
if [[ "$kind" != retrieval ]]; then
    chat_model=qwen3:4b
    export Features__LlmOps=true
fi
export MODEL_CHAT_REASONING=${MODEL_CHAT_REASONING:-$chat_model}
export MODEL_CHAT_FAST=${MODEL_CHAT_FAST:-$chat_model}
export AGENT_NODE_TIMEOUT_SECONDS=150 AGENT_RUN_TIMEOUT_SECONDS=290

if [[ ${Chunking__Strategy:-} == v2-structure-tokens && -z ${Chunking__TokenizerPath:-} ]]; then
    export Chunking__TokenizerPath="$PWD/.cache/tokenizer/qwen3-embedding-0.6b.json"
    scripts/knowledge/fetch-qwen-tokenizer.sh "$Chunking__TokenizerPath"
fi

admin=$(openssl rand -hex 32)
export AGENT_API_TOKEN=$(openssl rand -hex 32)
export KNOWLEDGE_MCP_TOKEN=$(openssl rand -hex 32)
public=$(openssl rand -hex 32)
secret=$(openssl rand -hex 32)
export LANGFUSE_PUBLIC_KEY="pk-lf-$public" LANGFUSE_SECRET_KEY="sk-lf-$secret"
export LANGFUSE_MASK_SALT=$(openssl rand -hex 32)
if [[ ${GITHUB_ACTIONS:-} == true ]]; then
    for value in "$admin" "$AGENT_API_TOKEN" "$KNOWLEDGE_MCP_TOKEN" "$public" "$secret" "$LANGFUSE_MASK_SALT"; do
        printf '::add-mask::%s\n' "$value"
    done
fi

stop() {
    local status=$?
    # Keep the agent's own log whenever a run failed or recorded failed answers.
    if [[ $status -ne 0 ]] || grep -q '"errors": \[$' "$output/agentic.json" 2> /dev/null; then
        aspire logs agent --apphost "$apphost" --non-interactive > "$output/agent.log" 2>&1 || true
    fi
    aspire stop --apphost "$apphost" > /dev/null 2>&1 || true
}

env "Parameters__local-admin-key=$admin" "Parameters__local-agent-token=$AGENT_API_TOKEN" \
    "Parameters__local-mcp-token=$KNOWLEDGE_MCP_TOKEN" "Parameters__langfuse-public-key=$public" \
    "Parameters__langfuse-secret-key=$secret" "Parameters__langfuse-mask-salt=$LANGFUSE_MASK_SALT" \
    aspire run --apphost "$apphost" --detach --non-interactive > "$output/aspire-start.log" 2>&1
trap stop EXIT

resource_url() {
    local resource=$1
    aspire describe --apphost "$apphost" --format Json | jq -er --arg resource "$resource" \
        '[.resources[] | select(.displayName==$resource and .state=="Running") | .urls[] | select(.url|startswith("http")) | .url] | first // empty'
}

wait_for_url() {
    local attempt url
    for ((attempt=0; attempt<180; attempt++)); do
        if url=$(resource_url "$1") && [[ -n "$url" ]] && curl -kfS "$url$2" > /dev/null 2>&1; then
            printf '%s\n' "$url"
            return 0
        fi
        sleep 2
    done
    printf 'Timed out waiting for %s\n' "$1" >&2
    aspire logs "$1" --apphost "$apphost" --non-interactive > "$output/$1.log" 2>&1 || true
    return 1
}

printf '%s\n' 'Waiting for Knowledge and Ollama'
EVAL_KNOWLEDGE_ENDPOINT=$(wait_for_url knowledge-service /health)
if [[ $Ollama__UseContainer == true ]]; then
    OLLAMA_ENDPOINT=$(wait_for_url ollama /api/tags)
fi
export EVAL_KNOWLEDGE_ENDPOINT OLLAMA_ENDPOINT
installed=false
for ((attempt=0; attempt<180; attempt++)); do
    if curl -kfSs "$OLLAMA_ENDPOINT/api/tags" | jq -e --arg embed "$MODEL_EMBEDDINGS" --arg chat "$MODEL_CHAT_REASONING" \
        '([.models[].name] | index($embed)) != null and ([.models[].name] | index($chat)) != null' > /dev/null; then
        installed=true
        break
    fi
    sleep 2
done
if [[ "$installed" != true ]]; then printf '%s\n' 'The Ollama models are not available' >&2; exit 1; fi
printf '%s\n' 'Ingesting the repository corpus'
job=$(curl -kfSs -X POST "$EVAL_KNOWLEDGE_ENDPOINT/admin/ingestions" -H "X-Admin-Key: $admin" | jq -er '.jobId // .id')
indexed=false
# Contextual retrieval calls the chat model once per chunk, so allow a longer wait.
ingestion_attempts=$(( ${EVAL_INGESTION_TIMEOUT_SECONDS:-600} / 2 ))
for ((attempt=0; attempt<ingestion_attempts; attempt++)); do
    ingestion=$(curl -kfSs "$EVAL_KNOWLEDGE_ENDPOINT/admin/ingestions/$job" -H "X-Admin-Key: $admin")
    case $(jq -r .state <<<"$ingestion") in
        completed) jq -e '.summary.filesFailed == 0 and .summary.chunksIndexed > 0' <<<"$ingestion" > /dev/null; indexed=true; break ;;
        failed|cancelled) exit 1 ;;
    esac
    sleep 2
done
# bash 3.2 does not apply errexit to a failed [[ ]], so exit explicitly.
if [[ "$indexed" != true ]]; then printf '%s\n' 'Ingestion did not complete' >&2; exit 1; fi
reviewed=()
if [[ -n ${EVAL_REVIEWED_DATASET:-} ]]; then reviewed+=(--reviewed "$EVAL_REVIEWED_DATASET"); fi
retrieval_split=all
if [[ -n ${EVAL_REVIEWED_DATASET:-} ]]; then retrieval_split=${EVAL_SPLIT:-test}; fi
uv run --project agent --locked python -m evals.retrieval_eval --split "$retrieval_split" --output "$output/retrieval.json" ${reviewed[@]+"${reviewed[@]}"}
if [[ "$kind" != retrieval ]]; then
    LANGFUSE_HOST=$(wait_for_url langfuse /api/public/health)
    EVAL_AGENT_ENDPOINT=$(wait_for_url agent /health)
    export LANGFUSE_HOST EVAL_AGENT_ENDPOINT
    printf 'Running the %s Agentic evaluation\n' "$kind"
    profile=()
    if [[ ${EVAL_WITH_JUDGE:-false} != true ]]; then profile+=(--deterministic-only); fi
    if [[ "$kind" == smoke ]]; then profile+=(--ci-smoke); fi
    if [[ -n ${EVAL_CONCURRENCY:-} ]]; then profile+=(--concurrency "$EVAL_CONCURRENCY"); fi
    uv run --project agent --locked python -m evals.sync_dataset ${reviewed[@]+"${reviewed[@]}"}
    uv run --project agent --locked python -m evals.run_experiment --target agentic --prefix "ci-${GITHUB_RUN_ID:-local}" \
        --aspire-dev-tls --split "${EVAL_SPLIT:-test}" --output "$output/agentic.json" ${profile[@]+"${profile[@]}"} ${reviewed[@]+"${reviewed[@]}"}
    if [[ ${GITHUB_ACTIONS:-} == true ]]; then
        jq 'del(.dataset_run_id, .results[].trace_id)' "$output/agentic.json" > "$output/agentic.tmp"
        mv "$output/agentic.tmp" "$output/agentic.json"
    fi
fi
