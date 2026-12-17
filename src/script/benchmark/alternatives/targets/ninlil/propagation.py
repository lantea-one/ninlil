"""Measure rewrite propagation from TARGET_IP to PEER_IP in the isolated DNS lab.

Read API_PORT, DNS_PORT and the bootstrap credentials from the load container.
Emit one JSON object with the elapsed milliseconds for 20 successive changes.
"""

from datetime import datetime, timedelta, timezone
import json
import os
import ssl
from statistics import median
import subprocess
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.request import HTTPSHandler, ProxyHandler, Request, build_opener
from uuid import uuid4

SAMPLES = 20
TIMEOUT_SECONDS = 70
FAST_POLL_SECONDS = 0.025
SLOW_POLL_SECONDS = 0.25
FAST_POLL_WINDOW_SECONDS = 1


class RewriteApi:
    """Use node A's administrative API to write the shared PostgreSQL rewrite."""

    def __init__(self, ip, port):
        self.base_url = f"https://{ip}:{port}/api"
        # The isolated lab serves its own temporary certificate. Bypass proxies so
        # the credentials travel directly between the lab containers.
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        tls.check_hostname = False
        tls.verify_mode = ssl.CERT_NONE
        self.opener = build_opener(ProxyHandler({}), HTTPSHandler(context=tls))
        self.session = None

    def request(self, method, route, fields):
        """Send JSON and return the response body, if any."""
        headers = {"Content-Type": "application/json"}
        if self.session and route != "/auth/refresh":
            headers["Authorization"] = f"Bearer {self.session['accessToken']}"
        request = Request(self.base_url + route, data=json.dumps(fields).encode(),
                          headers=headers, method=method)
        try:
            with self.opener.open(request, timeout=10) as response:
                body = response.read()
                return json.loads(body) if body else None
        except HTTPError as error:
            raise RuntimeError(f"{method} {route} returned HTTP {error.code}.") from None
        except (URLError, TimeoutError):
            raise RuntimeError(f"{method} {route} did not reach node A.") from None

    def ensure_session(self):
        """Refresh the administrative session before a sample if it is about to expire."""
        if self.session is None:
            self.session = self.request("POST", "/auth/login", {
                "userName": os.environ["NINLIL_IDENTITY_BOOTSTRAP_ADMINISTRATOR_USER_NAME"],
                "password": os.environ["NINLIL_IDENTITY_BOOTSTRAP_ADMINISTRATOR_PASSWORD"],
            })
        else:
            expiry = datetime.fromisoformat(self.session["expiresAtUtc"].replace("Z", "+00:00"))
            if expiry <= datetime.now(timezone.utc) + timedelta(seconds=15):
                self.session = self.request("POST", "/auth/refresh", {
                    "refreshToken": self.session["refreshToken"],
                })


def query_peer(ip, port, name):
    """Read an A answer directly from node B, without a client-side DNS cache."""
    try:
        reply = subprocess.run(
            ["dig", f"@{ip}", "-p", port, "+notcp", "+tries=1", "+time=1", "+short", f"{name}.", "A"],
            text=True, capture_output=True, timeout=2,
        )
    except subprocess.TimeoutExpired:
        return None
    return reply.stdout.strip() if reply.returncode == 0 else None


def wait_for_address(dns, expected, start):
    """Return elapsed milliseconds through the first reply containing the new address."""
    while True:
        actual = dns()
        elapsed = time.monotonic() - start
        if elapsed >= TIMEOUT_SECONDS:
            raise RuntimeError(f"Node B did not serve {expected} within {TIMEOUT_SECONDS} s.")
        if actual == expected:
            return elapsed * 1000
        interval = FAST_POLL_SECONDS if elapsed < FAST_POLL_WINDOW_SECONDS else SLOW_POLL_SECONDS
        time.sleep(interval)


def measure(api, dns, route, name, previous, expected):
    """Check the prior answer, replace its rewrite and time the peer's next matching reply."""
    api.ensure_session()
    if dns() != previous:
        raise RuntimeError(f"Node B did not serve the expected previous answer {previous}.")
    start = time.monotonic()
    api.request("PUT", route, {"domain": name, "target": expected})
    return wait_for_address(dns, expected, start)


def main():
    """Create a baseline rewrite and emit the observed propagation times."""
    api = RewriteApi(os.environ["TARGET_IP"], os.environ["API_PORT"])
    peer_ip = os.environ["PEER_IP"]
    if os.environ["TARGET_IP"] == peer_ip:
        raise RuntimeError("Rewrite propagation requires two distinct nodes.")
    dns_port = os.environ["DNS_PORT"]
    name = f"rewrite-{uuid4().hex}.bench.test"

    def dns():
        return query_peer(peer_ip, dns_port, name)

    previous = "192.0.2.90"
    api.ensure_session()
    rewrite = api.request("POST", "/dns-rewrites", {"domain": name, "target": previous})
    wait_for_address(dns, previous, time.monotonic())
    route = f"/dns-rewrites/{rewrite['id']}"
    delays = []
    for index in range(1, SAMPLES + 1):
        expected = f"192.0.2.{90 + index}"
        delays.append(measure(api, dns, route, name, previous, expected))
        previous = expected
    print(json.dumps({
        "domain": name,
        "delays_ms": delays,
        "median_ms": median(delays),
        "min_ms": min(delays),
        "max_ms": max(delays),
        "sample_count": len(delays),
        "timeout_seconds": TIMEOUT_SECONDS,
        "initial_poll_interval_seconds": FAST_POLL_SECONDS,
        "initial_poll_window_seconds": FAST_POLL_WINDOW_SECONDS,
        "fallback_poll_interval_seconds": SLOW_POLL_SECONDS,
    }))


if __name__ == "__main__":
    try:
        main()
    except RuntimeError as error:
        sys.exit(f"Rewrite propagation failed. {error}")
