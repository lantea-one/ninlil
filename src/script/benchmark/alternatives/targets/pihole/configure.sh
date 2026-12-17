#!/usr/bin/env bash
# Wait for Pi-hole's first import at TARGET_IP and DNS_PORT on the benchmark network.
# Exit nonzero with a diagnostic unless both ends of the synthetic list are blocked.
set -euo pipefail

blocked() {
    local answer
    answer="$(dig @"${TARGET_IP:?}" -p "${DNS_PORT:?}" +tries=1 +time=2 +short "$1." A)" || return 1
    [[ "$answer" == 0.0.0.0 ]]
}

deadline=$((SECONDS + 120))
until blocked b000000.block.bench.test && blocked b099999.block.bench.test; do
    if ((SECONDS >= deadline)); then
        echo "Pi-hole did not apply the benchmark block list within two minutes." >&2
        exit 1
    fi
    sleep 1
done
