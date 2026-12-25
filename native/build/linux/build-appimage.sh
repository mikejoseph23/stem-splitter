#!/usr/bin/env bash
# Builds the Linux download, StemSplitter-<version>-x86_64.AppImage, from one exact commit: the app is published for
# linux-x64 on this Mac and staged as an AppDir here; appimagetool packs it on a Linux builder (BEAST's WSL by default,
# or this machine when it runs Linux). Local only: nothing is uploaded or published. The shape of
# native/build/windows/build-msi.sh.
#
# Steps:
#   1. Gates: a clean working tree (tracked files) at the commit being built; version and build number from
#      native/Directory.Build.props; the ONNX model template and mapping whose SHA-256 DefaultManifest.cs pins; the
#      pinned packing tools (fetch-appimage-tools.sh).
#   2. libstemaudio.so for linux-x64, rebuilt from this commit (native/shim/stemaudio/build.sh linux-x64 --force, L1's
#      Linux build; it lands in Platform/runtimes/linux-x64/native/ and the publish carries it). A failed build stops here.
#   3. dotnet publish of the app for linux-x64, self-contained, Release, path-independent, into AppDir/usr/bin; beside
#      it the two weightless templates (templates/, no weights, checked), libICE.so.6 and libSM.so.6 (Avalonia's X11
#      backend needs them; WSLg and minimal desktops lack them), and update.json: the update feed, this build's number
#      and the Ed25519 public key the app will require of any update (the Sparkle key, pinned in
#      native/build/sparkle-public-ed-key.txt). AppRun, the desktop entry and the icon at the AppDir's root; licences
#      under usr/share/doc.
#   4. The AppDir and the pinned tools sent to the Linux builder; pack-appimage.sh packs it with every file time set to
#      the commit's time, so the same commit gives the same bytes, then checks inside the image.
#   5. The AppImage copied back; its SHA-256 must equal the builder's.
#
# Output: native/artifacts/release/linux/StemSplitter-<version>-x86_64.AppImage and a .build.json record beside it.
# Anything that is not a clean tree with the props' version, the public feed and the pinned key is written as StemSplitter-<version>-x86_64-NOT-SHIPPABLE.AppImage, which the release scripts refuse.
# The AppImage is not signed here: its update signature goes into the feed (make-feed.sh), as Sparkle's does for DMGs.
#
# Usage: native/build/linux/build-appimage.sh [options]
#   --version X.Y.Z     Override the version (test builds, e.g. an N+1 for an update test). NOT-SHIPPABLE.
#   --build N           Override the build number. NOT-SHIPPABLE.
#   --feed-url URL      Another update feed (http://127.0.0.1:<port>/... for a local test feed). NOT-SHIPPABLE.
#   --unsigned          The app accepts an update without a signature (the SHA-256 is still checked). NOT-SHIPPABLE.
#   --allow-dirty       Build with uncommitted changes. NOT-SHIPPABLE.
#   --remote-dir NAME   Work folder on the builder: ~/NAME in WSL, %USERPROFILE%\NAME on Windows (default stem-appimage).
#   --keep-remote       Leave the stage on the builder (default: deleted after a successful copy).
#   --force             Overwrite an existing AppImage of the same name.
#   -h, --help
# Environment: STEM_LINUX_HOST (default michaeljoseph@192.168.50.39, BEAST; "local" on a Linux machine),
#   STEM_LINUX_WSL_DISTRO (default Ubuntu), STEM_MODEL_TEMPLATES, STEM_SPARKLE_TEST_KEY (a THROWAWAY key file: its public
#   key goes into update.json instead of the pinned one; NOT-SHIPPABLE).
#
# Exit codes: 0 built and checked; 1 failure; 2 usage; 10 a precondition the owner must fix (a dirty tree, no builder).
set -euo pipefail

source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/linux-common.sh"
source "$BUILD_DIR/lane-lock.sh"

SET_VERSION=""; SET_BUILD=""; FEED=""; UNSIGNED=0; ALLOW_DIRTY=0; REMOTE_DIR="stem-appimage"; KEEP_REMOTE=0; FORCE=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --version) SET_VERSION="$2"; shift 2 ;;
    --build) SET_BUILD="$2"; shift 2 ;;
    --feed-url) FEED="$2"; shift 2 ;;
    --unsigned) UNSIGNED=1; shift ;;
    --allow-dirty) ALLOW_DIRTY=1; shift ;;
    --remote-dir) REMOTE_DIR="$2"; shift 2 ;;
    --keep-remote) KEEP_REMOTE=1; shift ;;
    --force) FORCE=1; shift ;;
    -h|--help) usage "$0"; exit 0 ;;
    *) echo "Unknown arg: $1 (see --help)" >&2; exit 2 ;;
  esac
done
[[ "$REMOTE_DIR" =~ ^[A-Za-z0-9._-]+$ ]] || die "--remote-dir must be a plain folder name (got '$REMOTE_DIR')."
# One run at a time on the shared builder (build/lane-lock.sh); the lock is released by the EXIT trap set below.
linux_is_local || lane_lock "$LINUX_HOST" "AppImage build" || exit $?

# ---- 1. Gates ----
step "1. Gates"
not_shippable=()
VERSION="${SET_VERSION:-$(app_version)}"
BUILD="${SET_BUILD:-$(app_build)}"
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "version '$VERSION' is not x.y.z."
[[ "$BUILD" =~ ^[0-9]+$ && "$BUILD" -gt 0 ]] || die "build number '$BUILD' is not a whole number above zero."
[[ "$VERSION" == "$(app_version)" ]] || not_shippable+=("version $VERSION is not Directory.Build.props' $(app_version)")
[[ "$BUILD" == "$(app_build)" ]] || not_shippable+=("build $BUILD is not Directory.Build.props' $(app_build)")
FEED="${FEED:-$(linux_feed_url)}"
[[ "$FEED" == "$(linux_feed_url)" ]] || not_shippable+=("the update feed is $FEED, not the public one")
if [[ "$UNSIGNED" == 1 ]]; then
  PUBLIC_KEY=""
  not_shippable+=("accepts unsigned updates")
else
  PUBLIC_KEY="$(release_public_key)" || exit 1
  [[ -n "$PUBLIC_KEY" ]] || { echo "ERROR: no update key is pinned." >&2; key_owner_step; exit 10; }
  using_test_key && not_shippable+=("update key is the throwaway STEM_SPARKLE_TEST_KEY")
fi

dirty="$(git -C "$REPO_ROOT" status --porcelain --untracked-files=no)"
if [[ -n "$dirty" ]]; then
  if [[ "$ALLOW_DIRTY" == 1 ]]; then
    not_shippable+=("built from a working tree with uncommitted changes")
  else
    echo "ERROR: the working tree has uncommitted changes to tracked files; the AppImage must come from one commit:" >&2
    printf '%s\n' "$dirty" | sed 's/^/    /' >&2
    exit 10
  fi
fi
COMMIT="$(git -C "$REPO_ROOT" rev-parse HEAD)"
SHORT="${COMMIT:0:10}"
EPOCH="$(git -C "$REPO_ROOT" log -1 --format=%ct HEAD)"

templates_src="${STEM_MODEL_TEMPLATES:-$NATIVE_DIR/artifacts/model-templates}"
pins="$NATIVE_DIR/src/StemSplitter.Core/Models/DefaultManifest.cs"
template_files=(htdemucs.net.onnxpackage.zip htdemucs.net.onnxpackage.mapping.json)
for f in "${template_files[@]}"; do
  [[ -f "$templates_src/$f" ]] || die "$templates_src/$f is missing. Build it: native/spikes/engine/.venv-export/bin/python scripts/make_template.py --out native/artifacts/model-templates --target onnx"
  h="$(sha256_of "$templates_src/$f")"
  grep -q "\"$h\"" "$pins" || die "$f (SHA-256 $h) is not the template DefaultManifest.cs pins."
done
TOOLS="$("$LINUX_DIR/fetch-appimage-tools.sh")"
if ! linux_is_local; then
  linux_sh "true" >/dev/null 2>&1 || { echo "ERROR: cannot reach WSL ($LINUX_WSL_DISTRO) on $LINUX_HOST over SSH." >&2; exit 10; }
fi
say "version $VERSION, build $BUILD, commit $SHORT, feed $FEED"
say "update key: $([[ "$UNSIGNED" == 1 ]] && echo "none (--unsigned)" || echo "$PUBLIC_KEY$(using_test_key && echo " (throwaway test key)")")"
say "builder: $(linux_is_local && echo "this machine" || echo "$LINUX_WSL_DISTRO on $LINUX_HOST")"

# ---- 2. libstemaudio.so ----
step "2. libstemaudio.so (linux-x64)"
audio_so="$NATIVE_DIR/src/StemSplitter.Platform/runtimes/$LINUX_RID/native/libstemaudio.so"
# Always rebuilt from this commit's sources (L1's build: a Linux C compiler on the builder, the same compiler gives the same
# bytes). A build that fails, or leaves no library, stops the AppImage: playback would not exist.
"$NATIVE_DIR/shim/stemaudio/build.sh" "$LINUX_RID" --force || die "libstemaudio.so did not build (native/shim/stemaudio/build.sh $LINUX_RID)."
[[ -f "$audio_so" ]] || die "the audio library build left no $audio_so."
say "built from this commit: $audio_so ($(size_of "$audio_so") bytes, SHA-256 $(sha256_of "$audio_so"))"

if [[ ${#not_shippable[@]} -eq 0 ]]; then OUT_NAME="$(appimage_filename "$VERSION")"; else OUT_NAME="$(appimage_not_shippable "$VERSION")"; fi

stage="$LINUX_RELEASE_DIR/.stage-${OUT_NAME%.AppImage}"
rm -rf "$stage"
appdir="$stage/AppDir"
bin="$appdir/usr/bin"
mkdir -p "$bin" "$stage/tools" "$stage/debs"
trap 'rm -rf "$stage" "$stage.tar"; lane_unlock' EXIT

# ---- 3. Publish and stage the AppDir ----
step "3. Publish ($LINUX_RID, self-contained, Release) and stage the AppDir"
"$NATIVE_DIR/dotnet.sh" publish "$NATIVE_DIR/src/StemSplitter.App" -c Release -r "$LINUX_RID" --self-contained true \
  -p:Version="$VERSION" -p:SourceRevisionId="$COMMIT" -p:StemReleaseBuild=true -p:ContinuousIntegrationBuild=true -o "$bin" --nologo -v q
rm -f "$bin"/StemSplitter.*.xml   # API docs of our own assemblies: not needed at run time
# .NET's LTTng tracing provider: loaded only when LTTng tracing is switched on, and it needs liblttng-ust, which desktops
# rarely have. Without it .NET simply does not trace.
rm -f "$bin/libcoreclrtraceptprovider.so"
mkdir -p "$bin/templates"
for f in "${template_files[@]}"; do cp "$templates_src/$f" "$bin/templates/$f"; done
if [[ "$UNSIGNED" == 1 ]]; then key_args=(--unsigned); else key_args=(--public-key "$PUBLIC_KEY"); fi
python3 -I "$APPIMAGE_SUPPORT" channel "$bin/update.json" --feed "$FEED" --version "$VERSION" --build "$BUILD" "${key_args[@]}"

# libICE.so.6 and libSM.so.6 from the pinned Ubuntu 20.04 packages, with their copyright files.
for deb in "$TOOLS"/libice6_*.deb "$TOOLS"/libsm6_*.deb; do
  python3 -I "$APPIMAGE_SUPPORT" extract-deb "$deb" "$stage/debs" >/dev/null
done
for lib in libICE.so.6 libSM.so.6; do
  cp -L "$stage/debs/usr/lib/x86_64-linux-gnu/$lib" "$bin/$lib"
done
mkdir -p "$appdir/usr/share/doc"
for pkg in libice6 libsm6; do
  mkdir -p "$appdir/usr/share/doc/$pkg"
  cp "$stage/debs/usr/share/doc/$pkg/copyright" "$appdir/usr/share/doc/$pkg/copyright"
done
mkdir -p "$appdir/usr/share/doc/stem-splitter"
cp "$REPO_ROOT/LICENSE" "$REPO_ROOT/THIRD-PARTY-NOTICES.md" "$appdir/usr/share/doc/stem-splitter/"

cp "$LINUX_DIR/appdir/AppRun" "$appdir/AppRun"
cp "$LINUX_DIR/appdir/$APP_ID.desktop" "$appdir/$APP_ID.desktop"
icon_dir="$appdir/usr/share/icons/hicolor/256x256/apps"
mkdir -p "$icon_dir"
cp "$DEPLOY_DIR/icon.png" "$icon_dir/$APP_ID.png"
cp "$DEPLOY_DIR/icon.png" "$appdir/$APP_ID.png"

for f in StemSplitter.App update.json libICE.so.6 libSM.so.6; do
  [[ -f "$bin/$f" ]] || die "the publish has no $f."
done
# The two native libraries are part of every AppImage (a build without either could not play or separate): missing one is
# an error, not a NOT-SHIPPABLE name. They are also checked inside the packed image by pack-appimage.sh.
for f in libstemaudio.so libonnxruntime.so; do
  [[ -f "$bin/$f" ]] || die "the publish has no $f."
  [[ "$(file -b "$bin/$f" 2>/dev/null)" == *"ELF 64-bit"*"x86-64"* ]] || die "$f is not a linux-x64 ELF library."
done
# No weights and no model: only the two pinned templates (zip and mapping) may describe the network.
weights="$(cd "$appdir" && find . \( -iname '*.th' -o -iname '*.onnx' -o -iname '*.weights' -o -iname '*.pt' -o -iname '*.mlpackage' -o -iname '*.mlmodelc' -o -iname '*.onnxpackage' -o -iname '*.safetensors' \) -print)"
[[ -z "$weights" ]] || die "the publish carries model or weight files: $weights"
[[ "$(ls "$bin/templates" | sort | tr '\n' ' ')" == "htdemucs.net.onnxpackage.mapping.json htdemucs.net.onnxpackage.zip " ]] \
  || die "templates/ must hold exactly the two pinned files."
# A check above may have added a NOT-SHIPPABLE reason after the name was chosen.
if [[ ${#not_shippable[@]} -gt 0 ]]; then OUT_NAME="$(appimage_not_shippable "$VERSION")"; fi
mkdir -p "$LINUX_RELEASE_DIR"
[[ ! -e "$LINUX_RELEASE_DIR/$OUT_NAME" || "$FORCE" == 1 ]] || die "$LINUX_RELEASE_DIR/$OUT_NAME exists; file names are never reused (bump the version, or --force for a build that will not be published)."
say "$(find "$appdir" -type f | wc -l | tr -d ' ') files, $(du -sh "$appdir" | cut -f1)"
if [[ ${#not_shippable[@]} -gt 0 ]]; then say "NOT-SHIPPABLE: $(IFS=';'; echo "${not_shippable[*]}")"; fi

# ---- 4. Pack on the Linux builder ----
cp "$TOOLS/appimagetool-x86_64.AppImage" "$TOOLS/runtime-x86_64" "$stage/tools/"
cp "$LINUX_DIR/pack-appimage.sh" "$stage/pack-appimage.sh"
rm -rf "$stage/debs"
if linux_is_local; then
  step "4. Pack (this machine)"
  bash "$stage/pack-appimage.sh" "$stage" "$OUT_NAME" "$EPOCH" >/dev/null
  result_dir="$stage/out"
else
  step "4. Pack on $LINUX_WSL_DISTRO ($LINUX_HOST)"
  COPYFILE_DISABLE=1 tar --no-xattrs --no-mac-metadata -C "$stage" -cf "$stage.tar" AppDir tools pack-appimage.sh
  say "stage $(du -h "$stage.tar" | cut -f1)"
  win_profile="$(linux_windows_profile_in_wsl)"
  ssh "${LINUX_SSH_OPTS[@]}" "$LINUX_HOST" "if not exist $REMOTE_DIR mkdir $REMOTE_DIR" >/dev/null
  scp "${LINUX_SSH_OPTS[@]}" -q "$stage.tar" "$LINUX_HOST:$REMOTE_DIR/stage.tar"
  linux_sh "set -euo pipefail
    w=\"\$HOME/$REMOTE_DIR\"; rm -rf \"\$w/stage\"; mkdir -p \"\$w/stage\"
    tar -xf '$win_profile/$REMOTE_DIR/stage.tar' -C \"\$w/stage\"; rm -f '$win_profile/$REMOTE_DIR/stage.tar'
    bash \"\$w/stage/pack-appimage.sh\" \"\$w/stage\" '$OUT_NAME' '$EPOCH' >/dev/null
    cp \"\$w/stage/out/$OUT_NAME\" \"\$w/stage/out/result.json\" '$win_profile/$REMOTE_DIR/'" \
    || die "packing on the builder failed (stage: ~/$REMOTE_DIR/stage in WSL)."
  result_dir="$stage/remote"
  mkdir -p "$result_dir"
  scp "${LINUX_SSH_OPTS[@]}" -q "$LINUX_HOST:$REMOTE_DIR/result.json" "$result_dir/result.json"
  scp "${LINUX_SSH_OPTS[@]}" -q "$LINUX_HOST:$REMOTE_DIR/$OUT_NAME" "$result_dir/$OUT_NAME"
fi

# ---- 5. Verify and keep ----
step "5. Verify, then keep"
field() { python3 -I -c 'import json,sys; v=json.load(open(sys.argv[1])).get(sys.argv[2]); print("" if v is None else (json.dumps(v) if isinstance(v,(list,bool)) else v))' "$result_dir/result.json" "$1"; }
[[ "$(field ok)" == "true" ]] || die "the AppImage failed its checks: missing $(field missing), weights $(field weights)"
R_SHA="$(field sha256)"; R_SIZE="$(field size)"
say "size $R_SIZE, audio library $(field hasAudioLibrary), ONNX Runtime $(field hasOnnxRuntime), unresolved libraries $(field unresolvedLibraries)"
L_SHA="$(sha256_of "$result_dir/$OUT_NAME")"
[[ "$L_SHA" == "$R_SHA" && "$(size_of "$result_dir/$OUT_NAME")" == "$R_SIZE" ]] || die "the copied AppImage does not match the builder's (sha $L_SHA, expected $R_SHA)."
mv -f "$result_dir/$OUT_NAME" "$LINUX_RELEASE_DIR/$OUT_NAME"
chmod 0755 "$LINUX_RELEASE_DIR/$OUT_NAME"
B_NAME="$OUT_NAME" B_VERSION="$VERSION" B_BUILD="$BUILD" B_COMMIT="$COMMIT" B_SHA="$R_SHA" B_SIZE="$R_SIZE" B_FEED="$FEED" \
B_KEY="$PUBLIC_KEY" B_EPOCH="$EPOCH" B_NOT="$(printf '%s\n' "${not_shippable[@]+"${not_shippable[@]}"}")" \
python3 -I -c '
import json, os, sys
e = os.environ
json.dump({"appImage": e["B_NAME"], "version": e["B_VERSION"], "build": int(e["B_BUILD"]), "commit": e["B_COMMIT"],
           "sha256": e["B_SHA"], "size": int(e["B_SIZE"]), "feed": e["B_FEED"], "publicKey": e["B_KEY"] or None,
           "sourceDateEpoch": int(e["B_EPOCH"]), "notShippable": [x for x in e["B_NOT"].splitlines() if x]},
          open(sys.argv[1], "w"), indent=2)' "$LINUX_RELEASE_DIR/$OUT_NAME.build.json"

if ! linux_is_local && [[ "$KEEP_REMOTE" == 0 ]]; then
  linux_sh "rm -rf \"\$HOME/$REMOTE_DIR/stage\" '$win_profile/$REMOTE_DIR/$OUT_NAME' '$win_profile/$REMOTE_DIR/result.json'" >/dev/null || true
fi

echo ""
say "AppImage: $LINUX_RELEASE_DIR/$OUT_NAME ($((R_SIZE / 1024 / 1024)) MB, SHA-256 $R_SHA)"
if [[ ${#not_shippable[@]} -gt 0 ]]; then say "NOT-SHIPPABLE: $(IFS=';'; echo "${not_shippable[*]}")"; fi
