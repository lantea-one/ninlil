#!/usr/bin/env bash
# Check the DNS benchmark's deterministic lists and query batches without Docker.
# Run from anywhere. Exit nonzero if a fixture has the wrong names, size or format.
set -euo pipefail

fixtures="$(cd "$(dirname "$0")/../../../src/script/benchmark/alternatives/fixtures" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
"$fixtures/make-blocklist.sh" "$work"
cd "$work"
[[ "$(sort -u domains.txt | wc -l)" == 100000 ]]
[[ "$(head -1 domains.txt)" == b000000.block.bench.test ]]
[[ "$(tail -1 domains.txt)" == b099999.block.bench.test ]]
awk '{print "0.0.0.0", $1}' domains.txt | cmp - hosts.txt
"$fixtures/make-queries.sh" S3 | cmp - <(awk '{print $1, "A"}' domains.txt)

"$fixtures/make-queries.sh" S1 first > warm
[[ "$(sort -u warm | wc -l)" == 1000 ]]
for mode in S4 S5; do
    "$fixtures/make-queries.sh" "$mode" first | cmp - warm
done
for step in first second; do
    "$fixtures/make-queries.sh" S2 "$step" 500
done > misses
[[ "$(sort -u misses | wc -l)" == 1000 ]]
[[ "$(grep -cE '\.miss\.bench\.test A$' misses)" == 1000 ]]
echo 'Benchmark fixture checks passed.'
