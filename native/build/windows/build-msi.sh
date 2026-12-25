#!/usr/bin/env bash
# Builds the Windows installer, StemSplitter-<version>-x64.msi, from one exact commit: the app is published on this
# Mac, the MSI is built (and signed) on BEAST, and the signed MSI is checked before it is accepted. Local only: nothing
# is uploaded or published. The LymeScribe shape (deploy/remote-build-msi.sh), with the .NET publish moved to the Mac.
#
# Steps:
#   1. Gates: a clean working tree (tracked files) at the commit being built; version and build number from
#      native/Directory.Build.props; the ONNX model templates whose SHA-256 DefaultManifest.cs pins.
#   2. stemaudio.dll and stemcapturewin.dll (WASAPI capture) rebuilt from this commit's source by MSVC on BEAST
#      (native/shim/*/build-win.sh --force); the publish carries both beside the program, and the checks fail without them.
#   3. dotnet publish of the app for win-x64, self-contained, Release, into a stage folder; the two weightless
#      templates go into templates\ beside the program (no weights, checked), and update.json names the update feed,
#      this build's number and the publisher the app will require of any update.
#   4. Files.wxs generated from the publish (msi_support.py), then the stage (payload, WiX sources, the BEAST scripts)
#      sent to BEAST.
#   5. Signed build (the default): through the scheduled task StemSplitterRemoteMsiBuild (a password logon, which
#      Azure Artifact Signing needs); it signs StemSplitter.App.exe, builds the MSI with WiX 5.0.2, signs the MSI.
#      Without the task it stops with the owner step. --unsigned builds over SSH with no signing.
#   6. Checks on BEAST before the copy: Authenticode Valid and signed by the pinned publisher (signed builds), the MSI's
#      ProductVersion, a per-user package (no ALLUSERS, Word Count bit 8: no elevation), plausible size. Then the copy's
#      SHA-256 must equal the one taken on BEAST.
#
# Output: native/artifacts/release/windows/StemSplitter-<version>-x64.msi and a .build.json record beside it.
# Anything that is not a signed build of a clean tree, with the props' version and the public feed, is written as
# StemSplitter-<version>-x64-NOT-SHIPPABLE.msi, which the release scripts refuse.
#
# Usage: native/build/windows/build-msi.sh [options]
#   --unsigned          Build without signing (no task needed). NOT-SHIPPABLE.
#   --version X.Y.Z     Override the version (test builds, e.g. an N+1 for an update test). NOT-SHIPPABLE.
#   --build N           Override the build number. NOT-SHIPPABLE.
#   --feed-url URL      Another update feed (http://127.0.0.1:<port>/... for a local test feed). NOT-SHIPPABLE.
#   --allow-dirty       Build with uncommitted changes. NOT-SHIPPABLE.
#   --remote-dir NAME   Work folder under the BEAST account's profile (default stem-msi).
#   --keep-remote       Leave the stage on BEAST (default: deleted after a successful copy).
#   --force             Overwrite an existing MSI of the same name.
#   -h, --help
# Environment: STEM_WIN_HOST (default michaeljoseph@192.168.50.39), STEM_WIN_PUBLISHER, STEM_MODEL_TEMPLATES.
#
# Exit codes: 0 built and verified; 1 failure; 2 usage; 10 a precondition the owner must fix (the task, a dirty tree).
set -euo pipefail

source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/windows-common.sh"

UNSIGNED=0; SET_VERSION=""; SET_BUILD=""; FEED=""; ALLOW_DIRTY=0; REMOTE_DIR="stem-msi"; KEEP_REMOTE=0; FORCE=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --unsigned) UNSIGNED=1; shift ;;
    --version) SET_VERSION="$2"; shift 2 ;;
    --build) SET_BUILD="$2"; shift 2 ;;
    --feed-url) FEED="$2"; shift 2 ;;
    --allow-dirty) ALLOW_DIRTY=1; shift ;;
    --remote-dir) REMOTE_DIR="$2"; shift 2 ;;
    --keep-remote) KEEP_REMOTE=1; shift ;;
    --force) FORCE=1; shift ;;
    -h|--help) usage "$0"; exit 0 ;;
    *) echo "Unknown arg: $1 (see --help)" >&2; exit 2 ;;
  esac
done
[[ "$REMOTE_DIR" =~ ^[A-Za-z0-9._-]+$ ]] || die "--remote-dir must be a plain folder name (got '$REMOTE_DIR')."

# ---- 1. Gates ----
step "1. Gates"
not_shippable=()
VERSION="${SET_VERSION:-$(app_version)}"
BUILD="${SET_BUILD:-$(app_build)}"
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "version '$VERSION' is not x.y.z."
[[ "$BUILD" =~ ^[0-9]+$ && "$BUILD" -gt 0 ]] || die "build number '$BUILD' is not a whole number above zero."
[[ "$VERSION" == "$(app_version)" ]] || not_shippable+=("version $VERSION is not Directory.Build.props' $(app_version)")
[[ "$BUILD" == "$(app_build)" ]] || not_shippable+=("build $BUILD is not Directory.Build.props' $(app_build)")
FEED="${FEED:-$(win_feed_url)}"
[[ "$FEED" == "$(win_feed_url)" ]] || not_shippable+=("the update feed is $FEED, not the public one")
[[ "$UNSIGNED" == 0 ]] || not_shippable+=("unsigned")

dirty="$(git -C "$REPO_ROOT" status --porcelain --untracked-files=no)"
if [[ -n "$dirty" ]]; then
  if [[ "$ALLOW_DIRTY" == 1 ]]; then
    not_shippable+=("built from a working tree with uncommitted changes")
  else
    echo "ERROR: the working tree has uncommitted changes to tracked files; the MSI must come from one commit:" >&2
    printf '%s\n' "$dirty" | sed 's/^/    /' >&2
    exit 10
  fi
fi
COMMIT="$(git -C "$REPO_ROOT" rev-parse HEAD)"
SHORT="${COMMIT:0:10}"

if [[ ${#not_shippable[@]} -eq 0 ]]; then OUT_NAME="$(msi_filename "$VERSION")"; else OUT_NAME="$(msi_not_shippable "$VERSION")"; fi
OUT_STEM="${OUT_NAME%.msi}"
mkdir -p "$WIN_RELEASE_DIR"
[[ ! -e "$WIN_RELEASE_DIR/$OUT_NAME" || "$FORCE" == 1 ]] || die "$WIN_RELEASE_DIR/$OUT_NAME exists; file names are never reused (bump the version, or --force for a build that will not be published)."

templates_src="${STEM_MODEL_TEMPLATES:-$NATIVE_DIR/artifacts/model-templates}"
pins="$NATIVE_DIR/src/StemSplitter.Core/Models/DefaultManifest.cs"
template_files=(htdemucs.net.onnxpackage.zip htdemucs.net.onnxpackage.mapping.json)
for f in "${template_files[@]}"; do
  [[ -f "$templates_src/$f" ]] || die "$templates_src/$f is missing. Build it: native/spikes/engine/.venv-export/bin/python scripts/make_template.py --out native/artifacts/model-templates --target onnx"
  h="$(sha256_of "$templates_src/$f")"
  grep -q "\"$h\"" "$pins" || die "$f (SHA-256 $h) is not the template DefaultManifest.cs pins."
done
ssh "${WIN_SSH_OPTS[@]}" "$WIN_HOST" "cd" >/dev/null 2>&1 || { echo "ERROR: cannot reach $WIN_HOST over SSH." >&2; exit 10; }
if [[ "$UNSIGNED" == 0 ]] && ! ssh "${WIN_SSH_OPTS[@]}" "$WIN_HOST" "schtasks /query /tn $WIN_TASK" >/dev/null 2>&1; then
  echo "ERROR: the signing task \"$WIN_TASK\" is not registered on $WIN_HOST." >&2
  win_task_owner_step
  exit 10
fi
say "version $VERSION, build $BUILD, commit $SHORT, feed $FEED"
say "signing: $([[ "$UNSIGNED" == 1 ]] && echo "none (--unsigned)" || echo "Azure Artifact Signing as \"$WIN_PUBLISHER\", task $WIN_TASK")"
if [[ ${#not_shippable[@]} -gt 0 ]]; then say "NOT-SHIPPABLE: $(IFS=';'; echo "${not_shippable[*]}")"; fi

stage="$WIN_RELEASE_DIR/.stage-$OUT_STEM"
rm -rf "$stage"
mkdir -p "$stage/payload" "$stage/installer"
trap 'rm -rf "$stage" "$stage.tar"' EXIT

# ---- 2. stemaudio.dll and stemcapturewin.dll from this commit ----
step "2. stemaudio.dll and stemcapturewin.dll (MSVC on ${WIN_HOST#*@})"
STEM_WIN_BUILD_HOST="$WIN_HOST" STEM_WIN_BUILD_DIR="$REMOTE_DIR\\audio" "$NATIVE_DIR/shim/stemaudio/build-win.sh" --force
STEM_WIN_BUILD_HOST="$WIN_HOST" STEM_WIN_BUILD_DIR="$REMOTE_DIR\\capture" "$NATIVE_DIR/shim/stemcapture-win/build-win.sh" --force

# ---- 3. Publish ----
step "3. Publish (win-x64, self-contained, Release)"
"$NATIVE_DIR/dotnet.sh" publish "$NATIVE_DIR/src/StemSplitter.App" -c Release -r "$WIN_RID" --self-contained true \
  -p:Version="$VERSION" -p:SourceRevisionId="$COMMIT" -p:StemReleaseBuild=true -o "$stage/payload" --nologo -v q
mkdir -p "$stage/payload/templates"
for f in "${template_files[@]}"; do cp "$templates_src/$f" "$stage/payload/templates/$f"; done
python3 -I "$MSI_SUPPORT" channel "$stage/payload/update.json" --feed "$FEED" --version "$VERSION" --build "$BUILD" \
  $([[ "$UNSIGNED" == 1 ]] && echo --unsigned) --publisher "$WIN_PUBLISHER"

for f in StemSplitter.App.exe stemaudio.dll stemcapturewin.dll onnxruntime.dll DirectML.dll update.json; do
  [[ -f "$stage/payload/$f" ]] || die "the publish has no $f."
done
# No weights and no model: only the two pinned templates (zip and mapping) may describe the network.
weights="$(cd "$stage/payload" && find . \( -iname '*.th' -o -iname '*.onnx' -o -iname '*.weights' -o -iname '*.pt' -o -iname '*.mlpackage' -o -iname '*.mlmodelc' -o -iname '*.onnxpackage' -o -iname '*.safetensors' \) -print)"
[[ -z "$weights" ]] || die "the publish carries model or weight files: $weights"
[[ "$(ls "$stage/payload/templates" | sort | tr '\n' ' ')" == "htdemucs.net.onnxpackage.mapping.json htdemucs.net.onnxpackage.zip " ]] \
  || die "templates/ must hold exactly the two pinned files."
say "$(find "$stage/payload" -type f | wc -l | tr -d ' ') files, $(du -sh "$stage/payload" | cut -f1)"

# ---- 4. Stage ----
step "4. Stage to ${WIN_HOST#*@}:%USERPROFILE%\\$REMOTE_DIR"
cp "$WIN_DIR/installer/Package.wxs" "$WIN_DIR/installer/StemSplitter.Installer.wixproj" "$WIN_DIR/installer/StemSplitter.ico" "$stage/installer/"
python3 -I "$MSI_SUPPORT" files-wxs "$stage/payload" "$stage/installer/Files.wxs"
cp "$WIN_DIR/build-msi.ps1" "$WIN_DIR/sign-artifact.ps1" "$stage/"
printf '{"version":"%s","build":%s,"commit":"%s","outputName":"%s","publisher":"%s"}\n' \
  "$VERSION" "$BUILD" "$COMMIT" "$OUT_STEM" "$WIN_PUBLISHER" > "$stage/job.json"
tar -C "$stage" -cf "$stage.tar" payload installer build-msi.ps1 sign-artifact.ps1 job.json
say "stage $(du -h "$stage.tar" | cut -f1)"

remote_home="$(win_ps "$WIN_HOST" 'Write-Output $env:USERPROFILE' | tail -n 1)"
[[ "$remote_home" =~ ^[A-Za-z]:\\ ]] || die "could not read the remote profile folder (got '$remote_home')."
rstage="$remote_home\\$REMOTE_DIR\\stage"
win_ps "$WIN_HOST" "\$w = Join-Path \$env:USERPROFILE '$REMOTE_DIR'; if (Test-Path \"\$w\\stage\") { Remove-Item -Recurse -Force \"\$w\\stage\" }; New-Item -ItemType Directory -Force \"\$w\\stage\" | Out-Null; 'ok'" >/dev/null
scp "${WIN_SSH_OPTS[@]}" -q "$stage.tar" "$WIN_HOST:$REMOTE_DIR/stage/stage.tar"
win_ps "$WIN_HOST" "Set-Location (Join-Path \$env:USERPROFILE '$REMOTE_DIR\\stage'); tar -xf stage.tar; Remove-Item stage.tar; 'ok'" >/dev/null

# ---- 5. Build (and sign) on BEAST ----
if [[ "$UNSIGNED" == 1 ]]; then
  step "5. Build the MSI over SSH (unsigned)"
  win_ps "$WIN_HOST" "& powershell -NoProfile -ExecutionPolicy Bypass -File '$rstage\\build-msi.ps1' -Stage '$rstage' *> '$rstage\\build.log'; 'exit ' + \$LASTEXITCODE" | tail -n 1
else
  step "5. Build and sign the MSI (scheduled task $WIN_TASK)"
  scp "${WIN_SSH_OPTS[@]}" -q "$WIN_DIR/run-stem-splitter-msi-build.ps1" "$WIN_HOST:$(tr '\\' '/' <<<"$WIN_TASK_SCRIPT")"
  job="$(printf '{"stage":"%s"}' "${rstage//\\/\\\\}" | base64 | tr -d '\n')"
  win_ps "$WIN_HOST" "New-Item -ItemType Directory -Force '$WIN_JOB_DIR' | Out-Null; [IO.File]::WriteAllText('$WIN_JOB_DIR\\job.json', [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('$job'))); 'ok'" >/dev/null
  ssh "${WIN_SSH_OPTS[@]}" "$WIN_HOST" "schtasks /run /tn $WIN_TASK" >/dev/null || die "schtasks /run /tn $WIN_TASK failed."
  say "waiting for the task (polling every 10 s, at most 25 minutes)"
  waited=0
  until win_ps "$WIN_HOST" "if (Test-Path '$rstage\\result.json') { 'done' }" | grep -q done; do
    (( waited >= 1500 )) && die "the task did not finish in 25 minutes; check it on BEAST (log: $rstage\\build.log)."
    sleep 10; waited=$((waited + 10))
  done
fi
mkdir -p "$WIN_RELEASE_DIR/logs"
scp "${WIN_SSH_OPTS[@]}" -q "$WIN_HOST:$REMOTE_DIR/stage/build.log" "$WIN_RELEASE_DIR/logs/$OUT_STEM.build.log" 2>/dev/null || true
scp "${WIN_SSH_OPTS[@]}" -q "$WIN_HOST:$REMOTE_DIR/stage/result.json" "$stage/result.json" || die "BEAST wrote no result.json; see $WIN_RELEASE_DIR/logs/$OUT_STEM.build.log"

# ---- 6. Verify, then copy ----
step "6. Verify on ${WIN_HOST#*@}, then copy"
field() { python3 -I -c 'import json,sys; v=json.load(open(sys.argv[1], encoding="utf-8-sig")).get(sys.argv[2]); print("" if v is None else v)' "$stage/result.json" "$1"; }
[[ "$(field ok)" == "True" ]] || die "the build on BEAST failed: $(field error) (log: $WIN_RELEASE_DIR/logs/$OUT_STEM.build.log)"
R_SHA="$(field sha256)"; R_SIZE="$(field size)"; R_SIG="$(field signature)"; R_SIGNER="$(field signer)"
R_VER="$(field productVersion)"; R_ALL="$(field allUsers)"; R_WC="$(field wordCount)"
say "size $R_SIZE, ProductVersion $R_VER, Authenticode $R_SIG${R_SIGNER:+ by $R_SIGNER}, ALLUSERS '${R_ALL}', Word Count $R_WC"
[[ "$R_VER" == "$VERSION.$BUILD" ]] || die "the MSI says ProductVersion $R_VER, not $VERSION.$BUILD."
[[ -z "$R_ALL" ]] || die "the MSI sets ALLUSERS=$R_ALL; a per-user package must not."
(( (R_WC & 8) == 8 )) || die "the MSI's Word Count ($R_WC) lacks bit 8: Windows would ask for elevation."
(( R_SIZE > 20000000 )) || die "the MSI is only $R_SIZE bytes; that is not a complete installer."
if [[ "$UNSIGNED" == 0 ]]; then
  [[ "$R_SIG" == "Valid" ]] || die "the MSI is not validly signed (Authenticode: $R_SIG)."
  [[ "$R_SIGNER" == "$WIN_PUBLISHER" ]] || die "the MSI is signed by '$R_SIGNER', not '$WIN_PUBLISHER'."
else
  [[ "$R_SIG" == "NotSigned" ]] || die "an --unsigned build came back with Authenticode status '$R_SIG'."
fi

scp "${WIN_SSH_OPTS[@]}" -q "$WIN_HOST:$REMOTE_DIR/stage/out/$OUT_NAME" "$WIN_RELEASE_DIR/$OUT_NAME.part"
L_SHA="$(sha256_of "$WIN_RELEASE_DIR/$OUT_NAME.part")"
[[ "$L_SHA" == "$R_SHA" && "$(size_of "$WIN_RELEASE_DIR/$OUT_NAME.part")" == "$R_SIZE" ]] \
  || { rm -f "$WIN_RELEASE_DIR/$OUT_NAME.part"; die "the copied MSI does not match the one on BEAST (sha $L_SHA, expected $R_SHA)."; }
mv -f "$WIN_RELEASE_DIR/$OUT_NAME.part" "$WIN_RELEASE_DIR/$OUT_NAME"
B_MSI="$OUT_NAME" B_VERSION="$VERSION" B_BUILD="$BUILD" B_COMMIT="$COMMIT" B_SHA="$R_SHA" B_SIZE="$R_SIZE" \
B_SIG="$R_SIG" B_SIGNER="$R_SIGNER" B_FEED="$FEED" B_NOT="$(printf '%s\n' "${not_shippable[@]+"${not_shippable[@]}"}")" \
python3 -I -c '
import json, os, sys
e = os.environ
json.dump({"msi": e["B_MSI"], "version": e["B_VERSION"], "build": int(e["B_BUILD"]), "commit": e["B_COMMIT"],
           "sha256": e["B_SHA"], "size": int(e["B_SIZE"]), "signature": e["B_SIG"], "signer": e["B_SIGNER"] or None,
           "feed": e["B_FEED"], "notShippable": [x for x in e["B_NOT"].splitlines() if x]},
          open(sys.argv[1], "w"), indent=2)' "$WIN_RELEASE_DIR/$OUT_NAME.build.json"

if [[ "$KEEP_REMOTE" == 0 ]]; then
  win_ps "$WIN_HOST" "Remove-Item -Recurse -Force (Join-Path \$env:USERPROFILE '$REMOTE_DIR\\stage') -ErrorAction SilentlyContinue; 'ok'" >/dev/null || true
fi

echo ""
say "MSI: $WIN_RELEASE_DIR/$OUT_NAME ($((R_SIZE / 1024 / 1024)) MB, SHA-256 $R_SHA)"
if [[ ${#not_shippable[@]} -gt 0 ]]; then say "NOT-SHIPPABLE: $(IFS=';'; echo "${not_shippable[*]}")"; fi
