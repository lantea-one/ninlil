#!/usr/bin/env bash
# Check the DNS benchmark storage and sharing matrix with synthetic replies and counters.
# Run from any directory with Python 3. No Docker daemon or network is needed.
set -euo pipefail
cd "$(dirname "$0")/../../../src/script/benchmark/alternatives"
python3 -B - <<'PY'
import unittest
from threading import Barrier
from unittest.mock import Mock, patch

from pair import forwarded, rate_limit, verify_connections
from runner import CONFIGS, Lab, main


class PairTests(unittest.TestCase):
    """Exercise the configuration guardrails and distinguish drops from transport loss."""

    def test_profiles_keep_the_base_storage_and_credentials_out_of_commands(self):
        self.assertEqual(len(CONFIGS), 6)
        for base, db in (("N-SQLite", None), ("N-PG", "postgres"), ("N-TS", "timescaledb")):
            for suffix in ("", "+V"):
                lab = Lab("ninlil", base + suffix)
                self.assertEqual(lab.database, db)
                with patch("runner.subprocess.run"):
                    lab.compose("config", "-q")
                command, = lab.commands
                self.assertEqual("--profile valkey" in command, bool(suffix))
                self.assertEqual(bool(lab.env["BENCH_VALKEY_CONNECTION"]), bool(suffix))
                if suffix:
                    self.assertNotIn(lab.env["BENCH_VALKEY_PASSWORD"], command)
                if db:
                    self.assertIn("--profile " + db, command)
                    self.assertNotIn(lab.env["BENCH_DATABASE_PASSWORD"], command)

    def test_s6_rejects_an_ineligible_configuration_before_docker(self):
        for target in (["ninlil"], ["ninlil", "--config", "N-TS+V"], ["pihole"]):
            with patch("sys.argv", ["runner.py", *target, "S6"]), patch("sys.stderr"), \
                 patch("runner.subprocess.run") as run, self.assertRaises(SystemExit) as error:
                main()
            self.assertEqual(error.exception.code, 2)
            run.assert_not_called()

    @patch("pair.time.sleep")
    def test_both_nodes_must_connect_to_valkey(self, _sleep):
        lab = Mock()
        lab.compose.return_value = "addr=172.29.91.10:30304"
        with self.assertRaises(RuntimeError):
            verify_connections(lab, ["172.29.91.10", "172.29.91.11"])

    @patch("pair.parse", side_effect=[{"correct": 1000}, {"correct": 1000}])
    def test_peer_count_excludes_warmup(self, _parse):
        lab = Mock(ip="A", peer="B", port="53")
        lab.next_count.side_effect = [7, 1007, 1011]
        result = forwarded(lab)
        self.assertEqual(result["a"]["upstream_queries"], 1000)
        self.assertEqual(result["b"]["upstream_queries"], 4)
        _, first, second = lab.load.call_args_list
        self.assertEqual((first.args[2], second.args[2]), ("A", "B"))
        self.assertEqual(first.args[3:], second.args[3:])

    @patch("pair.time.sleep")
    def test_combined_load_uses_both_nodes_and_verifies_the_cause_of_packet_loss(self, _sleep):
        lab = Mock(ip="A", peer="B", port="53", ids={"ninlil": "one", "peer": "two"})
        both = Barrier(2, timeout=3)

        def traffic(command, *args):
            if command == "dnsperf":
                self.assertEqual(args[args.index("-Q") + 1], "60")
                both.wait()
                return "simulated replies"

        lab.load.side_effect = traffic
        sample = dict(sent=600, completed=550, correct=550, lost=50)
        with patch("pair.parse", return_value=sample):
            lab.run.return_value = "token budget exhausted.\n" * 50
            self.assertEqual(rate_limit(lab)["limited_share"], 100 / 1200)
            lab.run.return_value = ""
            with self.assertRaises(RuntimeError):
                rate_limit(lab)


unittest.main()
PY
