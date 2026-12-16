#!/usr/bin/env bash
# Tests arch-packages.sh with a stub and, in the Arch toolchain, with makepkg.
#
# Covers: a missing binary stops the script with a non-zero exit before makepkg is ever called
# (a failed checksum must not leave an empty sum in the generated PKGBUILD).
#
# In the Arch image, run as root and as a regular user to check both package payloads, the Kerberos
# suggestion and file ownership in the caller's private output directory.
#
# Usage: .forgejo/scripts/tests/arch-packages.test.sh
# Needs: bash. Writes only to a temporary directory it removes on exit.
# Exit status: 0 when every assertion passes, 1 otherwise.

set -uo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
script="$(cd "${here}/.." && pwd)/arch-packages.sh"
# shellcheck source=./assert.sh
source "${here}/assert.sh"

work_root="$(mktemp -d)"
trap 'rm -rf "${work_root}"' EXIT
mkdir -p "${work_root}/bin" "${work_root}/binaries"
marker="${work_root}/makepkg-called"
printf '#!/usr/bin/env bash\ntouch "%s"\n' "${marker}" > "${work_root}/bin/makepkg"
chmod +x "${work_root}/bin/makepkg"
printf 'amd64' > "${work_root}/binaries/ninlil-linux-amd64"

output="$(PATH="${work_root}/bin:${PATH}" RELEASE_TAG=v2026.01.01.1 ARCH_VERSION=2026.01.01.1 \
    bash "${script}" "${work_root}/binaries" 2>&1)"
status=$?
if [[ "${status}" -ne 0 ]]; then pass 'arch-packages: a missing arm64 binary exits non-zero'; else fail 'arch-packages: a missing arm64 binary exits non-zero' "${output}"; fi
if [[ -e "${marker}" ]]; then
    fail 'arch-packages: makepkg is not called' 'the stub was run'
else
    pass 'arch-packages: makepkg is not called'
fi

if command -v makepkg >/dev/null; then
    binaries="${work_root}/binaries"
    printf 'arm64' > "${binaries}/ninlil-linux-arm64"
    if output="$(RELEASE_TAG=v2026.01.01.1 ARCH_VERSION=2026.01.01.1 bash "${script}" "${binaries}" 2>&1)"; then
        for arch in x86_64 aarch64; do
            package="${binaries}/ninlil-2026.01.01.1-1-${arch}.pkg.tar.zst"
            expected=amd64
            if [[ "${arch}" == aarch64 ]]; then expected=arm64; fi
            assert_eq "${arch} contains its binary" "${expected}" "$(bsdtar -xOf "${package}" usr/lib/ninlil/ninlil)"
            assert_contains "${arch} suggests the MIT Kerberos libraries" "$(bsdtar -xOf "${package}" .PKGINFO)" 'optdepend = krb5: GSS-TSIG secure dynamic updates'
            assert_eq "${arch} belongs to the caller" "$(id -u)" "$(stat -c %u "${package}")"
        done
    else
        fail 'arch-packages: build both packages' "${output}"
    fi
fi

finish
