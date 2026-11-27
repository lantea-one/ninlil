#!/usr/bin/env bash
# Print a Docker --mount specification for a checkout directory, its target and optional readonly mode.
# In a Forgejo job container, resolve the workspace volume from the current job. On a host use the directory directly.
# Usage: checkout-mount.sh <existing-directory> <container-path> [readonly]

set -euo pipefail

directory="$(cd "${1:?checkout directory required}" && pwd -P)"
target="${2:?container path required}"
mode="${3:+,${3}}"

if [[ -z "${FORGEJO_WORKSPACE:-}" || ! -f /.dockerenv ]]; then
    printf 'type=bind,src=%s,dst=%s%s\n' "${directory}" "${target}" "${mode}"
    exit 0
fi

workspace="$(cd "${FORGEJO_WORKSPACE}" && pwd -P)"
if [[ "${directory}" != "${workspace}" && "${directory}" != "${workspace}/"* ]]; then
    echo "The requested directory is outside the Forgejo checkout: ${directory}" >&2
    exit 1
fi

# Docker resolves mount sources on the daemon. Select just the volume for this job's checkout,
# and mount only the requested subdirectory when the runner mounts a parent at /workspace.
mount="$(docker container inspect --format '{{json .Mounts}}' "${HOSTNAME}" |
    jq -er --arg root "${workspace}" '
        [.[] | select(.Type == "volume" and
          (.Destination == $root or (.Destination == "/workspace" and ($root | startswith("/workspace/")))))]
        | max_by(.Destination | length) | select(. != null) | [.Name, .Destination] | @tsv')" || {
    echo 'Cannot resolve the checkout volume of the current Forgejo job container.' >&2
    exit 1
}
IFS=$'\t' read -r volume destination <<< "${mount}"
subpath="${directory#"${destination}"}"
printf 'type=volume,src=%s,dst=%s%s%s\n' "${volume}" "${target}" "${subpath:+,volume-subpath=${subpath#/}}" "${mode}"
