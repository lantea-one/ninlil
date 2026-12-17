#!/usr/bin/env bash
# Moves every pinned base image, the pinned actions (checkout and the artifact actions), the
# native-libraries lock and the Microsoft repository package sum to the newest upstream version,
# in place.
#
# What is pinned, and how:
#   - Container images are written as `name:tag@sha256:<index digest>` in the Dockerfile,
#     docker/ci.Dockerfile (which includes the nFPM image the packages toolchain copies nfpm
#     from), docker-compose.yml, QueryLogPostgreSqlTestHost.cs, the test hosts and KDC Dockerfile in
#     src/dotnet/tests/Ninlil.Dns.Data.EngineHosts, the benchmark Dockerfiles and Compose file
#     and linux-packages-smoke.sh (the
#     distribution images the Deb and RPM packages are install-tested in). The tag is for
#     readers; the digest decides what is pulled. This script re-resolves the tag and rewrites
#     the digest. It uses the multi-architecture index digest (never a single-architecture
#     manifest), because the pipeline builds for amd64 and arm64 from the same line, and it fails
#     when a tag does not resolve to an index. One exception: an image that resolves to a single
#     manifest and that appears only in files the repository runs on amd64 alone (the list
#     amd64_only_files below; today the SQL Server test host, whose image exists for amd64 only)
#     is pinned by that manifest's digest.
#   - Workflow steps use `actions/checkout@<40-hex commit> # vX.Y.Z` and
#     `https://code.forgejo.org/forgejo/upload-artifact@<40-hex commit> # vX.Y.Z` (the Forgejo
#     build of the upload action: the upstream one refuses to run outside GitHub). This script
#     keeps the major version in the comment and moves to the newest vX.Y.Z tag of that major,
#     pinned by the commit the tag points at (an annotated tag is peeled to its commit).
#
#   - docker/native-libraries.lock (QUIC and Kerberos packages, versions and SHA-256)
#     is recomputed by refresh-native-lock.sh, which needs dpkg for Debian version ordering and so
#     runs in the lint toolchain through in-container.sh.
#   - docker/ci.Dockerfile pins packages-microsoft-prod.deb by SHA-256 (ARG
#     MICROSOFT_REPOSITORY_DEB_SHA256); this script downloads the file again and rewrites the sum.
#
# The script only edits files in the working tree. .forgejo/workflows/bump-pins.yml runs it weekly
# and open-bump-pr.sh turns the change into a pull request, which runs the normal verify build.
#
# Usage: bump-pins.sh [--dry-run]
#   --dry-run  Lists every pin as "old -> new" (or "unchanged") and changes nothing.
#
# Environment:
#   ACTIONS_MIRROR_URL  where the checkout action's repository is looked up, as
#                       <ACTIONS_MIRROR_URL>/actions/checkout (default https://github.com; set it
#                       to the instance's actions mirror when Forgejo resolves actions elsewhere)
#   FORGEJO_ACTIONS_MIRROR_URL  where the upload and download action repositories are looked up
#                       under <FORGEJO_ACTIONS_MIRROR_URL>/forgejo/ (default
#                       https://code.forgejo.org, the host named in the pin)
#   BUMP_PINS_ROOT      the tree to edit (default: the repository this script is in)
#   BUMP_PINS_DOCKER    the docker command (default docker; the self-test substitutes a fake)
#   BUMP_PINS_LOCK_REFRESH   command that writes a fresh lock to the file named by its argument
#                       (default: in-container.sh lint .forgejo/scripts/refresh-native-lock.sh)
#   BUMP_PINS_MICROSOFT_DEB_URL  where packages-microsoft-prod.deb is downloaded from (default
#                       the Ubuntu 24.04 URL in docker/ci.Dockerfile; the self-test uses file://)
#
# Output: one line per pin on stdout and a summary line. Needs docker with buildx, git, jq, sed,
# curl and sha256sum.
# Exits non-zero, without editing any file, when any lookup fails.

set -euo pipefail
shopt -s inherit_errexit

dry_run=false
case "${1:-}" in
    '') ;;
    --dry-run) dry_run=true ;;
    *)
        echo "usage: bump-pins.sh [--dry-run]" >&2
        exit 2
        ;;
esac

root="${BUMP_PINS_ROOT:-$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)}"
docker_command="${BUMP_PINS_DOCKER:-docker}"
mirror="${ACTIONS_MIRROR_URL:-https://github.com}"
forgejo_mirror="${FORGEJO_ACTIONS_MIRROR_URL:-https://code.forgejo.org}"
cd "${root}"

image_files=(
    Dockerfile
    docker/ci.Dockerfile
    docker-compose.yml
    .forgejo/scripts/linux-packages-smoke.sh
    src/dotnet/tests/Ninlil.Dns.Server.QueryLog.Tests/QueryLogPostgreSqlTestHost.cs
    src/dotnet/tests/Ninlil.Dns.Data.EngineHosts/MongoDbEngineHost.cs
    src/dotnet/tests/Ninlil.Dns.Data.EngineHosts/MySqlEngineHost.cs
    src/dotnet/tests/Ninlil.Dns.Data.EngineHosts/PostgreSqlEngineHost.cs
    src/dotnet/tests/Ninlil.Dns.Data.EngineHosts/SqlServerEngineHost.cs
    src/dotnet/tests/Ninlil.Dns.Data.EngineHosts/ValkeyHost.cs
    src/dotnet/tests/Ninlil.Dns.Data.EngineHosts/Kerberos/Dockerfile
    src/script/benchmark/alternatives/fake-upstream.Dockerfile
    src/script/benchmark/alternatives/load.Dockerfile
    src/script/benchmark/alternatives/compose.yaml
)
workflow_files=(.forgejo/workflows/*.yml)

# Files whose images run on amd64 only. An image pinned in nothing but these files may resolve to
# a single-architecture manifest. The SQL Server image is published for amd64 only.
amd64_only_files=(
    src/dotnet/tests/Ninlil.Dns.Data.EngineHosts/SqlServerEngineHost.cs
)

# Succeeds when every image file that holds the pin $1 is in amd64_only_files (and one does).
pin_is_amd64_only() {
    local file only found=false
    for file in "${image_files[@]}"; do
        grep -qF -- "$1" "${file}" || continue
        found=true
        only=false
        for amd64_file in "${amd64_only_files[@]}"; do
            [[ "${file}" == "${amd64_file}" ]] && only=true
        done
        "${only}" || return 1
    done
    "${found}"
}

# Each edit is "<file>\t<old text>\t<new text>"; all lookups finish before any file is touched.
edits=()
changed=0
lock_changed=false
deb_download="$(mktemp)"
lock_candidate='docker/native-libraries.lock.new'
trap 'rm -f "${deb_download}" "${root}/${lock_candidate}"' EXIT

# Prints the multi-architecture index digest of an image reference (name:tag), or fails. $2 is
# "true" when the pin is used on amd64 only, which also accepts a single-architecture manifest.
resolve_image_digest() {
    local manifest media_type digest
    manifest="$("${docker_command}" buildx imagetools inspect "$1" --format '{{json .Manifest}}')"
    media_type="$(jq -r '.mediaType' <<< "${manifest}")"
    digest="$(jq -r '.digest' <<< "${manifest}")"
    if [[ "${media_type}" != *index* && "${media_type}" != *manifest.list* && "${2:-false}" != true ]]; then
        echo "$1 resolves to ${media_type}, not a multi-architecture index." >&2
        return 1
    fi
    if [[ ! "${digest}" =~ ^sha256:[0-9a-f]{64}$ ]]; then
        echo "$1 resolved to an unusable digest: ${digest}" >&2
        return 1
    fi
    printf '%s' "${digest}"
}

# Prints the newest vMAJOR.minor.patch tag of the action repository $1 (a URL) for the major
# version $2, as "<tag> <commit>", or fails. Lightweight tags list their commit directly; an
# annotated tag lists the tag object and a second "^{}" line with the commit, which wins.
resolve_action() {
    local repository="$1" major="$2" listing line sha ref name
    declare -A commits=()
    listing="$(git ls-remote --tags "${repository}" "refs/tags/${major}.*")"
    while read -r sha ref; do
        [[ -n "${sha}" ]] || continue
        name="${ref#refs/tags/}"
        name="${name%^\{\}}"
        [[ "${name}" =~ ^${major}\.[0-9]+\.[0-9]+$ ]] || continue
        if [[ "${ref}" == *'^{}' || -z "${commits[${name}]:-}" ]]; then
            commits["${name}"]="${sha}"
        fi
    done <<< "${listing}"
    if [[ "${#commits[@]}" -eq 0 ]]; then
        echo "No ${major}.x.y tag found in ${repository}." >&2
        return 1
    fi
    line="$(printf '%s\n' "${!commits[@]}" | sort -V | tail -n 1)"
    printf '%s %s' "${line}" "${commits[${line}]}"
}

# Images. The pin pattern is name:tag@sha256:<64 hex>; each distinct pin is resolved once.
mapfile -t image_pins < <(grep -ohE '[A-Za-z0-9][A-Za-z0-9._/-]*:[A-Za-z0-9._-]+@sha256:[0-9a-f]{64}' "${image_files[@]}" | sort -u)
for pin in "${image_pins[@]}"; do
    reference="${pin%@*}"
    old_digest="${pin#*@}"
    amd64_only=false
    if pin_is_amd64_only "${pin}"; then amd64_only=true; fi
    new_digest="$(resolve_image_digest "${reference}" "${amd64_only}")"
    if [[ "${new_digest}" == "${old_digest}" ]]; then
        echo "image     ${reference}: unchanged (${old_digest})"
        continue
    fi
    echo "image     ${reference}: ${old_digest} -> ${new_digest}"
    changed=$((changed + 1))
    for file in "${image_files[@]}"; do
        if grep -qF -- "${pin}" "${file}"; then
            edits+=("${file}"$'\t'"${pin}"$'\t'"${reference}@${new_digest}")
        fi
    done
done

# The pinned actions. Each is `<name>@<commit>' # vX.Y.Z` in a workflow; the comment after the
# commit names the tag, whose major version is kept. The two arrays are parallel: the name as
# written in the workflows, and the repository its tags are looked up in.
action_names=('actions/checkout' 'https://code.forgejo.org/forgejo/upload-artifact' 'https://code.forgejo.org/forgejo/download-artifact')
action_repositories=("${mirror}/actions/checkout" "${forgejo_mirror}/forgejo/upload-artifact" "${forgejo_mirror}/forgejo/download-artifact")
for index in "${!action_names[@]}"; do
    action="${action_names[${index}]}"
    mapfile -t action_pins < <(grep -ohE "${action}@[0-9a-f]{40}' # v[0-9]+\.[0-9]+\.[0-9]+" "${workflow_files[@]}" | sort -u)
    for pin in "${action_pins[@]}"; do
        old_sha="${pin#*@}"
        old_sha="${old_sha:0:40}"
        old_tag="${pin##* }"
        major="${old_tag%%.*}"
        # Not a process substitution: its failure would not stop the script.
        resolved="$(resolve_action "${action_repositories[${index}]}" "${major}")"
        read -r new_tag new_sha <<< "${resolved}"
        if [[ "${new_sha}" == "${old_sha}" && "${new_tag}" == "${old_tag}" ]]; then
            echo "action  ${action} ${major}: unchanged (${old_tag} ${old_sha})"
            continue
        fi
        echo "action  ${action} ${major}: ${old_tag} ${old_sha} -> ${new_tag} ${new_sha}"
        changed=$((changed + 1))
        new_pin="${action}@${new_sha}' # ${new_tag}"
        for file in "${workflow_files[@]}"; do
            if grep -qF -- "${pin}" "${file}"; then
                edits+=("${file}"$'\t'"${pin}"$'\t'"${new_pin}")
            fi
        done
    done
done

# The native-libraries lock. The new lock is written next to the old one and compared; a copy
# edit replaces the committed file only after every lookup has succeeded.
lock_file='docker/native-libraries.lock'
if [[ -f "${lock_file}" ]]; then
    if [[ -n "${BUMP_PINS_LOCK_REFRESH:-}" ]]; then
        read -r -a lock_refresh <<< "${BUMP_PINS_LOCK_REFRESH}"
    else
        lock_refresh=("${root}/.forgejo/scripts/in-container.sh" lint .forgejo/scripts/refresh-native-lock.sh)
    fi
    "${lock_refresh[@]}" "${lock_candidate}"
    if cmp -s "${lock_file}" "${lock_candidate}"; then
        echo "lock      ${lock_file}: unchanged"
    else
        echo "lock      ${lock_file}: changed (see the lines above)"
        changed=$((changed + 1))
        lock_changed=true
    fi
fi

# The Microsoft repository package sum in ci.Dockerfile.
sum_pattern='MICROSOFT_REPOSITORY_DEB_SHA256=[0-9a-f]{64}'
if grep -qE "${sum_pattern}" docker/ci.Dockerfile; then
    old_sum="$(grep -oE "${sum_pattern}" docker/ci.Dockerfile | head -n 1)"
    old_sum="${old_sum#*=}"
    deb_url="${BUMP_PINS_MICROSOFT_DEB_URL:-https://packages.microsoft.com/config/ubuntu/24.04/packages-microsoft-prod.deb}"
    # Not a pipe into sha256sum: a failed download must stop the script.
    curl --fail --silent --show-error --location "${deb_url}" -o "${deb_download}"
    new_sum="$(sha256sum "${deb_download}")"
    new_sum="${new_sum%% *}"
    if [[ "${new_sum}" == "${old_sum}" ]]; then
        echo "microsoft packages-microsoft-prod.deb: unchanged (${old_sum})"
    else
        echo "microsoft packages-microsoft-prod.deb: ${old_sum} -> ${new_sum}"
        changed=$((changed + 1))
        edits+=("docker/ci.Dockerfile"$'\t'"MICROSOFT_REPOSITORY_DEB_SHA256=${old_sum}"$'\t'"MICROSOFT_REPOSITORY_DEB_SHA256=${new_sum}")
    fi
fi

if [[ "${changed}" -eq 0 ]]; then
    echo "Nothing to bump."
    exit 0
fi
if [[ "${dry_run}" == 'true' ]]; then
    echo "${changed} pin(s) would change (dry run, nothing edited)."
    exit 0
fi

if [[ "${lock_changed}" == 'true' ]]; then
    mv "${lock_candidate}" "${lock_file}"
fi

# Literal replacement: the old text is escaped for sed (the dot is the only special character a
# pin holds), and "|" cannot appear in any pin, so it is a safe delimiter.
for edit in "${edits[@]}"; do
    IFS=$'\t' read -r file old new <<< "${edit}"
    sed -i "s|${old//./\\.}|${new}|g" "${file}"
done
echo "${changed} pin(s) changed."
