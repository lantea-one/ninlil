# Technitium DNS Server

The benchmark uses the [official image](https://hub.docker.com/r/technitium/dns-server)
and boots with a temporary admin password on the internal Docker bridge.
The [container settings](https://github.com/TechnitiumSoftware/DnsServer/blob/master/DockerEnvironmentVariables.md)
describe the first-start credentials and management port.

The setup script uses the [operator HTTP API](https://github.com/TechnitiumSoftware/DnsServer/blob/master/APIDOCS.md).
It sets one UDP forwarder, disables DNSSEC validation for the unsigned test
zone and clears both IP families' query limits. The isolated server disables
`locallyServedDnsZones` so it forwards the synthetic `.test` names instead of
answering them locally under RFC 6761. It subscribes to the plain
domain list from the lab HTTP server and waits for the dashboard to count all
100,000 entries. The image's default block response is `NXDOMAIN` for S3.
Query logging stays at its default.

S5 uses the lab's passwordless PFX on the DNS-over-TLS listener. The API and
DNS listeners have no published host ports.
