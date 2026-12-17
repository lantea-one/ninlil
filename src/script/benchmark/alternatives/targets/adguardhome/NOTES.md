# AdGuard Home benchmark target

The target uses the [published container](https://hub.docker.com/r/adguard/adguardhome)
and its [operator settings](https://adguard-dns.io/kb/adguard-home/configuration/).
The image's `--version` and `--check-config` commands identify the release and
validate the settings. The benchmark copies the template into the container's
writable configuration directory because the server saves settings at startup.

- The DNS listener uses UDP and TCP on port 53. Both upstream and bootstrap
  resolution use the fake upstream on the bridge. Private reverse lookups,
  DNSSEC and query rate limiting are off.
- The only filter subscribes to the local HTTP server's plain domain list.
  The setup script waits until both ends of the list return `NOERROR` with
  `0.0.0.0` for A queries. Query logging keeps the image default.
- DNS-over-TLS uses the lab certificate and key on port 853. HTTPS and
  DNS-over-QUIC are off. The administrator interface listens only on the
  container's loopback address.
