#!/usr/bin/env bash
# Write dnsperf input to stdout. S2 takes a distinct batch ID and a query count so
# neither another rate step nor another repetition can reuse a forwarded answer.
set -euo pipefail
export LC_ALL=C
case "${1:?Provide a scenario}" in
    S1|S4|S5) awk -v batch="${2:-0}" 'BEGIN {for (i=0; i<1000; i++) printf "h%s-%04d.hit.bench.test A\n", batch, i}' ;;
    S2) awk -v batch="${2:?Provide a batch ID}" -v count="${3:?Provide a query count}" \
            'BEGIN {for (i=0; i<count; i++) printf "m%s-%d.miss.bench.test A\n", batch, i}' ;;
    S3) awk 'BEGIN {for (i=0; i<100000; i++) printf "b%06d.block.bench.test A\n", i}' ;;
    *) echo 'Expected S1, S2, S3, S4 or S5.' >&2; exit 2 ;;
esac
