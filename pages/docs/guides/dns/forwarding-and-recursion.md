# Forwarding and recursion

This page shows how to let Ninlil answer queries for names it does not host. It can find the answer
in two ways:

- **Forwarding.** Ninlil sends the query to one or more **forwarders**, DNS servers you name, and
  relays the answer.
- **Recursion.** Ninlil asks the servers of the DNS tree itself, starting at the root servers and
  following the delegations down to the server that holds the answer.

Both are off by default, because a server that answers anyone can be misused in an attack. A query
reaches them in this order: a name inside a zone Ninlil hosts is answered from the zone.
Next, a hosts file can supply an address or reverse answer. Otherwise, Ninlil tries forwarding if it is on, then recursion if allowed. A selected proxied set blocks direct recursive fallback.
Ninlil validates DNSSEC for forwarded and recursive answers.

## Query a DNS server directly

Use **DNS Lookup** to compare a server's reply with what a client sees through Ninlil.
The Ninlil host sends the question directly, even when forwarding is off. The tool
bypasses the local answer cache, filtering and forwarder selection. It leaves the
forwarding configuration unchanged.

Grant `dnslookup:manage` only to operators trusted to contact DNS servers reachable from
this host, including private and loopback addresses. A zone restriction does not limit
where this tool sends questions. Each successful request records the action in the admin
audit log without the question or server. The destination can see the question.

1. Open **DNS Lookup**. Enter the name, such as `www.example.test`, or `.` for the root.
   Select a record type. For a PTR query, enter the reverse name, such as
   `4.2.0.192.in-addr.arpa.`.
2. Choose the transport and enter the server. For a custom port, use
   `192.0.2.53:5353` or `[2001:db8::53]:5353`. For a host name, Ninlil asks the
   system resolver and uses the first unicast address it returns.
3. Choose **Run lookup**. Check the responding address, DNS response code, elapsed time
   and flags, then read the answer, authority and additional sections. The TTL is in
   seconds. Opaque data appears as a byte count and hexadecimal octets.

| Transport | Server example | Behavior |
|---|---|---|
| UDP | `192.0.2.53` | Port 53, with a TCP retry for a truncated reply |
| TCP | `[2001:db8::53]:5353` | TCP from the first attempt, port 53 by default |
| TLS | `resolver.example.test` | DNS over TLS, port 853 by default |
| HTTPS | `https://resolver.example.test/dns-query` | DNS message POST to this URL, without redirects, credentials, query strings or fragments |
| QUIC | `resolver.example.test` | DNS over QUIC, port 853 by default, requires QUIC support on the host |
| DNSCrypt | `sdns://…` | Supply a complete DNSCrypt provider stamp |

Use a host name that matches the server certificate for TLS, HTTPS and QUIC. The
diagnostic asks for recursion. The AD flag reports the upstream's assertion. Ninlil
does not perform local DNSSEC validation on this path. A DNS error such as `NXDOMAIN`
is still a reply. A transport failure means there was no usable reply.

## Home network defaults

Two protections are on by default **including after an upgrade**. They apply to clients allowed
to use recursive service, before Ninlil uses a global or scoped forwarder or starts iterative resolution.
Hosted zones and matching conditional forwarders take priority. For example, to use a separate
DNS server for a private network, add a forwarder zone for `168.192.in-addr.arpa` pointing to it.

- **Private reverse lookups.** Ninlil answers locally served reverse zones as empty zones
  ([RFC 6303 §3](https://www.rfc-editor.org/rfc/rfc6303.html#section-3) and
  [RFC 7793](https://www.rfc-editor.org/rfc/rfc7793.html)). A query for
  `1.1.168.192.in-addr.arpa.` returns authoritative NXDOMAIN with the zone's SOA. The apex
  itself has SOA and NS records. This rule leaves discovery names under `resolver.arpa` alone.
  Set `DnsServer:Hygiene:AnswerPrivateReverseLocally` to `false` to send these queries through
  the usual upstream path.
- **Single-label names.** The first source that knows a bare name answers, even if it has no
  record of the requested type (NODATA). Ninlil checks these sources in order.

    1. **DHCP registrations.** A scope needs a DNS zone. Ninlil uses the A and AAAA records
       DHCP registered there, so a lease name that conflicts with a static record cannot
       override it. If several zones contain the name, a scope whose address range includes
       the client takes priority. Zone name breaks ties. Once the lease record disappears
       from the zone cache, it stops answering.
    2. **Hosts files.** Configured hosts files answer A and AAAA questions for bare names.
       A name with no address of the requested family returns NODATA.
    3. **Local domain.** Set `DnsServer:Hygiene:LocalDomain` to `lan` to try `printer.lan`
       for `printer.` in a zone Ninlil hosts. An empty value (the default) disables this step.
       A forwarder zone cannot supply these answers. The reply uses the bare owner and stored
       TTL. For a CNAME, the client follows the alias. This lookup expands a query, whereas
       the hosts-file `ExpandDomain` setting adds a qualified name for a file entry.
    4. **Unknown names.** Ninlil returns NXDOMAIN without an SOA so that a new registration
       can be found immediately. Set `DnsServer:Hygiene:KeepSingleLabelNamesLocal` to `false`
       to allow unknown names upstream. Local lookups still run first.

**Rebind protection** is off by default, including after upgrades. Some services publish
private addresses in public DNS. Set `DnsServer:Hygiene:RebindProtection` to `true` to remove
private A and AAAA records from forwarded and recursive answers, including cache hits.
DNS64 also checks source IPv4 addresses before synthesis. Ninlil keeps public addresses
and aliases. If the answer becomes empty, the client sees
NOERROR with no answers (NODATA). The query log records the block kind `Rebind`. Local
answers, including bare names, bypass this check.

The check covers private IPv4 networks, `0.0.0.0/8`, shared address space (`100.64.0.0/10`),
loopback, link-local and IPv6 unique local addresses. IPv4-mapped IPv6 addresses follow
the IPv4 rules. To allow a trusted service, add its DNS name to the
`DnsServer:Hygiene:RebindProtectionExemptDomains` list. For example, `vpn.example.com`
also exempts `login.vpn.example.com`. Choose the narrowest domain you trust. The list
defaults to empty and has no environment variable. Changes apply to the next lookup
without flushing the cache.

Open **Presets & Settings → Home network** to change these defaults. Enter one exempt
domain per line and choose **Save**. If the console warns that the local domain has no
hosted zone, add a zone or correct the domain, then reload the page.

Read the live settings with `GET /api/hygiene-settings` (`hygienesettings:read`).
When `localDomain` is set and `localDomainZoneFound` is false, check that the domain
belongs to an active hosted zone. A zone change updates this indicator automatically.
Apply a merge patch with `hygienesettings:write` to change just the fields you supply.

```bash
curl -k -X PATCH https://127.0.0.1:18443/api/hygiene-settings -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"localDomain":"lan","rebindProtection":true,"rebindProtectionExemptDomains":["vpn.example.com"]}'
```

The server reloads the settings without a restart. Send `"localDomain":""` to stop
searching a hosted domain or `"rebindProtectionExemptDomains":[]` to clear the list.
A supplied list replaces all entries from lower-priority configuration files.

To check the defaults, run `dig @127.0.0.1 -p 15300 -x 192.168.1.1` and
`dig @127.0.0.1 -p 15300 nas. A` from a permitted client, with no matching local zone or
conditional forwarder. The trailing dot keeps the client from appending a search domain.
Ninlil rejects standard queries containing multiple questions with FORMERR before choosing
an upstream ([RFC 9619 §4](https://www.rfc-editor.org/rfc/rfc9619.html#section-4)).

## Hosts files

Ninlil can answer A, AAAA and PTR queries from files on the server. The default path list
is empty. Add `/etc/hosts` on Linux or `C:\Windows\System32\drivers\etc\hosts` on Windows
to use the system hosts file. A directory adds its regular files in name order. Ninlil
skips symlinks inside directories and does not recurse. Paths apply to this node only.

Open **Presets & Settings → Hosts Files** to edit the ordered paths, expand bare names with a domain
and set the answer TTL and polling interval. With expansion set to `lan`, a file entry
`printer` also answers as `printer.lan`. The first name for an address supplies its PTR
answer, using the expanded name when applicable. Filtering, rewrites and authoritative zones take precedence over hosts files.

For a bare name such as `printer`, the local-name check runs when the client requests
recursion and has permission to use it. Ninlil checks DHCP registrations, hosts files
and the local domain in that order before using a global upstream. A matching conditional
forwarder takes precedence. The expanded name `printer.lan` can also answer clients
without recursion access.

An A or AAAA query for a known name with no address of that family returns NODATA.
Other types such as MX and TXT continue to the next resolver. The TTL defaults to 60 seconds.
Expansion creates an additional name in the table. The DNS hygiene local domain instead
tries a qualified name in a local zone after DHCP and hosts files miss.

For example, create `/etc/ninlil/hosts.d` and put `192.0.2.5 printer laser` in a file there.
To load the system file first and the directory second, send this JSON to
`PATCH /api/hosts-files-settings` on the node that owns those paths.

```json
{
  "paths": ["/etc/hosts", "/etc/ninlil/hosts.d"],
  "expandDomain": "lan",
  "timeToLiveSeconds": 60,
  "pollInterval": "00:00:30"
}
```

Both `printer.lan` and `laser.lan` now point to `192.0.2.5`. The PTR answer is
`printer.lan` unless an earlier file already names that address. Set `paths` to `[]`
to stop using hosts files. An empty `expandDomain` disables expansion.

Ninlil watches files and checks sizes and modification times every 30 seconds by default.
A reload publishes the whole table at once without restarting the server.
An unreadable or missing configured path keeps
its last loaded entries until it becomes readable, is removed from the configuration or Ninlil restarts.
Removing a file from a readable directory removes its entries. The status table shows
load errors and invalid line counts without exposing rejected file contents.

The service reads files as its operating-system account. Grant
`hostsfilessettings:write` only to administrators who may choose any file that account
can read. The settings API is at `GET/PATCH /api/hosts-files-settings` and
`GET /api/hosts-files-settings/status` reports load status with
`hostsfilessettings:read`.

The list accepts 32 paths. TTL ranges from 1 to 86400 seconds and polling from one
second to one day. The loader limits each file to 16 MiB, the total to 1,000,000 parsed
names and the file count to 4096. To fit a DNS message, a single name serves up to
4000 distinct IPv4 and 2048 distinct IPv6 addresses in file order. Ninlil logs a warning
when an answer reaches the limit and has to omit more addresses.

## Before you start

1. A running Ninlil and a signed-in API token, as in [Zones and records](zones-and-records.md)
   "Before you start". The commands use the Quick start values: the API on
   `https://127.0.0.1:18443` and DNS on port `15300`. `<token>` is the `accessToken` value.
2. A user that holds the `recursivesettings:write`, `forwardingsettings:write`, `forwarders:write`,
   `zones:write` and `accesscontrol:write` permissions.
3. `dig`, and an upstream server that Ninlil can reach on UDP and TCP port 53. This page uses the
   public resolver Quad9 (`9.9.9.9` and `149.112.112.112`). Check that it answers from this host:

    ```bash
    dig @9.9.9.9 example.com A +short
    ```

    ```text
    104.20.23.154
    172.66.147.243
    ```

    Your addresses differ. No output and a `timed out` message mean a firewall blocks the path.

The examples call the API on `127.0.0.1` with `curl -k`, which skips the certificate check.
That is safe only on the machine that runs Ninlil; see [Self-signed certificate](../../getting-started/quick-start.md#self-signed-certificate).

## Steps

### Allow recursive service

A client gets recursive service when its query has the RD (recursion desired) bit set, which every
stub resolver sets, and the client is **permitted recursion**. Ninlil answers any other client's
query for a name it does not host with `REFUSED`. Choose one of two ways.

1. To serve every client, turn recursion on
   ([`NINLIL_DNS_SERVER_RECURSIVE_ENABLE_RECURSION`](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#recursive-resolver)).
   The change takes effect at once, but the configuration reload can take about a second:

    ```bash
    curl -k -X PATCH https://127.0.0.1:18443/api/recursive-settings -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"enableRecursion":true}'
    ```

    ```text
    {"note":"Written to the configuration file. This setting is read live, so it takes effect immediately -- no restart required."}
    ```

    In the console: **Presets & Settings**, **Recursive Resolver**, tick **Recurse for a query this
    server does not itself host** and save.
2. To serve only some clients, leave recursion off and add an access rule instead. The `cidr` is an
   address or a network such as `192.168.1.0/24`:

    ```bash
    curl -k https://127.0.0.1:18443/api/access-control-rules -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"name":"Local network","cidr":"127.0.0.1","capabilities":["RecursionAccess"]}'
    ```

    ```text
    {"id":"...","name":"Local network","cidr":"127.0.0.1","capabilities":["RecursionAccess"],"isDisabled":false, ...
    ```

    In the console: **Access Control Rules**, **New rule**. The `dig` commands on this page come from
    `127.0.0.1`, so this rule serves them.

### Forward to global forwarders

**Global forwarders** serve queries without a matching zone or scoped set.

3. Turn forwarding on:

    ```bash
    curl -k -X PATCH https://127.0.0.1:18443/api/forwarding-settings -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"enable":true}'
    ```

    In the console: **Presets & Settings**, **Forwarding**. The variable is
    [`NINLIL_DNS_SERVER_FORWARDING_ENABLE`](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#forwarding).
4. Add a forwarder. `definitionString` says where to send queries. `sortOrder` puts the forwarder in
   line: lower values go first:

    ```bash
    curl -k https://127.0.0.1:18443/api/forwarders -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"name":"quad9","definitionString":"9.9.9.9","sortOrder":0}'
    curl -k https://127.0.0.1:18443/api/forwarders -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"name":"quad9-secondary","definitionString":"149.112.112.112","sortOrder":1}'
    ```

    ```text
    {"id":"...","name":"quad9","definitionString":"9.9.9.9","protocol":"Plain","sortOrder":0,"isDisabled":false, ...
    ```

    In the console: **Forwarders**, **New forwarder**. The form offers well-known public resolvers in
    a list and a field for a definition you type. These are the forms of `definitionString`:

    | `definitionString` | Meaning |
    |---|---|
    | `9.9.9.9` or `9.9.9.9:53` | Plain DNS over UDP, with TCP when an answer is truncated. Without a forwarding proxy, `udp://` and `tcp://` both use this behavior. |
    | `[2620:fe::fe]:53` | Plain DNS over IPv6. A port after an IPv6 address needs brackets. Without brackets the whole text is an address: `2620:fe::fe:53` is an IPv6 address on the default port, not address `2620:fe::fe` with port 53. |
    | `tls://dns.quad9.net` | DNS-over-TLS, port 853 unless you add `:<port>`. The host name is also the name Ninlil expects in the server's certificate. |
    | `https://dns.quad9.net/dns-query` | DNS-over-HTTPS. |
    | `quic://dns.example.net` | DNS-over-QUIC, port 853 unless you add `:<port>`. Needs `libmsquic` 2.4.20 or later on the host. |
    | `sdns://...` | A DNSCrypt stamp. See [Encrypted transports and DNS64](encrypted-transports.md). |

    For plain DNS over TCP, DNS-over-TLS and DNSCrypt over TCP, Ninlil sends the length and query
    together. This avoids a delay when the upstream waits to acknowledge a small TCP segment.

    Ninlil checks the syntax when you save and never looks a host name up at that point. A definition
    it cannot parse answers `400` with the reason, for example `a malformed bracketed IPv6 address` for
    `[2620:fe::fe`, or `is not a valid IPv6 address; an IPv6 address with a port must be written as
    [address]:port` for `2620:fe::fe::53`.

### Use a proxy for forwarding

Set `NINLIL_DNS_SERVER_FORWARDING_PROXY_URL` or `DnsServer:Forwarding:ProxyUrl` in
`appsettings.json` and restart Ninlil. Leave the value empty to use the default
forwarding behavior. For example, with a SOCKS5 proxy on the same host, set
`NINLIL_DNS_SERVER_FORWARDING_PROXY_URL=socks5://127.0.0.1:1080` and add a
`tls://dns.example.net` forwarder, replacing the example name with your resolver.

| Proxy example | Supported forwarders |
|---|---|
| `http://proxy.example.net:3128` | `https://` |
| `socks5://[2001:db8::1]:1080` | `https://`, `tls://` and `tcp://` |

Specify a host and port. The proxy must allow connections without authentication.
Credentials, paths, queries and fragments in the proxy address prevent startup.
Use a proxy IP address if the host cannot resolve the proxy name independently.
The proxy resolves forwarder names. Ninlil still checks the upstream certificate
for TLS and HTTPS. Plain TCP leaves the DNS question visible to the proxy.

Check global, scoped and zone forwarders before enabling the proxy. Bare addresses,
`udp://`, `quic://` and DNSCrypt stamps are incompatible. With SOCKS5, `tcp://` goes
straight to TCP. Ninlil rejects incompatible definitions on write and skips existing
incompatible entries. The same proxy carries health checks and DNSSEC lookups for
forwarded answers.

When a nonempty forwarder set is selected, Ninlil never retries directly. If every
attempt fails, Ninlil serves a stale answer when allowed or returns `SERVFAIL`.
A set with no compatible entries returns `SERVFAIL`. When forwarding is off or no
forwarders apply, ordinary recursion rules still apply. The **DNS Lookup** tool
continues to contact the operator's chosen server directly.

### Forward for a client or group

In **Forwarders → New forwarder**, choose **Global**, **Client** or **Client group** under
**Scope**. The selection applies to every server you add in that form. Use a unique name or
name prefix, even when another scope uses the same server. Browsing the selectors requires
`clients:read` or `clientgroups:read`. A saved target stays selected even if you cannot browse it.

For example, to send an office group's queries to its own resolver, replace the group ID below
with the ID from **Client groups** and submit this body to `POST /api/forwarders`.

```json
{
  "name": "Office DNS",
  "definitionString": "192.0.2.53",
  "clientGroupId": "ae9bd5e9-4bfe-4fd0-8b56-34c87fc76039"
}
```

For a registered device, use `clientId` with its registry UUID. Supply at most one ID.
Omitting both on creation or full replacement (`PUT`) makes the forwarder global. A `PATCH`
preserves omitted IDs. To switch from a group to a client in a single patch, send
`clientGroupId` as `null` and set `clientId`. Deleting or disabling the owner leaves its
forwarders out of the global set. Clear the scope explicitly to make them global.

Ninlil chooses **one set** before looking up a cached answer.

- The closest matching conditional forwarder zone wins.
- Otherwise, an enabled registered client's servers win, followed by its enabled group's servers.
- Other enabled groups match by source network or a case-insensitive ClientID from DoH, DoT or DoQ.
   For overlapping matches, the set with the lowest first `sortOrder` wins. The group UUID
   breaks ties. The default group applies when no enabled group matches.
- If no applicable set has enabled forwarders, Ninlil uses the global set.

A ClientID is a client-supplied label, so keep recursion access rules in place.
Failover stays within the chosen set. If every server in it fails, the normal stale-answer
and recursive fallback rules apply. The query log shows the selected forwarder on an
upstream answer. Configure scoped forwarders separately on each cluster node.

### Forward one domain to its own servers

A zone of the type `Forwarder` sends the names at and below its own name to its own list of servers
in place of global and scoped forwarders. Use one to send a private domain such as `corp.example` to the servers
that know it. The closest enabled zone above the queried name wins.

5. Create the zone. This example sends `corp.example` and every name below it to `192.0.2.53`. Use
   the address of a server you run. The forms are the ones in the table above:

    ```bash
    curl -k https://127.0.0.1:18443/api/zones -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"name":"corp.example","type":"Forwarder","forwarderAddresses":["192.0.2.53"]}'
    ```

    ```text
    {"id":"<forwarder-zone-id>","name":"corp.example","type":"Forwarder", ... "forwarderAddresses":["192.0.2.53"], ...
    ```

    Copy the `id` as `<forwarder-zone-id>`. In the console: **Zones**, **New zone**, type
    **Forwarder**.
6. The zone has `validateDnssec` off, which is right for a private domain. Turn it on only for a
   domain that is signed under the public root:

    ```bash
    curl -k -X PATCH https://127.0.0.1:18443/api/zones/<forwarder-zone-id> -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"validateDnssec":true}'
    ```

### Let a private domain pass DNSSEC validation

7. DNSSEC validation is on by default. A private domain has no chain of trust from the public root,
   so validation fails for it. Put the domain on the Insecure domains list. A name at or below an
   entry skips validation and is answered without the AD bit, so a forged answer for such a name is
   accepted: list only domains you control. Saving a list replaces the built-in
   one, so repeat the built-in names you still need (`home.arpa` and `internal` here):

    ```bash
    curl -k -X PATCH https://127.0.0.1:18443/api/recursive-settings -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"insecureDomains":["corp.example","home.arpa","internal"]}'
    ```

    To go back to the built-in list, send `{"insecureDomains":null}`. The console has the list under
    **Presets & Settings**, **Recursive Resolver**, with a **Restore defaults** button.

### Look at the caches and flush them

8. List this node's DNS caches, with sizes and hit counts:

    ```bash
    curl -k https://127.0.0.1:18443/api/dns-cache -H 'Authorization: Bearer <token>'
    ```

    ```text
    [{"name":"dnssec","entryCount":5,"maxEntries":10000,"hits":2,"misses":5},{"name":"forwarded","entryCount":5,"maxEntries":10000,"hits":1,"misses":6},{"name":"recursive","entryCount":84,"maxEntries":100000,"hits":276,"misses":119}]
    ```

9. Forget one name in every cache, or empty every cache. Both need the `recursivesettings:write`
   permission and neither touches another cluster node. The answer is the number of entries removed
   (your counts differ):

    ```bash
    curl -k -X DELETE https://127.0.0.1:18443/api/dns-cache/entries/example.com -H 'Authorization: Bearer <token>'
    curl -k -X DELETE https://127.0.0.1:18443/api/dns-cache -H 'Authorization: Bearer <token>'
    ```

    ```text
    {"removedEntryCount":5}
    {"removedEntryCount":89}
    ```

## Set cache lifetimes and retain forwarded answers

In **Forwarding** or **Recursive Resolver** settings, set **Minimum cache TTL** and
**Maximum cache TTL** independently. Each accepts whole seconds from `00:00:00` to
`7.00:00:00` in `[days.]hh:mm:ss` format. Zero disables that override and is the default.
A nonzero maximum must be at least the minimum.

For example, this request caps new forwarded cache entries at five minutes. Use the same
TTL fields with `PATCH /api/recursive-settings` for recursive entries.

```bash
curl -k -X PATCH https://127.0.0.1:18443/api/forwarding-settings \
  -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' \
  -d '{"minimumCacheTimeToLive":"00:00:00","maximumCacheTimeToLive":"00:05:00"}'
```

A maximum can shorten retention. **A minimum can delay DNS changes**, including the
appearance of a newly created name after a negative answer. Extending a TTL exceeds the
publisher's caching limit in [RFC 1035 §3.2.1](https://www.rfc-editor.org/rfc/rfc1035#section-3.2.1)
and [RFC 2181 §8](https://www.rfc-editor.org/rfc/rfc2181#section-8). The floor leaves
zero TTLs and signed answers alone. Signature expiry still applies, and negative
forwarded answers stay limited to three hours. Serve-stale has its own settings.

The bounds apply when Ninlil stores an answer. The initial upstream reply and existing
entries keep their TTLs. Cache hits count down from the stored TTL. With shared forwarding,
the writer sends the adjusted expiry to Valkey and peers keep that expiry. Use matching
bounds on nodes sharing a Valkey prefix.

**Keep forwarded answers across restarts** is off by default. To opt in, enable the
forwarding cache and select this option in **Forwarding**, or set `persistCache` to
`true` on `/api/forwarding-settings`. On orderly shutdown Ninlil saves up to 16 MiB of
fresh local forwarded answers in `forwarded-cache.bin` in the data directory. The file
can contain query names, subnets and upstream definitions. Keep the directory and its
data protection keys private.

At startup Ninlil consumes the snapshot once. Time offline counts toward expiry. A missing,
expired or unreadable snapshot leaves the cache cold. Restoring entries respects the
current capacity and preserves the scope and validation policy of each answer. It writes
nothing to Valkey. Recursive answers stay in memory only.

## Check that it worked

1. Ask Ninlil for a name it does not host:

    ```bash
    dig @127.0.0.1 -p 15300 example.com A +noall +comments +answer
    ```

    ```text
    ;; ->>HEADER<<- opcode: QUERY, status: NOERROR, id: 22877
    ;; flags: qr rd ra ad; QUERY: 1, ANSWER: 2, AUTHORITY: 0, ADDITIONAL: 1
    example.com.		300	IN	A	104.20.23.154
    example.com.		300	IN	A	172.66.147.243
    ```

    (Trimmed to the lines that matter. Your numbers and addresses differ.) `NOERROR` and an answer
    mean Ninlil found the name. The flag `ra` (recursion available) shows the client is served.
    `ad` (authentic data) shows Ninlil validated the answer with DNSSEC. A name in an unsigned zone
    has no `ad`.
2. Ask again after a few seconds. The TTL counts down, because Ninlil answers from its cache.
3. For a conditional forwarder zone, ask for a name below it. A name that the zone's servers know
   gets their answer, without `ad` while `validateDnssec` is off:

    ```bash
    dig @127.0.0.1 -p 15300 intranet.corp.example A +noall +comments +answer
    ```

    ```text
    ;; flags: qr rd ra; QUERY: 1, ANSWER: 1, AUTHORITY: 0, ADDITIONAL: 1
    intranet.corp.example.	300	IN	A	192.0.2.53
    ```

4. A client that is not permitted recursion gets `status: REFUSED`. To see that, turn
   `enableRecursion` off, remove the access rules and ask again.

## Good to know

- **Failover.** Each upstream has its own timeout (3 seconds by default). A timeout or a
  response code other than `NOERROR` or `NXDOMAIN` counts as a failure. If every candidate
  fails, Ninlil serves an expired answer when serve-stale allows it. Otherwise a proxied set
  returns `SERVFAIL` and an unproxied set allows recursive fallback.
- **Strategy.** Choose a strategy in forwarding settings or set
  `NINLIL_DNS_SERVER_FORWARDING_FAILOVER_STRATEGY`. It applies within the selected set.

    - `HealthCheckedRoundRobin` (default) takes turns among healthy servers. Three consecutive
      failures exclude a server and one success restores it. Ninlil probes every 30 seconds
      by default. When every server is unhealthy, all are eligible.
    - `TryInOrder` starts with the first configured server and tries the next on failure.
    - `FastestResponse` uses the same health checks as round-robin and tries servers one at
      a time. It starts with the lowest smoothed response time from successful queries and
      probes. Servers without measurements come last. Ties follow configuration order.
    - `Parallel` sends each uncached question to every available upstream in the set.
      The first acceptable reply wins, subject to the usual DNSSEC checks. Ninlil cancels
      outstanding requests, but every participating server can see the question and any
      forwarded client subnet. Enable this only if that disclosure and extra traffic are
      acceptable.

- Without a proxy, the operating system looks up forwarder names in the background using its
  resolver, and a query never waits for it. On a server whose own system resolver is Ninlil, give
  the forwarders as addresses.
- A conditional forwarder zone overrides client, group and global forwarders for the names below it.
- On a forwarded cache hit, Ninlil can reuse the encoded answer. Each client gets a separate
  copy with its query ID and the remaining TTLs. Filtering, cookies and UDP size limits still
  apply to each reply.
- Concurrent recursive requests for the same name, type and class share a lookup when the DO
  and CD bits, outgoing client subnet and recursive settings match. This reduces identical outstanding queries (RFC 5452 §5 explains the risk).
  Cancelling a waiting request leaves the lookup running. If the request performing the lookup
  is cancelled, the remaining clients receive `SERVFAIL` and a later query can try again.
- With validation on, a forwarded answer that fails DNSSEC counts as a failure of that forwarder. Without a proxy, a
  private name behind an unsigned conditional forwarder zone then gets the public DNS's `NXDOMAIN`
  unless the name is on the Insecure domains list.
- Recursion uses QNAME minimization (RFC 9156), serves an expired answer when servers are unreachable
  (RFC 8767) and keeps the root trust anchors up to date (RFC 5011). A network that blocks DNSSEC
  data needs `NINLIL_DNS_SERVER_RECURSIVE_ENABLE_DNSSEC_VALIDATION=false`, or clients get `SERVFAIL`.
  With validation off, Ninlil does not check the DNSSEC signatures of recursive and forwarded
  answers, so a forged answer is accepted. Turn it off only on a network that blocks DNSSEC data.
- The README holds the full rules:
  [Forwarding and recursion](https://git.lantea.one/lantea-one/ninlil/src/branch/main/README.md#forwarding-and-recursion).

## When something goes wrong

- *Every query answers `REFUSED`.* The client is not permitted recursion. Turn on `enableRecursion`
  or add an access rule for the client's address, and wait a few seconds.
- *`dig` says `recursion requested but not available`.* The same cause: the reply carries no `ra`
  flag.
- *The answer is `SERVFAIL`.* Validation failed or no server answered. Read the Ninlil log for
  `Bogus` or `Forwarder` lines. If a private zone is the cause, add it to the Insecure domains list.
  If your network blocks DNSSEC data, turn validation off.
- *`400` "'[::1' is not a valid forwarder definition: '[::1' carries a malformed bracketed IPv6
  address."* Close the bracket: `[::1]:53`.
- *A forwarder you added seems ignored.* A forwarder earlier in the order, or a conditional zone,
  answers first. List the forwarders with `GET /api/forwarders` and look at `sortOrder`.
- *A cached answer is stale after you changed upstream data.* Forget the name with the commands in
  step 9.

## Next

- [Filtering, rewrites and parental controls](filtering.md): block or rewrite what clients ask for.
- [Encrypted transports and DNS64](encrypted-transports.md): forward over TLS, HTTPS, QUIC or
  DNSCrypt, and synthesize AAAA records.
