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
