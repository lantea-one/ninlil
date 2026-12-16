#!/usr/bin/env bash
# Tests the built amd64 runtime with a private MIT KDC before publication.
# Run from the repository root with a local Ninlil image tag. Requires Docker,
# curl in the KDC fixture and jq on the runner. No ports or credentials leave
# the isolated pair of containers. A failed registration or lookup fails the job.

set -euo pipefail
image="${1:?usage: test-kerberos-image.sh <local-image>}"
kdc=''
server=''
volume=''
fixture="ninlil-kdc:$(cat /proc/sys/kernel/random/uuid)"
cleanup() {
    if [[ -n "$server" ]]; then docker rm -fv "$server" >/dev/null || true; fi
    if [[ -n "$kdc" ]]; then docker rm -fv "$kdc" >/dev/null || true; fi
    if [[ -n "$volume" ]]; then docker volume rm "$volume" >/dev/null || true; fi
    docker image rm "$fixture" >/dev/null || true
}
trap cleanup EXIT

docker build --quiet --tag "$fixture" src/dotnet/tests/Ninlil.Dns.Data.EngineHosts/Kerberos
volume="$(docker volume create)"
kdc="$(docker run -d --network none --mount "type=volume,src=$volume,dst=/service" "$fixture")"
for _ in {1..60}; do
    if docker exec "$kdc" klist -s; then break; fi
    sleep 1
done
docker exec "$kdc" klist -s
# Share only the service key and realm configuration with the non-root server.
docker exec "$kdc" install -o 1654 -m 0400 /run/dns.keytab /etc/krb5.conf /service/
password="Test1!$(cat /proc/sys/kernel/random/uuid)"
server="$(docker run -d --network "container:$kdc" \
    --mount "type=volume,src=$volume,dst=/service,readonly" \
    -e KRB5_CONFIG=/service/krb5.conf \
    -e NINLIL_DNS_SERVER_TSIG_GSS_ENABLE=true \
    -e NINLIL_DNS_SERVER_TSIG_GSS_KEYTAB_PATH=/service/dns.keytab \
    -e NINLIL_DNS_SERVER_TSIG_GSS_SERVICE_PRINCIPAL_NAME=DNS/dns.ninlil.test@NINLIL.TEST \
    -e NINLIL_DNS_SERVER_AUTHORITATIVE_HOSTNAME_STRING=dns.ninlil.test \
    -e NINLIL_IDENTITY_BOOTSTRAP_ADMINISTRATOR_PASSWORD="$password" "$image")"

# The server generates a self-signed certificate at first start. Only the KDC
# fixture can reach it over this shared loopback interface.
post() {
    docker exec -i "$kdc" curl -ksSf --max-time 30 -H 'Content-Type: application/json' \
        --data-binary @- "$@"
}
for _ in {1..60}; do
    if docker exec "$kdc" curl -ks --max-time 2 -o /dev/null https://127.0.0.1/; then break; fi
    sleep 1
done
token="$(jq -nc --arg password "$password" '{userName:"admin",password:$password}' \
    | post https://127.0.0.1/api/auth/login \
    | jq -er '.accessToken')"
post -H "Authorization: Bearer $token" https://127.0.0.1/api/zones/templates/active-directory \
    <<< '{"domain":"ninlil.test","realm":"NINLIL.TEST"}' | jq -e '.domainZoneId and .msdcsZoneId' >/dev/null

query() {
    docker exec "$kdc" dig +short +time=2 +tries=1 @127.0.0.1 "$@"
}
for _ in {1..30}; do
    if [[ "$(query ninlil.test. SOA)" == 'dns.ninlil.test. '* ]]; then break; fi
    sleep 1
done
# The same update must fail without Kerberos. An accidentally open update
# policy must not satisfy the registration check.
if refusal="$(docker exec -i "$kdc" nsupdate -v 2>&1 <<'UNSIGNED'
server dns.ninlil.test
zone ninlil.test.
update add host.ninlil.test. 30 A 192.0.2.17
send
UNSIGNED
)" || [[ "$refusal" != *"update failed: REFUSED"* ]]; then
    echo "Expected REFUSED for the unsigned registration, received '$refusal'." >&2
    exit 1
fi
echo 'Unsigned registration refused as expected.'
docker exec -i "$kdc" nsupdate -g -v <<'UPDATE'
server dns.ninlil.test
zone ninlil.test.
realm NINLIL.TEST
update add host.ninlil.test. 30 A 192.0.2.17
send
UPDATE
for _ in {1..30}; do
    if [[ "$(query host.ninlil.test. A)" == 192.0.2.17 ]]; then
        echo 'GSS-TSIG registration and authoritative lookup passed in the runtime image.'
        cleanup
        trap - EXIT
        exit 0
    fi
    sleep 1
done
echo 'The runtime did not serve the signed registration.' >&2
exit 1
