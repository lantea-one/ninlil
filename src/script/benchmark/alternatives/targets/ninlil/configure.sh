#!/usr/bin/env bash
# Configure a fresh Ninlil instance from the load generator on the benchmark network.
# TARGET_IP, API_PORT, DNS_PORT and UPSTREAM_IP identify its listeners
# and the fake upstream. BLOCKLIST_URL points to the plain synthetic domain list.
# The NINLIL_IDENTITY_BOOTSTRAP_ADMINISTRATOR_USER_NAME and
# NINLIL_IDENTITY_BOOTSTRAP_ADMINISTRATOR_PASSWORD environment variables supply the login.
# Exit successfully when Ninlil has applied the list or write a diagnostic to stderr.
set -euo pipefail

: "${TARGET_IP:?}" "${API_PORT:?}" "${DNS_PORT:?}" "${UPSTREAM_IP:?}" "${BLOCKLIST_URL:?}" \
    "${NINLIL_IDENTITY_BOOTSTRAP_ADMINISTRATOR_USER_NAME:?}" "${NINLIL_IDENTITY_BOOTSTRAP_ADMINISTRATOR_PASSWORD:?}"

api="https://$TARGET_IP:$API_PORT/api"

fail() {
    echo "Ninlil configuration failed. $*" >&2
    exit 1
}

# The API serves a self-signed certificate on the isolated network.
http() {
    curl --disable --noproxy '*' --insecure --fail --silent --show-error --max-time 10 "$@"
}

deadline=$((SECONDS + 60))
until http --output /dev/null "https://$TARGET_IP:$API_PORT/status" 2>/dev/null; do
    ((SECONDS < deadline)) || fail "The HTTPS listener did not become ready."
    sleep 1
done

# Read the bootstrap password from the environment and pass credentials over stdin so
# they do not appear in curl's arguments.
token="$(jq -nc '{
    userName: env.NINLIL_IDENTITY_BOOTSTRAP_ADMINISTRATOR_USER_NAME,
    password: env.NINLIL_IDENTITY_BOOTSTRAP_ADMINISTRATOR_PASSWORD
}' | http --header 'Content-Type: application/json' --data-binary @- "$api/auth/login" \
    | jq -er '.accessToken | strings | select(length > 0)')" || fail "Bootstrap login did not return an access token."

request() {
    local path="$1"
    shift
    printf 'Authorization: Bearer %s\n' "$token" \
        | http --header @- --header 'Content-Type: application/json' "$@" "$api/$path"
}

request 'forwarders?take=1' | jq -e '.totalCount == 0' >/dev/null \
    || fail "The benchmark requires an empty forwarder table."

forwarder="$(jq -nc --arg definition "udp://$UPSTREAM_IP:$DNS_PORT" \
    '{name: "Benchmark upstream", definitionString: $definition, sortOrder: 0, isDisabled: false}')"
request forwarders --data-binary "$forwarder" >/dev/null || fail "Could not create the fake upstream forwarder."

list="$(jq -nc --arg url "$BLOCKLIST_URL" \
    '{name: "Benchmark block list", kind: "Domain", action: "Block", source: "Subscribed", subscriptionUrl: $url, isDisabled: false}')"
list_id="$(request filter-lists --data-binary "$list" | jq -er '.id')" || fail "Could not subscribe to the benchmark block list."

# The default group applies the subscribed list to load generator queries without
# relying on a particular client identity.
group_id="$(request client-groups --data-binary '{"name":"Benchmark clients","isDefault":true,"isDisabled":false}' \
    | jq -er '.id')" || fail "Could not create the default client group."
assignment="$(jq -nc --arg id "$list_id" '{listId: $id}')"
request "client-groups/$group_id/list-assignments" --data-binary "$assignment" >/dev/null \
    || fail "Could not assign the subscribed list to the default client group."

# Ninlil checks for due subscriptions once per minute. The fetch timestamp is saved
# with the list entries, so it tells us when we can check the count.
deadline=$((SECONDS + 180))
until request "filter-lists/$list_id" | jq -e '.lastFetchedAtUtc != null' >/dev/null; do
    ((SECONDS < deadline)) || fail "The synthetic block list was not fetched within three minutes."
    sleep 2
done
request "filter-lists/$list_id/entries?take=1" | jq -e '.totalCount == 100000' >/dev/null \
    || fail "Expected 100,000 entries in the synthetic block list."

deadline=$((SECONDS + 15))
until dig @"$TARGET_IP" -p "$DNS_PORT" +time=2 +tries=1 +noall +comments b000000.block.bench.test. A \
    | grep -q 'status: NXDOMAIN,'; do
    ((SECONDS < deadline)) || fail "The subscribed list did not return NXDOMAIN for b000000.block.bench.test."
    sleep 1
done
