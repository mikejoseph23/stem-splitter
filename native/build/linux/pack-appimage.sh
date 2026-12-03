#!/usr/bin/env bash
# Turns a staged AppDir into an AppImage, on Linux (BEAST's WSL, a Linux PC, or a container). build-appimage.sh stages
# everything on the Mac and runs this on the Linux builder; nothing here downloads or installs anything.
#
#   pack-appimage.sh STAGE OUT_NAME EPOCH
#
#   STAGE     a folder holding AppDir/ and tools/ (the pinned appimagetool-x86_64.AppImage and runtime-x86_64)
#   OUT_NAME  the AppImage's file name; written to STAGE/out/OUT_NAME, with STAGE/out/result.json beside it
#   EPOCH     SOURCE_DATE_EPOCH: every file's time and the image's own time, so the same commit packs to the same bytes
#
# Reproducible: file modes are set here (not taken from whoever staged them), every time is EPOCH, mksquashfs sorts
# the files and runs with the AppImage defaults (zstd), and the runtime is the pinned file. appimagetool runs extracted
# (APPIMAGE_EXTRACT_AND_RUN=1) inside STAGE/tmp, so no FUSE is needed and nothing is left in /tmp.
set -euo pipefail

stage="$(cd "$1" && pwd)"; out_name="$2"; epoch="$3"
[[ "$out_name" =~ ^[A-Za-z0-9._-]+\.AppImage$ ]] || { echo "pack-appimage: bad output name '$out_name'" >&2; exit 2; }
[[ "$epoch" =~ ^[0-9]+$ ]] || { echo "pack-appimage: EPOCH must be seconds since 1970" >&2; exit 2; }
appdir="$stage/AppDir"; tools="$stage/tools"; out="$stage/out"
[[ -x "$appdir/AppRun" && -x "$appdir/usr/bin/StemSplitter.App" ]] || { echo "pack-appimage: $appdir is not a staged AppDir" >&2; exit 1; }
rm -rf "$out" "$stage/tmp"
mkdir -p "$out" "$stage/tmp"

# Modes: directories 755, files 644, then the few programs 755. Times: all EPOCH (links included).
find "$appdir" -type d -exec chmod 0755 {} +
find "$appdir" -type f -exec chmod 0644 {} +
chmod 0755 "$appdir/AppRun" "$appdir/usr/bin/StemSplitter.App"
[[ -f "$appdir/usr/bin/createdump" ]] && chmod 0755 "$appdir/usr/bin/createdump"
find "$appdir" -exec touch -h -d "@$epoch" {} +

chmod 0755 "$tools/appimagetool-x86_64.AppImage" "$tools/runtime-x86_64"
TMPDIR="$stage/tmp" ARCH=x86_64 APPIMAGE_EXTRACT_AND_RUN=1 SOURCE_DATE_EPOCH="$epoch" \
  "$tools/appimagetool-x86_64.AppImage" --no-appstream --runtime-file "$tools/runtime-x86_64" \
  --mksquashfs-opt -processors --mksquashfs-opt 1 \
  "$appdir" "$out/$out_name" >"$stage/appimagetool.log" 2>&1 \
  || { tail -n 30 "$stage/appimagetool.log" >&2; echo "pack-appimage: appimagetool failed" >&2; exit 1; }
chmod 0755 "$out/$out_name"

# Look inside the result: what the app needs is there, and nothing that holds model weights.
check="$stage/tmp/check"
mkdir -p "$check"
(cd "$check" && APPIMAGE_EXTRACT_AND_RUN=1 TMPDIR="$stage/tmp" "$out/$out_name" --appimage-extract >/dev/null)
root="$check/squashfs-root"
missing=()
for f in AppRun net.iadev.stem-splitter.desktop usr/bin/StemSplitter.App usr/bin/update.json usr/bin/libICE.so.6 usr/bin/libSM.so.6 \
         usr/bin/libstemaudio.so usr/bin/libonnxruntime.so \
         usr/bin/templates/htdemucs.net.onnxpackage.zip usr/bin/templates/htdemucs.net.onnxpackage.mapping.json \
         usr/share/icons/hicolor/256x256/apps/net.iadev.stem-splitter.png; do
  [[ -e "$root/$f" ]] || missing+=("$f")
done
weights="$(cd "$root" && find . \( -iname '*.th' -o -iname '*.onnx' -o -iname '*.weights' -o -iname '*.pt' -o -iname '*.mlpackage' -o -iname '*.mlmodelc' -o -iname '*.onnxpackage' -o -iname '*.safetensors' \) -print)"
unresolved="$(cd "$root/usr/bin" && for so in *.so *.so.*; do [[ -f "$so" ]] && LD_LIBRARY_PATH=. ldd "$so" 2>/dev/null | sed -n "s|^\s*\(\S*\) => not found|$so: \1|p"; done | sort -u || true)"
sha="$(sha256sum "$out/$out_name" | awk '{print $1}')"
size="$(stat -c%s "$out/$out_name")"
audio="$([[ -f "$root/usr/bin/libstemaudio.so" ]] && echo true || echo false)"
onnx="$([[ -f "$root/usr/bin/libonnxruntime.so" ]] && echo true || echo false)"
rm -rf "$stage/tmp"

python3 - "$out/result.json" "$out_name" "$sha" "$size" "$audio" "$onnx" "$(printf '%s\n' "${missing[@]+"${missing[@]}"}")" "$weights" "$unresolved" <<'PY'
import json, sys
path, name, sha, size, audio, onnx, missing, weights, unresolved = sys.argv[1:]
lines = lambda s: [x for x in s.splitlines() if x.strip()]
json.dump({"ok": not lines(missing) and not lines(weights), "appImage": name, "sha256": sha, "size": int(size),
           "hasAudioLibrary": audio == "true", "hasOnnxRuntime": onnx == "true", "missing": lines(missing),
           "weights": lines(weights), "unresolvedLibraries": lines(unresolved)}, open(path, "w"), indent=2)
PY
cat "$out/result.json"
