"""Measure cross-instance behavior on a shared PostgreSQL database in the isolated DNS lab."""

from concurrent.futures import ThreadPoolExecutor
import json
import time

from metrics import parse

CLIENT_LIMIT = 100


def verify_connections(lab, addresses):
    """Reject an old image or a silent fallback to local-only behavior."""
    for _ in range(30):
        clients = lab.compose("exec", "-T", "valkey", "valkey-cli", "client", "list")
        if all(f"addr={address}:" in clients for address in addresses):
            return
        time.sleep(1)
    raise RuntimeError("Not every requested server connected to Valkey.")


def start_nodes(lab, limited):
    """Migrate on A before booting B. Recreate both when switching the limiter on."""
    lab.env["BENCH_CLIENT_LIMIT"] = str(CLIENT_LIMIT)
    lab.limited = limited
    lab.pair = True
    lab.env["BENCH_PAIR"] = "true"
    lab.peer, api = lab.load("printenv", "PEER_IP", "API_PORT").splitlines()
    for service, ip in (("ninlil", lab.ip), ("peer", lab.peer)):
        lab.compose("up", "-d", "--no-build", service)
        lab.ids[service] = lab.compose("ps", "-q", service)
        lab.load("curl", "--disable", "--noproxy", "*", "-kfs", "--retry", "60",
                 "--retry-connrefused", "--retry-delay", "1", "-o", "/dev/null",
                 f"https://{ip}:{api}/status")
        reply = lab.load("dig", "@" + ip, "-p", lab.port, "+short", "+tries=1",
                         "ready.hit.bench.test.", "A")
        if reply != "192.0.2.77":
            raise RuntimeError(f"{service} cannot resolve through the shared forwarder.")
    lab.server = lab.ids["ninlil"]
    if lab.valkey:
        verify_connections(lab, [lab.ip, lab.peer])


def forwarded(lab):
    """Count upstream contacts for the exact same batch on A and then on B."""
    lab.load("bash", "-ec", "fixtures/make-queries.sh S2 shared 1000 > /tmp/shared")
    samples = {}
    before = lab.next_count()
    for node, ip in (("a", lab.ip), ("b", lab.peer)):
        output = lab.load("dnsperf", "-s", ip, "-p", lab.port, "-m", "udp", "-t", "1",
                          "-Q", "100", "-n", "1", "-v", "-d", "/tmp/shared")
        sample = parse(output, 100, 10, "NOERROR", True)
        if sample["correct"] != 1000:
            raise RuntimeError(f"Incomplete shared-cache sample on {node}.")
        after = lab.next_count()
        sample["upstream_queries"] = after - before
        samples[node] = sample
        before = after
    if samples["a"]["upstream_queries"] < 1000:
        raise RuntimeError("The warm-up names were not cold on A.")
    return samples


def measure_pair(lab):
    """Keep S6 separate from single-node rate sweeps and change the limiter only for S6b."""
    start_nodes(lab, False)
    containers = lab.metadata()["containers"]
    print("S6a: checking shared forwarded answers", flush=True)
    cache = forwarded(lab)
    print("S6c: timing 20 changes through the rewrite API", flush=True)
    changes = json.loads(lab.load("python3", "targets/ninlil/propagation.py", timeout=1600))
    print("S6b: checking the per-client limit", flush=True)
    start_nodes(lab, True)
    return dict(containers=containers, s6a=cache, s6b=rate_limit(lab), s6c=changes)


def rate_limit(lab):
    """Offer 60% of one client's budget to each node from the same IP.

    Count the pipeline's per-client drop messages separately from UDP timeouts.
    Other loss is not evidence that the shared limiter worked.
    """
    addresses = {"ninlil": lab.ip, "peer": lab.peer}
    seconds = 10
    limit = CLIENT_LIMIT
    rate = limit * 60 // 100
    lab.load("bash", "-ec", "fixtures/make-queries.sh S1 limit > /tmp/limit")

    def stream(ip):
        output = lab.load("dnsperf", "-s", ip, "-p", lab.port, "-m", "udp", "-t", "1",
                          "-Q", str(rate), "-l", str(seconds), "-d", "/tmp/limit")
        sample = parse(output, rate, seconds, "NOERROR", False)
        if sample["correct"] != sample["completed"] or sample["sent"] < rate * seconds * 0.99:
            raise RuntimeError("The limiter trial did not deliver the intended load.")
        return {key: sample[key] for key in ("sent", "completed", "lost")}

    # Let the readiness probes age out of the one-second client budget.
    time.sleep(2)
    with ThreadPoolExecutor(max_workers=2) as pool:
        futures = {name: pool.submit(stream, ip) for name, ip in addresses.items()}
        nodes = {name: task.result() for name, task in futures.items()}
    for name, sample in nodes.items():
        logs = lab.run("docker", "logs", lab.ids[name])
        sample["limited"] = logs.count("token budget exhausted.")
        if sample["limited"] != sample["lost"]:
            raise RuntimeError(f"UDP loss and logged per-client drops disagree on {name}: {sample}")
    sent = sum(node["sent"] for node in nodes.values())
    limited = sum(node["limited"] for node in nodes.values())
    return dict(limit_qps=limit, per_node_qps=rate, duration_seconds=seconds,
                nodes=nodes, limited_share=limited / sent)
