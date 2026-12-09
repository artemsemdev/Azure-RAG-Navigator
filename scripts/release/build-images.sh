#!/usr/bin/env bash
set -euo pipefail

tag=${1:?expected a local image tag}
[[ $tag =~ ^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$ ]]
repo=$(cd "$(dirname "$0")/../.." && pwd)
cd "$repo"
revision=$(git rev-parse HEAD)
docker_platform=${CONTAINER_PLATFORM:-linux/amd64}
case "$docker_platform" in
    linux/amd64) dotnet_arch=x64 ;;
    linux/arm64) dotnet_arch=arm64 ;;
    *) printf 'Unsupported image platform %s\n' "$docker_platform" >&2; exit 2 ;;
esac

for service in Web Knowledge.Service; do
    dotnet publish "src/$service" -c Release --os linux --arch "$dotnet_arch" /t:PublishContainer \
        "-p:ContainerImageTag=$tag"
done
docker build --platform "$docker_platform" --label "org.opencontainers.image.revision=$revision" \
    --label org.opencontainers.image.source=https://github.com/artemsemdev/Azure-RAG-Navigator \
    -t "ragnavigator-agent:$tag" agent
