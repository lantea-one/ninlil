# Zones and records

This page shows how to add and change the records of a primary zone, accept dynamic updates from a
client such as `nsupdate`, and let Ninlil write the matching PTR records. A **zone** is one part
of the DNS name space that Ninlil answers for, stored as a list of **records**.

An administrator can [limit an account to selected zones](../security/security.md#limit-an-account-to-selected-zones).
Use an account with access to the zone in each example. Creating zones requires unrestricted access.

## Before you start

1. A running Ninlil and the `example.test` zone from the [Quick start](../../getting-started/quick-start.md),
   with its SOA record and the `www` A record. The commands use the Quick start values: the API on
   `https://127.0.0.1:18443` and DNS on port `15300`. Replace them if you chose other ports.
2. A signed-in API token. Step 4 of the Quick start prints it. A token is valid for 15 minutes by
   default
   ([`NINLIL_JWT_ACCESS_TOKEN_LIFETIME`](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#identity-authentication--sso)).
   A request with an expired token answers `401` with no body: sign in again. `<token>` stands for
   the `accessToken` value in every command. `-k` accepts Ninlil's self-signed certificate.
3. A user that holds the `zones:read` and `zones:write` permissions. The bootstrap administrator
   holds every permission.
4. `dig` and `nsupdate` (your distribution's DNS utilities package provides both). Check them:

    ```bash
    dig -v
    nsupdate -V
    ```

5. Look up the zone's `id`. The commands call it `<zone-id>`:

    ```bash
    curl -k 'https://127.0.0.1:18443/api/zones?skip=0&take=100' -H 'Authorization: Bearer <token>'
    ```

    ```text
    {"items":[{"id":"<zone-id>","name":"example.test","type":"Primary", ...
    ```

    A page holds 50 zones unless you set `take` (500 at most). Raise `skip` to reach the next page.

The examples call the API on `127.0.0.1` with `curl -k`, which skips the certificate check.
That is safe only on the machine that runs Ninlil; see [Self-signed certificate](../../getting-started/quick-start.md#self-signed-certificate).

## Steps

### Add and change records

1. Add an MX record and a CNAME record. A record's `name` is its full owner name. The name `@`
   stands for the zone's own name. Each record's `data` object has the fields of its type
   (`preference` and `exchange` for MX, `target` for CNAME, `values` for TXT). The console form
   shows the fields of the type you pick, and `/swagger` on your Ninlil lists them for every type.

    ```bash
    curl -k https://127.0.0.1:18443/api/zones/<zone-id>/records -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"name":"example.test","type":"MX","timeToLiveSeconds":300,"data":{"preference":10,"exchange":"mail.example.test"}}'
    curl -k https://127.0.0.1:18443/api/zones/<zone-id>/records -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"name":"web.example.test","type":"CNAME","timeToLiveSeconds":300,"data":{"target":"www.example.test"}}'
    ```

    ```text
    {"id":"<mx-record-id>","zoneId":"<zone-id>","name":"example.test","type":"MX","class":"IN", ...
    {"id":"...","zoneId":"<zone-id>","name":"web.example.test","type":"CNAME","class":"IN", ...
    ```

    Copy the MX record's `id` as `<mx-record-id>`. In the console: open **Zones**, press **Manage
    records** on the zone's row, press **Add record**, fill in the form and press **Save**.
2. To find the `id` of a record you did not just add, list the zone's records:

    ```bash
    curl -k 'https://127.0.0.1:18443/api/zones/<zone-id>/records?skip=0&take=100' -H 'Authorization: Bearer <token>'
    ```

3. Change the MX preference. A `PATCH` changes only the fields you send, but it replaces `data` as a
   whole, so send every field of the type:

    ```bash
    curl -k -X PATCH https://127.0.0.1:18443/api/zones/<zone-id>/records/<mx-record-id> -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"data":{"preference":20,"exchange":"mail.example.test"}}'
    ```

    The answer is `204` with no body.
4. To take a record out of service without deleting it, send `{"isDisabled":true}` in the same kind
   of `PATCH`. To delete it, send `DELETE` to the same address.

### Use client networks and address failover

For a static A or AAAA record in an unsigned primary zone, open **Records**, edit the
address and choose a **Client group**, a **Failover priority**, or both. Leave both
empty for an ordinary record. Clear policies on all records, including disabled ones,
before enabling DNSSEC or changing the zone type.

For example, give `app.example.test` an ordinary A record for everyone and another A
record for a group with the network `192.0.2.0/24`. Query the same Ninlil node from
inside and outside that network with `dig @<server> app.example.test A +norecurse`.
The first client sees the group's address and the second sees the ordinary address.
AAAA is selected independently.

- Ninlil matches the transport peer against enabled groups' explicit networks. The
  longest prefix wins, with the lowest group GUID breaking ties. Registered clients,
  client labels, EDNS Client Subnet and default membership do not select a view.
  Include the resolver's address if it forwards the queries. Clients that need
  different answers need separate resolver caches. Apply access controls separately.
  Group changes on another node can take a cache refresh and any replica lag to reach
  this node. A failed group refresh leaves only unscoped answers until it succeeds.
- For each name and type, enabled addresses in the winning group take precedence.
  If there are none, Ninlil uses unscoped addresses. A deleted or disabled group
  leaves its records scoped and inactive. Reassign them or deliberately clear the
  group to make them unscoped.
- To edit through the API, send `{"clientGroupId":"<group-guid>","failoverPriority":10}`
  to `PATCH /api/zones/<zone-id>/records/<record-id>`. Omitting a policy field on
  PUT or PATCH preserves it. Explicit `null` clears it.

#### Check a service before returning its address

Set `DnsServer:Authoritative:HealthChecks` in the node's JSON configuration and restart.
Use addresses and TCP ports of services you operate. For example, replace these
documentation addresses with your primary and backup service addresses.

```json
{
  "DnsServer": {
    "Authoritative": {
      "HealthChecks": [
        { "Address": "192.0.2.10", "Port": 443 },
        { "Address": "192.0.2.11", "Port": 443 }
      ]
    }
  }
}
```

Give the primary A record priority `0` and the backup `10` in the same group, or leave
both records unscoped. Ninlil returns all healthy addresses at the lowest available
priority (0 through 65535). Addresses without a priority in that pool are the last
fallback. Without a fallback, a fully unavailable pool returns `SERVFAIL`. Failure
never switches to a different group. Answers from a monitored pool have a TTL of at
most 30 seconds, including fallback answers. Allow for cached answers when testing.

The node checks every listed service at startup and waits five seconds between sweeps.
It makes up to four connections at once with a one-second timeout. A successful TCP
connection says only that the port accepts connections. Missing checks, failed checks
and results at least 30 seconds old count as unavailable. Queries and record edits
cannot add destinations. Use up to 32 distinct literal addresses, one port per address.
The highest-priority configuration source that defines the list replaces it in full.
An empty list disables checks. Invalid settings stop startup with exit code 78.

Addresses with either policy stay local to Ninlil. Zone files, AXFR, IXFR, cloud
publication, delegation glue and automatic PTR creation omit them. Ordinary fallback
records remain eligible for publication. Configure checks on every serving node and
use native backups to retain policy metadata.

### Use an apex alias (ANAME)

To give `example.test` the addresses of `www.example.test` while keeping the apex SOA, NS
and MX records, edit the unsigned **Primary** zone under **Zones**. Enter
`www.example.test` in **Apex alias target (ANAME)** and save. The **Records** page shows the
saved target. Use a full DNS name in ASCII, with or without a final dot. Wildcards, the root
and the zone's own name are invalid.

You can also set the target through the zone API with `zones:write`. For example, with the
Quick start zone and its `www` address, run:

```bash
curl -k -X PATCH 'https://127.0.0.1:18443/api/zones/<zone-id>' -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"anameTarget":"www.example.test."}'
dig @127.0.0.1 -p 15300 example.test A +noall +answer
```

The answer lists the address under `example.test.` An explicit apex A or AAAA record wins
for its own family. Other record types keep their usual answers. Ninlil follows up to 16
ANAME and CNAME links and uses the shortest TTL in the address set and its CNAME chain.
A missing target or missing address family returns NODATA with the apex zone's SOA.
The negative TTL cannot outlive the target's negative answer or an intervening CNAME.
A loop, a referral that cannot be followed or a failed lookup returns SERVFAIL.

Choose a target in a hosted zone for clients that query without recursion. External targets
require a query with recursion requested and a client allowed to use Ninlil's forwarding or
recursive service. Test both address families from the networks that will use the alias.
With CNAME cloaking protection on, domain lists also check the names behind the alias.

ANAME is a Ninlil zone setting. Zone files and AXFR or IXFR transfers carry only ordinary
records. Secondaries do not receive the setting or the generated addresses. Use explicit
apex records when secondaries must serve the same addresses or the zone needs DNSSEC signing.

Clear the field and save before enabling signing or changing the zone type. A merge patch
with `{"anameTarget":null}` clears it. Omitting the field keeps it on PATCH and clears it
on a full PUT.

### Accept dynamic updates (optional)

Enable `dynamicUpdateEnabled` on a `Primary` or `CloudPrimary` zone to accept RFC 2136
updates. Each zone also controls which senders may update it. HMAC keys must appear in
`updateTsigKeyNames`. For Kerberos, enable `gssUpdateEnabled` and list the permitted
principals in `gssUpdatePrincipals`. Patterns match the entire case-sensitive principal.
An asterisk matches any sequence of characters, so `*@EXAMPLE.TEST` permits principals
in that realm. A proxy must match both this list and `gssUpdateProxyPrincipals`.

A Kerberos sender claims names it registers. Other principals cannot change a claimed name
unless they are permitted proxies. A proxy preserves an existing claim. Deleting the
last record at a name removes its claim. An authorized HMAC key can change any name
in the zone.

For unsigned updates, list IPv4 or IPv6 CIDR networks in `unsignedUpdateNetworks`.
An allowed address can change only names without a Kerberos claim. Unsigned updates
never create claims. Address checks cannot authenticate a sender. Restrict these networks
to trusted clients and prevent source address spoofing at the network boundary.
GSS updates are disabled by default and all sender lists default to empty. A valid
signed request without permission gets a signed `REFUSED` reply. An invalid signature
fails TSIG verification.

Ninlil reads and writes TKEY records (RFC 2930) during DNS exchanges and excludes them
from zones and DNS caches. Over UDP, TCP and TLS, a TKEY query with truncated key data in the
additional section gets a header-only `FORMERR` reply.

On Linux with MIT Kerberos, you can enable GSS-TSIG (RFC 3645) for DNS message authentication.
The container image includes the MIT libraries `libgssapi_krb5.so.2` and `libkrb5.so.3`.
On Linux hosts, install `libgssapi-krb5-2` (Debian or Ubuntu), `krb5-libs` (RPM) or
`krb5` (Arch). For a container, mount the DNS service keytab read-only at the configured
path and grant user ID `1654` read access.
Set `DnsServer:Tsig:Gss:KeytabPath` to the absolute path of a keytab readable by Ninlil and
`DnsServer:Tsig:Gss:ServicePrincipalName` to its DNS principal, for example
`DNS/ns1.example.test@EXAMPLE.TEST`. Protect the keytab as a service credential.
Set `DnsServer:Tsig:Gss:Enable` to `true` and restart Ninlil. It defaults to `false`.

Clients start negotiation with an unsigned TKEY query over TCP or UDP. For a truncated
UDP reply, retry the same step promptly over TCP from the same address.
Keep a client's exchanges on the same server. A restart drops negotiated keys. The server keeps up
to 1,024 contexts by default
(`DnsServer:Tsig:Gss:MaxContexts`). Unfinished negotiations expire after 60 seconds and
authenticated keys expire with the Kerberos security context. A GSS identity does not
inherit the permissions of a configured HMAC key with the same name. Dynamic updates and
zone transfers still require their own authorization.

GSS and unsigned updates require transactional storage. Relational providers and
transaction-capable MongoDB deployments support these updates. Standalone MongoDB
returns `SERVFAIL` for GSS and unsigned updates. HMAC updates can still work when
they do not change ownership claims.

For example, enable a Kerberos realm and an update proxy for a zone through the API.
Replace `<zone-id>` and `<token>` with the zone identifier and a token with
`zones:write` permission. Configure the MIT keytab and service principal above before
sending signed updates.

    ```bash
    curl -k -X PATCH 'https://127.0.0.1:18443/api/zones/<zone-id>' -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"dynamicUpdateEnabled":true,"gssUpdateEnabled":true,"gssUpdatePrincipals":["*@EXAMPLE.TEST"],"gssUpdateProxyPrincipals":["dhcp@EXAMPLE.TEST"],"unsignedUpdateNetworks":[]}'
    ```

The HMAC example below uses a separate key.

1. Create a TSIG key. Leave out `secret` and Ninlil generates one. The answer shows the secret
   once; copy it as `<secret>`:

    ```bash
    curl -k https://127.0.0.1:18443/api/tsig-keys -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"name":"update-key"}'
    ```

    ```text
    {"key":{"id":"...","name":"update-key","algorithmName":"hmac-sha256", ...},"secret":"<secret>"}
    ```

    In the console: **TSIG Keys**, **New key**. That page needs the `tsigkeys:write` permission.
2. Turn updates on for the zone and list the key. An empty list accepts no key:

    ```bash
    curl -k -X PATCH https://127.0.0.1:18443/api/zones/<zone-id> -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"dynamicUpdateEnabled":true,"updateTsigKeyNames":["update-key"]}'
    ```

    In the console: edit the zone, open **Dynamic updates & transfers**, tick **Accept RFC 2136
    dynamic updates** and tick the key under **Keys allowed to send dynamic updates**.
3. Write an update file and send it, signed with the key:

    ```bash
    printf 'server 127.0.0.1 15300\nzone example.test\nupdate add dyn.example.test. 300 A 192.0.2.99\nsend\n' > update.txt
    nsupdate -y 'hmac-sha256:update-key:<secret>' update.txt
    ```

    `nsupdate` prints nothing when the update succeeds.

### Age and scavenge dynamic records (optional)

Record aging removes stale records created by dynamic updates. Enable `agingEnabled` on a
`Primary` or `CloudPrimary` zone to allow scavenging. It defaults to `false`. Each zone has
an `agingNoRefreshInterval` and an `agingRefreshInterval`, both seven days by default.

An unchanged dynamic registration renews its timestamp after the no-refresh interval.
Before then, the timestamp stays unchanged. A record becomes eligible for removal when
its last refresh is older than the sum of both intervals. Static records, SOA records,
apex NS records and records managed by a feature are exempt. Creating or editing a record through the
REST API makes it static. The read-only `dynamicRefreshedUtc` field shows the last
dynamic refresh, or `null` for a static record.

Scheduled sweeps run by default. Ninlil waits one hour before the first sweep and
between completed sweeps. Set `DnsServer:Scavenging:Enable` to `false` to stop scheduled
sweeps. Set `DnsServer:Scavenging:Interval` to change the delay. An on-demand pass remains
available when scheduled sweeps are off. See the
[scavenging settings](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#authoritative-dns-engine) for environment variables.

Scavenging requires transactional storage. Relational providers and MongoDB deployments
that support transactions can remove stale records and their ownership claims together.
Standalone MongoDB cannot run a scavenging pass on an aging-enabled primary zone.
Each batch contains at most 100 records and advances the SOA serial once when records
are removed. A claim is removed when its last record disappears. A timestamp-only
refresh leaves the SOA serial unchanged.

In **Zones**, edit a primary zone and open **Dynamic updates & transfers**.
For secure registrations, enable dynamic updates and **Allow Kerberos (GSS-TSIG)
updates**. Enter one principal pattern per line. Leave the unsigned networks list
empty unless specific networks need access to unowned names.

To age records, select **Allow scavenging of stale dynamic records**. Enter the
no-refresh and refresh intervals as `d.hh:mm:ss`, such as `7.00:00:00` for seven
days, and save. The zone's records page shows when each dynamic record was last
refreshed. With `zones:write`, select **Scavenge now** and confirm to remove
expired records from that zone.

To enable aging for a zone, send a PATCH with a token that has `zones:write` permission.
Replace `<zone-id>` and `<token>` with the zone identifier and token. The example uses
seven days for each interval.

```bash
curl -k -X PATCH 'https://127.0.0.1:18443/api/zones/<zone-id>' -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"agingEnabled":true,"agingNoRefreshInterval":"7.00:00:00","agingRefreshInterval":"7.00:00:00"}'
```

Run a pass immediately for the same zone. A successful request returns
`{"deletedRecords":0}` when no records were removed. The count can be higher. Zones with
aging disabled or a type other than `Primary` or `CloudPrimary` return zero. An unknown
zone returns 404.

```bash
curl -k -X POST 'https://127.0.0.1:18443/api/zones/<zone-id>/scavenge' -H 'Authorization: Bearer <token>'
```

### Create Active Directory zones (optional)

The Active Directory template creates a primary zone for the domain and a separate
`_msdcs` zone beneath it. Both zones enable dynamic updates, GSS-TSIG for principals
in the specified Kerberos realm, and aging with seven-day no-refresh and refresh
intervals. The template leaves unsigned updates disabled. It does not configure the
Kerberos service or issue a keytab. Configure the Linux MIT Kerberos service as
described in the dynamic updates guide before clients register.

The SOA and NS records use `DnsServer:Authoritative:HostnameString`. Its default is
the machine name. Ninlil appends the domain to a single-label name. Configure a
resolvable fully qualified hostname explicitly and ensure its address records resolve
from clients. The template delegates `_msdcs` from the new domain zone to that
hostname. Arrange any delegation from the domain's parent separately.

Send the request with a token that has `zones:write` permission. Replace `<token>`
with the token. The example creates static locator and address records for one domain
controller. Each controller must have a distinct fully qualified hostname beneath the
domain and at least one IPv4 or IPv6 address when `addLocatorRecords` is `true`.
The forest-root template assumes every listed controller is a global catalog.
In the console, open **Zones** and select **New Active Directory zone**.
Enter the domain and case-sensitive realm. Select **Add DC locator records**
only when you want to supply static controller records. Enter each controller's
host name and addresses, then submit the form.
Omit `domainControllers` and `addLocatorRecords` to create the zones for dynamic
registration alone. The realm is a literal, case-sensitive Kerberos realm.

By default any authenticated principal in that realm can claim an unowned name.
Static records are exempt from scavenging but still subject to dynamic updates.
Narrow `gssUpdatePrincipals` on both zones to the identities that need to register.
When several controllers update a shared locator name, the first claim can block
other controllers. Add trusted registration services that must update names owned
by others to both `gssUpdatePrincipals` and `gssUpdateProxyPrincipals`.

```bash
curl -k -X POST 'https://127.0.0.1:18443/api/zones/templates/active-directory' -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"domain":"corp.example","realm":"CORP.EXAMPLE","domainControllers":[{"hostName":"dc1.corp.example","addresses":["192.0.2.10","2001:db8::10"]}],"addLocatorRecords":true}'
```

A successful request returns 201 and the two zone identifiers in `domainZoneId` and
`msdcsZoneId`. Check the records in each zone and verify that clients can resolve the
advertised hostname. Invalid settings return 400. If either zone already exists or
the storage deployment cannot create both zones atomically, the request returns 409.
The template requires a relational provider or a MongoDB deployment with transactions.

### Keep PTR records in step (optional)

Ninlil can write a PTR record for every A and AAAA record of a zone into the matching reverse zone.

1. Create the reverse zone and its SOA record. The reverse zone for `192.0.2.0/24` is
   `2.0.192.in-addr.arpa`. Copy the first answer's `id` as `<reverse-zone-id>`:

    ```bash
    curl -k https://127.0.0.1:18443/api/zones -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"name":"2.0.192.in-addr.arpa","type":"Primary"}'
    curl -k https://127.0.0.1:18443/api/zones/<reverse-zone-id>/records -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"name":"2.0.192.in-addr.arpa","type":"SOA","timeToLiveSeconds":3600,"data":{"primaryNameServer":"ns1.example.test","responsiblePersonMailbox":"admin.example.test","serial":1,"refreshSeconds":3600,"retrySeconds":900,"expireSeconds":1209600,"minimumTtlSeconds":3600}}'
    ```

2. Turn PTR management on for `example.test`. A pass in the background writes the records within a
   few seconds:

    ```bash
    curl -k -X PATCH https://127.0.0.1:18443/api/zones/<zone-id> -H 'Authorization: Bearer <token>' -H 'Content-Type: application/json' -d '{"autoManagePtrRecords":true}'
    ```

    The answer is `204`. `POST /api/zones/<zone-id>/reconcile-ptr` runs one pass on demand.

### Import and export zone files

On a zone’s records page, choose **Export** or call `GET /api/zones/{id}/export` using
`zones:read`. Import into a primary zone with `zones:write`. The import dialog
accepts pasted text or a file. Choose **Create from file** on the Zones page
to create a primary zone. Preview the changes before applying them.

For example, a master file can contain the following records.

```dns
$ORIGIN example.test.
$TTL 3600
@ IN SOA ns.example.test. hostmaster.example.test. ( 2026122101 3600 600 86400 300 )
  IN NS ns.example.test.
ns IN A 192.0.2.1
www IN A 192.0.2.2
```

For an existing zone, send a JSON body to `POST /api/zones/{id}/import` with
`text` containing the file, `mode` set to `Merge` or `Replace`, and `dryRun`
set to `true`. The response reports added, removed and unchanged counts and
warnings. Review the preview, then send the same body with `dryRun` set to
`false` to apply it. Merge adds missing records, keeping the existing SOA and
the TTL of matching records. Replace requires an apex SOA and removes unlisted
records, preserving records managed by other Ninlil features. All records in
an affected record set must have the same TTL.

To create a primary zone, use `POST /api/zones/import` with the same body.
The file needs an SOA at the apex and an origin from `$ORIGIN` or the optional
`origin` field. A duplicate zone returns HTTP 409. Previewing a new zone leaves
the database unchanged.

Files are limited to 4 MiB of UTF-8 text and 100,000 physical lines. Include
directives are rejected. Errors identify the input line when available.
Applying changes requires transactional storage. A signed zone skips records
generated by Ninlil's DNSSEC signer and reports warnings. An import cannot move
the SOA serial backwards. Records without a supported storage codec, or whose
data would change during storage, are rejected. Export uses generic hexadecimal
RDATA when a typed presentation cannot preserve the stored bytes.

An export includes disabled records. Master files omit Ninlil metadata such
as the disabled flag. Review the file before importing into another zone,
where those records will be active.

## Check that it worked

1. Ask for the records you added:

    ```bash
    dig @127.0.0.1 -p 15300 example.test MX +noall +answer
    dig @127.0.0.1 -p 15300 web.example.test A +noall +answer
    ```

    ```text
    example.test.		300	IN	MX	20 mail.example.test.
    web.example.test.	300	IN	CNAME	www.example.test.
    www.example.test.	3600	IN	A	192.0.2.10
    ```

    The CNAME answer also carries the A record it points at.
2. The SOA serial rises by one for every accepted change, so you never edit it. Read it (your
   values differ):

    ```bash
    dig @127.0.0.1 -p 15300 example.test SOA +noall +answer
    ```

    ```text
    example.test.		3600	IN	SOA	ns1.example.test. admin.example.test. 5 3600 900 1209600 3600
    ```

3. After the dynamic update:

    ```bash
    dig @127.0.0.1 -p 15300 dyn.example.test A +noall +answer
    ```

    ```text
    dyn.example.test.	300	IN	A	192.0.2.99
    ```

4. After the PTR pass:

    ```bash
    dig @127.0.0.1 -p 15300 -x 192.0.2.10 +noall +answer
    ```

    ```text
    10.2.0.192.in-addr.arpa. 3600	IN	PTR	www.example.test.
    ```

## Good to know

- A zone you create has no records. Its first record must be its SOA record. Every accepted change
  afterwards advances the serial.
- A disabled record is kept but never answered. A disabled zone answers queries with `REFUSED` and updates with `NOTAUTH`.
- A record with `excludeFromSync` set stays on this server: zone transfers and cloud pushes never
  send it.
- Each zone lists its own HMAC TSIG keys: `updateTsigKeyNames` for updates and `transferTsigKeyNames` for
  transfers. A key is not valid for a zone that does not list it.
- A change to a TSIG key (create, change, disable or delete) applies to the next signed message on
  the node that made it. A change made on another node, or directly in the database, shows after
  about 10 seconds while the database answers. If the reload after a change fails or takes longer
  than 30 seconds, Ninlil refuses every TSIG key until a reload succeeds.
- PTR management works for `Primary` and `CloudPrimary` zones. `ptrIpv4PrefixLength` (default 24)
  sets the size of each reverse zone. The README lists the other zone types and the full rules:
  [Zones and records](https://git.lantea.one/lantea-one/ninlil/src/branch/main/README.md#zones-and-records).
- Settings: the PTR and NOTIFY defaults are in the
  [Authoritative DNS engine](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#authoritative-dns-engine)
  table and the TSIG clock tolerance is in the
  [TSIG](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#tsig) table.

## When something goes wrong

- *`401` with no body.* The token expired. Sign in again.
- *`400` "A zone's very first record must be its own SOA record."* Add the SOA record first. The
  Quick start shows the command.
- *`400` "'www' is not in zone 'example.test'; did you mean 'www.example.test'?"* A record name must
  be the zone's name or a name below it. Write the full name, or `@` for the zone's own name.
- *`nsupdate` prints `update failed: REFUSED`.* Ninlil verified nothing that lets the update in.
  Check, in this order: the zone has `dynamicUpdateEnabled` set to `true`; you passed a key with
  `nsupdate -y`; the key's name is in the zone's `updateTsigKeyNames`. A key that exists but is not
  listed for the zone gets `REFUSED`.
- *`nsupdate` prints `update failed: NOTAUTH(BADSIG)`.* The secret is wrong. Use the secret that the
  key creation answered.
- *`nsupdate` prints `update failed: NOTAUTH(BADKEY)`.* Ninlil has no key of that name. Check the
  name you pass to `nsupdate -y`.
- *`nsupdate` prints `update failed: NOTAUTH`.* The zone name in the update file is not a zone that
  Ninlil hosts (a disabled zone counts as not hosted), or the update names a class other than `IN`.

## Next

- [Active Directory DNS with Windows or Samba](active-directory.md) covers Kerberos setup and registration.
- [DNSSEC](dnssec.md): sign the zone.
- [Secondary zones and transfers](secondary-zones.md): copy the zone to another server.
- [Cloud DNS sync](cloud-dns-sync.md): keep the zone in step with a provider.
