#!/usr/bin/env bash
# Authenticate for this invocation only. The password/token is read on stdin.
set -euo pipefail

mode="${1:-}"
image="${2:-}"
username="${3:-}"
local_tag="${4:-}"
registry="${image%%/*}"
if [[ ! "$registry" =~ ^[a-z0-9][a-z0-9.-]*(:[0-9]+)?$ || "$registry" == "$image" || -z "$username" ]]; then
    echo 'Expected a registry-qualified image and username' >&2
    exit 1
fi
case "$mode" in
    push)
        [[ $# == 3 && "$image" =~ ^[a-z0-9./:_-]+:v[0-9]+\.[0-9]+\.[0-9]+$ ]] ||
            { echo 'Expected a versioned image tag' >&2; exit 1; }
        ;;
    pull)
        [[ $# == 4 && "$image" =~ ^[a-z0-9./:_-]+@sha256:[0-9a-f]{64}$ && "$local_tag" =~ ^figvam-server:v[0-9]+\.[0-9]+\.[0-9]+$ ]] ||
            { echo 'Expected an immutable image digest and local version tag' >&2; exit 1; }
        ;;
    *) echo 'Expected push or pull' >&2; exit 1 ;;
esac

umask 077
config=$(mktemp -d)
trap 'rm -rf -- "$config"' EXIT
trap 'exit 143' TERM HUP
trap 'exit 130' INT
# An explicit auth entry prevents Docker from auto-selecting a machine-wide credential helper.
printf '{"auths":{"%s":{}}}\n' "$registry" > "$config/config.json"
docker --config "$config" login "$registry" --username "$username" --password-stdin >&2

if [[ "$mode" == push ]]; then
    docker --config "$config" push "$image" | tee "$config/push.log" >&2
    digest=$(awk '$2 == "digest:" { print $3 }' "$config/push.log")
    [[ "$digest" =~ ^sha256:[0-9a-f]{64}$ ]] ||
        { echo 'Registry did not report a single valid manifest digest' >&2; exit 1; }
    printf '%s@%s\n' "${image%:*}" "$digest"
else
    docker --config "$config" pull "$image"
    docker image tag "$image" "$local_tag"
fi
