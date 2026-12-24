# Client networks and address failover

## Scope and invariants

An operator can attach a client group, a failover priority, or both to a static IN A or
AAAA row in an unsigned primary zone. The policy lives on the record so two addresses at
the same owner can have different audiences and availability. Other types, managed records,
dynamic updates, signed answers and delegation glue keep their ordinary semantics. A single
signed RRset or ordinary secondary cannot describe multiple views. Reject enabling signing
or changing the zone to an incompatible type while policy rows exist.

Add nullable ClientGroupId (GUID) and FailoverPriority (0 through 65535) to RecordEntity.
Both null gives today's behavior. Migrate four relational providers without backfilling
and register the MongoDB shape change. Keep an unresolved group ID if the group disappears.
Setting it to null by cascade would publish private records. Expose both fields through
the existing record API and generated console client. Validate group references and values
on write. Preserve omitted fields on edits and support explicit null to remove a policy.

## Resolution

Use the requesting peer's address and enabled client-group CIDRs. Choose the longest prefix,
then the lowest group GUID on ties. Ignore client labels, EDNS Client Subnet and implicit
default membership. A shared recursive resolver represents its clients, so separate caches
are necessary where clients need distinct answers. This is routing, not access control.

Cache owner names and their ancestors by group to preserve wildcard and empty non-terminal
semantics without copying the full zone for each network. For each owner and type, prefer
enabled rows in the matching group, otherwise take unscoped rows. Resolve CNAME and apex
alias targets in the client's view. A private-only name is absent in other views.
Keep ordinary lookups independent of the health service and group directory when possible.

Within that pool serve all healthy addresses at the lowest numbered priority. Plain rows
in the same pool are the last fallback. Never switch audiences on a health failure.
If every monitored address is unavailable and there is no plain fallback, return SERVFAIL.
Bound the selected pool's TTL by its shortest answer TTL and by 30 seconds when monitored.
Health changes do not rewrite records or advance the SOA serial.

## Operations and verification

Only an operator can opt a node into TCP checks via DnsServer:Authoritative:HealthChecks,
a startup list of unique literal addresses and service ports. No target comes from a query
or record edit. Limit concurrency and duration, check periodically off the query path,
and treat missing, stale and failed results as unavailable. A TCP connection establishes
reachability only. Different nodes can see different service availability.

Keep policy rows out of ordinary zone files, AXFR, IXFR, cloud publication and automatic PTR
creation. Preserve them through imports and dynamic updates. Keep policy metadata in native
storage and backups. Invalidate cached views on policy edits and group changes. Verify
storage upgrades, API set/clear and invalid combinations, source selection, wildcard and
alias behavior, health transitions on loopback, transfer boundaries, and console round trips.
Roll out group definitions and health settings before assigning records. For rollback, restore a
pre-upgrade backup. Older builds cannot interpret the new storage schema safely.
