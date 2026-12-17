#!/usr/bin/env bash
# Exercise benchmark target selection and DNS answer checks with synthetic dig replies.
# Run from anywhere with Python 3. No containers or network access are needed.
set -euo pipefail
cd "$(dirname "$0")/../../../src/script/benchmark/alternatives"
python3 -B - <<'PY'
import unittest
from unittest.mock import Mock, patch

from runner import Lab, check_reply, main, repetition


class TargetTests(unittest.TestCase):
    """Ensure each target uses its own configuration and block response."""

    def test_compose_isolates_the_selected_target(self):
        for target in ("adguardhome", "pihole", "technitium"):
            lab = Lab(target, None)
            with patch.object(lab, "run") as run:
                lab.compose("up", "-d", target)
                run.assert_called_once_with(
                    "docker", "compose", "-p", lab.project, "-f", "compose.yaml",
                    "-f", f"targets/{target}/compose.yaml", "up", "-d", target, timeout=120
                )

    def test_alternative_rejects_storage_option_before_start(self):
        with patch("sys.argv", ["runner.py", "pihole", "--config", "N-PG"]), \
             patch("sys.stderr"), self.assertRaises(SystemExit) as error:
            main()
        self.assertEqual(error.exception.code, 2)

    def test_warmup_populates_the_udp_cache_before_checking_the_measured_transport(self):
        for scenario, transport, port in (("S4", "+tcp", "53"), ("S5", "+tls", "853")):
            lab = Mock(target="ninlil", ip="192.0.2.1", port="53", dot="853")
            lab.load.side_effect = [
                "", "warm statistics",
                ";; status: NOERROR, id: 7\nhbatch-0000.hit.bench.test. 300 IN A 192.0.2.77",
            ]
            lab.next_count.side_effect = StopIteration
            with patch("runner.parse", return_value={"correct": 1000}), self.assertRaises(StopIteration):
                repetition(lab, scenario, "batch", False)
            generate, warm, check = lab.load.call_args_list
            self.assertEqual(generate.args[-2:], (scenario, "batch"))
            self.assertEqual(warm.args[:7], ("dnsperf", "-s", lab.ip, "-p", "53", "-m", "udp"))
            self.assertEqual(check.args[2:5], ("-p", port, transport))
            self.assertEqual(check.args[-2], "hbatch-0000.hit.bench.test.")

    def test_blocked_reply_must_match_the_target(self):
        for target, code, address in (
            ("ninlil", "NXDOMAIN", None),
            ("technitium", "NXDOMAIN", None),
            ("pihole", "NOERROR", "0.0.0.0"),
            ("adguardhome", "NOERROR", "0.0.0.0"),
        ):
            lab = Mock(target=target, ip="192.0.2.1")
            reply = f";; status: {code}, id: 123"
            if address:
                reply += f"\nb000000.block.bench.test. 10 IN A {address}"
            lab.load.return_value = reply
            self.assertEqual(check_reply(lab, "S3", "udp", "53", "batch")["rcode"], code)
            with self.assertRaises(RuntimeError):
                check_reply(lab, "S2", "udp", "53", "batch")
            lab.load.return_value = ";; status: NOERROR, id: 123\nb000000.block.bench.test. 10 IN A 192.0.2.77"
            with self.assertRaises(RuntimeError):
                check_reply(lab, "S3", "udp", "53", "batch")


unittest.main()
PY
