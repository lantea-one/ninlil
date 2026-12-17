#!/usr/bin/env bash
# Configure a fresh Technitium server from the load container over the internal bridge.
# Compose supplies TARGET_IP, TECHNITIUM_API_PORT, BENCH_PASSWORD, UPSTREAM_IP, DNS_PORT,
# DOT_PORT and BLOCKLIST_URL. Exit successfully once the settings and list are active.
set -euo pipefail

api="http://${TARGET_IP}:${TECHNITIUM_API_PORT}/api"

fail() {
    echo "Technitium setup failed. $*" >&2
    exit 1
}

http() {
    curl --disable --noproxy '*' --silent --show-error --fail --max-time 10 "$@"
}

deadline=$((SECONDS + 60))
until http --output /dev/null "http://${TARGET_IP}:${TECHNITIUM_API_PORT}/" 2>/dev/null; do
    ((SECONDS < deadline)) || fail "The management listener did not start."
    sleep 1
done

# Keep both the form password and the session token out of command lines and logs.
token="$(printf '%s' "${BENCH_PASSWORD:?}" | http --data user=admin --data-urlencode pass@- "$api/user/login" \
    | jq -er 'select(.status == "ok") | .token | strings | select(length > 0)')" || fail "Admin login failed."

request() {
    local route="$1"
    shift
    printf 'Authorization: Bearer %s\n' "$token" | http --header @- "$@" "$api/$route" \
        | jq -e 'select(.status == "ok")'
}

# The built-in special-use zones would answer .test locally before the fake upstream.
request settings/set \
    --data "forwarderProtocol=Udp&forwarders=$UPSTREAM_IP:$DNS_PORT" \
    --data 'locallyServedDnsZones=false&dnssecValidation=false&qpmPrefixLimitsIPv4=false&qpmPrefixLimitsIPv6=false' \
    --data 'enableBlocking=true' --data-urlencode "blockListUrls=$BLOCKLIST_URL" \
    --data "enableDnsOverTls=true&dnsOverTlsPort=$DOT_PORT" \
    --data 'dnsTlsCertificatePath=/tls/server.pfx&dnsTlsCertificatePassword=' \
    | jq -e --arg endpoint "$UPSTREAM_IP:$DNS_PORT" --arg url "$BLOCKLIST_URL" '.response |
        .forwarders == [$endpoint] and .forwarderProtocol == "Udp" and
        .locallyServedDnsZones == false and .dnssecValidation == false and
        .qpmPrefixLimitsIPv4 == [] and .qpmPrefixLimitsIPv6 == [] and
        .enableBlocking and .blockingType == "NxDomain" and .blockListUrls == [$url] and
        .enableDnsOverTls and .dnsTlsCertificatePath == "/tls/server.pfx"' >/dev/null \
    || fail "The server did not apply the requested DNS settings."

request settings/forceUpdateBlockLists >/dev/null || fail "Could not refresh the block list."
deadline=$((SECONDS + 120))
until request dashboard/stats/get | jq -e '.response.stats.blockListZones == 100000' >/dev/null; do
    ((SECONDS < deadline)) || fail "Expected 100,000 entries from the synthetic list."
    sleep 2
done
request user/logout >/dev/null || fail "Could not close the setup session."
