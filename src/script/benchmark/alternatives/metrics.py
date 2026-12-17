"""Read dnsperf 2.10 statistics and summarize repeated runs for the benchmark JSON."""

import math
import re
from statistics import median


def _field(output, label, pattern):
    matches = re.findall(rf"^[ \t]*{label}:[ \t]*({pattern})[ \t]*$", output, re.MULTILINE)
    if len(matches) != 1:
        raise ValueError(f"Expected one dnsperf {label} field.")
    return matches[0]


def _response_codes(output, completed):
    if completed == 0:
        return {}
    fields = _field(output, "Response codes", r"\S[^\n]*")
    response_codes = {}
    for field in fields.split(","):
        match = re.fullmatch(r"\s*(\S+)\s+([0-9]+)\s+\([0-9.]+%\)\s*", field)
        if not match:
            raise ValueError(f"Malformed dnsperf response code count {field!r}.")
        code, count = match.groups()
        if code in response_codes:
            raise ValueError(f"Duplicate dnsperf response code {code}.")
        response_codes[code] = int(count)
    if sum(response_codes.values()) != completed:
        raise ValueError("The dnsperf response code counts do not add up to the completed queries.")
    return response_codes


def parse(output, rate, seconds, rcode, verbose):
    """Return load and reply counts for one rate step, with percentiles for verbose runs.

    The caller sets the dnsperf response deadline. A sustainable rate completes at least
    99% of the offered and sent queries by that deadline, all with the expected response code.
    """
    count_with_share = r"[0-9]+[ \t]+\([0-9.]+%\)"
    sent = int(_field(output, "Queries sent", r"[0-9]+"))
    completed = int(_field(output, "Queries completed", count_with_share).split()[0])
    lost = int(_field(output, "Queries lost", count_with_share).split()[0])
    actual_qps = float(_field(output, "Queries per second", r"[0-9]+(?:\.[0-9]+)?"))
    if sent <= 0 or completed + lost != sent or not math.isfinite(actual_qps):
        raise ValueError("Inconsistent dnsperf query counts or throughput.")
    response_codes = _response_codes(output, completed)
    correct = response_codes.get(rcode, 0)
    sustained = (
        correct == completed
        and correct * 100 >= sent * 99
        and correct * 100 >= rate * seconds * 99
    )

    result = {
        "rate_qps": rate,
        "duration_seconds": seconds,
        "sent": sent,
        "completed": completed,
        "lost": lost,
        "correct": correct,
        "response_codes": response_codes,
        "actual_qps": actual_qps,
        "sustained": sustained,
    }
    if verbose:
        # The reply lines record elapsed seconds. Exclude timeouts and incorrect replies.
        pattern = rf"^> {re.escape(rcode)}[ \t]+\S+[ \t]+\S+[ \t]+([0-9]+\.[0-9]+)[ \t]*$"
        samples = sorted(float(value) for value in re.findall(pattern, output, re.MULTILINE))
        if len(samples) != correct or any(not math.isfinite(sample) for sample in samples):
            raise ValueError("The verbose dnsperf samples do not match the correct reply count.")
        for percentile in (50, 99):
            index = math.ceil(len(samples) * percentile / 100) - 1
            result[f"p{percentile}_ms"] = samples[index] * 1000 if samples else None
    return result


def _spread(samples):
    return {"median": median(samples), "min": min(samples), "max": max(samples)}


def summarize(repetitions):
    """Return medians and ranges of each repetition's capacity, latency and peak RSS."""
    if not repetitions or any(not run["latency"]["sustained"] for run in repetitions):
        raise ValueError("Every repetition must complete the fixed-rate latency run.")
    sustained_rates = [
        max((step["rate_qps"] for step in run["steps"] if step["sustained"]), default=0)
        for run in repetitions
    ]
    return {
        "highest_sustained_qps": _spread(sustained_rates),
        "p50_ms": _spread([run["latency"]["p50_ms"] for run in repetitions]),
        "p99_ms": _spread([run["latency"]["p99_ms"] for run in repetitions]),
        "peak_rss_kib": _spread([run["peak_rss_kib"] for run in repetitions]),
    }
