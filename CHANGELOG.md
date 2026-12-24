# Changelog

Release notes for Ninlil, newest release first. The `Unreleased` section holds the release that
the next release branch cuts; a maintainer renames it to the release's name (see [Cutting a
release](./CONTRIBUTING.md#cutting-a-release)). Each section describes Ninlil as that release
ships. Installation, operation and every setting are in the [README](./README.md) and
[`ENVIRONMENT.md`](./ENVIRONMENT.md); these notes link the guide that explains each item.
Each entry ends with a link to its issue, for example
`([#42](https://git.lantea.one/lantea-one/ninlil/issues/42))`. The full URL keeps the link working
outside Forgejo.

## Unreleased

### Added

- The shared HTTPS listener can serve the console, REST API and DNS over HTTPS on
  HTTP/3. Enable it in Web Listener settings and restart. See
  [HTTP/3 on the HTTPS port](./README.md#quic-on-the-web-listener)
  ([#250](https://git.lantea.one/lantea-one/ninlil/issues/250)).

- Configured DNS forwarders can use an HTTP proxy for DNS over HTTPS or a SOCKS5
  proxy for HTTPS, TLS and explicit TCP. A failed proxied query cannot fall back to
  direct recursion. [Configure a forwarding proxy](./README.md#forwarding-and-recursion)
  ([#249](https://git.lantea.one/lantea-one/ninlil/issues/249)).

**[Sign in with LDAP](./README.md#sign-in-with-ldap).**
Administrators can map direct directory groups to Ninlil roles. Users select LDAP over HTTPS
and complete their usual two-factor check. Local sign-in remains the default.
([#246](https://git.lantea.one/lantea-one/ninlil/issues/246))

**[Query a DNS server directly](./README.md#query-a-dns-server-directly).**
Operators with `dnslookup:manage` can send one DNS question from the console or API
over UDP, TCP, TLS, HTTPS, QUIC or DNSCrypt and inspect the reply without changing
the configured forwarders.
([#248](https://git.lantea.one/lantea-one/ninlil/issues/248))

**[Review administrative and server activity](./README.md#review-administrative-and-server-activity).**
The console shows successful management requests and selected server events. Each history
has a separate read permission and keeps 30 days of activity on a best-effort basis.
([#247](https://git.lantea.one/lantea-one/ninlil/issues/247))

**[Limit an account to selected zones](./README.md#limit-an-account-to-selected-zones).**
Administrators can restrict a user's zone list, records, DNSSEC keys and live zone events.
Existing sessions and personal API tokens follow grant changes. Upgrade every serving
node before enabling limits. New backups require a server that reads payload format 3.
([#245](https://git.lantea.one/lantea-one/ninlil/issues/245))

**[Use client networks and address failover](./README.md#use-client-networks-and-address-failover).**
Unsigned primary zones can return different A and AAAA records by client network and
switch to a backup address when a configured TCP service stops accepting connections.
([#244](https://git.lantea.one/lantea-one/ninlil/issues/244))

**[Use an apex alias (ANAME)](./README.md#use-an-apex-alias-aname).** Unsigned primary zones can
serve another name's IPv4 and IPv6 addresses at the zone apex. Configure the target in the zone
editor or API. Explicit apex addresses take precedence for their family.
([#243](https://git.lantea.one/lantea-one/ninlil/issues/243))

**[Populate Linux nftables sets from DNS answers](./README.md#populate-linux-nftables-sets-from-dns-answers).**
Routers can add resolved IPv4 and IPv6 addresses for selected names to existing sets on
64-bit Linux. Enable the feature per node and configure the target sets in JSON.
([#242](https://git.lantea.one/lantea-one/ninlil/issues/242))

**[Filter by DNS query type](./README.md#block-queries-by-record-type).** Select record types
such as AAAA to return NODATA before domain lists and rewrites. The selection starts empty
and follows the filtering pause ([#241](https://git.lantea.one/lantea-one/ninlil/issues/241)).

**[Local DNS policy signals](./README.md#signal-local-dns-policy-to-firefox-and-icloud-private-relay).**
Operators can return NXDOMAIN for the Firefox canary and the two iCloud Private Relay probe
names independently. Both presets are off by default. A third preset restores normal
resolution without changing other settings ([#240](https://git.lantea.one/lantea-one/ninlil/issues/240)).

**[Client groups for DNS over TLS and QUIC](./README.md#match-client-groups-by-tls-server-name).**
Set a ClientID base name per listener to use the first label of a matching TLS server name
for filtering and forwarding. Leave it empty to keep matching disabled
([#239](https://git.lantea.one/lantea-one/ninlil/issues/239)).

**[Cache lifetime controls and optional forwarding snapshots](./README.md#set-cache-lifetimes-and-retain-forwarded-answers).**
Set a minimum or maximum TTL separately for forwarded and recursive answers. Forwarding
can also keep fresh answers across an orderly restart. All three overrides are off by default.
([#238](https://git.lantea.one/lantea-one/ninlil/issues/238)).

**[Two optional forwarding strategies](./README.md#forwarding-and-recursion).**
`FastestResponse` tries the quickest healthy server first. `Parallel` asks all available
servers in the selected set and accepts the first usable reply. Health-checked round-robin
remains the default.
([#237](https://git.lantea.one/lantea-one/ninlil/issues/237)).

**[Forwarders can serve one client or client group](./README.md#forwarding-and-recursion).**
Choose a scope on the Forwarders page or set `clientId` or `clientGroupId` through the API.
Conditional zones still win. Existing forwarders stay global, and scoped assignments stay
local to the node.
([#236](https://git.lantea.one/lantea-one/ninlil/issues/236)).

- **Install Ninlil with WinGet from a release.** Each release includes three manifests
  for its x64 MSI. The [Windows guide](./README.md#windows) covers MSI and WinGet setup,
  custom ports and manual installation
  ([#221](https://git.lantea.one/lantea-one/ninlil/issues/221),
  [#222](https://git.lantea.one/lantea-one/ninlil/issues/222)).
- **Install the Windows service with an x64 MSI.** Upgrades and removal keep the data.
  Firewall rules are optional. [Windows installation](./README.md#windows)
  ([#220](https://git.lantea.one/lantea-one/ninlil/issues/220)).
- **The console asks before discarding unsaved settings.** On forms that track changed
  fields, you can cancel navigation to keep editing. Reloading or closing the tab can
  also trigger a browser warning. [Using the admin console](./README.md#using-the-admin-console)
  ([#200](https://git.lantea.one/lantea-one/ninlil/issues/200)).
- **Edit Router Advertisement prefixes in the DHCP settings console or API.** Ninlil validates
  networks and lifetimes before saving. The console asks for confirmation. Cluster peers share
  the default list, and each node keeps its own interface overrides.
  [Configure Router Advertisement](./README.md#dhcp-dhcpv6-and-router-advertisement)
  ([#191](https://git.lantea.one/lantea-one/ninlil/issues/191)).
- **DHCP scopes can try a stable client suffix when a DNS name is taken.** Choose
  the conflict policy on each scope. Existing scopes keep refusing conflicting
  registrations by default. See [Register leased names in DNS](./pages/docs/guides/dhcp/dhcp.md#register-leased-names-in-dns)
  ([#186](https://git.lantea.one/lantea-one/ninlil/issues/186)).

- **Zones support master-file import and export.** Preview merge or replacement
  changes, create a primary zone from a file, and download zone records from
  the console. See [Zones and records](./README.md#zones-and-records)
  ([#179](https://git.lantea.one/lantea-one/ninlil/issues/179)).

- **DNS answers can use node-local hosts files.** Configure ordered paths, domain
  expansion and TTL in the console and inspect load status. See [Hosts files](./README.md#hosts-files)
  ([#173](https://git.lantea.one/lantea-one/ninlil/issues/173)).

- **DHCP scopes support exclusions and known clients.** Set ranges and admission policy in
  the console, reserve active leases from the lease list, and configure DHCPv4 conflict
  detection in DHCP settings. See the [DHCP guide](./pages/docs/guides/dhcp/dhcp.md)
  ([#165](https://git.lantea.one/lantea-one/ninlil/issues/165)).

- **Notification channels can deliver device presence and DHCP lease changes.** Select events under Devices and DHCP in the console. The first discovery batch is silent, and online, offline and address-change alerts apply to favorites. See [Notifications](./README.md#notifications) ([#160](https://git.lantea.one/lantea-one/ninlil/issues/160)).

### Fixed

- **Windows ships as a single executable.** The Windows ZIP is gone. The executable
  places its embedded `msquic.dll` beside itself for DNS-over-QUIC. If it cannot install
  the matching library, it warns once and keeps the other transports running.
  [Windows installation](./README.md#windows) ([#19](https://git.lantea.one/lantea-one/ninlil/issues/19)).

- **Read replica details fit on phones.** The [Storage page](./pages/docs/guides/operations/storage.md#add-a-read-replica)
  stacks labels and values on narrow screens and wraps long host names.
  ([#201](https://git.lantea.one/lantea-one/ninlil/issues/201)).

### Security

- **The bundled .NET runtime and Microsoft.Bcl.Cryptography move to 10.0.16.** This update
  addresses [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).
  Upgrade the [Ninlil binary](./README.md#download-a-binary) to update its embedded runtime
  ([#479](https://git.lantea.one/lantea-one/ninlil/issues/479)).

### Removed

**The [identity settings API](./README.md#security) drops three deprecated fields.**
Remove `defaultLockoutTimeSpan`, `maxFailedAccessAttempts` and `allowedForNewUsers` from clients.
`GET /api/identity-settings` omits them and `PATCH` ignores them. Existing `Identity:Lockout`
configuration and `NINLIL_IDENTITY_LOCKOUT_*` variables remain readable by ASP.NET Core Identity.
([#234](https://git.lantea.one/lantea-one/ninlil/issues/234)).

**Building the admin console from source no longer requires Java.** Node.js and npm
generate the TypeScript client from the committed OpenAPI snapshot. The development
Arch package also drops its Java build dependency.
[Build and run from source](./README.md#build-and-run-from-source)
([#202](https://git.lantea.one/lantea-one/ninlil/issues/202)).

**The notification channels API replaces `/api/webhooks` without an alias.** Update callers to
`/api/notification-channels` and use `/{id}/deliveries` for history. Read the created ID from
`channel.id`. The console moves from `/webhooks` to `/notification-channels`.
See [Notifications](./README.md#notifications)
([#156](https://git.lantea.one/lantea-one/ninlil/issues/156),
[#157](https://git.lantea.one/lantea-one/ninlil/issues/157)).

**Notification delivery settings replace the webhook delivery names.** Startup moves saved
values in Ninlil's runtime file once, including the default `appsettings.json` when it is
the runtime file. Rename variables and other configuration keys manually. Update integrations
and monitoring before upgrading. The previous names have no aliases
([#152](https://git.lantea.one/lantea-one/ninlil/issues/152)).

| Previous name | Current name |
|---|---|
| `DnsServer:Webhooks:Delivery` | `DnsServer:Notifications:Delivery` |
| `/api/webhook-delivery-settings` | `/api/notification-delivery-settings` |
| `webhook-delivery-retry-sweep` | `notification-delivery-retry-sweep` |
| `webhookDelivery` | `notificationDelivery` |
| `/settings/webhook-delivery` | `/settings/notification-delivery` |
| `NINLIL_DNS_SERVER_WEBHOOKS_DELIVERY_REQUEST_TIMEOUT` | `NINLIL_DNS_SERVER_NOTIFICATIONS_DELIVERY_REQUEST_TIMEOUT` |
| `NINLIL_DNS_SERVER_WEBHOOKS_DELIVERY_INITIAL_RETRY_DELAY` | `NINLIL_DNS_SERVER_NOTIFICATIONS_DELIVERY_INITIAL_RETRY_DELAY` |
| `NINLIL_DNS_SERVER_WEBHOOKS_DELIVERY_MAX_RETRY_DELAY` | `NINLIL_DNS_SERVER_NOTIFICATIONS_DELIVERY_MAX_RETRY_DELAY` |
| `NINLIL_DNS_SERVER_WEBHOOKS_DELIVERY_SWEEP_INTERVAL` | `NINLIL_DNS_SERVER_NOTIFICATIONS_DELIVERY_SWEEP_INTERVAL` |
| `NINLIL_DNS_SERVER_WEBHOOKS_DELIVERY_ATTEMPT_RETENTION_PERIOD` | `NINLIL_DNS_SERVER_NOTIFICATIONS_DELIVERY_ATTEMPT_RETENTION_PERIOD` |

- **Library API (NuGet).** `IClientIdentityResolver.ResolveAsync` returns
  `ValueTask<ClientIdentityResolution>` instead of `Task<ClientIdentityResolution>`, so an answer
  from memory allocates no task. Code that implements the interface changes its return type
  (`ValueTask.FromResult(...)` replaces `Task.FromResult(...)`); code that awaits the call needs
  no change, and code that stores the result or awaits it twice must call `AsTask()` first
  ([#228](https://git.lantea.one/lantea-one/ninlil/issues/228)).

### Behaviour worth knowing

**[Forwarding and recursion](./README.md#forwarding-and-recursion) do less repeated work.**
Forwarded cache hits reuse encoded answers when only the ID and TTLs change. Concurrent
matching recursive queries share a lookup. Each client still receives a separate reply.
([#231](https://git.lantea.one/lantea-one/ninlil/issues/231),
[#232](https://git.lantea.one/lantea-one/ninlil/issues/232)).

**Console unit tests run with Vitest and Chromium.** Run `npm test -- --watch=false`
from `src/angular`. Set `CHROME_BIN` to use an installed Chromium executable.
([#213](https://git.lantea.one/lantea-one/ninlil/issues/213)).

**The [notification library](./README.md#clustering-events-and-notifications) renders a separate
payload for each channel.** Webhooks can sign a custom body. Email uses the identity SMTP
settings and retries at most once, including recipients who accepted the first message.
The Notifications page offers four webhook presets, a test action and per-channel history
([#158](https://git.lantea.one/lantea-one/ninlil/issues/158),
[#159](https://git.lantea.one/lantea-one/ninlil/issues/159))
([#154](https://git.lantea.one/lantea-one/ninlil/issues/154),
[#155](https://git.lantea.one/lantea-one/ninlil/issues/155)).

- **Webhook subscriptions become notification channels.** The upgrade keeps IDs, encrypted
  credentials, signing secrets and delivery history. Give MongoDB subscriptions unique names
  before upgrading. User and role grants move from `webhooks:read` and `webhooks:write` to
  `notifications:read` and `notifications:write`, and from `webhookdeliverysettings:read` and
  `webhookdeliverysettings:write` to `notificationdeliverysettings:read` and
  `notificationdeliverysettings:write`. The NuGet package is now `Ninlil.Dns.Server.Notifications`
  ([#150](https://git.lantea.one/lantea-one/ninlil/issues/150),
  [#151](https://git.lantea.one/lantea-one/ninlil/issues/151)).
- **Backup restore accepts legacy webhook subscriptions.** Formats 1 and 2 preserve IDs,
  encrypted fields and permission grants. Keep a pre-upgrade archive if you may need to return
  to a version that requires the old entry name
  ([#153](https://git.lantea.one/lantea-one/ninlil/issues/153)).

- **Swagger UI shows which operations accept admin credentials.** Public and cluster peer
  operations no longer request a bearer or API token. The e-mail change and password reset
  operations list each option separately. See [REST API](./README.md#rest-api)
  ([#463](https://git.lantea.one/lantea-one/ninlil/issues/463)).

- **The optional [Valkey connection](./README.md#valkey) reports its health on `GET /status`.**
  It defaults to off. A configured server that cannot be reached leaves Ninlil running
  with a degraded Valkey check ([#70](https://git.lantea.one/lantea-one/ninlil/issues/70)).

- **Instances sharing a database can use [Valkey](./README.md#valkey) to refresh DNS caches.**
  Notifications are on by default when a connection is configured. Periodic checks still run
  if an update is missed ([#71](https://git.lantea.one/lantea-one/ninlil/issues/71)).

- **The console can share live events through a [Valkey backplane](./README.md#valkey).**
  The feed keeps its permission checks and continues serving local events during an outage
  ([#72](https://git.lantea.one/lantea-one/ninlil/issues/72)).

- **Instances can share DNS rate limits through [Valkey](./README.md#valkey).**
  Background checks combine IP and subnet counts without delaying queries ([#73](https://git.lantea.one/lantea-one/ninlil/issues/73)).

- **Administrator sign-in and account recovery can share [Valkey](./README.md#valkey) limits.**
  Each policy keeps its own budget across instances ([#74](https://git.lantea.one/lantea-one/ninlil/issues/74)).

- **Instances can reuse fresh [forwarded answers](./README.md#valkey) through Valkey.**
  Shared hits retain the original age and validation result ([#75](https://git.lantea.one/lantea-one/ninlil/issues/75)).

- **Forwarders send each TCP request in one write.** Plain DNS, DNS-over-TLS and DNSCrypt
  send the length with the payload so a delayed acknowledgement cannot hold up the query body.
  See [Forwarding and recursion](./README.md#forwarding-and-recursion)
  ([#467](https://git.lantea.one/lantea-one/ninlil/issues/467)).

- **Query logging keeps up when a live-feed viewer stops reading.** Viewers in the same
  permission group share a queue of 2,000 events. A stalled viewer can delay the next event
  for that whole group. When the queue fills, the hub drops the group's oldest queued event.
  The dispatcher and the other groups keep processing events. See [REST API](./README.md#rest-api)
  ([#227](https://git.lantea.one/lantea-one/ninlil/issues/227)).
- **The OpenAPI document declares the API token scheme.** `/swagger/v1/swagger.json` lists
  `ApiToken` beside `Bearer` as an `apiKey` in the `Authorization` header, so Swagger UI's
  **Authorize** dialog can send an API token typed as the word `ApiToken`, a space and the token.
  Fill only one of the dialog's two fields. See [REST API](./README.md#rest-api)
  ([#447](https://git.lantea.one/lantea-one/ninlil/issues/447)).
- **Cluster peers agree on the account or role that keeps a contested name.** They compare
  timestamps, then recorded origin IDs, and then row IDs for distinct identities. A bootstrap
  row uses its holding node as its origin. The losing row is renamed to
  `<name>-conflict-<origin-id>-<row-id>`, so two accounts or roles from one origin can both
  be preserved. Existing conflict names stay valid. See [Clustering](./README.md#clustering-events-and-notifications)
  ([#465](https://git.lantea.one/lantea-one/ninlil/issues/465)).
- **Cluster identity appliers use the configured node ID for rows with no recorded origin.**
  For code that uses the `Ninlil.Dns.Server.ClusterSync` package, the constructors of
  `UserClusterConfigSyncApplier` and `RoleClusterConfigSyncApplier` take an
  `IOptionsMonitor<ClusterOptions>` as a new last argument. The two-argument
  `ClusterCollisionRenamer.BuildRenamedValue` throws an `ArgumentException` for an empty node ID
  ([#450](https://git.lantea.one/lantea-one/ninlil/issues/450)).
- **Saved SSO scopes and self-signed certificate names are read back as saved.** After a restart,
  a saved SSO scope list was appended to the three defaults (`openid`, `profile`, `email`), so
  `GET /api/sso-settings` showed the list twice, and a list that left out `profile` or `email`
  still requested it. A saved list now replaces the defaults, and the defaults apply only when
  nothing is saved. The same fix applies to the self-signed certificate names
  (`SelfSignedSubjectAlternativeNames`), whose saved list was appended to `localhost`. For code
  that uses the NuGet packages: `OidcSsoOptions.Scopes` and
  `TlsCertificateOptions.SelfSignedSubjectAlternativeNames` are empty unless a list is saved;
  read `EffectiveScopes` and `EffectiveSelfSignedSubjectAlternativeNames` for what applies.
  ([#448](https://git.lantea.one/lantea-one/ninlil/issues/448))
- **A pending storage switch names the administrator who requested it.** `pendingSwitch.requestedBy`
  in `GET /api/storage` showed `unknown` for every signed-in user; it now holds the user name.
  ([#449](https://git.lantea.one/lantea-one/ninlil/issues/449))
- **The AAAA record form refuses an IPv4 tail that is followed by `::`.** Text such as `1.2.3.4::`
  or `0:0:192.0.2.1::` passed the form's check and was refused only by the server. The form now
  shows "Enter a valid IPv6 address." before it saves.
  ([#420](https://git.lantea.one/lantea-one/ninlil/issues/420))
- **The dashboard's Zones tile shows the Zones menu icon.** It showed the product's brand icon. The
  four At a Glance tiles now take their icons from the menu entries of the same pages.
  ([#431](https://git.lantea.one/lantea-one/ninlil/issues/431))
- **An idle MongoDB replica is no longer refused for one check when it is only a moment late with
  the primary's periodic no-op write.** A lag of more than 2 seconds is read again after 2 seconds
  and the second reading decides, so a replica that catches up in between stays eligible and a
  stuck one is still refused. A refused replica sends its reads to the primary until the next
  check, so this removes a short performance dip, not a correctness problem. See
  [read replicas](./README.md#read-replicas-and-database-clusters)
  ([#432](https://git.lantea.one/lantea-one/ninlil/issues/432)).
- **IPv6 addresses with an IPv4 tail are sent with the right bytes, and malformed IPv6 text is
  refused.** In APL records and DHCP option values, the console turned the IPv4 part of
  `::ffff:192.0.2.1` into wrong bytes and sent them without an error; such an address is now sent
  as its 16 octets. The console also sent malformed text such as `12g::1` or `1:2:3:4:5:6:7:8::`.
  For that text the APL record form now shows "Enter a valid CIDR prefix, e.g. 192.0.2.0/24 or
  2001:db8::/32." and the DHCP scope and tag rule forms show
  `Option row N (tag T): "<text>" is not a valid IPv6 address.`
  ([#198](https://git.lantea.one/lantea-one/ninlil/issues/198))
- **Every table in the admin console scrolls sideways inside its card on a narrow screen.** A long
  value no longer widens the page. ([#195](https://git.lantea.one/lantea-one/ninlil/issues/195))
- **The dashboard's Live Activity title and the zone form's key headings match the text around
  them.** Live Activity has the size of the Getting Started header, and "Keys allowed to send
  dynamic updates" and "Keys allowed to transfer this zone" have the size of the other field
  labels. ([#196](https://git.lantea.one/lantea-one/ninlil/issues/196))
- **On Windows, a port Ninlil serves can no longer be shared with another program.** The DNS,
  DNS-over-TLS, DNSCrypt, DHCPv4, DHCPv6, TFTP and web sockets claim their ports exclusively, so
  a second program that binds the same port, on a specific address or with address reuse, fails
  instead of taking some clients' traffic. When another program holds a DNS port on some address
  (typically UDP 53 held by connection sharing, Hyper-V or WSL), the DNS transports with no listen
  addresses set fall back to binding each local address on its own and log one warning; addresses
  added to the machine later are served after the transport restarts. DHCPv4, DHCPv6 and TFTP do
  not start beside another program on their port (a DHCP relay agent on the same host, for
  example), and a failed web bind stops Ninlil as before. DNS-over-QUIC is not covered. See
  [Ports](./README.md#ports). ([#403](https://git.lantea.one/lantea-one/ninlil/issues/403))
- **The Zones menu entry has its own icon, and the Storage page offers no engine switch when its
  status fails to load.** Zones no longer shares the logo's icon. Without the current status the
  page shows the error and hides the switch form, so nobody schedules a switch blind.
  ([#199](https://git.lantea.one/lantea-one/ninlil/issues/199))
- **A TSIG key that you delete, disable or change is refused or used as changed by the very next
  signed message, and signing no longer opens a service scope.** The keys now live in one
  in-memory copy that a key change expires at once on the node that made the change (before, the
  old verdict lasted up to 10 seconds). A change made by another node or by a direct database edit
  shows after about 10 seconds while the database answers; a refresh for age alone that fails
  keeps the last good copy. If the reload after a change fails or runs past its 30-second limit,
  every TSIG key is refused until a reload succeeds. For code that uses the
  `Ninlil.Dns.Server.Tsig` package: `TsigService` and `ITsigService` are singletons, the
  `TsigService` constructor no longer takes a repository, and `TsigKeyLookupCache` needs an
  `IEntityChangeNotifier` and no longer takes a repository per lookup.
  ([#229](https://git.lantea.one/lantea-one/ninlil/issues/229))

## v2026.11.13.1

### Behaviour worth knowing

- **A QUIC zone transfer completes when the primary closes its stream early.** A secondary that
  pulls a zone over QUIC no longer fails the transfer, or logs "Unhandled exception while checking
  secondary zones", when the primary sends the whole answer and drops its stream without reading
  the secondary's end of stream. A missing or incomplete answer still fails the transfer and
  reports why. ([#350](https://git.lantea.one/lantea-one/ninlil/issues/350))
- **Building the image yourself needs Docker Engine 23.0 or later and buildx 0.8 or later.** The
  `Dockerfile` and `docker/ci.Dockerfile` no longer start with a `# syntax=` line, so a build makes no
  request to Docker Hub for a Dockerfile frontend and uses the one built into the engine. An older
  engine fails on the named build context. See [Building the image
  yourself](./README.md#building-the-image-yourself).
  ([#381](https://git.lantea.one/lantea-one/ninlil/issues/381))

## v2026.11.12.1

### Security

- **The Data Protection key ring is encrypted at rest.** Set `NINLIL_DATA_PROTECTION_CERTIFICATE_PATH`
  (an RSA certificate in a PFX file) to encrypt it with that certificate on every platform;
  `NINLIL_DATA_PROTECTION_PREVIOUS_CERTIFICATE_PATH` keeps entries written under the old certificate
  readable after a change. With no certificate, Windows encrypts it with DPAPI for the account that
  runs Ninlil, which cannot be read on another machine or account. Elsewhere it stays unencrypted in
  an owner-only folder. A certificate setting that does not work stops the start with exit code 78.
  A restore refuses a backup whose key ring this server cannot read and names the setting to fix.
  See [Encrypt the key ring](./README.md#security) and
  [`ENVIRONMENT.md`](./ENVIRONMENT.md#data-protection-key-ring).
  ([#42](https://git.lantea.one/lantea-one/ninlil/issues/42))

### Accepted risks

- **The JWT signing key is stored unencrypted at rest, and so is the Data Protection key ring when no
  certificate is set on Linux and macOS.** Both live in the data directory. On Linux and macOS
  Ninlil sets the folder to mode 0700 and the files to 0600; on Windows you restrict the folder with
  `icacls`. Anyone who can read the whole data directory can mint tokens for any enabled account,
  and, with an unencrypted key ring, decrypt the stored secrets (TSIG secrets, DNSSEC private keys,
  cloud credentials, TOTP keys, the ACME account key). Set a Data Protection certificate to encrypt
  the key ring. Keep the data directory readable by the administrators of the host only, and protect
  backups with a passphrase. See [Security](./README.md#security).
  ([#42](https://git.lantea.one/lantea-one/ninlil/issues/42))

### Deprecated

- **The identity settings lockout fields are deprecated.** `defaultLockoutTimeSpan`,
  `maxFailedAccessAttempts` and `allowedForNewUsers` of `/api/identity-settings`, and the
  `NINLIL_IDENTITY_LOCKOUT_*` variables, never had an effect: Ninlil has no account lockout, and
  sign-in is rate limited per client address instead. The OpenAPI document marks the three fields
  `deprecated`. Reads and writes keep working; a later release removes them
  ([#32](https://git.lantea.one/lantea-one/ninlil/issues/32)).

### Removed

- **Settings that had no effect are gone.** These variables never changed anything, because
  DNS-over-HTTPS is served by the web listener and startup sets the two backup paths itself:
  - `NINLIL_DNS_SERVER_PROTOCOL_DNS_OVER_HTTPS_PORT`
  - `NINLIL_DNS_SERVER_PROTOCOL_DNS_OVER_HTTPS_CERTIFICATE_PFX_PATH`
  - `NINLIL_DNS_SERVER_PROTOCOL_DNS_OVER_HTTPS_CERTIFICATE_PFX_PASSWORD`
  - `NINLIL_DNS_SERVER_PROTOCOL_DNS_OVER_HTTPS_CERTIFICATE_SELF_SIGNED_CERTIFICATE_STATE_PATH`
  - `NINLIL_DNS_SERVER_PROTOCOL_DNS_OVER_HTTPS_CERTIFICATE_ALLOWED_PROTOCOLS`
  - `NINLIL_DNS_SERVER_PROTOCOL_DNS_OVER_HTTPS_CERTIFICATE_CERTIFICATE_RELOAD_POLL_INTERVAL`
  - `NINLIL_DNS_SERVER_BACKUP_DATA_PROTECTION_KEY_RING_DIRECTORY`
  - `NINLIL_DNS_SERVER_BACKUP_RUNTIME_CONFIGURATION_FILE_PATH`

  An environment that still sets one starts as before and logs a warning that the variable
  matches no known setting and was ignored; the same keys in a configuration file are ignored
  silently. Remove them to silence the warning
  ([#27](https://git.lantea.one/lantea-one/ninlil/issues/27)).
- **Library API (NuGet).** `DnsOverHttpsOptions.Port` and `Certificate` moved to the new
  `DnsOverHttpsListenerOptions`, which `DnsOverHttpsHostedService` now also takes in its
  constructor; Ninlil itself does not bind it. `BackupOptions.DataProtectionKeyRingDirectory` and
  `RuntimeConfigurationFilePath` moved to the new `BackupPathSettings`, which `SystemBackupService`
  takes in its constructor. Code that builds these types itself needs the new argument.

### Behaviour worth knowing

- **The Debian release files are named with hyphens.** They are now `ninlil-<version>-amd64.deb`
  and `ninlil-<version>-arm64.deb`, like every other release file. The package inside is still
  called `ninlil`, so `apt install ./ninlil-<version>-amd64.deb` installs and upgrades it as
  before. A script that downloads the Deb by its file name needs the new name. See [Debian,
  Ubuntu, Fedora, RHEL and Rocky Linux](./README.md#debian-ubuntu-fedora-rhel-and-rocky-linux).
  ([#342](https://git.lantea.one/lantea-one/ninlil/issues/342))
- **A node that joins a cluster receives the inviting node's configuration, and a peer that missed
  a change catches up.** When a join completes, the inviting node sends the new peer its
  filter lists, the entries of local lists, access control rules, global rewrites, forwarders,
  users, roles, deletion records and the five synced settings sections, after the next heartbeat
  that reaches it. A failed live delivery, or a change made while a peer is `Unreachable`, makes
  the next successful heartbeat send that peer a full pass too, so a node that was down catches up
  without another save. A failed pass runs again in full, after a wait that doubles from the heartbeat interval up to 1 hour. Zones, records, DHCP data, the entries
  of subscribed lists and rewrites scoped to a client or group are not copied. The joining node's
  own bootstrap account and role merge by the newest-write rule and the loser is renamed: delete the
  joining node's own pair after the join. Membership stays pairwise and changes are not relayed.
  Password hashes, two-factor secrets and synced secrets travel inside the signed, encrypted
  cluster channel, so treat an invite code as full trust. The log shows each pass as `Config
  backfill to peer node '<name>' started`, `done: <n> items delivered` or `failed`. See
  [Clustering, events and notifications](./README.md#clustering-events-and-notifications)
  ([#59](https://git.lantea.one/lantea-one/ninlil/issues/59)).
- **Renaming a DHCP scope keeps its leases.** A lease refers to its scope by id, so a renamed
  scope keeps its leases, the DHCP engine renews them, and their DNS records stay registered. On
  upgrade, each existing lease takes the id of the scope with its scope name, and a lease whose
  scope name matches no scope (its scope was deleted) is deleted. A backup taken before this
  change restores the same way: its leases are relinked by scope name and the orphans are
  dropped. See [DHCP, DHCPv6 and Router
  Advertisement](./README.md#dhcp-dhcpv6-and-router-advertisement)
  ([#58](https://git.lantea.one/lantea-one/ninlil/issues/58)).
- **Settings saved to a custom runtime configuration file now take effect.** If
  `NINLIL_DNS_SERVER_RUNTIME_SETTINGS_CONFIGURATION_FILE_PATH` points at a file other than
  `appsettings.json`, Ninlil now loads and watches that file as a configuration source: its values
  apply at start, and a saved change applies at once where the page says so. Values already saved
  in that file, which Ninlil ignored until now, take effect after the upgrade. They override
  `appsettings.json` and `appsettings.{Environment}.json`; `NINLIL_*` variables and command-line
  arguments still override them. Review or clear the file before you upgrade. Ninlil creates
  the file's folder at start when it is missing, so a mistyped path leaves an empty folder. See
  [Configuration](./README.md#configuration)
  ([#314](https://git.lantea.one/lantea-one/ninlil/issues/314),
  [#321](https://git.lantea.one/lantea-one/ninlil/issues/321)).
- **Enum fields in API requests take names only.** A request body field that holds an enum
  (for example a zone's `type`) accepts a declared name. Names match without regard to case,
  and surrounding spaces are ignored. A flags field takes a comma list of names, such as
  `"Sunday, Monday"` for a schedule's days. A digit string (`"1"`), a JSON number (`1`) or a
  value that is no name (`"99"`) now answers `400` with a message that lists the valid values,
  and a `null` for a required enum answers `400` too. This covers create and update bodies,
  `PATCH` merge-patch bodies, the DNSSEC policy's allowed algorithms, the storage switch's
  encryption mode and the settings pages that take enum text. Responses are unchanged: they
  write names, and a number only for a code that has no name. Enums inside a record's `data`
  payload are not covered by this rule. Enum query-string parameters and route segments
  (a client list's `presence` and `sort`, the DHCP option catalog's `protocolVersion`, the
  `{kind}` of `/api/dhcp-services/{kind}/start`) follow it too: a digit string or an undefined
  name answers `400` with the valid names. Scripts that send numbers
  must send the names that the OpenAPI document (`/swagger/v1/swagger.json`) lists for the
  field. The MySQL load-balance and MongoDB read-preference replica settings refuse comma lists
  and numbers in the same way. See [REST API](./README.md#rest-api)
  ([#296](https://git.lantea.one/lantea-one/ninlil/issues/296),
  [#316](https://git.lantea.one/lantea-one/ninlil/issues/316),
  [#327](https://git.lantea.one/lantea-one/ninlil/issues/327)).

- **A zone transfer or DNSCrypt answer over TCP is no longer lost when the client sent one more
  message.** After the last reply the server shuts down its side, discards what the client still
  sends for up to 2 seconds, and then closes, so the close is not a connection reset. On Windows
  a reset made the client throw away the final reply it had not read yet.
  ([#12](https://git.lantea.one/lantea-one/ninlil/issues/12))

- **The OpenAPI document has the same text on Windows as on Linux.** The server turns every
  `\r\n` in a summary or description into `\n`, so an executable built on Windows serves the same
  document as one built on Linux.
  ([#15](https://git.lantea.one/lantea-one/ninlil/issues/15))

- **Saving settings on Windows works while another program is reading the file.** A virus
  scanner, a backup tool or an editor can briefly hold the settings file open. The save then
  retries the file replace for up to about a second instead of failing.
  ([#13](https://git.lantea.one/lantea-one/ninlil/issues/13))

- **On Windows, a client that closes its port before the reply no longer logs a warning.** Windows
  reports the ICMP "port unreachable" that follows as an error on the server's next UDP receive,
  and Ninlil logged "Error receiving a UDP datagram" for each one, which any sender could
  provoke. Plain DNS, DNSCrypt, DHCPv4, DHCPv6, the TFTP listener and the DHCPv6 relay now switch
  that behaviour off on their UDP sockets. Linux is unaffected.
  ([#17](https://git.lantea.one/lantea-one/ninlil/issues/17))

- **On Windows, a pooled outbound UDP socket no longer fails a query because of an earlier one.**
  With the outbound source-port pool on (`EnableSourcePortPool`), one UDP socket carries many
  queries to different upstreams. Windows reports the ICMP "port unreachable" from a query to a
  dead upstream as an error on that socket's next receive, which could be a later query to a
  healthy upstream, and that query then failed. Pooled sockets now switch that behaviour off, so
  a dead upstream is detected by the per-forwarder timeout, as on Linux. With the pool off (the
  default), each query still has its own socket and a dead upstream fails at once on Windows.
  ([#364](https://git.lantea.one/lantea-one/ninlil/issues/364))

- **On Windows, a zone transfer over DNS-over-TLS no longer loses its last message when the
  client sent one more.** A secondary that sent another query before the transfer ended left it
  unread on the server's socket, and closing a socket in that state sends a reset. On Windows the
  reset makes the client throw away a reply it had received but not read. After a completed
  transfer the DNS-over-TLS listener now sends the TLS close alert, waits up to 2 s for the client
  to close its side, and only then closes the socket, as the plain TCP and DNSCrypt listeners
  already do. Linux is unaffected.
  ([#340](https://git.lantea.one/lantea-one/ninlil/issues/340))

- **Registering a YAML converter while another thread serializes no longer throws.** In the
  `Ninlil.Common.Serializer` library, `YamlSerializer.AddConverter` and the serializers it builds
  share one converter list; a YAML request read at the same moment as a registration could fail
  with "Collection was modified". The list is now locked, as the JSON serializer's already was.
  ([#354](https://git.lantea.one/lantea-one/ninlil/issues/354))

## v2026.10.31.1

Ninlil is a DNS, DHCPv4, DHCPv6 and Router Advertisement server suite that runs as one process with
a REST API and an admin console.

### Highlights

- **A DNS server for every role.** Primary, secondary, stub, forwarder and catalog zones; recursive
  resolution with DNSSEC validation; DNSSEC signing with automated key rollover. See [Zones and
  records](./README.md#zones-and-records), [DNSSEC](./README.md#dnssec) and [Forwarding and
  recursion](./README.md#forwarding-and-recursion).
- **Every major DNS transport.** Plain UDP and TCP, DNS-over-TLS, DNS-over-HTTPS, DNS-over-QUIC
  and DNSCrypt v2; every transport beyond plain DNS is off until you enable it. See [Encrypted
  transports and DNS64](./README.md#encrypted-transports-and-dns64).
- **Zone transfers, signed updates and certificates.** AXFR and IXFR over TCP, TLS and QUIC with
  TSIG, RFC 2136 dynamic updates, cloud DNS sync for Cloudflare, AWS Route 53 and DigitalOcean, and
  an ACME DNS-01 client. See [Secondary zones and transfers](./README.md#secondary-zones-and-transfers),
  [Cloud DNS sync](./README.md#cloud-dns-sync) and [Certificates
  (ACME)](./README.md#certificates-acme).
- **Filtering and parental controls.** Block lists, blocked services, Safe Search, rewrites,
  per-client and per-group policy and schedules. See [Filtering, rewrites and parental
  controls](./README.md#filtering-rewrites-and-parental-controls).
- **DHCP in the same process.** DHCPv4, DHCPv6 with prefix delegation, Router Advertisement, relay
  agents, a read-only TFTP server for PXE and automatic DNS registration of leases. See [DHCP,
  DHCPv6 and Router Advertisement](./README.md#dhcp-dhcpv6-and-router-advertisement) and [TFTP and
  PXE](./README.md#tftp-and-pxe).
- **A REST API and an admin console.** Every resource is in the API, which Swagger UI and ReDoc
  document. The Angular console covers the same resources with a live event feed. Sign-in supports
  two-factor codes, API tokens and OpenID Connect. See [Using the admin
  console](./README.md#using-the-admin-console), [REST API](./README.md#rest-api) and
  [Security](./README.md#security).
- **Clusters, events and webhooks.** Nodes share configuration, users and roles, and publish events
  to webhooks and to a message broker. See [Clustering, events and
  webhooks](./README.md#clustering-events-and-notifications).
- **Five storage engines and encrypted backups.** SQLite, PostgreSQL, MySQL, SQL Server and
  MongoDB, with migration snapshots, read replicas and passphrase-encrypted backups. The query
  path and the storage layer are measured with the benchmark project (see the Benchmark section of
  [`AGENTS.md`](./AGENTS.md#benchmark)). See [Storage](./README.md#storage) and [Backup and
  restore](./README.md#backup-and-restore).

### Platform support

| Artefact | What runs | Tested by the pipeline |
|---|---|---|
| `ninlil-linux-amd64` binary, Arch Linux, Deb and RPM packages (amd64), container image | Everything: DNS, DHCP, Router Advertisement, TFTP, REST API, console | The .NET and console test suites run in Linux containers. Each Deb and RPM package is installed and started on Debian 12, Ubuntu 22.04, Ubuntu 24.04, Rocky Linux 9 and Fedora 41. |
| `ninlil-linux-arm64` binary, arm64 packages and image layer | The same as amd64 | Built from the same sources. No job starts them. |
| `ninlil-macos-amd64`, `ninlil-macos-arm64` | DNS, REST API and console. DHCP, Router Advertisement and passive device presence need Linux. | Built. No job starts them. |
| `ninlil-windows-amd64.zip` (the executable and `msquic.dll`) | DNS, REST API and console. DHCP, Router Advertisement and passive device presence need Linux. | A smoke test unzips it, starts the executable and checks `/status`, the console, a DNS query over UDP, HTTPS and DNS-over-TLS on the first start, and DNS-over-QUIC. There is no Windows test suite. |

Binaries are unsigned; the macOS binaries are ad-hoc signed and not notarized. Check every download
against `SHA256SUMS`. See [Download a binary](./README.md#download-a-binary),
[Windows](./README.md#windows) and [Debian, Ubuntu, Fedora, RHEL and Rocky
Linux](./README.md#debian-ubuntu-fedora-rhel-and-rocky-linux).

### Behaviour worth knowing

Sign-in and sessions ([Security](./README.md#security)):

- An access token follows its account at every request. Disabling or deleting the account, locking
  it out, or changing its roles or permissions applies to a token that already exists on the next
  request. Ninlil keeps each account's state in memory for 15 seconds, and a change made through the
  API, the console or cluster sync clears it at once.
- A password change, an administrator's password reset, a password reset by link, confirming an
  authenticator, turning two-factor off and generating recovery codes each end every session of the
  account. Access tokens answer `401` and refresh tokens stop working, including the changer's.
  The console signs the user out and says why. API tokens keep working and are revoked by name.
- A backup restore clears the access-token check. A restore on a machine with another JWT key
  refuses the old access tokens with `401` until the client refreshes or signs in again; refresh
  tokens and API tokens come back with the database. See [Backup and
  restore](./README.md#backup-and-restore).
- A JWT signing key shorter than 16 bytes stops the start with exit code 78 and a message that names
  the remedy. See [`NINLIL_JWT_SIGNING_KEY`](./ENVIRONMENT.md#identity-authentication--sso).
- A sign-in or Forgot password request that the rate limit refuses answers `429` with a
  `Retry-After` header that holds the seconds left in the window. Sign-in never locks an account.

Transports and protocols ([Encrypted transports and DNS64](./README.md#encrypted-transports-and-dns64),
[Secondary zones and transfers](./README.md#secondary-zones-and-transfers)):

- An enabled DNS transport that cannot bind its port logs one error, shows as unhealthy in
  `GET /status` with the reason, and leaves the rest of Ninlil running. The web listener must bind,
  or Ninlil stops.
- DNS-over-HTTPS answers carry `Content-Length`.
- A request signed with a truncated TSIG MAC (HMAC-SHA1-96, HMAC-SHA256-128 and similar) is
  verified. A MAC outside the limits of RFC 8945 gets `FORMERR`, and HMAC-SHA1 with 10 or 11 octets
  gets `BADTRUNC`.
- A dynamic update for a zone class other than `IN` gets `NOTAUTH`.
- A DNS64 synthesized AAAA record gets the smaller of the A record's TTL and the SOA TTL of the empty
  AAAA answer, or 600 seconds at most when the answer has no SOA.
- DNS-over-QUIC resets a stream the server gives up on with `DOQ_INTERNAL_ERROR` and closes the
  connection with `DOQ_PROTOCOL_ERROR` for a message that does not decode.
- A PROXY protocol v1 header must end with CRLF within its first 107 characters.
- The DNSCrypt client pads UDP queries to at least 256 bytes and TCP queries by a random 1 to 256
  bytes, and it fetches the certificate over TCP when UDP fails, is truncated or yields no usable
  certificate. The DNSCrypt listener closes a TCP connection after one answer. A DNSCrypt
  certificate is valid for 28 hours by default.
- The forwarder form's resolver dropdown offers Mullvad DNS, DNS4EU, AdGuard DNS, Control D and
  CleanBrowsing, with each provider's filtering variants over plain DNS, DNS-over-TLS,
  DNS-over-HTTPS and, for AdGuard DNS and Control D, DNS-over-QUIC. See [Forwarding and
  recursion](./README.md#forwarding-and-recursion).
- A Blocked Services toggle on the settings page blocks the service for every client, including
  clients that no group matches. Client and group toggles add to it. See [Filtering, rewrites and
  parental controls](./README.md#filtering-rewrites-and-parental-controls).

DHCP ([DHCP, DHCPv6 and Router Advertisement](./README.md#dhcp-dhcpv6-and-router-advertisement)):

- A DHCPv6 server ignores a Solicit, Confirm or Rebind that carries a Server Identifier, and an
  Information-request that names another server or carries an IA.
- A Router Advertisement Route Information option may carry a longer prefix field than its prefix
  length needs (RFC 4191 section 2.3).
- A DHCPv4 relay forwards a request that another relay already stamped with a `giaddr` without
  adding or replacing Relay Agent Information. A relay that adds the option drops a request whose
  `giaddr` is the relay's address.
- A reservation must hold an address of its scope's IP version. The API answers `400` otherwise.
- A scope range must lie inside one subnet. An enabled scope must not share an address with another
  enabled scope of the same IP version and kind. An IPv4 range must not include the network or
  broadcast address of its subnet, except in a `/31` or `/32`. The API answers `400` otherwise.
- An enabled DHCPv4, DHCPv6, Router Advertisement or TFTP service that cannot bind its socket logs
  one error, shows in the `dhcpServices` check of `GET /status` with the reason, and leaves the rest
  of Ninlil running.

### Known limitations

- **DNS-over-QUIC needs `libmsquic` 2.4.20 or later.** An older `libmsquic` (2.4.11 was tested)
  aborts the whole process when a DNS-over-QUIC peer advertises a maximum UDP payload size of 1200
  bytes over IPv4. The Deb and RPM packages suggest `libmsquic (>= 2.4.20)` and the Arch packages
  list `msquic>=2.4.20` as optional, and neither installs it. The container image ships 2.6.2.
  Install 2.4.20 or later before you enable DNS-over-QUIC. See [Encrypted transports and
  DNS64](./README.md#encrypted-transports-and-dns64).
- **DHCP, Router Advertisement and passive device presence need Linux.** The macOS and Windows
  builds run DNS, the REST API and the console.
- **The self-update check needs a feed URL.** Ninlil publishes no feed. See
  [Self-update](./README.md#self-update).
- **DNS64 synthesis runs on the recursive path only.** Forwarded and authoritative answers are
  relayed unchanged.
- **A cluster pushes a change once, when you save it.** A node that joins or returns later converges
  at the next save. DHCP data and webhook subscriptions are not copied. See [Clustering, events and
  webhooks](./README.md#clustering-events-and-notifications).
- **Webhooks deliver seven event types.**
- **MongoDB cannot be the source or the target of a storage switch.** A standalone MongoDB server
  saves several documents non-atomically; a replica set is atomic. See
  [Storage](./README.md#storage).
- **MySQL cannot roll back a failed migration.** Restore the migration snapshot. See [Upgrades and
  migration snapshots](./README.md#upgrades-and-migration-snapshots).
- **DHCPv6 option codes above 255 cannot be stored.** The DHCPv4 Client FQDN option (RFC 4702,
  option 81) and option 119 are not in the option catalog.
- **The query log records an RFC 2136 update as an SOA query for the zone.**
- **A live-feed connection can outlast a disabled account by up to 15 minutes.** Ninlil checks it
  when it opens and closes it when its token expires.

### Accepted risks

- **The Data Protection key ring and the JWT signing key are stored unencrypted at rest, on every
  platform.** Both live in the data directory. On Linux and macOS Ninlil sets the folder to mode
  0700 and the files to 0600; on Windows you restrict the folder with `icacls`. Anyone who can read
  the whole data directory can decrypt the stored secrets (TSIG secrets, DNSSEC private keys, cloud
  credentials, TOTP keys, the ACME account key) and can mint tokens for any enabled account. Keep
  the data directory readable by the administrators of the host only, and protect backups with a
  passphrase. See [Security](./README.md#security).
- **Sign-in does not lock accounts.** The per-address sign-in rate limit bounds password guessing
  (an IPv6 client counts by its /64 network). The API's lockout settings have no effect.
- **The two-factor attempt limit and pending sign-ins are kept per node, in memory.** A restart or a
  second node starts the counts again.
- **Cluster-synced secrets travel over the signed and encrypted cluster channel.** Each receiving
  node encrypts them with its key ring.
- **Webhook targets, forwarders, filter-list subscriptions and the self-update feed URL can name any
  host the server can reach**, including a loopback address. Grant the matching `*:write`
  permissions to people you trust.

### Security notes

- **MySqlConnector 2.6.2.** MySqlConnector before 2.6.1 sends the account password before it checks
  the server certificate in zero-configuration TLS mode (advisory GHSA-473q-m89c-ghf8). The MySQL
  storage engine references MySqlConnector 2.6.2.
- **DNSCrypt.** A certificate is valid for 28 hours and Ninlil issues a replacement every 24 hours.
  Ninlil drops an expired certificate with its secret key and does not answer a query encrypted for
  it. A replacement certificate never gets a client magic that starts with seven zero bytes or that another
  valid certificate uses. A DNSCrypt TCP connection carries one query.
- **DNS-over-QUIC and `libmsquic`.** The abort described under Known limitations comes from a check
  inside `libmsquic`. The same check runs on the server side, so a DNS-over-QUIC client that
  advertises a maximum UDP payload size of 1200 over IPv4 may be able to stop a listener that runs
  on a `libmsquic` older than 2.4.20. No client here could set that parameter, so this is not
  confirmed. Use 2.4.20 or later.
- **Vulnerability reports.** Report a vulnerability privately, as [`SECURITY.md`](./SECURITY.md)
  describes. A fix is listed here, and the reporter is named unless they ask not to be.
