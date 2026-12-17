#!/usr/bin/env bash
# Run the Docker DNS benchmark for a target, optional configuration and scenarios.
# See --help for the scale options. The runner prints the path of the resulting JSON file.
set -euo pipefail
cd "$(dirname "$0")"
exec python3 -B runner.py "$@"
