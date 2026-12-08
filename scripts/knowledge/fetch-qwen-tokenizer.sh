#!/usr/bin/env bash
# Fetch the tokenizer data file for the pinned Qwen3 embedding model.
set -euo pipefail

destination=${1:?Usage: fetch-qwen-tokenizer.sh /path/to/tokenizer.json}
revision=97b0c614be4d77ee51c0cef4e5f07c00f9eb65b3
checksum=def76fb086971c7867b829c23a26261e38d9d74e02139253b38aeb9df8b4b50a
verify() {
    [[ $(shasum -a 256 "$1" | awk '{ print $1 }') == "$checksum" ]]
}

if [[ -e "$destination" ]]; then
    verify "$destination" || { echo "Existing tokenizer has a different checksum." >&2; exit 1; }
    exit 0
fi
mkdir -p "$(dirname "$destination")"
temporary=$(mktemp "$destination.XXXXXX")
trap 'rm -f -- "$temporary"' EXIT
curl --fail --silent --show-error --location \
    "https://huggingface.co/Qwen/Qwen3-Embedding-0.6B/resolve/$revision/tokenizer.json" -o "$temporary"
verify "$temporary" || { echo "Tokenization file failed checksum validation." >&2; exit 1; }
mv "$temporary" "$destination"
