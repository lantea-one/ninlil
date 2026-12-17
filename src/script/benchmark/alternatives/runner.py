"""Drive the isolated DNS benchmark from run.sh and save one JSON report per invocation."""

import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import secrets
import shlex
import signal
import socket
import subprocess
import sys
import time

from metrics import parse, summarize
from pair import measure_pair, verify_connections

# A blocked A query returns either NXDOMAIN or a sink address. Validate the
# configured result explicitly so an upstream failure cannot pass the check.
BLOCKED = {"ninlil": None, "adguardhome": "0.0.0.0", "pihole": "0.0.0.0", "technitium": None}
DATABASES = {"N-SQLite": None, "N-PG": "postgres", "N-TS": "timescaledb"}
CONFIGS = list(DATABASES) + [base + "+V" for base in DATABASES]
MODES = {"S1": "udp", "S2": "udp", "S3": "udp", "S4": "tcp", "S5": "dot"}
SECONDS = 10
FIXED_RATE = 100
RATES = (500, 1000, 2000, 4000, 8000, 16000, 32000, 64000, 128000)


class Lab:
    """Scope every container and volume to this invocation and retain its command history."""

    def __init__(self, target, config):
        self.target = target
        self.project = "ninlil-bench-" + secrets.token_hex(5)
        self.commands = []
        self.env = dict(os.environ, BENCH_PASSWORD=secrets.token_urlsafe(30) + "aA2!")
        self.valkey = bool(config and config.endswith("+V"))
        self.database = DATABASES.get((config or "").removesuffix("+V"))
        self.pair = False
        self.limited = False
        self.env.update(BENCH_PAIR="false", BENCH_VALKEY=str(self.valkey).lower(),
                        BENCH_VALKEY_CONNECTION="", BENCH_VALKEY_PASSWORD="")
        if self.valkey:
            key = secrets.token_hex(32)
            self.env.update(BENCH_VALKEY_PASSWORD=key,
                            BENCH_VALKEY_CONNECTION=f"valkey:6379,password={key}")
        self.storage_engine = "Sqlite" if config else None
        self.env.update(BENCH_STORAGE_CONNECTION_STRING="", BENCH_DATABASE_PASSWORD="")
        if self.database:
            password = secrets.token_hex(32)
            self.storage_engine = "PostgreSql"
            self.env.update(
                BENCH_DATABASE_PASSWORD=password,
                BENCH_STORAGE_CONNECTION_STRING=(
                    f"Host={self.database};Database=ninlil;Username=ninlil;Password={password}"
                ),
            )
        self.env["BENCH_STORAGE_ENGINE"] = self.storage_engine or "Sqlite"
        self.ids = {}

    def run(self, *args, timeout=120):
        self.commands.append(shlex.join(args))
        return subprocess.run(
            args, check=True, text=True, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
            env=self.env, timeout=timeout,
        ).stdout.strip()

    def compose(self, *args, timeout=120):
        override = () if self.target == "ninlil" else ("-f", f"targets/{self.target}/compose.yaml")
        if self.limited:
            override = ("-f", "limit.yaml")
        profile = []
        for service in (self.database, "valkey" if self.valkey else None, "pair" if self.pair else None):
            if service:
                profile.extend(["--profile", service])
        return self.run("docker", "compose", "-p", self.project, "-f", "compose.yaml",
                        *override, *profile, *args, timeout=timeout)

    def load(self, *args, timeout=120):
        return self.run("docker", "exec", self.ids["load"], *args, timeout=timeout)

    def start(self):
        target = self.target
        if target == "ninlil":
            # Use one version across all six configurations, including the control rows.
            image = self.env.get("BENCH_SERVER_IMAGE")
            if image:
                if not re.fullmatch(r"git[.]lantea[.]one/lantea-one/ninlil:[a-zA-Z0-9_.-]+@sha256:[a-f0-9]{64}", image):
                    raise ValueError("BENCH_SERVER_IMAGE requires a Ninlil registry tag and digest.")
            else:
                self.run("docker", "build", "-f", "fake-upstream.Dockerfile", "--target", "server",
                         "-t", "ninlil-bench-server", "../../../..", timeout=1200)
        self.compose("build", "load", "upstream", timeout=1200)
        self.compose("up", "-d", "--no-build", "upstream", "load")
        self.compose("exec", "-T", "-u", "0", "load", "bash", "-ec",
                     "fixtures/make-blocklist.sh /lists; fixtures/certs.sh /tls")
        services = ("upstream", "load", "lists", target)
        if self.database:
            self.compose("up", "-d", "--no-build", self.database, timeout=600)
            # The init server listens only on a Unix socket. Probe TCP before load so
            # health checks cannot add database processes to the RSS samples.
            ready = ('for attempt in $(seq 1 90); do '
                     'pg_isready -q -h 127.0.0.1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -t 1 '
                     '&& exit 0; sleep 1; done; '
                     'echo "Timed out waiting for PostgreSQL." >&2; exit 1')
            self.compose("exec", "-T", self.database, "sh", "-ec", ready, timeout=200)
            services += (self.database,)
        if self.valkey:
            self.compose("up", "-d", "valkey", timeout=600)
            self.compose("exec", "-T", "valkey", "sh", "-ec",
                         'for i in $(seq 1 30); do valkey-cli ping | grep -qx PONG && exit 0; sleep 1; done; exit 1', timeout=60)
            services += ("valkey",)
        # Some servers fetch their subscription only once at startup.
        self.compose("up", "-d", "--no-build", "lists")
        self.compose("exec", "-T", "load", "bash", "-ec",
                     'curl --disable --noproxy "*" -fsS --retry 10 --retry-connrefused --retry-delay 1 -I "$BLOCKLIST_URL"')
        self.compose("up", "-d", "--no-build", target, timeout=600)
        for service in services:
            self.ids[service] = self.compose("ps", "-q", service)
            if not self.ids[service]:
                raise RuntimeError(f"{service} failed to start.")
        self.server = self.ids[target]
        self.ip, self.port, self.dot = self.load("printenv", "TARGET_IP", "DNS_PORT", "DOT_PORT").splitlines()
        self.load(f"targets/{target}/configure.sh", timeout=300)
        if self.valkey:
            verify_connections(self, [self.ip])

    def database_query(self, sql):
        """Query the active database over TCP using its temporary credentials."""
        command = ('PGPASSWORD="$POSTGRES_PASSWORD" exec psql -h 127.0.0.1 '
                   '-U "$POSTGRES_USER" -d "$POSTGRES_DB" -XAtq -v ON_ERROR_STOP=1 -c "$1"')
        return self.run("docker", "exec", self.ids[self.database], "sh", "-ec", command,
                        "database-query", sql)

    def database_report(self):
        """Require persisted test queries and report the database version and schema mode."""
        sql = ("SELECT count(*) FROM \"NinlilDnsQueryLogEntries\" "
               "WHERE rtrim(\"QueriedName\", '.') LIKE '%.bench.test'")
        rows = int(self.database_query(sql))
        if rows < 1:
            raise RuntimeError("The database query log contains no benchmark names.")
        report = {
            "service": self.database,
            "server_version": self.database_query("SHOW server_version"),
            "benchmark_query_log_rows": rows,
        }
        if self.database == "timescaledb":
            report["query_log_hypertable_setting_available"] = False
            report["timescaledb_extension_version"] = self.database_query(
                "SELECT extversion FROM pg_extension WHERE extname = 'timescaledb'"
            ) or None
        return report

    def metadata(self):
        containers = {}
        for name, container in self.ids.items():
            # Select fields explicitly so the bootstrap credentials never enter the report.
            fields = "{{.Config.Image}} {{.Image}} {{.HostConfig.CpusetCpus}} {{.HostConfig.Memory}}"
            image, digest, cpus, memory = self.run("docker", "inspect", "-f", fields, container).split()
            containers[name] = dict(image=image, image_id=digest, cpuset=cpus, memory_bytes=int(memory))
        return {
            "containers": containers,
            "storage_engine": self.storage_engine,
            "cpu": json.loads(self.run("lscpu", "-J")),
            "kernel": self.run("uname", "-r"),
            "docker": self.run("docker", "version", "--format", "{{.Server.Version}}"),
            "compose": self.run("docker", "compose", "version", "--short"),
            "dnsperf": self.load("dpkg-query", "-W", "dnsperf"),
            "dnsperf_dot": "dot" in self.load("bash", "-c", "dnsperf -h 2>&1"),
            "revision": self.run("git", "rev-parse", "HEAD"),
        }

    def next_count(self):
        """Wait for a new cumulative sample, even when its value has not changed."""
        deadline = time.monotonic() + 25
        first = None
        while time.monotonic() < deadline:
            line = self.run("docker", "logs", "--timestamps", "--tail", "1", self.ids["upstream"])
            match = re.search(r"Received queries: (\d+)$", line)
            if first is None:
                first = line
            elif line != first and match:
                return int(match[1])
            time.sleep(1)
        raise RuntimeError("No fresh fake-upstream counter sample.")

    def rss(self, container):
        """Sum the current resident set sizes of the processes in a container."""
        # docker stats includes nonresident accounting such as kernel memory. Sum the
        # RSS column separately so the result has the same unit for every service.
        rows = self.run("docker", "top", container, "-eo", "pid,rss").splitlines()[1:]
        if not rows:
            raise RuntimeError("No container processes to measure.")
        return sum(int(row.split()[1]) for row in rows)


def check_reply(lab, scenario, mode, port, batch):
    """Require an A answer on the measured transport or the target's block response."""
    name = {"S2": "probe.miss.bench.test", "S3": "b000000.block.bench.test"}.get(
        scenario, f"h{batch}-0000.hit.bench.test")
    transport = {"udp": "+notcp", "tcp": "+tcp", "dot": "+tls"}[mode]
    reply = lab.load("dig", "@" + lab.ip, "-p", port, transport, "+time=3", "+tries=1",
                     "+noall", "+comments", "+answer", name + ".", "A")
    address = BLOCKED[lab.target] if scenario == "S3" else "192.0.2.77"
    rcode = "NXDOMAIN" if address is None else "NOERROR"
    answers = [line.split() for line in reply.splitlines() if line and not line.startswith(";")]
    expected = [] if address is None else [["IN", "A", address]]
    if f"status: {rcode}," not in reply or [row[2:] for row in answers] != expected:
        raise RuntimeError(f"{scenario} returned an unexpected reply for {name}\n{reply}")
    return {"passed": True, "name": name, "rcode": rcode, "answers": answers}


def repetition(lab, scenario, batch, full):
    mode = MODES[scenario]
    port = lab.dot if mode == "dot" else lab.port
    command = ["dnsperf", "-s", lab.ip, "-p", port, "-m", mode, "-t", "1", "-d", "/tmp/queries"]
    if mode != "udp":
        # dnsperf polls the socket during each handshake. Printing a warning per poll
        # can dominate the load generator. Timeouts and send errors stay visible.
        command.extend(["-O", "num-queries-per-conn=50", "-O", "suppress=sockready"])
    generate = 'fixtures/make-queries.sh "$@" > /tmp/queries'
    if scenario != "S2":
        lab.load("bash", "-ec", generate, "generate", scenario, batch)
    if scenario in ("S1", "S4", "S5"):
        # A server may forward cold TCP lookups over TCP too. Prime the same
        # names over UDP for every transport because the lab upstream is UDP-only.
        warm = lab.load("dnsperf", "-s", lab.ip, "-p", lab.port, "-m", "udp",
                        "-t", "1", "-d", "/tmp/queries", "-n", "1", "-Q", "500")
        if parse(warm, 500, 2, "NOERROR", False)["correct"] != 1000:
            raise RuntimeError("Cache warm-up did not complete all 1,000 queries.")

    check = check_reply(lab, scenario, mode, port, batch)
    before = lab.next_count()
    steps = []
    peak = 0
    database_peak = 0
    valkey_peak = 0
    with ThreadPoolExecutor(max_workers=1) as worker:
        for rate in (FIXED_RATE, *RATES) if full else (FIXED_RATE,):
            verbose = rate == FIXED_RATE
            flags = ["-v"] if verbose else []
            if scenario == "S2":
                lab.load("bash", "-ec", generate, "generate", scenario, f"{batch}-{rate}",
                         str(rate * (SECONDS + 1)))
                flags.extend(["-n", "1"])
            load = worker.submit(lab.load, *command, "-Q", str(rate), "-l", str(SECONDS), *flags)
            while not load.done():
                peak = max(peak, lab.rss(lab.server))
                if lab.database:
                    database_peak = max(database_peak, lab.rss(lab.ids[lab.database]))
                if lab.valkey:
                    valkey_peak = max(valkey_peak, lab.rss(lab.ids["valkey"]))
                time.sleep(1)
            step = parse(load.result(), rate, SECONDS, check["rcode"], verbose)
            steps.append(step)
            if not step["sustained"]:
                break

    delta = lab.next_count() - before
    if scenario == "S2":
        if delta <= 0:
            raise RuntimeError("No forwarded misses reached the upstream.")
    elif delta != 0:
        raise RuntimeError(f"{scenario} sent {delta} unexpected upstream queries.")
    report = dict(answer_check=check, upstream_queries=delta, latency=steps[0], steps=steps,
                  peak_rss_kib=peak, docker_stats=lab.run(
                      "docker", "stats", "--no-stream", "--format", "{{.MemUsage}}", lab.server))
    if lab.valkey:
        report["valkey_peak_rss_kib"] = valkey_peak
    if lab.database:
        report["database_peak_rss_kib"] = database_peak
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=BLOCKED)
    parser.add_argument("--config", choices=CONFIGS)
    parser.add_argument("--full", action="store_true", help="five rate sweeps instead of a 10 s check")
    parser.add_argument("scenarios", nargs="*", metavar="S1..S6")
    args = parser.parse_intermixed_args()
    scenarios = args.scenarios or list(MODES)
    if set(scenarios) - MODES.keys() - {"S6"} or len(set(scenarios)) != len(scenarios):
        parser.error("Specify each scenario at most once and choose from S1 to S6.")

    if args.target == "ninlil":
        args.config = args.config or "N-SQLite"
    elif args.config:
        parser.error("Only Ninlil has a storage configuration.")
    if "S6" in scenarios and args.config not in ("N-PG", "N-PG+V"):
        parser.error("S6 requires Ninlil with N-PG or N-PG+V.")
    lab = Lab(args.target, args.config)
    if lab.run("docker", "network", "ls", "-q", "--filter", "name=^ninlil-bench$"):
        parser.error("The ninlil-bench network is in use. Run only one benchmark at a time.")
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    directory = Path("results") / f"{stamp}-{socket.gethostname()}"
    result = dict(target=args.target, config=args.config, full=args.full, scenarios={},
                  commands=lab.commands, invocation=shlex.join(["./run.sh", *sys.argv[1:]]))
    try:
        lab.start()
        result.update(lab.metadata())
        if args.target != "ninlil":
            result["scenarios"]["S6"] = {"status": "not-applicable"}
        if args.target == "pihole":
            result["scenarios"]["S5"] = {"status": "not-supported"}
            scenarios = [scenario for scenario in scenarios if scenario != "S5"]
        if "S5" in scenarios and not result["dnsperf_dot"]:
            raise RuntimeError("This dnsperf build lacks DoT support.")
        if lab.valkey and any(item != "S6" for item in scenarios):
            result["single_node"] = "single node: overhead only expected"
        for scenario in scenarios:
            if scenario == "S6":
                continue
            runs = []
            for index in range(5 if args.full else 1):
                print(f"Checking {scenario}, run {index + 1}", flush=True)
                runs.append(repetition(lab, scenario, f"{scenario}-{index}", args.full))
            result["scenarios"][scenario] = dict(runs=runs, summary=summarize(runs))
        if "S6" in scenarios:
            result["scenarios"]["S6"] = measure_pair(lab)
        if lab.database:
            result["database"] = lab.database_report()
    finally:
        lab.compose("down", "--timeout", "2", "--volumes")

    directory.mkdir(parents=True)
    suffix = f"-{args.config}" if args.config else ""
    path = directory / f"{args.target}{suffix}.json"
    path.write_text(json.dumps(result, indent=2) + "\n")
    print(path)


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, signal.default_int_handler)
    main()
