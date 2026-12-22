#!/usr/bin/env bash
# SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
# SPDX-License-Identifier: Apache-2.0
#
# Start a real NVIDIA OpenShell gateway with the Docker compute driver, for the integration tests.
#
#   scripts/integration-gateway.sh <command> [args...]   start the gateway, run the command against it, stop it
#   scripts/integration-gateway.sh                       start the gateway, print the test variables, wait for Ctrl-C
#
# For example: scripts/ci.sh build && scripts/integration-gateway.sh scripts/ci.sh integration
#
# Linux only (x86_64 or aarch64), with Docker, curl, openssl, and python3. It follows upstream's
# e2e/with-docker-gateway.sh (host, non-container branch) as of v0.1.12; v0.1.13 removed it, and the Docker
# driver's e2e tests moved to ai-openshell/desktop. For the tag in UPSTREAM_VERSION it:
#   - downloads the openshell-gateway release binary for that tag, and the openshell-driver-docker release binary
#     for the driver tag (see below), and verifies their SHA-256 checksums (falling back to the same binary in
#     quay.io/ai-openshell/gateway:<version> of that tag if a download fails);
#   - pulls quay.io/ai-openshell/{supervisor,sandbox}:<version> and the default sandbox image;
#   - generates the gateway PKI (`openshell-gateway generate-certs`) and the Ed25519 gateway JWT keys;
#   - starts the gateway on 127.0.0.1 with TLS and mTLS client authentication, and waits for /healthz.
#
# The command runs with OPENSHELL_GATEWAY_ADDRESS, OPENSHELL_CA_CERT, OPENSHELL_CLIENT_CERT, and
# OPENSHELL_CLIENT_KEY set (see tests/OpenShell.Sdk.IntegrationTests/GatewayFixture.cs).
#
# Environment overrides:
#   OPENSHELL_INTEGRATION_LOG_DIR      where the gateway log and, on failure, sandbox container logs are
#                                      written (default: TestResults/integration-gateway)
#   OPENSHELL_INTEGRATION_CACHE_DIR    where the gateway binary is downloaded (default: .cache/integration-gateway)
#   OPENSHELL_INTEGRATION_DRIVER_TAG   release tag of the openshell-driver-docker binary (default: v0.1.12)
#   OPENSHELL_DOTNET_SDK_TEST_IMAGE    default sandbox image (default: nvcr.io/nvidia/base/ubuntu:24.04)
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
tag="$(tr -d '[:space:]' < "$root/UPSTREAM_VERSION")"
version="${tag#v}"
registry="quay.io/ai-openshell"
supervisor_image="$registry/supervisor:$version"
sandbox_runtime_image="$registry/sandbox:$version"
sandbox_image="${OPENSHELL_DOTNET_SDK_TEST_IMAGE:-nvcr.io/nvidia/base/ubuntu:24.04}"
log_dir="${OPENSHELL_INTEGRATION_LOG_DIR:-$root/TestResults/integration-gateway}"
cache_dir="${OPENSHELL_INTEGRATION_CACHE_DIR:-$root/.cache/integration-gateway}"

die() {
  echo "ERROR: $*" >&2
  exit 2
}

[[ "$(uname -s)" == Linux ]] || die "the gateway runs on Linux only (Docker compute driver)"
case "$(uname -m)" in
  x86_64 | amd64) target="x86_64-unknown-linux-gnu" ;;
  aarch64 | arm64) target="aarch64-unknown-linux-gnu" ;;
  *) die "unsupported architecture $(uname -m)" ;;
esac
for tool in docker curl openssl python3 sha256sum tar; do
  command -v "$tool" >/dev/null 2>&1 || die "$tool is required"
done
docker info >/dev/null 2>&1 || die "the Docker daemon is not reachable (docker info failed)"

pull() {
  local image=$1 attempt
  if docker image inspect "$image" >/dev/null 2>&1; then
    return 0
  fi
  for attempt in 1 2 3 4; do
    echo "Pulling $image (attempt $attempt)..."
    docker pull --quiet "$image" && return 0
    sleep 10
  done
  die "could not pull $image"
}

# ── Gateway and Docker driver binaries ───────────────────────────────
# From v0.1.11 the gateway launches the Docker compute driver as a separate binary (upstream PR 5914). It is
# installed next to the gateway, one of the places the gateway searches, and named in driver_dir below.
# From v0.1.13 core releases no longer publish the driver, and the gateway image no longer contains it (upstream
# PRs 6423, 6463, 6470): it moved to ai-openshell/desktop, which has no releases yet. Until it has, the gateway
# runs with the v0.1.12 driver. Since then the gateway-to-driver protocol only adds fields and drops the experimental
# app-endpoint service, which no test here uses.
driver_tag="${OPENSHELL_INTEGRATION_DRIVER_TAG:-v0.1.12}"
release_url="https://github.com/ai-openshell/OpenShell/releases/download"
gateway_image="$registry/gateway:$version"
driver_image="$registry/gateway:${driver_tag#v}"
bin_dir="$cache_dir/$tag-docker-$driver_tag-$target"
gateway_bin="$bin_dir/openshell-gateway"
driver_bin="$bin_dir/openshell-driver-docker"

# A release tarball, checked against the named SHA-256 list of the release. Returns non-zero when a download
# fails; a checksum mismatch is fatal. Usage: download_release_binary <binary name> <checksums file> <release tag>
download_release_binary() {
  local name=$1 sums=$2 release=$3 asset download expected actual found
  asset="$name-$target.tar.gz"
  download="$(mktemp -d)"
  echo "Downloading $asset ($release)..."
  if ! curl -fsSL --retry 4 --retry-all-errors --retry-delay 5 --connect-timeout 30 -o "$download/$asset" "$release_url/$release/$asset" \
    || ! curl -fsSL --retry 4 --retry-all-errors --retry-delay 5 --connect-timeout 30 -o "$download/checksums.txt" "$release_url/$release/$sums"; then
    rm -rf "$download"
    return 1
  fi
  expected="$(awk -v f="$asset" '$2 == f || $2 == "*" f { print $1 }' "$download/checksums.txt")"
  [[ -n "$expected" ]] || die "$asset is not listed in $sums"
  actual="$(sha256sum "$download/$asset" | cut -d' ' -f1)"
  [[ "$expected" == "$actual" ]] || die "checksum mismatch for $asset: expected $expected, got $actual"
  mkdir -p "$download/extract" "$bin_dir"
  tar -xzf "$download/$asset" -C "$download/extract"
  found="$(find "$download/extract" -type f -name "$name" | head -1)"
  [[ -n "$found" ]] || die "$name not found in $asset"
  install -m 0755 "$found" "$bin_dir/$name"
  rm -rf "$download"
  echo "Verified $asset ($release) against $sums."
}

# Fallback: the same prebuilt binary from a release's gateway image (deploy/docker/Dockerfile.gateway copies the
# gateway to /usr/local/bin and, up to v0.1.12, the drivers to /usr/libexec/openshell). GitHub release downloads
# intermittently answer 504 from Actions runners. Usage: extract_image_binary <image> <path in the image> <target>
extract_image_binary() {
  local image=$1 source=$2 dest=$3 container
  pull "$image"
  echo "Using $(basename "$source") from $image ($(docker image inspect --format '{{index .RepoDigests 0}}' "$image"))."
  container="$(docker create "$image")"
  mkdir -p "$bin_dir"
  docker cp "$container:$source" "$dest.tmp"
  docker rm "$container" >/dev/null
  install -m 0755 "$dest.tmp" "$dest"
  rm -f "$dest.tmp"
}

if [[ ! -x "$gateway_bin" ]] && ! download_release_binary openshell-gateway openshell-gateway-checksums-sha256.txt "$tag"; then
  echo "WARNING: the gateway download failed; falling back to the gateway image." >&2
  extract_image_binary "$gateway_image" /usr/local/bin/openshell-gateway "$gateway_bin"
fi
if [[ ! -x "$driver_bin" ]] && ! download_release_binary openshell-driver-docker openshell-checksums-sha256.txt "$driver_tag"; then
  echo "WARNING: the driver download failed; falling back to the $driver_tag gateway image." >&2
  extract_image_binary "$driver_image" /usr/libexec/openshell/openshell-driver-docker "$driver_bin"
fi
"$gateway_bin" --version
echo "Docker compute driver: openshell-driver-docker $driver_tag"

# ── Images ───────────────────────────────────────────────────────────
pull "$supervisor_image"
pull "$sandbox_runtime_image"
pull "$sandbox_image"

# ── Work directory, PKI, JWT keys, config ────────────────────────────
pick_port() {
  python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1]); s.close()'
}
toml_string() {
  local value=$1
  value="${value//\\/\\\\}"
  value="${value//\"/\\\"}"
  printf '"%s"' "$value"
}

workdir="$(mktemp -d "${TMPDIR:-/tmp}/openshell-integration.XXXXXX")"
mkdir -p "$log_dir"
gateway_log="$log_dir/gateway.log"
: > "$gateway_log"
port="$(pick_port)"
health_port="$(pick_port)"
namespace="dotnet-it-$$-$port"
gateway_pid=""

cleanup() {
  local status=$?
  trap - EXIT INT TERM
  if [[ -n "$gateway_pid" ]] && kill -0 "$gateway_pid" 2>/dev/null; then
    echo "Stopping openshell-gateway (pid $gateway_pid)..."
    kill "$gateway_pid" 2>/dev/null || true
    for _ in $(seq 1 60); do
      kill -0 "$gateway_pid" 2>/dev/null || break
      sleep 0.5
    done
    kill -KILL "$gateway_pid" 2>/dev/null || true
    wait "$gateway_pid" 2>/dev/null || true
  fi

  local ids id name
  ids="$(docker ps -aq --filter "label=openshell.ai/managed-by=openshell" \
    --filter "label=openshell.ai/sandbox-namespace=$namespace" 2>/dev/null || true)"
  if [[ "$status" -ne 0 && -n "$ids" ]]; then
    echo "Saving sandbox container logs to $log_dir..."
    for id in $ids; do
      name="$(docker inspect --format '{{.Name}}' "$id" 2>/dev/null | tr -d '/' || true)"
      {
        docker inspect --format '{{.Name}} state={{.State.Status}} exit={{.State.ExitCode}} restarts={{.RestartCount}} error={{.State.Error}}' "$id" || true
        docker logs "$id" 2>&1 || true
      } > "$log_dir/container-${name:-$id}.log" 2>&1
    done
  fi
  if [[ -n "$ids" ]]; then
    # shellcheck disable=SC2086
    docker rm -f $ids >/dev/null 2>&1 || true
  fi

  if [[ "$status" -ne 0 ]]; then
    echo "=== gateway log (last 200 lines; full log in $gateway_log) ==="
    tail -n 200 "$gateway_log" || true
    echo "=== end gateway log ==="
  fi
  rm -rf "$workdir"
  exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

pki="$workdir/pki"
"$gateway_bin" generate-certs --output-dir "$pki" --server-san host.openshell.internal >/dev/null

jwt="$workdir/jwt"
mkdir -p "$jwt"
(umask 077 && openssl genpkey -algorithm Ed25519 -out "$jwt/signing.pem" >/dev/null 2>&1)
openssl pkey -in "$jwt/signing.pem" -pubout -out "$jwt/public.pem" >/dev/null 2>&1
openssl rand -hex 16 > "$jwt/kid"

config="$workdir/gateway.toml"
{
  printf '[openshell]\nversion = 2\n\n'
  printf '[openshell.gateway]\nlog_level = "info"\n'
  printf 'driver_dir = %s\n' "$(toml_string "$bin_dir")"
  # Lets the tests manage workspace secrets (v0.1.10); upstream leaves them off by default. Reveal stays off.
  printf 'enable_workspace_secrets = true\n'
  # Lets the tests create child sandboxes (v0.1.14, experimental); upstream leaves them off by default.
  printf 'experimental_enable_child_sandboxes = true\n'
  printf 'guest_tls_ca = %s\n\n' "$(toml_string "$pki/ca.crt")"
  printf '[openshell.gateway.gateway_jwt]\n'
  printf 'signing_key_path = %s\n' "$(toml_string "$jwt/signing.pem")"
  printf 'public_key_path = %s\n' "$(toml_string "$jwt/public.pem")"
  printf 'kid_path = %s\n' "$(toml_string "$jwt/kid")"
  printf 'gateway_id = %s\n\n' "$(toml_string "openshell-dotnet-it-$port")"
  printf '[openshell.gateway.mtls_auth]\nenabled = true\n\n'
  printf '[openshell.drivers.docker]\n'
  printf 'allow_driver_config = true\n'
  printf 'sandbox_label = %s\n' "$(toml_string "$namespace")"
  printf 'default_image = %s\n' "$(toml_string "$sandbox_image")"
  printf 'image_pull_policy = "if_not_present"\n'
  printf 'enable_bind_mounts = true\n'
  printf 'sandbox_runtime_image = %s\n' "$(toml_string "$sandbox_runtime_image")"
  printf 'supervisor_image = %s\n' "$(toml_string "$supervisor_image")"
  printf '\n[openshell.drivers.docker.resource_admission]\nenabled = false\n'
} > "$config"
cp "$config" "$log_dir/gateway.toml"

# ── Start and wait for health ────────────────────────────────────────
echo "Starting openshell-gateway $tag on 127.0.0.1:$port (namespace $namespace)..."
NO_COLOR=1 XDG_STATE_HOME="$workdir/state" XDG_CONFIG_HOME="$workdir/config" XDG_DATA_HOME="$workdir/data" \
  "$gateway_bin" \
  --config "$config" \
  --bind-address 127.0.0.1 \
  --port "$port" \
  --health-port "$health_port" \
  --compute-driver docker \
  --tls-cert "$pki/server/tls.crt" \
  --tls-key "$pki/server/tls.key" \
  --tls-client-ca "$pki/ca.crt" \
  --enable-websocket-tunnel true \
  --db-url "sqlite:$workdir/gateway.db?mode=rwc" \
  >> "$gateway_log" 2>&1 &
gateway_pid=$!

elapsed=0
until curl -sf "http://127.0.0.1:$health_port/healthz" >/dev/null 2>&1; do
  kill -0 "$gateway_pid" 2>/dev/null || { echo "ERROR: openshell-gateway exited before becoming healthy" >&2; exit 1; }
  [[ "$elapsed" -lt 120 ]] || { echo "ERROR: the gateway did not become healthy within 120s" >&2; exit 1; }
  sleep 2
  elapsed=$((elapsed + 2))
done
echo "Gateway healthy after ${elapsed}s."

export OPENSHELL_GATEWAY_ADDRESS="https://127.0.0.1:$port"
export OPENSHELL_CA_CERT="$pki/ca.crt"
export OPENSHELL_CLIENT_CERT="$pki/client/tls.crt"
export OPENSHELL_CLIENT_KEY="$pki/client/tls.key"
export OPENSHELL_DOTNET_SDK_TEST_IMAGE="$sandbox_image"

if [[ "$#" -eq 0 ]]; then
  cat <<EOF

The gateway is running. In another shell:

  export OPENSHELL_GATEWAY_ADDRESS='$OPENSHELL_GATEWAY_ADDRESS'
  export OPENSHELL_CA_CERT='$OPENSHELL_CA_CERT'
  export OPENSHELL_CLIENT_CERT='$OPENSHELL_CLIENT_CERT'
  export OPENSHELL_CLIENT_KEY='$OPENSHELL_CLIENT_KEY'
  export OPENSHELL_DOTNET_SDK_TEST_IMAGE='$OPENSHELL_DOTNET_SDK_TEST_IMAGE'

Press Ctrl-C to stop it.
EOF
  trap 'exit 0' INT
  wait "$gateway_pid"
  exit 1
fi

echo "Running against $OPENSHELL_GATEWAY_ADDRESS: $*"
"$@"
