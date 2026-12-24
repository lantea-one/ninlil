# Clustering, events and notifications

This page lets you join two or more Ninlil servers into a cluster, carry events to other systems
through a message broker, and deliver events by webhook or email. The README holds the complete
reference, including every behaviour of the backfill:
[Clustering, events and notifications](https://git.lantea.one/lantea-one/ninlil/src/branch/main/README.md#clustering-events-and-notifications).

- A **cluster** joins Ninlil servers, called **nodes**. Every node keeps its own database, caches and
  DNS answers, and serves queries by itself. The nodes exchange heartbeats and push configuration
  changes to each other. Clustering is off by default.
- **Events** are messages Ninlil publishes inside the process when something happens, such as a zone
  change. An optional **event broker** (RabbitMQ or ActiveMQ) carries them to other Ninlil instances
  and to other programs.
- **Notification channels** deliver seven kinds of events by webhook or email. Each channel
  has its own template, destination and delivery history.

A cluster copies users and roles (with password hashes and two-factor secrets), filter lists, access
control rules, global forwarders, global rewrites, settings and deletion records. The
[shared Router Advertisement prefix list](../dhcp/router-advertisement.md) syncs independently of the other RA settings. Interface
overrides stay local because interface names belong to one node. Upgrade all nodes to a version
that recognizes `DhcpServer:Ra:Prefixes` before relying on prefix sync. The cluster does not
copy zones and records (use [zone transfers](../dns/secondary-zones.md)), refresh and API tokens,
notification channels, DHCP scopes and leases, clients, client groups, TLS certificates or the JWT signing key.
Forwarders and rewrites scoped to a client or group stay on their node. Changing a global
forwarder to a local scope removes its global copy from peers.

## Check the optional Valkey connection

Valkey helps several instances share work behind a load balancer or on one database.
A single node can keep all its state locally. Valkey is never a source of truth.

For a local Compose trial, uncomment `NINLIL_VALKEY_CONNECTION_STRING` on the bridge-network
`ninlil` service and run `docker compose --profile valkey up --build`. Only the profile starts
the example Valkey service. It accepts connections from the Compose network without a password
and publishes no host port. To end the trial, run `docker compose --profile valkey stop valkey`,
remove the connection setting and recreate Ninlil with `docker compose up --build`.
For a deployment, use a trusted server with TLS and authentication.
See [Shared state with Valkey](https://git.lantea.one/lantea-one/ninlil/src/branch/main/README.md#shared-state-with-valkey).

Leave `Valkey:ConnectionString` empty to run without Valkey. To check a server, set
`NINLIL_VALKEY_CONNECTION_STRING` to its StackExchange.Redis connection string and restart Ninlil.
Keep credentials in your deployment's secret store. Use a separate `Valkey:KeyPrefix` for each
independent deployment. A blank prefix disables sharing.

Call `GET /status` with `status:read` and find `valkey` in the components. It reports `Healthy`
when disabled or connected and `Degraded` when configured but disconnected. Ninlil keeps
serving requests while it reconnects.

For instances sharing a database, use the same Valkey server and key prefix. Instances that sign
the same zones need the same readable Data Protection key ring and matching certificate settings
to decrypt the stored DNSSEC keys. By default a save
on one instance notifies peers so they can refresh their DNS caches within a second or two.
Set `NINLIL_VALKEY_ENABLE_CACHE_INVALIDATION=false` to disable the notifications. Peers reload
from the primary database and refresh again after reconnecting. Periodic checks still run if
a notification is missed.

A cluster with separate databases uses the cluster channel to copy the supported data. Valkey
cache notifications cannot synchronize separate databases.

## Share the console's live feed through Valkey

The SignalR backplane can carry live events without a broker. Use a common Valkey server and
a nonempty key prefix for instances allowed to share event data. Set
`NINLIL_VALKEY_ENABLE_SIGNAL_R_BACKPLANE=true` on each instance and restart Ninlil. Turn off
cache invalidation if the instances use separate databases.
Use a trusted Valkey server. A prefix separates traffic but grants no protection against
other publishers or subscribers. Restrict channel access to trusted instances with Valkey ACLs.

A signed-in viewer needs the same permission for local and remote events, such as `zones:read`
for zone changes. When a broker is configured too, the feed ignores broker copies to avoid
duplicates. If Valkey disconnects, viewers still see local events. Remote events resume on
reconnection. Events missed while disconnected cannot be recovered.

## Zone access on peers

Upgrade every serving node before limiting accounts. Grants synchronize independently
of profile edits and take effect on each peer when it applies the change. A disconnected
peer can still have the earlier policy. A grant identifies a zone by ID. A secondary
created from a catalog has a different ID, so granting its primary does not grant that
secondary. Check access on each node where the account signs in.

Coordinate changes for the same account through one administrator. The newest grant
revision wins regardless of profile edits. If revisions match, the cluster prefers a
restricted account over an unrestricted one, then fewer zones, then the lower list of
sorted IDs. Account changes and role memberships do not reach every node at once.
To expand the zone list while reducing permissions, remove the permissions first and
verify the change on each node before granting the additional zones.

The local server checks its current grants before delivering each zone change, including
events received from Valkey or the event broker.

## Share DNS rate limits

Enable DNS rate limiting and set `NINLIL_VALKEY_ENABLE_SHARED_RATE_LIMIT=true` on each
instance. Use the same prefix, settings and synchronized clocks. Restart Ninlil.
Background checks combine each address's query count across instances and keep separate
UDP and TCP totals for each subnet. Bursts between checks can exceed the shared budget.
Each DNS query uses local state, so a Valkey outage leaves local limits in force.

The same switch shares administrator sign-in and account recovery limits when enabled.
Each policy has its own counter per IPv4 address or IPv6 /64. A node checks its local
budget first and waits up to 250 ms for the shared counter. The local budget also applies
during a Valkey outage.

## Share fresh forwarded answers

Enable the forwarding cache and set `NINLIL_VALKEY_ENABLE_SHARED_FORWARDED_CACHE=true`.
Use matching upstream and DNSSEC trust settings and restrict access to trusted instances.
Restart Ninlil. A node checks its own cache first and waits up to 50 ms on a shared read.
Expired or mismatched answers count as misses. Only local answers can be served stale.

## Before you start

1. Two or more Ninlil servers, all on one version, each able to reach the web HTTPS port of the
   others. Check from one node (`<node-b>` is the other node's name or address; `-k` accepts the
   self-signed certificate):

    ```bash
    curl -k -s -o /dev/null -w '%{http_code}\n' https://<node-b>/status
    ```

    ```text
    200
    ```

2. An account on each node with `clustersettings:write` and `clusternodes:write` (the bootstrap
   administrator has both) and its access token. The commands call the tokens `<token-a>` and
   `<token-b>`. Sign in as the [quick start](../../getting-started/quick-start.md) shows.
3. One random value for the JWT signing key, used on every node:

    ```bash
    openssl rand -base64 48
    ```

    The commands call it `<jwt-key>` (your value differs).
4. For a broker: a RabbitMQ or ActiveMQ Classic server every node reaches. For webhooks: a web address
   that accepts `POST` requests with a JSON body.
5. On the node that will join (node B), the ids of its own `admin` account and `Administrators` role.
   After the join, two accounts share each name:

    ```bash
    curl -k https://<node-b>/api/users -H 'Authorization: Bearer <token-b>'
    curl -k https://<node-b>/api/roles -H 'Authorization: Bearer <token-b>'
    ```

    Note the `id` of each. The commands call them `<bootstrap-user-id>` and `<bootstrap-role-id>`.

The commands that name a node (`<node-a>`, `<node-b>`) call another machine with `curl -k`, which
skips the certificate check, so anyone in the path could pose as that node and read the token. Run
them only on a network you trust, or install a trusted certificate on each node and leave `-k` out.
The other examples call `127.0.0.1`; see
[Self-signed certificate](../../getting-started/quick-start.md#self-signed-certificate).

## Form a cluster

Node A invites, node B joins.

1. On every node, set the same JWT signing key and restart the node
   ([`NINLIL_JWT_SIGNING_KEY`](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#identity-authentication--sso)).
   For a container add `-e NINLIL_JWT_SIGNING_KEY=<jwt-key>`, for a Linux package put
   `NINLIL_JWT_SIGNING_KEY=<jwt-key>` in `/etc/ninlil/ninlil.env`. Ninlil checks an access token's
   signature with this key, so without the same key a client that moves between nodes gets `401`.
   Use at least 32 bytes: Ninlil refuses to start with a key shorter than 16 bytes.
2. On every node, switch clustering on and tell the node which address its peers use. Run this on
   node A, and again on node B with its own name (`<node-a>` is the name or address peers use, without
   `https://`):

    ```bash
    curl -k -X PATCH https://<node-a>/api/cluster-settings -H 'Authorization: Bearer <token-a>' -H 'Content-Type: application/json' -d '{"enable":true,"advertisedHost":"<node-a>"}'
    ```

    ```text
    {"note":"Written to the configuration file. This setting is read live, so it takes effect immediately -- no restart required."}
    ```

    If the HTTPS port is not 443, add `"advertisedPort":<port>`. Wait a few seconds before step 3:
    Ninlil reloads its configuration file first, and an invite sent at once can answer
    `Clustering is not enabled on this node`.
3. On node A, create an invite:

    ```bash
    curl -k -X POST https://<node-a>/api/cluster/nodes/invite -H 'Authorization: Bearer <token-a>'
    ```

    ```text
    {"inviteCode":"ninlil-cluster-invite-1.eyJWZXJzaW9uIjoxLC...","expiresAtUtc":"..."}
    ```

    Copy the `inviteCode`. It holds the secret of a TSIG key, so treat it like a password and send it over a
    private channel. It works for 15 minutes.
4. On node B, join with that code. The display name is optional:

    ```bash
    curl -k -X POST https://<node-b>/api/cluster/nodes/join -H 'Authorization: Bearer <token-b>' -H 'Content-Type: application/json' -d '{"inviteCode":"<invite-code>","displayName":"office"}'
    ```

    ```text
    {"id":"...","name":"office","remoteNodeId":"...","host":"<node-a>","port":443,"status":"Joining", ...
    ```

    The console does the same on the **Cluster** page (**Invite a peer** and **Join a cluster**).
5. Wait for the backfill: after the next heartbeat that reaches node B (30 seconds by default), node A
   sends node B everything in the list above. Zones, records and DHCP scopes and leases are not copied.
6. Delete node B's own bootstrap account and role, after the backfill has finished and only when node B
   holds nothing you want to keep. Use `<token-a>`, which works on node B because both nodes share the
   key and node A's administrator exists there:

    ```bash
    curl -k -X DELETE https://<node-b>/api/users/<bootstrap-user-id> -H 'Authorization: Bearer <token-a>'
    curl -k -X DELETE https://<node-b>/api/roles/<bootstrap-role-id> -H 'Authorization: Bearer <token-a>'
    ```

    Each answers `204`. Before the delete, node B lists both pairs. When different users or roles
    claim one name, the later timestamp wins. On an exact tie, the greater recorded origin ID
    wins. A bootstrap row uses its holding node's ID. If both timestamp and origin match,
    the greater row ID wins.

    The losing row carries a `clusterConflictNote`. Its new name is
    `<name>-conflict-<origin-id>-<row-id>`. Each ID has 32 hex digits without dashes.
    For example, node A's renamed administrator account carries node A's ID and the account's ID.
    Use the name shown in the user list and node A's password to sign in. Existing conflict
    names stay valid. If a different identity already owns the generated name, the receiver
    logs its ID and skips that envelope. Review permissions and ownership before freeing the
    generated name, then save the source identity again.

### Check that it worked

1. The peer is `Healthy` within one heartbeat:

    ```bash
    curl -k https://<node-a>/api/cluster/nodes -H 'Authorization: Bearer <token-a>'
    ```

    ```text
    {"items":[{"id":"...","name":"office","remoteNodeId":"...","host":"<node-b>","port":443,"status":"Healthy","lastHeartbeatAtUtc":"...","missedHeartbeatCount":0, ...}],"skip":0,"take":50,"totalCount":1}
    ```

2. A setting the cluster copies reaches the other node. Switch the rewrite engine on at node A, then
   read it at node B:

    ```bash
    curl -k -X PATCH https://<node-a>/api/rewrite-settings -H 'Authorization: Bearer <token-a>' -H 'Content-Type: application/json' -d '{"enable":true}'
    curl -k https://<node-b>/api/rewrite-settings -H 'Authorization: Bearer <token-b>'
    ```

    ```text
    {"enable":true,"timeToLiveSeconds":300,"lastModifiedUtc":"...","originatingNodeId":"..."}
    ```

3. Node A's log shows the backfill (for a container use `docker logs <container>`):

    ```bash
    journalctl -u ninlil | grep 'Config backfill'
    ```

    ```text
    Config backfill to peer node 'office' started.
    Config backfill to peer node 'office' done: 4 items delivered.
    ```

    (your count differs).
4. A token from node A works on node B:

    ```bash
    curl -k -s -o /dev/null -w '%{http_code}\n' https://<node-b>/api/zones -H 'Authorization: Bearer <token-a>'
    ```

    ```text
    200
    ```

    With different keys it is `401`.

## Switch on an event broker

Optional. Do this on every node that should share events.

1. Set the transport and the connection in the environment of each node's Ninlil process, then restart
   it. The console cannot switch the transport live. For RabbitMQ (for ActiveMQ use `ActiveMq` and the
   `NINLIL_DNS_SERVER_EVENTS_ACTIVE_MQ_*` variables, all listed in
   [Event broker transports](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#event-broker-message-queue-transports)):

    ```text
    NINLIL_DNS_SERVER_EVENTS_TRANSPORT=RabbitMq
    NINLIL_DNS_SERVER_EVENTS_RABBIT_MQ_HOST_NAME=<broker-host>
    NINLIL_DNS_SERVER_EVENTS_RABBIT_MQ_USER_NAME=<user>
    NINLIL_DNS_SERVER_EVENTS_RABBIT_MQ_PASSWORD=<password>
    ```

2. Look for the connection line in the log:

    ```text
    Connected to the RabbitMQ event broker at <broker-host>:5672.
    ```

   `GET /status` (signed in) shows the `eventBroker` component as `Connected to the RabbitMq event broker.`
   The broker carries every event except settings sync, which holds secrets and uses the cluster
   channel. An instance acts only on events it made: a zone change from another instance does not start
   this instance's webhooks.

**Notification delivery settings.** Open **Settings**, **Notification Delivery** to set the
retry delays and webhook HTTP timeout. After reload, the next webhook request uses the
new timeout. Requests in progress keep their timeout. Retry delays apply when Ninlil
schedules a retry. The API accepts `GET` and `PATCH` at
`/api/notification-delivery-settings`. For monitoring, use `notificationDelivery` in
`/status` and `notification-delivery-retry-sweep` in `/api/services`.

On upgrade, Ninlil moves the delivery section in its runtime settings file once. By default
this is `appsettings.json` in the content root, which also stores settings saved through the
console. If you configured a separate runtime file, only that file is migrated. Existing
values under the new section take precedence. Rename the keys in other configuration
files and update environment variables before restarting. Ninlil warns about obsolete
names and ignores them. Update scripts and monitors to use the new names.

## Notifications

Open **Notifications** and choose **New channel**. Pick **Webhook** or **Email**, give
the channel a unique name and select the events to deliver. Save the channel, then open
it for editing and choose **Send test**. This sends a synthetic event to the saved
destination even if the channel is disabled. Tests make one attempt and leave no
delivery history. Each node sends its own events. Configure the channel on every node
that should send alerts.

**Access and trust.** Grant `notifications:read` only to people who can see recipients,
rendered messages and full destination URLs. Discord and Slack put a secret in the URL.
Give `notifications:write` only to trusted operators. They can send email through the
server and make HTTP requests to any address it can reach, including loopback and
internal services. The delivery settings have separate `notificationdeliverysettings:read`
and `notificationdeliverysettings:write` permissions.

**Using the API.** Replace `/api/webhooks` with `/api/notification-channels` in existing
integrations. The old route has no alias. Use `GET` for a page of channels, optionally
filtered by `?kind=Email` or `?kind=Webhook`. Use `POST` to create a channel. The response
holds the new ID under `channel.id` and reveals any authentication credentials and
signing secret once. Use `GET`, `PUT`, `PATCH` or `DELETE` on `/api/notification-channels/{id}`.
To change the kind, create a separate channel. When editing an authenticated webhook,
supply fresh credentials if the URL changes. If a legacy URL embeds a username and
password, remove them from the URL and enter them in the Basic authentication fields
before saving. A patch to an unchanged destination can omit credentials to keep them.

| Request under `/api/notification-channels` | Result |
|---|---|
| `GET event-types` | Names available for `eventTypeNames` |
| `POST {id}/test` | Check `success`, `statusCode` and `errorMessage` to see how the attempt ended |
| `GET {id}/deliveries` | Paged delivery history with the stored `payload`, attempt count and last error |

**Webhook presets.** Select a preset for [ntfy](https://docs.ntfy.sh/publish/#publish-as-json),
[Gotify](https://gotify.net/docs/pushmsg), [Discord](https://docs.discord.com/developers/resources/webhook#execute-webhook)
or [Slack](https://docs.slack.dev/messaging/sending-messages-using-incoming-webhooks/).
Supply your destination URL and check the template before saving. Leave the template
empty for the standard Ninlil event envelope.

For an ntfy alert, select `DnsZoneChanged`, use the root URL of your ntfy server and
set the content type to `application/json`. Enter this template and replace the example
topic with a private topic you control.

```json
{"topic":"ninlil-example","message":"Zone {{event.zoneName}} changed on {{server.hostName}}"}
```

For Discord, paste the webhook URL for the intended channel. Select the same event
and content type. This example suppresses mentions in the message.

```json
{"content":"Zone {{event.zoneName}} changed on {{server.hostName}}","allowed_mentions":{"parse":[]}}
```

**Email.** Configure SMTP in Settings first. A channel accepts 1 to 20 recipients and
requires a subject and an HTML body. For example, send this JSON to
`POST /api/notification-channels` after substituting your recipient address.

```json
{
  "name": "Zone changes",
  "kind": "Email",
  "eventTypeNames": ["DnsZoneChanged"],
  "emailRecipients": ["operator@example.test"],
  "emailSubjectTemplate": "Zone changed on {{server.hostName}}",
  "emailBodyTemplate": "<p>Zone {{event.zoneName}} changed at {{occurredAtUtc}}.</p>",
  "maxDeliveryAttempts": 2
}
```

**Rendering and retries**

- A webhook with a `payloadTemplate` sends the rendered text as UTF-8. For example,
  `{"topic":"ninlil","message":"Zone {{event.zoneName}} changed"}` uses the zone name
  from a `DnsZoneChanged` event. The default content type is `application/json`.
  Ninlil escapes substituted values for JSON and signs the exact bytes it sends when
  signing is enabled. A non-JSON template receives plain text substitutions.
- Templates can use `{{eventType}}`, `{{occurredAtUtc}}`, `{{server.hostName}}` and
  `{{event.<property>}}` with a camelCase event property. A field defined on another
  event type expands to empty text. The API rejects unknown placeholders. Templates cannot evaluate expressions or run code.
- Email uses the SMTP settings for identity messages. Ninlil strips line breaks from
  the subject and HTML-escapes values in the body. Each recipient gets a separate
  message. A partial failure can repeat a message because the one allowed retry
  sends the saved subject and body to every recipient again. A limit of one disables
  the retry. An empty SMTP host immediately dead-letters the delivery with
  `SMTP is not configured`.
- Retries keep the original message and use the channel's current recipients or
  webhook URL, credentials and content type. Let pending deliveries finish before
  changing the destination or content type. Otherwise, an earlier message can reach
  a new recipient or carry a content type that no longer matches the body.
- `NotificationDeliveryService.SendTestAsync` sends a synthetic example of the first
  selected event, or `DnsZoneChanged` if the list is empty. It contacts the configured
  destination once even for a disabled channel and writes no delivery history.

## Verify a signed webhook on loopback

Ninlil stores each webhook subscription as a notification channel. On upgrade, each channel
keeps its ID, encrypted credentials, signing secret and delivery history, including pending
retries. Stop every instance that uses the database before upgrading. Start one upgraded
instance and let it finish migrating before starting any other instances. Concurrent writes
to the old collections during the copy can lose changes.

On MongoDB, give subscriptions unique names before upgrading. If names collide, startup
stops before copying any subscriptions. Rename the duplicates with the previous version
and retry the upgrade. If an upgrade stops during the copy, restart the upgraded version
to resume it.

The Notifications page and API use `notifications:read` and `notifications:write`. Delivery settings
use `notificationdeliverysettings:read` and `notificationdeliverysettings:write`. Ninlil migrates
existing role and user grants. If a session still carries the old grants, sign in again.

1. Start a receiver. For a test, save this as `receiver.py` and run `python3 receiver.py` in a second
   terminal. It prints each request and answers `204`:

    ```python
    import http.server


    class Receiver(http.server.BaseHTTPRequestHandler):
        def do_POST(self):
            body = self.rfile.read(int(self.headers.get("Content-Length", 0)))
            print(self.headers.get("Authorization"), self.headers.get("X-Ninlil-Signature"))
            print(body.decode(), flush=True)
            self.send_response(204)
            self.send_header("Content-Length", "0")
            self.end_headers()

        def log_message(self, *args):
            return


    http.server.HTTPServer(("127.0.0.1", 8099), Receiver).serve_forever()
    ```

2. Create the subscription (permission `notifications:write`). Subscriptions are not copied between nodes, so
   repeat this on each node that should send. `BearerToken` is the secret your receiver checks in
   the `Authorization` header:

    ```bash
    curl -k -X POST https://<node-a>/api/notification-channels -H 'Authorization: Bearer <token-a>' -H 'Content-Type: application/json' -d '{"name":"zone-changes","kind":"Webhook","targetUrl":"http://127.0.0.1:8099/hook","eventTypeNames":["DnsZoneChanged"],"authMode":"Bearer","authCredentials":{"BearerToken":"demo-token"},"enableHmacSigning":true,"maxDeliveryAttempts":3}'
    ```

    ```text
    {"channel":{"id":"<channel-id>","name":"zone-changes", ...},"authCredentials":{"BearerToken":"demo-token"},"hmacSigningSecret":"1hp++cErLc4L..."}
    ```

    Copy the `id` and the `hmacSigningSecret`. This is the only time Ninlil shows the secret. The
    console's **Notifications** page does the same.
3. Trigger an event by creating a zone:

    ```bash
    curl -k -X POST https://<node-a>/api/zones -H 'Authorization: Bearer <token-a>' -H 'Content-Type: application/json' -d '{"name":"hook.test","type":"Primary"}'
    ```

4. Read the receiver's terminal. The first line holds the `Authorization` and `X-Ninlil-Signature`
   headers, the second the body:

    ```text
    Bearer demo-token 7511dff72e60152049c5ab40e7f4dd851f149f67b5c5af699eac3f5a49b3e5fe
    {"eventType":"DnsZoneChanged","deliveredAtUtc":"...","data":{"occurredAtUtc":"...","zoneId":"...","zoneName":"hook.test"}}
    ```

5. Check the signature. The header is the lowercase hexadecimal HMAC-SHA256 of the body, keyed with the
   secret. Paste the body line between the quotes:

    ```bash
    printf '%s' '<body>' | openssl dgst -sha256 -hmac '<hmac-signing-secret>'
    ```

    The value equals the `X-Ninlil-Signature` header.
6. The delivery shows as `Succeeded`:

    ```bash
    curl -k https://<node-a>/api/notification-channels/<channel-id>/deliveries -H 'Authorization: Bearer <token-a>'
    ```

    ```text
    {"items":[{"id":"...","channelName":"zone-changes","eventTypeName":"DnsZoneChanged", ... "status":"Succeeded","attemptCount":1,"maxAttempts":3, ...}],"skip":0,"take":50,"totalCount":1}
    ```

The DNS infrastructure events a channel can deliver include `DnsZoneChanged`, `DnsCacheEvicted`,
`DnssecZoneResigningCompleted`, `AcmeCertificateRenewalSucceeded`, `AcmeCertificateRenewalFailed`,
`CloudDnsZoneSyncFailed` and `TrustAnchorRollover`. Device and DHCP events include `ClientDiscovered`, `ClientWentOffline`, `ClientCameOnline`, `ClientAddressChanged` and `DhcpLeaseChanged`. The API rejects names outside the catalog.

The first discovery batch is silent when no discovered devices exist. Subsequent discoveries alert for all devices. Online, offline and address-change alerts apply to favorites. A device stays online while any address is within the online window. The offline check runs each flush interval and looks back one interval at startup. Changing the online window can skip or repeat alerts near the cutoff. Each server checks for departures independently. If several servers share a database, you can receive more than one alert for the same departure. Device and DHCP payloads may contain identifiers, IP addresses and host names. Restrict access to the event broker and send alerts only to trusted destinations. The console groups these events under Devices and DHCP.

A webhook defaults to five attempts. The retry delay doubles from one second to a maximum
of 30 seconds. Email allows at most two attempts. After a permanent failure or the last
failed attempt, the delivery becomes `DeadLettered`. To rotate a signing secret, delete
the channel and create it again.

## Settings

| Setting | Variable and console page |
|---|---|
| Clustering, this node's address, heartbeat | `NINLIL_CLUSTER_*` ([rows](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#webhooks-backup-self-update--clustering)). **Settings**, **Cluster**. |
| Token signing key | `NINLIL_JWT_SIGNING_KEY` |
| Event transport | `NINLIL_DNS_SERVER_EVENTS_TRANSPORT` |
| Broker connection | [Event broker rows](https://git.lantea.one/lantea-one/ninlil/src/branch/main/ENVIRONMENT.md#event-broker-message-queue-transports). **Settings**, **Event broker**. |
| Notification delivery timing | `NINLIL_DNS_SERVER_NOTIFICATIONS_DELIVERY_*`. **Settings**, **Notification Delivery**. |

## When something goes wrong

- *Creating an invite answers `Clustering is not enabled on this node -- set 'Cluster:Enable' before inviting a peer.`* Run step 2 on that node and wait a few seconds.
- *It answers `This node's own 'Cluster:AdvertisedHost' has not been configured -- a peer would have no way to reach it.`* Set `advertisedHost` (step 2).
- *Joining answers `This does not look like a Ninlil cluster invite code.`* The code was cut or changed on the way. Copy the whole `inviteCode`.
- *Joining answers `409` with `This node is already a member of that peer's cluster.`* List the nodes with `GET /api/cluster/nodes`.
- *Joining fails because the inviter cannot be reached, or the code has expired.* Check that node B reaches node A's address and port, create another invite and join again. A failed join leaves nothing behind.
- *A peer stays `Unreachable`.* Check that the peer runs and that its `host` and `port` reach its HTTPS port from this node. It turns `Healthy` at the next heartbeat after it answers.
- *A token from one node gets `401` on another.* The nodes use different `NINLIL_JWT_SIGNING_KEY`, `NINLIL_JWT_ISSUER` or `NINLIL_JWT_AUDIENCE` values. Set the same on every node and restart.
- *A webhook delivery is `DeadLettered`.* Read `lastErrorMessage` and `lastHttpStatusCode` in the delivery attempt. The receiver must answer with a status from 200 to 299.
- *A webhook never fires.* A subscription fires only for events this instance produced. Check that `isDisabled` is `false` and the event name is in `eventTypeNames`.

## Next steps

- [Security](../security/security.md): the cluster sends some secrets over its channel.
- [Storage](storage.md): read replicas and cluster refresh delays.
- README: [Behaviour worth knowing](https://git.lantea.one/lantea-one/ninlil/src/branch/main/README.md#behaviour-worth-knowing-12)
  for the backfill, cache delays and event limits.
