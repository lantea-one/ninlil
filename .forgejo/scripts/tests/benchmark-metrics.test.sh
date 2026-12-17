#!/usr/bin/env bash
# Exercises benchmark metrics against synthetic dnsperf 2.10 output.
# Run from any directory with Python 3. Prints test results and exits nonzero on a failure.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
python3 -B - "${root}/src/script/benchmark/alternatives/metrics.py" <<'PY'
import runpy
import sys
import unittest
from pathlib import Path


module_path = Path(sys.argv.pop())


def dnsperf(sent, completed, codes):
    return f"""Statistics:

  Queries sent:         {sent}
  Queries completed:    {completed} (99.00%)
  Queries lost:         {sent - completed} (1.00%)

  Response codes:       {codes}
  Queries per second:   99.000000
"""


class BenchmarkMetricsTests(unittest.TestCase):
    """Checks the counts, deadlines and percentiles reported by the benchmark runner."""

    def setUp(self):
        self.assertTrue(module_path.is_file(), "The benchmark must provide a metrics parser.")
        functions = runpy.run_path(str(module_path))
        self.parse = functions["parse"]
        self.summarize = functions["summarize"]

    def test_one_percent_loss_is_sustainable(self):
        result = self.parse(dnsperf(100, 99, "NOERROR 99 (100.00%)"), 100, 1, "NOERROR", False)
        self.assertTrue(result["sustained"])
        self.assertEqual(result["lost"], 1)
        self.assertEqual(result["correct"], 99)
        self.assertEqual(result["actual_qps"], 99)
        self.assertEqual(result["response_codes"], {"NOERROR": 99})

    def test_incomplete_offered_load_is_unsustainable(self):
        result = self.parse(dnsperf(98, 98, "NOERROR 98 (100.00%)"), 100, 1, "NOERROR", False)
        self.assertFalse(result["sustained"])

    def test_excess_loss_is_unsustainable(self):
        result = self.parse(dnsperf(110, 108, "NOERROR 108 (100.00%)"), 100, 1, "NOERROR", False)
        self.assertFalse(result["sustained"])

    def test_unexpected_response_code_is_unsustainable(self):
        output = dnsperf(100, 100, "NXDOMAIN 99 (99.00%), SERVFAIL 1 (1.00%)")
        result = self.parse(output, 100, 1, "NXDOMAIN", False)
        self.assertFalse(result["sustained"])
        self.assertEqual(result["response_codes"], {"NXDOMAIN": 99, "SERVFAIL": 1})

    def test_all_queries_lost_is_unsustainable(self):
        output = dnsperf(100, 0, "").replace("  Response codes:       \n", "")
        output = output.replace("99.000000", "0.000000")
        result = self.parse(output, 100, 1, "NOERROR", False)
        self.assertFalse(result["sustained"])
        self.assertEqual(result["correct"], 0)

    def test_zero_sent_is_rejected(self):
        with self.assertRaises(ValueError):
            self.parse(dnsperf(0, 0, ""), 100, 1, "NOERROR", False)

    def test_invalid_counts_are_rejected(self):
        output = dnsperf(100, 100, "NOERROR 99 (100.00%)")
        with self.assertRaises(ValueError):
            self.parse(output, 100, 1, "NOERROR", False)
        with self.assertRaises(ValueError):
            self.parse(output.replace("Queries sent:         100", "Queries sent:         -100"),
                       100, 1, "NOERROR", False)

    def test_verbose_percentiles_use_nearest_rank(self):
        # Reverse the samples to ensure the parser ranks by latency.
        samples = "".join(f"> NXDOMAIN b{i}.block.bench.test A {i / 1000:.6f}\n"
                          for i in range(100, 0, -1))
        output = samples + dnsperf(100, 100, "NXDOMAIN 100 (100.00%)")
        result = self.parse(output, 100, 1, "NXDOMAIN", True)
        self.assertAlmostEqual(result["p50_ms"], 50)
        self.assertAlmostEqual(result["p99_ms"], 99)
        with self.assertRaises(ValueError):
            self.parse(output.split("\n", 1)[1], 100, 1, "NXDOMAIN", True)

    def test_summary_reports_the_median_and_spread(self):
        repetitions = [
            {
                "steps": [
                    {"sustained": True, "rate_qps": rate},
                    {"sustained": False, "rate_qps": 500},
                ],
                "latency": {"sustained": True, "p50_ms": p50, "p99_ms": p99},
                "peak_rss_kib": rss,
            }
            for rate, p50, p99, rss in [(300, 1, 8, 2048), (100, 3, 4, 4096), (200, 2, 6, 1024)]
        ]
        self.assertEqual(self.summarize(repetitions), {
            "highest_sustained_qps": {"median": 200, "min": 100, "max": 300},
            "p50_ms": {"median": 2, "min": 1, "max": 3},
            "p99_ms": {"median": 6, "min": 4, "max": 8},
            "peak_rss_kib": {"median": 2048, "min": 1024, "max": 4096},
        })
        repetitions[0]["latency"]["sustained"] = False
        with self.assertRaises(ValueError):
            self.summarize(repetitions)


unittest.main()
PY
