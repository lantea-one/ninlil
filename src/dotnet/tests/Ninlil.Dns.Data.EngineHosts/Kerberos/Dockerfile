# Build a private MIT KDC for the GSS integration tests.
# The test host copies the probe assemblies in at run time. No keys enter the image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:70aed2775011f119f2f2cca25a498b252db7bd67e6a683fd2b76ac729c21e784 AS runtime
FROM docker.io/library/debian:bookworm-slim@sha256:99c0b25c46d0214d5a2091092e7908907dcaecd6a962cde0ac700acee222b6f3

RUN apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
        bind9-dnsutils curl krb5-kdc krb5-admin-server krb5-user libicu72 libssl3 \
    && rm -rf /var/lib/apt/lists/*

COPY --from=runtime /usr/share/dotnet /usr/share/dotnet
COPY krb5.conf /etc/krb5.conf
COPY start.sh /start.sh
ENV KRB5_KTNAME=FILE:/run/dns.keytab KRB5CCNAME=FILE:/run/user.ccache
ENTRYPOINT ["/bin/sh", "/start.sh"]
