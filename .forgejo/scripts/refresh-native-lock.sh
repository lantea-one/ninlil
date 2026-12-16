#!/usr/bin/env bash
# Computes a fresh docker/native-libraries.lock for the QUIC and MIT Kerberos libraries the
# container image installs (Dockerfile and docker/fetch-native-libraries.sh), per architecture.
#
# For every architecture and package it reads the Packages.gz index of each source below, takes
# every stanza of that package, and keeps the one with the highest Debian version. Versions are
# compared with `dpkg --compare-versions`, which knows epochs ("1:1.0" beats "2.0") and the tilde
# ("2.0~rc1" sorts before "2.0"); sort -V gets both wrong. The sources are:
#   libmsquic comes from Microsoft's Ubuntu 24.04 repository, suite noble, on both architectures.
#   libnuma1 and the Kerberos libraries come from Ubuntu noble, noble-updates and noble-security
#   so the lock picks up security patches. Use the archive for amd64 and the ports mirror for arm64.
# The index is only used to find the file name and its SHA-256. The lock then pins that sum in
# git, so the image build trusts the reviewed lock, not whatever the server answers later.
#
# The script only writes the file named by its argument; bump-pins.sh decides whether to replace
# the committed lock with it. It needs dpkg, so bump-pins.sh runs it in the lint toolchain:
#   .forgejo/scripts/in-container.sh lint .forgejo/scripts/refresh-native-lock.sh <output>
#
# Usage: refresh-native-lock.sh <output-file>   (relative paths are relative to the repository root)
#
# Environment (all optional; the self-test points them at fixture directories):
#   NATIVE_LOCK_UBUNTU_URL        Ubuntu archive for amd64 (default https://archive.ubuntu.com/ubuntu)
#   NATIVE_LOCK_UBUNTU_PORTS_URL  Ubuntu ports for arm64 (default https://ports.ubuntu.com/ubuntu-ports)
#   NATIVE_LOCK_MICROSOFT_URL     Microsoft repository (default https://packages.microsoft.com/ubuntu/24.04/prod)
#   NATIVE_LOCK_CURRENT           the lock to compare with, for the report (default docker/native-libraries.lock)
#
# Output: the new lock in <output-file> (tab-separated: arch, package, version, repository URL,
# file name, sha256) and one "lock  <package> <arch>: <old version> -> <new version>" line per
# entry on stdout. Exits non-zero, writing nothing, when a package is missing or a download fails.

set -euo pipefail
shopt -s inherit_errexit

output="${1:?usage: refresh-native-lock.sh <output-file>}"
repository_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "${repository_root}"

ubuntu_url="${NATIVE_LOCK_UBUNTU_URL:-https://archive.ubuntu.com/ubuntu}"
ports_url="${NATIVE_LOCK_UBUNTU_PORTS_URL:-https://ports.ubuntu.com/ubuntu-ports}"
microsoft_url="${NATIVE_LOCK_MICROSOFT_URL:-https://packages.microsoft.com/ubuntu/24.04/prod}"
current="${NATIVE_LOCK_CURRENT:-docker/native-libraries.lock}"

work="$(mktemp -d)"
trap 'rm -rf "${work}"' EXIT

# Downloads one index per suite and architecture so every package from the suite uses the same
# snapshot. Arguments are index destination, repository URL, suite and architecture.
download_index() {
    curl --fail --silent --show-error --location \
        "$2/dists/$3/main/binary-$4/Packages.gz" | gzip -d > "$1"
}

# Prints "<version>\t<file name>\t<sha256>" for each stanza of a package in one index.
list_stanzas() {
    awk -v wanted="$2" '
        /^Package: / { name = $2 }
        /^Version: / { version = $2 }
        /^Filename: / { filename = $2 }
        /^SHA256: / { sha = $2 }
        /^$/ {
            if (name == wanted) printf "%s\t%s\t%s\n", version, filename, sha
            name = ""; version = ""; filename = ""; sha = ""
        }
        END { if (name == wanted) printf "%s\t%s\t%s\n", version, filename, sha }
    ' "$1"
}

# Prints the lock line for the highest version of a package across the given suites.
# Arguments: repository URL, architecture, package, index...
best_entry() {
    local url="$1" arch="$2" package="$3" index stanza version filename sha
    local best_version='' best_filename='' best_sha=''
    shift 3
    for index in "$@"; do
        stanza="$(list_stanzas "${index}" "${package}")"
        while IFS=$'\t' read -r version filename sha; do
            [[ -n "${version}" ]] || continue
            if [[ -z "${best_version}" ]] || dpkg --compare-versions "${version}" gt "${best_version}"; then
                best_version="${version}"
                best_filename="${filename}"
                best_sha="${sha}"
            fi
        done <<< "${stanza}"
    done
    if [[ -z "${best_version}" ]]; then
        echo "Package ${package} not found for ${arch} in ${url}." >&2
        return 1
    fi
    if [[ ! "${best_sha}" =~ ^[0-9a-f]{64}$ ]]; then
        echo "Package ${package} ${best_version} (${arch}) has no usable SHA256 in the index." >&2
        return 1
    fi
    printf '%s\t%s\t%s\t%s\t%s\t%s\n' "${arch}" "${package}" "${best_version}" "${url}" "${best_filename}" "${best_sha}"
}

# Prints the version a package had in the current lock, or "none".
old_version() {
    local found=''
    if [[ -f "${current}" ]]; then
        found="$(awk -F '\t' -v arch="$1" -v package="$2" '$1 == arch && $2 == package { print $3 }' "${current}")"
    fi
    printf '%s' "${found:-none}"
}

# Saves the chosen entry and reports a version change against the current lock.
# Takes the same arguments as best_entry.
append_entry() {
    local line new_version
    line="$(best_entry "$@")"
    printf '%s\n' "${line}" >> "${work}/lock"
    new_version="$(cut -f 3 <<< "${line}")"
    echo "lock      $3 $2: $(old_version "$2" "$3") -> ${new_version}"
}

{
    cat <<'HEADER'
# Native libraries the container image installs, pinned by version and SHA-256.
# Read by docker/fetch-native-libraries.sh; rewritten by .forgejo/scripts/refresh-native-lock.sh
# (run weekly by bump-pins.sh). Do not edit by hand. Columns, separated by one tab:
# architecture, package, version, repository URL, file name below it, SHA-256 of the file.
HEADER
} > "${work}/lock"

for arch in amd64 arm64; do
    if [[ "${arch}" == 'amd64' ]]; then
        ubuntu="${ubuntu_url}"
    else
        ubuntu="${ports_url}"
    fi
    download_index "${work}/microsoft" "${microsoft_url}" noble "${arch}"
    append_entry "${microsoft_url}" "${arch}" libmsquic "${work}/microsoft"
    ubuntu_indexes=()
    for suite in noble noble-updates noble-security; do
        index="${work}/${suite}"
        download_index "${index}" "${ubuntu}" "${suite}" "${arch}"
        ubuntu_indexes+=("${index}")
    done
    for package in libnuma1 libgssapi-krb5-2 libkrb5-3 libk5crypto3 libkrb5support0 libkeyutils1 libcom-err2; do
        append_entry "${ubuntu}" "${arch}" "${package}" "${ubuntu_indexes[@]}"
    done
done

cp "${work}/lock" "${output}"
