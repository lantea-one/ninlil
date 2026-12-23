#!/usr/bin/env bash
# Verify WinGet release metadata and reject missing or ambiguous MSI inputs offline.
# Usage: bash .forgejo/scripts/tests/winget-manifest.test.sh
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=./assert.sh
source "${here}/assert.sh"
work="$(mktemp -d)"
trap 'rm -rf "${work}"' EXIT
out="${work}/manifests"
tag=v2026.12.23.2Rdevelop+123abcd
hash="$(printf 'installer' | sha256sum | cut -d' ' -f1)"
sum="${hash}  ninlil-windows-amd64.msi"
generate() {
    printf '%s\n' "$2" > "${work}/SHA256SUMS"
    bash "${here}/../winget-manifest.sh" "$1" "${work}/SHA256SUMS" "${out}"
}
FORGEJO_SERVER_URL=https://forgejo.example.test/ FORGEJO_REPOSITORY=example/ninlil generate "${tag}" "${sum}"
installer="$(cat "${out}/Lantea.Ninlil.installer.yaml")"
assert_contains 'winget: exact encoded release path' "${installer}" 'https://forgejo.example.test/example/ninlil/releases/download/v2026.12.23.2Rdevelop%2B123abcd/ninlil-windows-amd64.msi'
assert_contains 'winget: MSI checksum' "${installer}" "InstallerSha256: ${hash^^}"
assert_contains 'winget: display version matches WiX' "${installer}" 'DisplayVersion: 38.125.2'
for file in Lantea.Ninlil.yaml Lantea.Ninlil.installer.yaml Lantea.Ninlil.locale.en-US.yaml; do
    assert_contains "winget: version in ${file}" "$(cat "${out}/${file}")" 'PackageVersion: 2026.12.23.2'
done
assert_contains 'winget: MSI upgrade code' "${installer}" "$(sed -n 's/.*UpgradeCode="\([^"]*\)".*/{\1}/p' "${here}/../../../src/windows-installer/Ninlil.wxs")"
generate v2028.02.29.65535R123abcd "${hash} *ninlil-windows-amd64.msi"
assert_contains 'winget: release tag' "$(cat "${out}/Lantea.Ninlil.installer.yaml")" '/v2028.02.29.65535R123abcd/'
reject() {
    if generate "$2" "$3" 2>/dev/null; then fail "winget: $1" 'accepted invalid input'; else pass "winget: $1"; fi
}
reject 'missing checksum' "${tag}" "${hash}  ninlil-windows-amd64.exe"
reject 'duplicate checksum' "${tag}" "${sum}"$'\n'"${sum}"
reject 'checksum with trailing data' "${tag}" "${sum} extra"
reject 'zero increment' v2026.02.28.0R123abcd "${sum}"
reject 'short checksum' "${tag}" 'abc  ninlil-windows-amd64.msi'
reject 'invalid date' v2026.02.29.1R123abcd "${sum}"
reject 'overflow' v2026.02.28.65536R123abcd "${sum}"
reject 'path segment' ../v2026.02.28.1R123abcd "${sum}"
finish
