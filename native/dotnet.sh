#!/usr/bin/env bash
# Runs the right .NET SDK for this machine. Every .NET command in this repo goes through here.
#
# On an arm64 Mac the `dotnet` first on PATH can be an x64 build under Rosetta, which cannot load
# arm64 native code (ONNX Runtime, the audio shim) and hangs test hosts. So prefer the arm64 SDK.
set -euo pipefail

arm64_sdk="/usr/local/share/dotnet/dotnet"
os="$(uname -s)"
machine="$(uname -m)"

# No build-time telemetry and no network chatter from the toolchain: the fast lane is meant to run offline, and the
# Avalonia build package would otherwise report project and machine details on every build. Remove these lines to
# opt back in.
export AVALONIA_TELEMETRY_OPTOUT=1
export TESTINGPLATFORM_TELEMETRY_OPTOUT=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

# DOTNET_ROOT must not point at a different install than the one we run.
unset DOTNET_ROOT DOTNET_ROOT_X64 DOTNET_ROOT_ARM64 || true

# `dotnet test` reads its runner mode (Microsoft.Testing.Platform, needed by xUnit v3) from native/global.json, and
# dotnet looks for global.json upward from the current directory. So a `test` run from anywhere else, such as the
# repo root, moves into native/ first; arguments that name existing paths are made absolute before the move.
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
if [[ "${1:-}" == "test" && "$PWD" != "$here" && "$PWD" != "$here"/* ]]; then
  args=()
  for a in "$@"; do
    if [[ "$a" != -* && -e "$a" ]]; then args+=("$(cd "$(dirname "$a")" && pwd)/$(basename "$a")"); else args+=("$a"); fi
  done
  cd "$here"
  set -- "${args[@]}"
fi

sdk_rid() { "$1" --info 2>/dev/null | awk '/^ *RID:/ {print $2; exit}'; }

if [[ "$os" == "Darwin" && "$machine" == "arm64" ]]; then
  if [[ -x "$arm64_sdk" && "$(sdk_rid "$arm64_sdk")" == osx-arm64 ]]; then
    exec "$arm64_sdk" "$@"
  fi
  if command -v dotnet >/dev/null 2>&1 && [[ "$(sdk_rid "$(command -v dotnet)")" == osx-arm64 ]]; then
    exec "$(command -v dotnet)" "$@"
  fi
  echo "dotnet.sh: this Mac is arm64 but only an x64 .NET SDK was found; install the arm64 .NET 10 SDK (expected at $arm64_sdk)." >&2
  exit 1
fi

if command -v dotnet >/dev/null 2>&1; then
  exec "$(command -v dotnet)" "$@"
fi
echo "dotnet.sh: no .NET SDK found on PATH; install the .NET 10 SDK." >&2
exit 1
