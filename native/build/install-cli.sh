#!/usr/bin/env bash
# Publishes the `stem-splitter` command line for this Mac into native/artifacts/cli/ and links it into a folder
# on PATH that needs no admin rights: ~/.local/bin by default, or the folder given as the first argument.
#
#   native/build/install-cli.sh [link-folder]
#   native/build/install-cli.sh --rid osx-x64      # an Intel build into native/artifacts/cli-osx-x64/, not linked
#
# --rid publishes for another Mac architecture (osx-arm64 or osx-x64) from either kind of Mac: it builds that RID's shim
# libraries first and leaves the folder for copying to the other Mac (it is not linked here, because it may not run
# here). Apple Silicon and Intel get separate builds, not one universal one: .NET publishes a self-contained program per
# RID, and a universal bundle would mean hand-merging two runtimes and doubling every download.
#
# The published program is self-contained (no .NET install needed to run it) and sits next to the two shared
# libraries it loads (libstemaudio, libstemmodel) and the model templates in templates/. Run it from anywhere through
# the link: it finds the Python engine's .venv by walking up from where it was published, so keep the checkout where
# it is, or set STEM_PYTHON.
# Re-running replaces the published files and the link. Nothing here needs sudo.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/.." && pwd)"

rid=""
link_dir=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    --rid) rid="${2:-}"; shift 2 ;;
    *) link_dir="$1"; shift ;;
  esac
done
link_dir="${link_dir:-$HOME/.local/bin}"

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "install-cli.sh publishes for macOS (osx-arm64 or osx-x64); this machine is $(uname -s) $(uname -m)." >&2
  exit 1
fi
case "$(uname -m)" in
  arm64)  host_rid=osx-arm64 ;;
  x86_64) host_rid=osx-x64 ;;
  *) echo "install-cli.sh: unsupported machine $(uname -m)." >&2; exit 1 ;;
esac
rid="${rid:-$host_rid}"
case "$rid" in
  osx-arm64|osx-x64) ;;
  *) echo "install-cli.sh: --rid must be osx-arm64 or osx-x64, not '$rid'." >&2; exit 2 ;;
esac

out="$native/artifacts/cli"
[[ "$rid" != "$host_rid" ]] && out="$native/artifacts/cli-$rid"

# The shim libraries for that RID (incremental; the publish copies them from where these scripts leave them).
"$native/shim/stemaudio/build.sh" "$rid" >/dev/null
"$native/shim/stemmodel-mac/build.sh" "$rid" >/dev/null
"$native/shim/stemcapture-mac/build.sh" "$rid" >/dev/null

rm -rf "$out"
"$native/dotnet.sh" publish "$native/src/StemSplitter.Cli" \
  -c Release -r "$rid" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false \
  -p:DebugType=none -p:GenerateDocumentationFile=false \
  -o "$out" --nologo -v q

[[ -x "$out/stem-splitter" ]] || { echo "The publish did not produce $out/stem-splitter." >&2; exit 1; }
for lib in libstemaudio.dylib libstemmodel.dylib; do
  [[ -f "$out/$lib" ]] || { echo "$lib is missing from $out. Build the shims first: native/gate.sh fast (or each native/shim/*/build.sh), then run this again." >&2; exit 1; }
done

# The model templates (D7, D8): `stem-splitter models install` builds htdemucs from Meta's checkpoint and these
# weightless templates, which it finds in templates/ next to the program (ModelStoreOptions.DefaultBundleRoot gives the
# program's own folder outside an app bundle). Same files and the same SHA-256 pin check as make-app.sh; a missing or
# unpinned file is a warning, and setup then says the template is missing. Never weights.
templates_src="${STEM_MODEL_TEMPLATES:-$native/artifacts/model-templates}"
pins="$native/src/StemSplitter.Core/Models/DefaultManifest.cs"
template_files=(htdemucs.net.mlpackage.zip htdemucs.net.mlpackage.mapping.json
                htdemucs.macos14.net.mlpackage.zip htdemucs.macos14.net.mlpackage.mapping.json)
template_problem=""
for f in "${template_files[@]}"; do
  if [[ ! -f "$templates_src/$f" ]]; then template_problem="$templates_src/$f is missing"; break; fi
  h="$(shasum -a 256 "$templates_src/$f" | cut -d' ' -f1)"
  if ! grep -q "\"$h\"" "$pins"; then template_problem="$f (SHA-256 $h) is not the template DefaultManifest.cs pins"; break; fi
done
if [[ -z "$template_problem" ]]; then
  mkdir -p "$out/templates"
  for f in "${template_files[@]}"; do cp "$templates_src/$f" "$out/templates/$f"; done
  echo "Templates ${#template_files[@]} files from $templates_src, each pinned"
else
  echo "Warning: no model templates copied: $template_problem. 'stem-splitter models install' will say the template is missing." >&2
  echo "Build them with: native/spikes/engine/.venv-export/bin/python scripts/make_template.py --out native/artifacts/model-templates" >&2
fi

if [[ "$rid" != "$host_rid" ]]; then
  echo "Published $out/stem-splitter for $rid (not linked: it is for another kind of Mac)."
  echo "Copy the whole folder to that Mac and run ./stem-splitter from it."
  exit 0
fi

mkdir -p "$link_dir"
ln -sfn "$out/stem-splitter" "$link_dir/stem-splitter"
echo "Published $out/stem-splitter"
echo "Linked    $link_dir/stem-splitter"
case ":$PATH:" in
  *":$link_dir:"*) ;;
  *) echo "Note: $link_dir is not on your PATH. Add it to your shell profile to run \`stem-splitter\` from anywhere." ;;
esac
"$link_dir/stem-splitter" --version
