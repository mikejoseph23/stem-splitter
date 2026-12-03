#!/bin/sh
# Publishes the D12 harness self-contained, so the target needs no .NET SDK.
#   native/spikes/onnx/publish.sh [win-x64|linux-x64|osx-arm64] [extra msbuild args]   -> out/<rid>/
#   OUT=native/spikes/onnx/out/win-x64-cpu native/spikes/onnx/publish.sh win-x64 -p:OrtCpuOnly=true
set -eu
here=$(cd "$(dirname "$0")" && pwd)
rid=${1:-win-x64}
[ $# -gt 0 ] && shift
"$here/../../dotnet.sh" publish "$here/Harness/Harness.csproj" -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=false -o "${OUT:-$here/out/$rid}" "$@"
