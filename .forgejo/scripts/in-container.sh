#!/usr/bin/env bash
# Runs a command in a throwaway container of one of the pipeline's toolchains (docker/ci.Dockerfile),
# with the repository mounted at /src, so nothing is built or tested on the host.
#
# The command runs as the calling user, so everything it writes into the checkout stays owned by
# that user, with HOME set to the container's /tmp. Most commands run on Docker's bridge network,
# so a test listener never collides with a service the host runs. The only other thing shared
# with other jobs is a package cache (NuGet and npm), which saves every job
# downloading the same packages again. NuGet's lock files (NUGET_SCRATCH) are shared too: they
# keep two jobs on one host from extracting the same package into that cache at once, and would
# otherwise sit in each container's /tmp, where no other container sees them.
#
# Every call builds the toolchain image from the checkout's docker/ci.Dockerfile (cached when the
# file is unchanged), tags it ninlil-builder-<toolchain>:<first 12 hex digits of the file's
# SHA-256> with the label ninlil.builder=<toolchain>, and runs the container from that tag. Each invocation also
# holds a private tag until its container exits. Hourly cleanup removes superseded shared tags.
#
# Usage: in-container.sh [--docker] <dotnet|node|smoke|arch|lint|packages|docs> <command> [argument...]
#   --docker  Also hands the container the host's Docker socket, for the tests that start
#             database containers (Testcontainers), and routes those containers' published ports
#             through the bridge gateway or the rootless daemon's private loopback.
#
# TEST_NINLIL_DOT_HOST selects the live TLS resolver for .NET tests. TEST_NINLIL_DOT_IPV4
# optionally pins that name to its LAN address in this container only.
# BUILD_VERSION, BUILD_PACKAGE_VERSION, BUILD_ASSEMBLY_VERSION, RELEASE_TAG, ARCH_VERSION,
# DEB_VERSION, RPM_VERSION, RPM_RELEASE, NPM_CI_TIMEOUT and NPM_CI_KILL_AFTER (see npm-ci.sh) are
# passed through when they are set. Exits with the command's status, or 1 when the toolchain image fails to build (its build log is printed then).

set -euo pipefail

docker_socket=false
if [[ "${1:-}" == '--docker' ]]; then
    docker_socket=true
    shift
fi
toolchain="${1:?usage: in-container.sh [--docker] <dotnet|node|smoke|arch|lint|packages|docs> <command> [argument...]}"
shift

repository_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
# The tag names the Dockerfile's content, so jobs on branches with different Dockerfiles never
# share a tag. That matters because Docker's containerd image store deletes an image as soon as
# its last tag moves elsewhere, which would pull the image from under a job about to start it.
dockerfile="${repository_root}/docker/ci.Dockerfile"
dockerfile_hash="$(sha256sum < "${dockerfile}" | cut -c1-12)"
image="ninlil-builder-${toolchain}:${dockerfile_hash}"
cache="${XDG_CACHE_HOME:-${HOME}/.cache}/ninlil-ci"
mkdir -p "${cache}"
checkout_mount="$("${repository_root}/.forgejo/scripts/checkout-mount.sh" "${repository_root}" /src)"
if [[ -n "${FORGEJO_WORKSPACE:-}" && -f /.dockerenv ]]; then
    # The job's HOME is private to its container. Docker manages the toolchain cache on the daemon.
    # Verification jobs have a separate cache from jobs that build release artifacts.
    cache_mounts=(--mount "type=volume,src=ninlil-ci-${CI_CACHE_SCOPE:-verify}-cache,dst=/cache")
else
    mkdir -p "${cache}/nuget" "${cache}/nuget-scratch" "${cache}/npm"
    cache_mounts=()
    for name in nuget nuget-scratch npm; do
        cache_mounts+=(--mount "type=bind,src=${cache}/${name},dst=/cache/${name}")
    done
fi

# Arch Linux publishes amd64 images only, so an arm64 runner needs amd64 emulation (binfmt) here.
platform=()
if [[ "${toolchain}" == 'arch' ]]; then
    platform=(--platform linux/amd64)
fi

# The shared tag keeps the builder cached. The private tag pins this build even if a concurrent
# cold build moves the shared tag to another image before Docker creates our container.
build_log="$(mktemp)"
run_image="ninlil-job-${toolchain}-$(cat /proc/sys/kernel/random/uuid):${dockerfile_hash}"
cleanup() {
    rm -f "${build_log}"
    docker image rm "${run_image}" >/dev/null 2>&1 || true
}
trap cleanup EXIT
if ! docker build --progress=plain "${platform[@]}" --target "${toolchain}" \
    --tag "${image}" --tag "${run_image}" --label "ninlil.builder=${toolchain}" \
    - < "${dockerfile}" > "${build_log}" 2>&1; then
    cat "${build_log}" >&2
    exit 1
fi

arguments=(
    --rm
    "${platform[@]}"
    --user "$(id -u):$(id -g)"
    --mount "${checkout_mount}"
    --workdir /src
    "${cache_mounts[@]}"
    --env HOME=/tmp
    --env DOTNET_CLI_HOME=/tmp
    --env NUGET_PACKAGES=/cache/nuget
    --env NUGET_SCRATCH=/cache/nuget-scratch
    --env npm_config_cache=/cache/npm
    --env DOTNET_CLI_TELEMETRY_OPTOUT=1
    --env DOTNET_NOLOGO=1
    --env BUILD_VERSION
    --env BUILD_PACKAGE_VERSION
    --env BUILD_ASSEMBLY_VERSION
    --env RELEASE_TAG
    --env ARCH_VERSION
    --env DEB_VERSION
    --env RPM_VERSION
    --env RPM_RELEASE
    --env NPM_CI_TIMEOUT
    --env NPM_CI_KILL_AFTER
)
# The smoke host runs with disposable credentials. Only Chromium in the same container needs it.
if [[ "${toolchain}" == 'smoke' ]]; then
    arguments+=(--network none)
fi
if [[ "${toolchain}" == 'dotnet' && -n "${TEST_NINLIL_DOT_HOST:-}" ]]; then
    arguments+=(--env TEST_NINLIL_DOT_HOST)
    if [[ -n "${TEST_NINLIL_DOT_IPV4:-}" ]]; then
        arguments+=(--add-host "${TEST_NINLIL_DOT_HOST}:${TEST_NINLIL_DOT_IPV4}")
    fi
fi
if [[ "${docker_socket}" == 'true' ]]; then
    arguments+=(
        --volume /var/run/docker.sock:/var/run/docker.sock
        --group-add "$(stat -c %g /var/run/docker.sock)"
    )
    security_options="$(docker info --format '{{json .SecurityOptions}}')"
    if [[ "${security_options}" == *'"name=rootless"'* ]]; then
        # RootlessKit forwards published ports on the daemon's loopback. The bridge gateway
        # cannot reach those listeners. Check who owns the network namespace before running tests.
        arguments+=(--network host --env TESTCONTAINERS_HOST_OVERRIDE=127.0.0.1)
        set -- /src/.forgejo/scripts/in-rootless-network.sh "$@"
    else
        arguments+=(--add-host host.docker.internal:host-gateway --env TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal)
    fi
fi

docker run "${arguments[@]}" "${run_image}" "$@"
