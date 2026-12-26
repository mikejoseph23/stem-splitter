#!/usr/bin/env bash
# Makes the folder for the hands-on test on Windows: a development build of the app, the stand-in for Play Music Online,
# made-up songs and the files to double-click. A person then follows "Read me.txt" in it.
#
#   native/tests/tools/WindowsHandsOn/make.sh <new folder> <htdemucs.net.onnx>
#
# The Windows shims must be there (native/shim/stemaudio/build-win.sh, native/shim/stemcapture-win/build-win.sh). The model
# is never part of the repo; the folder with it is for the owner's own machine. Debug builds, because only those let an
# unsigned Play Music Online ask.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/../../.." && pwd)"
out="${1:?a new folder}"; model="${2:?htdemucs.net.onnx}"
[[ ! -e "$out" ]] || { echo "$out is there already" >&2; exit 1; }
mkdir -p "$out"
for project in src/StemSplitter.App src/StemSplitter.Cli tests/tools/WindowsHandsOn; do
  "$native/dotnet.sh" publish "$native/$project" -c Debug -r win-x64 --self-contained true -p:UseAppHost=true -o "$out/app" --nologo -v q
done
for f in StemSplitter.App.exe PlayMusicOnline.exe stem-splitter.exe stemaudio.dll stemcapturewin.dll onnxruntime.dll DirectML.dll; do
  [[ -f "$out/app/$f" ]] || { echo "the publish has no $f" >&2; exit 1; }
done
"$native/dotnet.sh" run --project "$here" -c Debug -- make "$out/start" "$model"
cp -R "$here/folder/." "$out/"
find "$out" -maxdepth 2 -type f \( -name '*.cmd' -o -name '*.ps1' -o -name '*.txt' \) -not -path '*/app/*' -exec perl -pi -e 's/\r?\n/\r\n/' {} +
echo "made $out"
