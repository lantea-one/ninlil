#!/usr/bin/env bash
# Runs its arguments in the rootless daemon's network namespace so Testcontainers can reach
# published ports. Exits before starting the command if the namespace is not private to rootless Docker.
set -euo pipefail

# Docker's host network can be the machine's initial network namespace in some rootless setups.
# Require a non-root UID mapping and a network namespace owned by the current user namespace.
network_owner="$(lsns --raw --noheadings --type net --task "$$" --output ONS)"
user_namespace="$(stat -Lc %i /proc/self/ns/user)"
if ! awk '$1 == 0 && $2 != 0 { mapped = 1 } END { exit !mapped }' /proc/self/uid_map ||
    [[ -z "${network_owner}" || "${network_owner}" != "${user_namespace}" ]]; then
    echo "Docker-backed tests require a network namespace owned by the rootless daemon's user namespace." >&2
    exit 1
fi

exec "$@"
