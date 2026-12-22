# There is no `# syntax=` line on purpose: it makes BuildKit fetch a frontend image from Docker
# Hub on every build, an unpinned network dependency. This file uses nothing newer than Dockerfile
# 1.4, the frontend built into Docker Engine 23.0 and later.
#
# The toolchains the pipeline's build and test steps run in, one target per toolchain. Nothing
# from the repository is copied in: .forgejo/scripts/in-container.sh builds a target from this
# file alone (tagged ninlil-builder-<target>:<hash of this file>) and runs a script in it with the checkout mounted, so
# the runner needs only Docker, and every build and test stays off the host.
#
#   dotnet  The .NET SDK, plus libmsquic from Microsoft's Ubuntu 24.04 repository for the
#           DNS-over-QUIC tests, and zip for the Windows release archive.
#   node    Node.js 24 with a Java runtime (`npm run build` regenerates the typed API client with
#           openapi-generator-cli, a Java tool) and Chromium for the Karma suite.
#   smoke   The Node.js toolchain with the .NET SDK for the browser harness and its SQLite host.
#   arch    makepkg, for the ninlil packages. Arch Linux publishes amd64 images only, so
#           in-container.sh runs this one as linux/amd64 everywhere.
#   lint    shellcheck and actionlint at pinned versions, plus bash, git, jq, curl and python3,
#           which the script self-tests in .forgejo/scripts/tests need. Runs
#           .forgejo/scripts/lint.sh.
#   packages  nFPM (copied from its own pinned image), plus dpkg and bash, for the Deb and RPM
#           packages (.forgejo/scripts/linux-packages.sh). The packages only copy files, so one
#           amd64 run builds both architectures.
#   docs    MkDocs with the Material theme, which builds the wiki under pages/
#           (.forgejo/scripts/build-wiki.sh). The base image already holds both at fixed versions.
#
# The base images are build arguments (SDK_IMAGE, NODE_IMAGE, ARCH_IMAGE, LINT_IMAGE,
# NFPM_IMAGE, DOCS_IMAGE), pinned by multi-architecture index digest. The tag is for readers; the digest
# decides what is pulled.
# .forgejo/workflows/bump-pins.yml refreshes the digests weekly.

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:8e275ae10c1e25bad09a33afd15ae38a96fb8c7b7183b3a158a35d58e4dd46da
ARG NODE_IMAGE=node:24-bookworm-slim@sha256:c86ecead9e55a5210ac1727de38a4ca840bf03dcaf34dc9749addbf383b1920c
ARG ARCH_IMAGE=archlinux:base-devel@sha256:624bdc7fc6615155d67bc34cf7146c0c9fd0e3c92943977da63a630e4ca49c30
ARG LINT_IMAGE=debian:bookworm-slim@sha256:99c0b25c46d0214d5a2091092e7908907dcaecd6a962cde0ac700acee222b6f3
ARG NFPM_IMAGE=ghcr.io/goreleaser/nfpm:v2.47.0@sha256:a662cb167d7b6d3a83920c83d76b12d02b8ac5dd2c13e5c62c15270b23f6df0c
ARG DOCS_IMAGE=squidfunk/mkdocs-material:9.8.1@sha256:f797da217ff01b20b298d2185eb9d88fb81f5a322c439eba854f2e4de8a48e65

# ---------------------------------------------------------------------------------------------
# dotnet
# ---------------------------------------------------------------------------------------------
FROM ${SDK_IMAGE} AS dotnet

# The Microsoft repository package is a fixed URL whose content changes without notice, so its
# SHA-256 is pinned: a change fails this build until bump-pins.sh rewrites the sum and a reviewer
# reads the pull request. apt checks every package it installs afterwards against the key this
# package provides.
ARG MICROSOFT_REPOSITORY_DEB_SHA256=c13f01ac7c3001b51a9281d40dde666db5e037e05512840c319832f7852bfec4

RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl \
    && curl -fsSL https://packages.microsoft.com/config/ubuntu/24.04/packages-microsoft-prod.deb \
        -o /tmp/packages-microsoft-prod.deb \
    && echo "${MICROSOFT_REPOSITORY_DEB_SHA256}  /tmp/packages-microsoft-prod.deb" | sha256sum -c - \
    && dpkg -i /tmp/packages-microsoft-prod.deb \
    && rm /tmp/packages-microsoft-prod.deb \
    && apt-get update \
    && apt-get install -y --no-install-recommends libmsquic zip \
    && rm -rf /var/lib/apt/lists/*

# ---------------------------------------------------------------------------------------------
# node
# ---------------------------------------------------------------------------------------------
FROM ${NODE_IMAGE} AS node

RUN apt-get update \
    && apt-get install -y --no-install-recommends default-jre-headless chromium \
    && rm -rf /var/lib/apt/lists/*

# Karma's Chrome launcher finds the browser through CHROME_BIN.
ENV CHROME_BIN=/usr/bin/chromium

# The harness launches the prebuilt host with dotnet run and drives Chromium over loopback.
FROM node AS smoke
COPY --from=dotnet /usr/share/dotnet /usr/share/dotnet
ENV DOTNET_ROOT=/usr/share/dotnet PATH=/usr/share/dotnet:${PATH}

# ---------------------------------------------------------------------------------------------
# arch
# ---------------------------------------------------------------------------------------------
FROM ${ARCH_IMAGE} AS arch

# ---------------------------------------------------------------------------------------------
# lint
# ---------------------------------------------------------------------------------------------
FROM ${LINT_IMAGE} AS lint

# The release binaries are pinned by version and checked against the SHA-256 sums below, one
# pair per CPU architecture (the image builds natively on amd64 and arm64 runners). To bump a
# tool, change the version and take the new sums from the release page: actionlint publishes a
# checksums file, ShellCheck does not, so its sums are computed from the downloaded archives.
ARG SHELLCHECK_VERSION=0.11.0
ARG SHELLCHECK_SHA256_AMD64=8c3be12b05d5c177a04c29e3c78ce89ac86f1595681cab149b65b97c4e227198
ARG SHELLCHECK_SHA256_ARM64=12b331c1d2db6b9eb13cfca64306b1b157a86eb69db83023e261eaa7e7c14588
ARG ACTIONLINT_VERSION=1.7.12
ARG ACTIONLINT_SHA256_AMD64=8aca8db96f1b94770f1b0d72b6dddcb1ebb8123cb3712530b08cc387b349a3d8
ARG ACTIONLINT_SHA256_ARM64=325e971b6ba9bfa504672e29be93c24981eeb1c07576d730e9f7c8805afff0c6

RUN set -eux; \
    apt-get update; \
    apt-get install -y --no-install-recommends bash ca-certificates curl git jq python3 xz-utils; \
    case "$(dpkg --print-architecture)" in \
        amd64) shellcheck_arch=x86_64; actionlint_arch=amd64; \
               shellcheck_sha="${SHELLCHECK_SHA256_AMD64}"; actionlint_sha="${ACTIONLINT_SHA256_AMD64}" ;; \
        arm64) shellcheck_arch=aarch64; actionlint_arch=arm64; \
               shellcheck_sha="${SHELLCHECK_SHA256_ARM64}"; actionlint_sha="${ACTIONLINT_SHA256_ARM64}" ;; \
        *) echo "Unsupported architecture" >&2; exit 1 ;; \
    esac; \
    cd /tmp; \
    curl -fsSLO "https://github.com/koalaman/shellcheck/releases/download/v${SHELLCHECK_VERSION}/shellcheck-v${SHELLCHECK_VERSION}.linux.${shellcheck_arch}.tar.xz"; \
    echo "${shellcheck_sha}  shellcheck-v${SHELLCHECK_VERSION}.linux.${shellcheck_arch}.tar.xz" | sha256sum -c -; \
    tar -xJf "shellcheck-v${SHELLCHECK_VERSION}.linux.${shellcheck_arch}.tar.xz"; \
    install -m 0755 "shellcheck-v${SHELLCHECK_VERSION}/shellcheck" /usr/local/bin/shellcheck; \
    curl -fsSLO "https://github.com/rhysd/actionlint/releases/download/v${ACTIONLINT_VERSION}/actionlint_${ACTIONLINT_VERSION}_linux_${actionlint_arch}.tar.gz"; \
    echo "${actionlint_sha}  actionlint_${ACTIONLINT_VERSION}_linux_${actionlint_arch}.tar.gz" | sha256sum -c -; \
    tar -xzf "actionlint_${ACTIONLINT_VERSION}_linux_${actionlint_arch}.tar.gz" actionlint; \
    install -m 0755 actionlint /usr/local/bin/actionlint; \
    rm -rf /tmp/* /var/lib/apt/lists/*; \
    shellcheck --version; \
    actionlint -version

# ---------------------------------------------------------------------------------------------
# packages
# ---------------------------------------------------------------------------------------------
# The nFPM image has no bash, which the packaging script needs, so only its static binary is
# taken from it and placed on the same Debian base the lint target uses.
FROM ${NFPM_IMAGE} AS nfpm

FROM ${LINT_IMAGE} AS packages

COPY --from=nfpm /usr/bin/nfpm /usr/local/bin/nfpm

RUN apt-get update \
    && apt-get install -y --no-install-recommends bash \
    && rm -rf /var/lib/apt/lists/* \
    && nfpm --version

# ---------------------------------------------------------------------------------------------
# docs
# ---------------------------------------------------------------------------------------------
# The base image starts `mkdocs` through tini and serves the site by default. in-container.sh runs
# an arbitrary command, so both are cleared: the command is the whole entry point.
FROM ${DOCS_IMAGE} AS docs

# The base image is Alpine and has no bash, which the build script needs. The package is not
# pinned by version, as the other targets do not pin their distribution packages either (their
# `apt-get install bash` takes the current Debian package). The base image's digest fixes the Alpine
# release, so apk can only choose among that release's bash builds, and the version of MkDocs and
# its theme, which decide the output, stay pinned by DOCS_IMAGE.
RUN apk add --no-cache bash

ENTRYPOINT []
CMD []
