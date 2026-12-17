#!/usr/bin/env bash
# Create the test-only DoT key, certificate and passwordless PFX in the given volume.
# TARGET_IP comes from Compose. The unprivileged server reads the PFX on a read-only mount.
set -euo pipefail
cd "${1:?Provide the certificate directory}"
openssl req -x509 -newkey rsa:2048 -nodes -keyout server.key -out server.crt -days 2 \
    -subj /CN=dns.bench.test -addext "subjectAltName=DNS:dns.bench.test,IP:${TARGET_IP}" 2>/dev/null
openssl pkcs12 -export -out server.pfx -inkey server.key -in server.crt -passout pass:
chmod 444 server.pfx
