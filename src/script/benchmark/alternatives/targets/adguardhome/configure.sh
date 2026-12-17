#!/usr/bin/env bash
# The image reads its settings on startup. From the load generator, wait for the
# first and last subscribed names on TARGET_IP:DNS_PORT or fail before warm-up.
set -euo pipefail

blocked() {
    dig @"${TARGET_IP:?}" -p "${DNS_PORT:?}" +time=2 +tries=1 +short "$1.block.bench.test." A \
        | grep -Fxq '0.0.0.0'
}

deadline=$((SECONDS + 90))
until blocked b000000 && blocked b099999; do
    if ((SECONDS >= deadline)); then
        echo 'AdGuard Home has not applied the synthetic domain list.' >&2
        exit 1
    fi
    sleep 1
done
