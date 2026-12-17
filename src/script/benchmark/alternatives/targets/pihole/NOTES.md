# Pi-hole

Run `./run.sh pihole S1 S2 S3` from the benchmark directory. The target uses
the published [Pi-hole image](https://hub.docker.com/r/pihole/pihole) on the
internal bridge. The release tag and digest are in [compose.yaml](compose.yaml).

The [Docker settings](https://docs.pi-hole.net/docker/configuration/) and
[FTL reference](https://docs.pi-hole.net/ftldns/configfile/) describe the
environment variables for the web password, upstreams, validation, rate limits
and clock synchronization. The runner supplies a temporary password. Pi-hole
forwards to the fake upstream alone, leaves query logging at its default and
disables DNSSEC validation. Both rate-limit values are zero. Time synchronization
is off because there is no external time service on the bridge.

The pinned image returns `NXDOMAIN` locally for unlisted `.test` names.
The [domain-specific forwarding rule](https://thekelleys.org.uk/dnsmasq/docs/dnsmasq-man.html)
in `FTLCONF_misc_dnsmasq_lines` sends `bench.test` queries to the same fake
upstream. The rule leaves other reserved names alone.

The image checks DNS during the first Gravity import, before its own DNS listener
is ready. The container uses the fake upstream for that check and seeds
`/etc/pihole/adlists.list` with just the lab HTTP URL. The
[readiness check](configure.sh) waits for the first and last names in the
100,000-domain list to return the default
[blocked IPv4 answer](https://docs.pi-hole.net/ftldns/blockingmode/),
`NOERROR` with `0.0.0.0`.

The [DNS listeners](https://docs.pi-hole.net/main/prerequisites/) provide UDP
and TCP. S5 is `not-supported` because this image has no native DNS-over-TLS
listener. S6 is `not-applicable` because it tests shared state between Ninlil
instances.
