#!/usr/bin/env bash
# Generate the three WinGet manifests for one Ninlil release.
# Usage: winget-manifest.sh <release-tag> <SHA256SUMS> <output-directory>
# Inputs are the release tag emitted by compute-version.sh and the MSI checksum.
# Use the Actions repository URL when called from a release workflow.
# A validation failure stops before any output is written.

set -euo pipefail

tag="${1:?missing release tag}"
sums="${2:?missing SHA256SUMS}"
output="${3:?missing manifest directory}"
id=Lantea.Ninlil
asset=ninlil-windows-amd64.msi
server="${FORGEJO_SERVER_URL:-${GITHUB_SERVER_URL:-https://git.lantea.one}}"
repository="${FORGEJO_REPOSITORY:-${GITHUB_REPOSITORY:-lantea-one/ninlil}}"
base="${server%/}/${repository}"

if [[ ! "${tag}" =~ ^v([0-9]{4})\.([0-9]{2})\.([0-9]{2})\.([0-9]{1,5})R([a-z0-9-]+\+)?[0-9a-f]{7,40}$ ]]; then
    echo 'Invalid Ninlil release tag.' >&2
    exit 1
fi
date="${BASH_REMATCH[1]}-${BASH_REMATCH[2]}-${BASH_REMATCH[3]}"
revision="$((10#${BASH_REMATCH[4]}))"
epoch="$(date -u -d "${date}" +%s)"
reference="$(date -u -d 2000-01-01 +%s)"
# Mirror the three ProductVersion fields in src/windows-installer/build.ps1.
days=$(( (epoch - reference) / 86400 ))
if (( days < 512 || days > 65535 || revision < 1 || revision > 65535 )); then
    echo 'Invalid MSI version.' >&2
    exit 1
fi
version="${date//-/.}.${revision}"
display="$((days >> 8)).$((days & 255)).${revision}"
hash="$(awk -v name="${asset}" '
    $2 == name || $2 == "*" name {
        if (++matches > 1 || NF != 2) exit 1
        print $1
    }
' "${sums}")" || { echo 'Invalid or duplicate Windows installer checksum.' >&2; exit 1; }
if [[ ! "${hash}" =~ ^[[:xdigit:]]{64}$ ]]; then
    echo 'Expected exactly one SHA-256 for the Windows installer.' >&2
    exit 1
fi

mkdir -p "${output}"
cat > "${output}/${id}.yaml" <<EOF
# yaml-language-server: \$schema=https://aka.ms/winget-manifest.version.1.10.0.schema.json

PackageIdentifier: ${id}
PackageVersion: ${version}
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.10.0
EOF
cat > "${output}/${id}.installer.yaml" <<EOF
# yaml-language-server: \$schema=https://aka.ms/winget-manifest.installer.1.10.0.schema.json

PackageIdentifier: ${id}
PackageVersion: ${version}
InstallerType: wix
Scope: machine
UpgradeBehavior: install
Installers:
  - Architecture: x64
    InstallerUrl: ${base}/releases/download/${tag//+/%2B}/${asset}
    InstallerSha256: ${hash^^}
    AppsAndFeaturesEntries:
      - DisplayName: Ninlil
        DisplayVersion: ${display}
        UpgradeCode: '{D34F44D6-BFFA-42CF-BA6D-FA429DCDF1A5}'
ManifestType: installer
ManifestVersion: 1.10.0
EOF
cat > "${output}/${id}.locale.en-US.yaml" <<EOF
# yaml-language-server: \$schema=https://aka.ms/winget-manifest.defaultLocale.1.10.0.schema.json

PackageIdentifier: ${id}
PackageVersion: ${version}
PackageLocale: en-US
Publisher: Lantea
PackageName: Ninlil
PackageUrl: ${base}
License: MIT
LicenseUrl: ${base}/src/tag/${tag//+/%2B}/LICENSE
ShortDescription: DNS server with authoritative zones, recursive resolution, network filtering and a web console.
ReleaseNotesUrl: ${base}/releases/tag/${tag//+/%2B}
ManifestType: defaultLocale
ManifestVersion: 1.10.0
EOF
