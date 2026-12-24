# REST API

Everything the [admin console](admin-console.md) does is a REST call, and the API covers more than
the console shows. This page shows you how to find the API documents, sign in, call the API from a
script, page through a list, read an error and connect to the live event hub.

The API speaks JSON over HTTPS. The commands on this page use the Quick start ports (`18443` for
HTTPS) and the Quick start administrator. The default HTTPS port is `443`. They use `-k` because the
self-signed certificate that Ninlil makes is not trusted by `curl`.

## Before you start

1. A running Ninlil with a known administrator ([Quick start](getting-started/quick-start.md)).
2. `curl`. Check it:

    ```bash
    curl --version
    ```

    It prints a version line. `command not found` means `curl` is missing.
3. Know the routes you need:

    | What | Route |
    |---|---|
    | Swagger UI, to read and try every call | `/swagger` (redirects to `/swagger/index.html`) |
    | The OpenAPI document (JSON) | `/swagger/v1/swagger.json` |
    | ReDoc reference | `/documentation` (the page loads its viewer script from `cdn.jsdelivr.net`, so the browser needs internet access) |
    | Health | `GET /status` |
    | Sign in | `POST /api/auth/login` |
    | Live events | `/hubs/events` (SignalR) |

    The API answers on both web ports. Use the HTTPS port: the plain-HTTP port sends tokens in the
    clear. There is no API version in the address and no CORS, so a browser page from another origin
    cannot call the API. A `curl` call is not affected.

Two kinds of credential work, and both carry the permissions of the account behind them:

- An **access token** is a JSON Web Token (JWT) from signing in. It lasts 15 minutes
  ([`NINLIL_JWT_ACCESS_TOKEN_LIFETIME`](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#identity-authentication--sso)).
- An **API token** is a long-lived secret you create for a program that runs unattended.

Each call needs the permission its route names, such as `zones:write`.
[Account zone grants](guides/security/security.md#limit-an-account-to-selected-zones)
also apply to personal API tokens and existing sign-ins.

The examples call the API on `127.0.0.1` with `curl -k`, which skips the certificate check.
That is safe only on the machine that runs Ninlil; see [Self-signed certificate](getting-started/quick-start.md#self-signed-certificate).

## Steps

### Sign in

For directory accounts, first check that `GET /api/auth/sso` returns `ldapEnabled: true`.
Send `"useLdap": true` in the login body over HTTPS with a trusted server certificate.
Omitting it selects local authentication. Ninlil never tries the other method on failure.
The two-factor and token steps are the same for both methods. See
[Sign in with LDAP](guides/security/security.md#sign-in-with-ldap) for `/api/ldap-settings`.

1. Send the user name and password. The commands keep the two tokens in the shell variables
   `TOKEN` and `REFRESH`. The `sed` commands cut the values out of the answer. You can also copy
   the values by hand:

    ```bash
    LOGIN=$(curl -k -s https://127.0.0.1:18443/api/auth/login -H 'Content-Type: application/json' -d '{"userName":"admin","password":"Change-Me-Now1!"}')
    echo "$LOGIN"
    TOKEN=$(echo "$LOGIN" | sed -n 's/.*"accessToken":"\([^"]*\)".*/\1/p')
    REFRESH=$(echo "$LOGIN" | sed -n 's/.*"refreshToken":"\([^"]*\)".*/\1/p')
    ```

    ```text
    {"requiresTwoFactor":false,"mfaToken":null,"accessToken":"eyJhbGciOi...","expiresAtUtc":"2026-11-14T03:09:55.8648095+00:00","refreshToken":"a0iJqn-Vzk..."}
    ```

    (Your values differ.) The request body is `userName`, `password` and, optionally, `rememberMe`
    and `refreshTokenDelivery`.
2. If the answer says `"requiresTwoFactor":true`, the account uses two-factor sign-in. Send the
   `mfaToken` from the answer with a code to `POST /api/auth/login/two-factor`. `provider` is
   `Authenticator`, `Email` or `RecoveryCode`. The answer has the same shape as step 1:

    ```bash
    curl -k -s https://127.0.0.1:18443/api/auth/login/two-factor -H 'Content-Type: application/json' -d '{"mfaToken":"<mfa-token>","code":"123456","provider":"Authenticator"}'
    ```

3. Call the API with the access token in an `Authorization: Bearer` header. List the zones:

    ```bash
    curl -k -s https://127.0.0.1:18443/api/zones -H "Authorization: Bearer $TOKEN"
    ```

    ```text
    {"items":[],"skip":0,"take":50,"totalCount":0}
    ```

### Create and change things

1. Create an object with `POST` and a JSON body. Send `Content-Type: application/json`. A success
   answers `201` and the created object:

    ```bash
    curl -k -s -w '\n[HTTP %{http_code}]\n' https://127.0.0.1:18443/api/zones -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' -d '{"name":"one.test","type":"Primary"}'
    ```

    ```text
    {"id":"84c60fae-3468-48f1-b363-c7b9f191a3da","name":"one.test","type":"Primary","isDnssecSigned":false, ...}
    [HTTP 201]
    ```

    Copy the `id`. The next commands call it `<zone-id>`.
2. Change part of an object with `PATCH`. The body is an
   [RFC 7396](https://www.rfc-editor.org/rfc/rfc7396) JSON merge patch: a field you leave out
   stays, a field you set replaces the old value, and `null` clears a field that may be empty:

    ```bash
    curl -k -s -w '[HTTP %{http_code}]\n' -X PATCH https://127.0.0.1:18443/api/zones/<zone-id> -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' -d '{"isDisabled":true,"comments":null}'
    ```

    ```text
    [HTTP 204]
    ```

    `204` has no body. Read the zone again to see the result. A `PATCH` ignores a field it does not
    know, so a misspelled name still answers `204`.
3. A settings `PATCH` answers `200` with a note that says whether the change is live or needs a
   restart, as in the console:

    ```bash
    curl -k -s -X PATCH https://127.0.0.1:18443/api/forwarding-settings -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' -d '{"enable":false}'
    ```

    ```text
    {"note":"Written to the configuration file. This setting is read live, so it takes effect immediately -- no restart required."}
    ```

    A live change reaches the running server within about a second. A `GET` straight after the
    `PATCH` can still return the old values, so read again after a moment.

`GET /api/identity-settings` returns the password rules and e-mail change confirmation policy.
Remove `defaultLockoutTimeSpan`, `maxFailedAccessAttempts` and `allowedForNewUsers` from clients.
A `PATCH` ignores these fields and applies any supported changes in the same request. With only
unknown fields it returns `200` and a note that there is nothing to change. The settings file
stays untouched. To limit sign-in attempts, use `/api/admin-login-rate-limit-settings`.

An enum field, such as `type` here, takes one of the names the OpenAPI document lists. Case does not
matter. A number, a digit string or an unknown name answers `400` and the message lists the valid
names.

### Page through a list

Every list route takes `skip` (how many items to leave out) and `take` (how many to return). The
answer repeats both and adds `totalCount`:

```bash
curl -k -s "https://127.0.0.1:18443/api/zones?skip=1&take=1" -H "Authorization: Bearer $TOKEN"
```

```text
{"items":[{"id":"...","name":"two.test", ...}],"skip":1,"take":1,"totalCount":3}
```

- `take` defaults to 50. A value above 500 becomes 500. A `take` of 0 or less becomes 50.
- A negative `skip` becomes 0. A `skip` that is not a number answers `400`.
- There is no general `search` parameter. A list route that can be filtered has its own named
  parameters. The query log takes `clientAddress`, `domain`, `queriedType`, `responseCode`,
  `fromUtc`, `toUtc`, `clientIdentifier`, `clientProtocolVersion`, `answerSource`, `blocked`,
  `blockListId`, `upstream` and `opcode`. This example finds two entries by domain.

    ```bash
    curl -k -s "https://127.0.0.1:18443/api/query-log?domain=one.test&take=2" -H "Authorization: Bearer $TOKEN"
    ```

  Swagger UI shows the parameters of every route.

### Read statistics

Use a token with `querylog:read` to read DNS statistics. For example, this request
returns hourly query counts for one UTC day.

```bash
curl -k -H 'Authorization: Bearer <token>' \
  'https://127.0.0.1:18443/api/statistics/timeseries?fromUtc=2026-01-01T00:00:00Z&toUtc=2026-01-02T00:00:00Z&bucket=Hour'
```

Replace the dates with a range in your retained history. All time ranges require
`fromUtc` and `toUtc`. The API includes whole buckets that overlap the requested
range. A boundary at exactly the end is excluded. Equal endpoints give an empty
range. A reversed range or more than 48 hours with `bucket=Minute` returns 400.
Omit `nodeId` to combine the nodes in this database, or supply a node ID to
restrict the results. An unknown ID gives no data.

| GET path under `/api/statistics/` | What to request |
|---|---|
| `nodes` | Find reporting node IDs and peer names. `isThisNode` identifies the current node. |
| `summary` | Read query totals, denials, cache hits, NXDOMAIN, SERVFAIL and mean latency in microseconds. Older or longer ranges use hourly data. |
| `timeseries` | Add `bucket=Minute` or `bucket=Hour` for total, blocked and cached queries over time. |
| `top` | Choose `kind=Domain`, `BlockedDomain` or `Client`. The default is 10 items, capped at 100. The key `:other:` groups overflow entries. |
| `mix` | Read counts by query type, response code and answer source. Both `top` and `mix` use hourly data. |
| `upstreams` | Choose a bucket size for per-upstream counts and average latency over the range and in each bucket. |

The two DHCP routes require `dhcpscopes:read`. Use `GET /api/statistics/dhcp/summary`
without a range or node filter for this node's configured modes and live local
pool utilisation. Slot counts are decimal strings so large IPv6 pools keep their
precision. Pool percentages count each occupied slot once, in order of active
lease, offer, reservation and other occupancy such as quarantine. The raw counts
can overlap and include reservations outside the pool.

For message counts, relay outcomes and lease samples, use
`GET /api/statistics/dhcp/timeseries` with the time range, bucket size, optional
node ID and `protocol=IPv4` or `protocol=IPv6`. A null `activeLeases` means there
was no sample for that bucket.

### Enable HTTP/3 on the shared web listener

With `weblistensettings:write`, send `{"enableHttp3":true}` to
`PATCH /api/web-listen-settings`. A successful write requires a full restart.
With `weblistensettings:read`, `GET /api/web-listen-settings` reports the value
requested at startup. To verify negotiation and UDP reachability, follow
[HTTP/3 on the HTTPS port](guides/dns/encrypted-transports.md#quic-on-the-web-listener).

### Look up one DNS name

Send `POST /api/dns-lookup` with `dnslookup:manage` and a JSON body like this one.
Replace the example address with a DNS server the Ninlil host can reach.

```json
{
  "name": "www.example.test.",
  "type": "A",
  "server": "192.0.2.53:5353",
  "transport": "Udp"
}
```

All four fields are required. Choose `Udp`, `Tcp`, `Tls`, `Https`, `Quic` or `DnsCrypt`.
The question uses class IN. Zone transfers and protocol metadata types are excluded.
A 200 response includes `responseCode`, `serverAddress`, `port`, `elapsedMilliseconds`,
flags and the `answers`, `authority` and `additional` arrays. DNS errors such as
`REFUSED` also use 200. Invalid input returns 400. The server admits eight concurrent
diagnostic requests per process and returns 429 for excess work. A failed exchange
returns 502. The eight-second deadline includes host resolution and returns 504 on expiry.
See [server and transport formats](guides/dns/forwarding-and-recursion.md#query-a-dns-server-directly).

### Search administrative and server activity

Use `GET /api/logs/audit` with `auditlog:read` or `GET /api/logs/server` with
`serverlog:read`. Both accept inclusive `fromUtc` and `toUtc` timestamps, `minimumSeverity`,
`skip` and `take`. The default window is 30 days and the maximum is 31. A page defaults
to 50 entries and holds at most 500. For example, `GET /api/logs/server?minimumSeverity=Warning&take=10`
returns the newest ten matching entries and the total count. Audit entries use
`Information`. See [recorded events and limits](guides/security/security.md#review-administrative-and-server-activity).

### Search the query log

Use an account with `querylog:read`. To find a denial and identify the policy behind it, run

```bash
curl -k -s "https://127.0.0.1:18443/api/query-log?blocked=true&take=10" -H "Authorization: Bearer $TOKEN"
```

Look at `blockKind`. A list match can include `blockListId`, `blockListName` and
`blockRule`. A client pause or schedule needs no list. Set `blocked=false` to exclude
denials, or leave the filter out for all sources. Combine filters to narrow the result.

| To find | Query parameters |
|---|---|
| Dynamic updates, even with an SOA question | `opcode=Update` |
| Cache hits | `answerSource=Cache` |
| Replies from the forwarder named Primary | `answerSource=Forwarder&upstream=Primary` |
| Denials from a particular list | `blocked=true&blockListId=<list-uuid>` |

The upstream filter compares the first 255 UTF-16 code units of the label, preserving whole
characters and matching case. A recursive lookup uses `recursive`. Cached
replies have no upstream. Each entry reports the answer source, opcode, processing
time in microseconds and whether the answer carried the AD flag. A zero time means
no measurement was recorded. Older entries without an opcode read as `Query`.

At full detail, `answerSummary` can contain up to 512 characters of answer records.
At `DomainRedacted` or a stricter privacy level, the server removes the queried name,
matching rule and answer summary before writing new entries. This setting leaves
existing records unchanged. Policy and upstream labels remain visible. A conditional
forwarder uses its configured zone name, which can match the queried name at the
zone apex. Avoid putting client details in these labels.

### Renew the access token

Renew the access token before it expires, with the refresh token from the sign-in. Each refresh
token works once, and the answer holds the next one. Put it in `REFRESH` for the next renewal:

```bash
curl -k -s https://127.0.0.1:18443/api/auth/refresh -H 'Content-Type: application/json' -d "{\"refreshToken\":\"$REFRESH\"}"
```

```text
{"accessToken":"eyJhbGciOi...","expiresAtUtc":"2026-11-14T03:24:55.1234567+00:00","refreshToken":"Trqd_-lmMt..."}
```

The refresh token lasts 30 days
([`NINLIL_JWT_REFRESH_TOKEN_LIFETIME`](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#identity-authentication--sso)).
A used, revoked or expired refresh token answers `401`. Send refresh requests to the node that
issued the token when the cluster uses separate databases.

Keep the replacement from each successful response. If the server completes the refresh and
the connection drops before you receive the replacement in the body (or the `Set-Cookie` header
for cookie delivery), the old token is already revoked. Sign in again if refresh still returns
`401` after connectivity returns. A rejected retry leaves an issued replacement valid.

### Use an API token for a script

1. Create the token. The answer shows its `rawToken` once. Copy it:

    ```bash
    curl -k -s https://127.0.0.1:18443/api/api-tokens -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' -d '{"name":"backup script","oneTime":false}'
    ```

    ```text
    {"rawToken":"KpkPNpTpp1Wg...","token":{"id":"a07a9db8-5ff0-4e69-bb73-3ab221b8202a","name":"backup script","type":"Static","createdAtUtc":"2026-11-14T02:52:48.1494056+00:00","expiresAtUtc":null,"consumedAtUtc":null,"revokedAtUtc":null}}
    ```

    `"oneTime":true` makes a token that works for one call. Add
    `"expiresAtUtc":"2027-08-31T00:00:00+00:00"` to give it an end date. In the console:
    **API Tokens**, **New**. A token without an end date stays valid until you revoke it, so give a
    script's token an end date or revoke it when you stop using it.
2. Use it with the header `Authorization: ApiToken <raw-token>`. The word is `ApiToken`, not
   `Bearer`:

    ```bash
    curl -k -s https://127.0.0.1:18443/api/zones -H 'Authorization: ApiToken <raw-token>'
    ```

3. Revoke it with its `id`. A revoked token answers `401`:

    ```bash
    curl -k -s -X DELETE -w '[HTTP %{http_code}]\n' https://127.0.0.1:18443/api/api-tokens/<token-id> -H "Authorization: Bearer $TOKEN"
    ```

    ```text
    [HTTP 204]
    ```

### Check that Ninlil is healthy

`GET /status` needs no credential and returns the overall state:

```bash
curl -k -s https://127.0.0.1:18443/status
```

```text
{"status":"Healthy","components":null}
```

With an access token whose account holds `status:read`, it adds one entry for each subsystem:

```bash
curl -k -s https://127.0.0.1:18443/status -H "Authorization: Bearer $TOKEN"
```

```text
{"status":"Healthy","components":[{"name":"storage","status":"Healthy","description":"Sqlite storage is reachable.","error":null},{"name":"tlsCertificate", ...
```

The status is `Healthy`, `Degraded` or `Unhealthy`. [Troubleshooting](troubleshooting.md) explains
what to do with a component that is not `Healthy`.

### Sign out

Revoke the refresh token. No access token is needed, and the answer is `204` even for an unknown
token:

```bash
curl -k -s -o /dev/null -w '%{http_code}\n' https://127.0.0.1:18443/api/auth/logout -H 'Content-Type: application/json' -d "{\"refreshToken\":\"$REFRESH\"}"
```

```text
204
```

## Errors

Error answers are JSON with a `status` and a `traceId` that you can find in the log.

| Status | Meaning | Example body |
|---|---|---|
| `400` | The request is wrong. `errors` names each field. | `{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.","status":400,"errors":{"$.type":["'Bogus' is not a valid value for ZoneTypeEnum. Valid values: Primary, Secondary, Stub, ..."]},"traceId":"..."}` |
| `401` | No valid credential. The header `www-authenticate: Bearer` is set and the body is empty or `{"title":"Unauthorized", ...}`. | |
| `403` | The account lacks the permission. The body is empty. | |
| `404` | Unknown id. `entityType` and `entityId` name it. | `{"type":"https://httpstatuses.io/404","title":"Not found.","status":404,"detail":"Zone '<id>' could not be found.","entityType":"Zone","entityId":"<id>","traceId":"..."}` |
| `409` | The name is taken. | `{"type":"https://httpstatuses.io/409","title":"Conflict.","status":409,"detail":"A zone named 'one.test' already exists.","traceId":"..."}` |
| `415` | The `Content-Type: application/json` header is missing. | `{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.16","title":"Unsupported Media Type","status":415,"traceId":"..."}` |
| `429` | Too many sign-in attempts. The `Retry-After` header holds the seconds to wait. | |

## The event hub

The console's live feed uses a [SignalR](https://learn.microsoft.com/en-us/aspnet/core/signalr/introduction)
hub at `/hubs/events`. Your own program can connect with any SignalR client. The hub only pushes
events. It has no methods to call.

1. Sign in and keep the access token ([Sign in](#sign-in)). A JWT and an API token both work.
2. Connect to `https://<host>:<port>/hubs/events` and send the token in the `Authorization` header
   of the negotiate request. A browser cannot set a header on a WebSocket request, so the hub also
   accepts the token as the `access_token` query parameter. Only the routes under `/hubs` accept it
   that way. Check the connection door with `curl`:

    ```bash
    curl -k -s -X POST "https://127.0.0.1:18443/hubs/events/negotiate?negotiateVersion=1" -H "Authorization: Bearer $TOKEN"
    ```

    ```text
    {"negotiateVersion":1,"connectionId":"65_frgKZRyGIOJoOzNLnTQ","connectionToken":"XjjM-SDBTNc_meI0cF-vuw","availableTransports":[{"transport":"WebSockets","transferFormats":["Text","Binary"]},{"transport":"ServerSentEvents", ...
    ```

    Without a credential the answer is `401`.
3. Listen for these four methods. Each carries one JSON object with camelCase fields:

    | Method | Fields | Needs |
    |---|---|---|
    | `DnsQueryReceived` | `occurredAtUtc`, `protocol`, `remoteAddress`, `queriedName`, `queriedType` | `querylog:read` |
    | `DnsQueryAnswered` | the fields above, plus `responseCode`, `answerCount`, `opcode`, `answerSource`, `upstream`, `elapsedMicroseconds`, `isAuthenticData`, `blockKind`, `blockListId`, `blockListName`, `blockRule`, `answerSummary` | `querylog:read` |
    | `DnsZoneChanged` | `occurredAtUtc`, `zoneId`, `zoneName` | `zones:read` and access to the zone at delivery |
    | `DnsCacheEvicted` | `occurredAtUtc`, `reason`, `entryCount` | `recursivesettings:read` |

For `DnsQueryAnswered`, the source identifies the component that supplied the final reply.
A forwarding lookup names its configured forwarder or conditional zone in `upstream`.
An iterative lookup reports `recursive`. Cache hits omit the upstream. A policy denial
can identify a pause, schedule, matching rule or list. A DNS UPDATE carries its own
opcode even when the question type is SOA.

The publishing server builds `answerSummary` only with query logging enabled at the
`Full` privacy level. It includes up to 512 characters from the answer section and
excludes zone transfers and TKEY and TSIG records. The live feed can still carry client
addresses, queried names and matching rules even when stored queries are redacted.
Restrict `querylog:read` to viewers who may see those details.

The server decides which methods a connection receives when it opens, from the permissions in its
token. A permission you gain or lose applies after the next reconnect. The server checks zone
grants again at delivery, even on a connection that stays open. The server closes a
connection when its access token expires, so a client must reconnect with a fresh token. The
browser client does so automatically.

Clients with the same event permission share a queue. For example, if one query viewer stops
reading, other query viewers can wait longer for their next event. Zone and cache events have
separate queues, and query logging continues independently. Each queue holds 2,000 events.
When a queue fills, the server drops the oldest queued event for everyone in that group.
A warning reports the total number of skipped feed events at most once per minute.

## Check that it worked

A call without a token is refused:

```bash
curl -k -s -o /dev/null -w '%{http_code}\n' https://127.0.0.1:18443/api/zones
```

```text
401
```

Open `https://127.0.0.1:18443/swagger` in a browser, choose **Authorize** and try a call. The dialog
offers two schemes:

- **Bearer**: paste the access token without the word `Bearer`.
- **ApiToken**: type the whole header value, the word `ApiToken`, a space and the raw token (for
  example `ApiToken 7f2e...`). Swagger UI sends this field as typed, so the prefix has to be part
  of it. A raw token without the prefix answers `401`.

The two fields are alternatives: fill only one. Swagger UI sends one `Authorization` header, and
with both filled the value of the **ApiToken** field is the one sent. A mistyped token there makes
protected calls answer `401`, even though the access token is valid.

Swagger UI offers these credentials on operations that require an administrator or a signed-in
user. Public operations such as login and the basic health check require neither. Cluster peers
sign requests with their TSIG key.

If you use the generated Angular client outside the console, supply the full header value,
including the `ApiToken ` prefix, in `apiKeys['ApiToken']` or its fallback `apiKeys['Authorization']`.
The console uses its HTTP interceptor to attach the signed-in user's bearer token.

## Common mistakes

- **`curl` prints `SSL certificate problem: self-signed certificate`.** Add `-k`, or install a
  trusted certificate ([Security](guides/security/security.md)).
- **Every call answers `401`.** The access token expired after 15 minutes or is missing. Sign in
  again or refresh it. With an API token, check that the header starts with `ApiToken ` and not
  `Bearer `. A token in the `access_token` query parameter works only on `/hubs` routes.
- **A call answers `403`.** The account lacks the permission the route needs. Swagger UI shows it in
  the call's description.
- **A call answers `415`.** Add `-H 'Content-Type: application/json'`.
- **A call answers `400` with `is not a valid value for ...`.** Use one of the names the message
  lists.
- **The sign-in answers `429`.** The address reached the sign-in limit (5 attempts in 5 minutes by
  default). Wait for `Retry-After` seconds.

## Next steps

- [Using the admin console](admin-console.md): the same operations in the browser.
- [Troubleshooting](troubleshooting.md): sign-in problems and health components.
- [Security](guides/security/security.md): roles, permissions and the sign-in limit.
- The [README](https://git.lantea.one/lantea-one/ninlil/src/branch/main/README.md#rest-api) for the
  complete reference.
