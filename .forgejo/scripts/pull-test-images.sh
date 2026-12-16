#!/usr/bin/env bash
# Ensures the pinned Testcontainers images in the checkout are available on the job's Docker
# daemon. Exits nonzero if a pin cannot be read or pulled after three attempts.
set -euo pipefail

cd "$(dirname "$0")/../.."
# Multiple fixtures need the same database image. Pull once per digest before parallel fixture
# startup to avoid throttling the registry on an empty runner cache.
pin_pattern='[A-Za-z0-9][A-Za-z0-9._/-]*:[A-Za-z0-9._-]+@sha256:[0-9a-f]{64}'
pins="$(grep -rhoE --include='*.cs' --include='Dockerfile' --exclude-dir=bin --exclude-dir=obj "${pin_pattern}" src/dotnet/tests | sort -u)"
while IFS= read -r image; do
    if docker image inspect "${image}" >/dev/null 2>&1; then
        continue
    fi
    for attempt in 1 2 3; do
        if docker pull "${image}"; then
            break
        fi
        if (( attempt == 3 )); then
            exit 1
        fi
        sleep "$(( attempt * 10 ))"
    done
done <<< "${pins}"
