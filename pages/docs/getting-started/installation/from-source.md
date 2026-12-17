# Build and run from source

## Before you start

Check each tool with the command in the last column. The first must print a `10.x` version.

| Tool | Why | Check |
|---|---|---|
| [.NET 10 SDK](https://dotnet.microsoft.com/download) (the version in `global.json`) | Builds and runs everything under `src/dotnet/` | `dotnet --version` |
| [Node.js](https://nodejs.org/) and npm | Builds the Angular admin console. Without them the DNS and DHCP engines and the REST API still build | `node --version` |
| A Java runtime | The OpenAPI generator that builds the console's API client is a Java tool. Needed only when the console builds | `java -version` |

You need no database server. The default storage engine is SQLite, and Ninlil creates and migrates
the file on first run.

## Steps

1. Clone the repository:

    ```bash
    git clone https://git.lantea.one/lantea-one/ninlil.git
    cd ninlil
    ```

2. Build and run it. The ports are moved off the privileged defaults:

    ```bash
    NINLIL_DNS_SERVER_WEB_HTTP_PORT=18080 \
    NINLIL_DNS_SERVER_WEB_HTTPS_PORT=18443 \
    NINLIL_DNS_SERVER_PROTOCOL_PLAIN_PORT=15300 \
    dotnet run --project src/dotnet/src/Ninlil.Web
    ```

## Check that it worked

The log ends with these lines (the `Storage:` line comes earlier; your paths differ):

```text
      Storage: Sqlite, primary a local file, no read replica.
      Now listening on: http://[::]:18080
      Now listening on: https://[::]:18443
      Application started. Press Ctrl+C to shut down.
```

```bash
curl http://localhost:18080/status
```

```text
{"status":"Healthy","components":null}
```

## Behaviour worth knowing

A `dotnet build`, `dotnet run` or `dotnet publish` of `Ninlil.Web` also builds the Angular workspace
and copies it into the project's `wwwroot/`. When `npm` is not on your `PATH`, the build logs a
warning and skips that step: the engines and the REST API work, and the admin console is missing.
To change the code, follow
[CONTRIBUTING.md](https://git.lantea.one/lantea-one/ninlil/src/branch/main/CONTRIBUTING.md).

## Test a forwarder with a local upstream

To test a forwarder without contacting an external resolver, run the benchmark
program's UDP upstream from the repository root. Use an isolated test network.
Without `--listen` the server binds all IPv4 interfaces on port 53.

```bash
dotnet run -c Release --project src/dotnet/benchmarks/Ninlil.Benchmarks -- fake-upstream --listen 127.0.0.1:15399 --delay-ms 0
```

In another terminal, run `dig @127.0.0.1 -p 15399 x.miss.bench.test A +short`.
Expect `192.0.2.77` with a 300-second TTL. Other query types return `NOERROR`
with an empty answer section. The server logs its bound endpoint and cumulative
query count every ten seconds. Subtract two counts to measure requests during a
scenario. Stop the server with Ctrl+C or SIGTERM.

For a container, build from the repository root and create an isolated bridge.
Connect the forwarder to the same network and use `upstream` on UDP port 53.
The arguments after the image name go to `fake-upstream`.

```bash
docker build -f src/script/benchmark/alternatives/fake-upstream.Dockerfile -t ninlil-upstream .
docker network create --internal ninlil-upstream-test
docker run --rm --network ninlil-upstream-test --name upstream ninlil-upstream --delay-ms 0
```

After stopping the containers, remove the test network with
`docker network rm ninlil-upstream-test`.

### Run the isolated DNS benchmark

See the [DNS benchmark method](https://git.lantea.one/lantea-one/ninlil/src/branch/main/src/script/benchmark/alternatives/README.md) for scenarios, resource limits and report fields.

Use Linux with Git, `lscpu` (util-linux), Python 3.9 or newer, Docker Engine, Compose v2 or
later and four available logical CPUs numbered 0 through 3. From the repository
root, run the SQLite cache check. The harness builds a Release image from
the checkout without the Angular console. All Ninlil configurations use
the same server build. To select a published build, set `BENCH_SERVER_IMAGE`
to a full `git.lantea.one/lantea-one/ninlil` image reference with a version
tag and SHA-256 digest. Valkey runs require a build that supports sharing.

```bash
cd src/script/benchmark/alternatives
./run.sh ninlil --config N-SQLite S1
```

To test PostgreSQL or TimescaleDB, use logical CPUs 0 through 4 and select
the corresponding configuration from the same directory.

```bash
./run.sh ninlil --config N-PG S1 S3
./run.sh ninlil --config N-TS S1 S3
```

Both configurations start with an empty database and use Ninlil's PostgreSQL
schema. The TimescaleDB configuration stores the query log in a regular table.
The report includes the database image, CPU assignment and memory limit.
Each repetition records the largest sampled sum of process RSS in the database
container. Shared pages can count more than once in this sum. Before writing
the report, the runner verifies that the query log contains benchmark names.

Append `+V` to any configuration to enable all Valkey switches. Valkey uses
logical CPU 5. To check sharing on one PostgreSQL database, run S6 with and
without Valkey. The second server uses logical CPUs 6 and 7.

```bash
./run.sh ninlil --config N-PG+V S1
./run.sh ninlil --config N-PG S6
./run.sh ninlil --config N-PG+V S6
```

S6 checks forwarded answers, a shared client limit and propagation of 20
rewrite changes. Only the limit check turns on rate limiting. Allow over
20 minutes for the run without Valkey because each change can wait for the
next cache refresh. S6 runs only when explicitly requested.

For an alternative, use its directory name under
`src/script/benchmark/alternatives/targets/` in place of `ninlil` and omit
`--config`. Each alternative's `NOTES.md` describes the pinned image,
settings and expected block response. The report marks an unavailable TLS
listener as `not-supported` and the Ninlil-only two-instance scenario as
`not-applicable`. These entries have no timing or rate.

The first run builds the load generator and fake upstream. Setup waits for
Ninlil to download 100,000 synthetic domains from the local HTTP server.
The internal `ninlil-bench` bridge uses `172.29.91.0/24` and publishes no
host ports. Run one benchmark at a time.

S1 warms 1,000 names and checks that no queries reach the upstream under UDP
load. S2 forwards unique names, S3 checks blocked names, S4 uses TCP and S5
uses DNS-over-TLS. S1, S4 and S5 warm the cache over UDP before checking
and timing replies on the selected transport. Omit S1 to run all five.
The default is one ten-second
check per scenario. Add `--full` for five repetitions with increasing rates.

The last line gives the JSON path under `results/`. Each report includes reply
checks, upstream counts, command lines, images, CPU assignments and memory
limits. The fixed-rate run measures latency at 100 queries per second. The
highest sustained rate is the highest tested step with at most 1% loss or
timeouts at a one-second deadline and no unexpected response codes. A short
check only tests the fixed rate. The runner removes its containers, network
and temporary volumes on exit.
