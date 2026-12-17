# DNS benchmark method

The benchmark sends synthetic DNS queries between containers on one Linux host.
It checks answers and counts contacts with a local fake upstream. It does not
measure internet resolution, DHCP, production traffic or service availability.

## Before you start

1. Use a Git checkout on Linux with Python 3.9 or newer, `lscpu` (util-linux),
   Docker Engine with BuildKit and Docker Compose v2 or later. Check that your
   account can run these commands from the repository root.

   ```bash
   git --version
   python3 --version
   lscpu
   docker version
   docker compose version
   docker ps
   ```

2. Check the logical CPU **numbers** in [Resource limits](#resource-limits).
   The first check needs CPUs 0 through 3. Allow additional memory and disk
   space for the host, Docker builds, volumes and images. The initial build
   needs network access for images and packages. The test traffic stays on an
   internal Docker bridge with no published host ports. Check that
   `172.29.91.0/24` does not overlap another network. Run one benchmark at a
   time because each invocation uses the same bridge name and subnet.
3. By default the runner builds a Release server from the checkout without
   the Angular console. To use a published server, set `BENCH_SERVER_IMAGE`
   to `git.lantea.one/lantea-one/ninlil:<tag>@sha256:<digest>`, replacing
   the placeholders with the version tag and 64 lowercase hexadecimal digits.
   Use the same build for every configuration. Valkey runs require a server
   that supports sharing.
4. Enter the benchmark directory. Run all remaining commands from here.

   ```bash
   cd src/script/benchmark/alternatives
   ```

## Small check

Run a cache check with SQLite. Leave other workloads running for this
functional check. The first invocation can take several minutes to build
the images and load the blocklist.

```bash
./run.sh ninlil --config N-SQLite S1
```

The last line gives the path of a JSON file. Follow [Read the report](#read-the-report)
to open it. In `scenarios.S1.runs[0]`, check that `answer_check.passed` is
`true` and `upstream_queries` is zero. A Small check runs one fixed-rate
step per selected single-node scenario. Use it to verify the setup before
collecting performance figures.

## Scenarios

| Scenario | What it measures | What it excludes |
|---|---|---|
| S1 | UDP answers for 1,000 warmed names | Cold resolution |
| S2 | UDP forwarding of fresh names to the fake upstream | Internet latency and cache hits |
| S3 | UDP filtering against a local list of 100,000 blocked names | Live feeds and arbitrary rule sets |
| S4 | TCP answers for names warmed over UDP | Cold TCP resolution |
| S5 | DNS over TLS answers for names warmed over UDP | Cold resolution and certificate deployment |
| S6 | Sharing between two Ninlil nodes on one PostgreSQL database | Single-node capacity and rate sweeps |

All targets use synthetic names under `.test` with DNSSEC validation off
because the upstream is unsigned. Query logging keeps each server's default.
Rate limiting is off except in S6b.

The runner checks one answer on the measured transport and compares response
codes during load. S2 must contact the upstream. S1, S3, S4 and S5 must make
no upstream queries during measurement. TCP and TLS use 50 queries per
connection. Each alternative's `targets/<target>/NOTES.md` describes its
image, settings and expected block response.

S6 runs only when requested with `N-PG` or `N-PG+V`. It records one set of
three checks even with `--full`. It runs the limit check last so that rate
limiting cannot affect the other two checks.

- **S6a** sends 1,000 fresh names to A and then the same names to B. Compare
  B's upstream count and latency percentiles to see whether B reuses A's answers.
- **S6b** enables a per-client limit of 100 queries per second (QPS) with a
  burst size of five. Two concurrent `dnsperf` processes on one client IP each
  send 60 QPS to a different node for ten seconds. Each stream fits within
  one local budget. Together they exceed a shared budget. The runner requires
  each node's logged client-limit drops to match its lost UDP replies.
- **S6c** creates a rewrite through A's API and confirms B serves it. For
  each of 20 changes, the runner checks B's prior answer, updates the rewrite
  on A and polls B until it sees the new address. It waits 25 ms between
  polls in the first second and 250 ms thereafter, with a 70-second timeout
  per change. Without Valkey, the 60-second cache refresh can make this run
  take over 20 minutes.

## Resource limits

Count the logical CPUs assigned to the server, database and Valkey to compare
configurations. SQLite runs inside Ninlil. Both PostgreSQL and TimescaleDB
use Ninlil's PostgreSQL schema with a regular query-log table. The runner
checks that the database query log contains benchmark names.

The server uses CPUs 0 and 1 with a 2 GiB limit. PostgreSQL or TimescaleDB
uses CPU 4 and 2 GiB. Valkey uses CPU 5 and 1 GiB. The whole lab also includes
the fake upstream and blocklist server on CPU 2 and the load generator on
CPU 3. Each of those three containers has a 512 MiB limit. These are container
limits. Actual memory use varies.

| Configuration | Storage | Valkey | Server and services CPUs | Whole lab CPUs | Whole lab memory limit |
|---|---|---|---:|---:|---:|
| N-SQLite | SQLite | No | 2 | 4 | 3.5 GiB |
| N-PG | PostgreSQL | No | 3 | 5 | 5.5 GiB |
| N-TS | TimescaleDB | No | 3 | 5 | 5.5 GiB |
| N-SQLite+V | SQLite | Yes | 3 | 5 | 4.5 GiB |
| N-PG+V | PostgreSQL | Yes | 4 | 6 | 6.5 GiB |
| N-TS+V | TimescaleDB | Yes | 4 | 6 | 6.5 GiB |

For S6, add a second server on CPUs 6 and 7 with another 2 GiB to the
corresponding PostgreSQL row. Alternative targets use the same CPU and memory
limits as the SQLite row.

`+V` enables Valkey for cache invalidation, the event backplane, shared rate
limits and the shared forwarded-answer cache. A single node has no peer to
share state with. Its `+V` row measures the overhead of enabling these features.
Use S6 to examine the benefit across instances.

## Formal measurement

- The machine is quiet.
- The person running it stops other workloads themselves.
- Before measuring, check that the 1-minute load average is below 0.5 and that `docker ps` shows only the benchmark containers.
- Record what was stopped.

Use a clean checkout and leave it unchanged throughout the run. The report
records Git HEAD, while Docker builds from the working tree. Check that
`git status --porcelain` prints nothing and read the first number in `/proc/loadavg`.
If a check fails, wait until the conditions hold. Keep the workload record,
hardware details and any published image reference with the reports.

```bash
git status --porcelain
git rev-parse HEAD
cat /proc/loadavg
docker ps
```

For S1 through S5, `--full` repeats each scenario five times. Each repetition
starts at 100 QPS for latency, then tries 500 QPS and doubles the offered rate
up to 128,000 QPS. Each step lasts ten seconds with a one-second reply deadline.
The sweep stops at the first unsustained step. All completed replies must have
the expected response code and at least 99 percent of both the sent and the
offered queries must complete. A failed fixed-rate step invalidates the run.

### Select one target or configuration

Run a single scenario or omit the scenario to run S1 through S5. For an
alternative, list the directories under `targets/` and replace `<target>`
with a directory name other than `ninlil`. Omit `--config` for alternatives.
These are independent examples.

```bash
./run.sh ninlil --config N-PG --full S1
./run.sh ninlil --config N-PG --full
ls targets/
./run.sh "<target>" --full
```

### Run everything

Run the six single-node configurations, both S6 configurations and all
alternative targets in sequence. The subshell stops on the first error.
Each invocation removes its containers and volumes before writing its report.
If a command fails, check the error and repeat that invocation before continuing.

```bash
(
  set -e
  for config in N-SQLite N-PG N-TS N-SQLite+V N-PG+V N-TS+V; do
    ./run.sh ninlil --config "$config" --full
  done
  ./run.sh ninlil --config N-PG S6
  ./run.sh ninlil --config N-PG+V S6
  for target in targets/*/; do
    target=${target%/}
    target=${target##*/}
    if [ "$target" != ninlil ]; then
      ./run.sh "$target" --full
    fi
  done
)
```

## Read the report

Replace `<report-path>` with the path printed by the runner, including the
`results/` directory. Keep the path in quotes.

```bash
python3 -m json.tool "<report-path>"
```

1. Check `revision`, `containers`, `cpu`, `kernel`, `docker`, `compose` and
   `dnsperf` before comparing reports. Container entries include the image ID,
   CPU assignment and memory limit. The report also records the invocation
   and commands. Database reports include the server version and the count of
   benchmark query-log rows.
2. Open `scenarios`. A status of `not-supported` or `not-applicable` means
   there is no measurement for that scenario. For S1 through S5, inspect
   `answer_check`, `upstream_queries` and `steps` in each run. The fixed-rate
   step reports nearest-rank p50 and p99 in milliseconds for correct replies.
3. Use `summary` for the median, minimum and maximum across the five runs of
   the highest sustained offered rate, fixed-rate latency percentiles and peak
   sampled server RSS. RSS means resident set size. The runner sums process RSS,
   so shared pages can count more than once. Database and Valkey peaks appear
   in each run when present. A Small check has one repetition, so its minimum,
   median and maximum are the same.
4. In `scenarios.S6`, check `containers` for the two nodes. Read `s6a` for
   per-node upstream counts and latencies, `s6b.nodes` for sent, completed,
   lost and logged limited counts and `s6b.limited_share` for the fraction
   of all sent queries that the servers limited. Read `s6c` for individual
   rewrite delays and their median, minimum and maximum. The delay includes
   the API request and polling time. Compare the two S6 reports separately
   from single-node summaries.
