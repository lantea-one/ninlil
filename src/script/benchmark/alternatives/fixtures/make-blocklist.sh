#!/usr/bin/env bash
# Write the same 100,000 synthetic domains in plain and hosts format to the given directory.
set -euo pipefail
cd "${1:?Provide the blocklist directory}"
LC_ALL=C awk 'BEGIN {for (i=0; i<100000; i++) printf "b%06d.block.bench.test\n", i}' > domains.txt
awk '{print "0.0.0.0", $1}' domains.txt > hosts.txt
