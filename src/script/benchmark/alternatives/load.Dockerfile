# Build the isolated load generator and static blocklist server from this directory.
# The runner invokes dnsperf, dig and the target setup scripts with Compose exec.
FROM debian:bookworm-slim@sha256:99c0b25c46d0214d5a2091092e7908907dcaecd6a962cde0ac700acee222b6f3
RUN apt-get update && apt-get install -y --no-install-recommends \
    dnsperf=2.10.0-2 bind9-dnsutils curl jq openssl python3 && rm -rf /var/lib/apt/lists/*
WORKDIR /bench
USER 65534
CMD ["sleep", "infinity"]
