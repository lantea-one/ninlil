#!/usr/bin/env bash
# Exercise the benchmark rewrite probe with a fake clock, DNS replies and API.
# Run from any directory with Python 3. Prints test results and needs no sockets.
set -euo pipefail
cd "$(dirname "$0")/../../../src/script/benchmark/alternatives"
python3 -B - <<'PY'
import importlib.util
import unittest
from datetime import datetime, timedelta, timezone
from unittest.mock import Mock, call, patch

spec = importlib.util.find_spec("targets.ninlil.propagation")
if spec is not None:
    from targets.ninlil import propagation


class RewritePropagationTests(unittest.TestCase):
    """Checks that the probe times a change from an established peer answer."""

    def setUp(self):
        self.assertIsNotNone(spec, "The harness must provide a rewrite propagation probe.")

    def test_reads_old_answer_before_writing_and_times_first_new_reply(self):
        api = Mock()
        dns = Mock(side_effect=["192.0.2.90", "192.0.2.90", "192.0.2.91"])
        trace = Mock()
        trace.attach_mock(api, "api")
        trace.attach_mock(dns, "dns")
        with patch.object(propagation.time, "monotonic", side_effect=[10.0, 10.25, 10.5]), \
             patch.object(propagation.time, "sleep") as sleep:
            delay = propagation.measure(api, dns, "/dns-rewrites/id", "rewrite.bench.test",
                                        "192.0.2.90", "192.0.2.91")
        self.assertEqual(delay, 500)
        self.assertEqual(trace.mock_calls, [
            call.api.ensure_session(),
            call.dns(),
            call.api.request("PUT", "/dns-rewrites/id",
                             {"domain": "rewrite.bench.test", "target": "192.0.2.91"}),
            call.dns(),
            call.dns(),
        ])
        sleep.assert_called_once_with(propagation.FAST_POLL_SECONDS)

    def test_rejects_unexpected_baseline_without_overwriting_it(self):
        api = Mock()
        with self.assertRaisesRegex(RuntimeError, "expected previous answer 192.0.2.90"):
            propagation.measure(api, lambda: "192.0.2.91", "/dns-rewrites/id", "rewrite.bench.test",
                                "192.0.2.90", "192.0.2.91")
        api.request.assert_not_called()

    def test_timeout_reports_the_expected_address(self):
        with patch.object(propagation.time, "monotonic", return_value=70.0):
            with self.assertRaisesRegex(RuntimeError, "192.0.2.91 within 70 s"):
                propagation.wait_for_address(lambda: "192.0.2.90", "192.0.2.91", 0.0)

    def test_refreshes_expiring_session_without_repeating_login(self):
        api = propagation.RewriteApi("192.0.2.1", "443")
        fresh = datetime.now(timezone.utc) + timedelta(minutes=15)
        with patch.object(api, "request", return_value={
            "accessToken": "new-access", "refreshToken": "new-refresh",
            "expiresAtUtc": fresh.isoformat(),
        }) as request:
            api.session = {
                "accessToken": "old-access", "refreshToken": "old-refresh",
                "expiresAtUtc": datetime.now(timezone.utc).isoformat(),
            }
            api.ensure_session()
            api.ensure_session()
        request.assert_called_once_with("POST", "/auth/refresh", {"refreshToken": "old-refresh"})


unittest.main()
PY
