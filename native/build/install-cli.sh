#!/usr/bin/env bash
# Publishes the `stem-splitter` command line for Apple Silicon into native/artifacts/cli/ and links it into a folder
# on PATH that needs no admin rights: ~/.local/bin by default, or the folder given as the first argument.
#
#   native/build/install-cli.sh [link-folder]
#
# The published program is self-contained (no .NET install needed to run it) and sits next to the two shared
# libraries it loads (libstemaudio, libstemmodel). Run it from anywhere through the link: it finds the Python engine's
# .venv by walking up from where it was published, so keep the checkout where it is, or set STEM_PYTHON.
# Re-running replaces the published files and the link. Nothing here needs sudo.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/.." && pwd)"
out="$native/artifacts/cli"
link_dir="${1:-$HOME/.local/bin}"

if [[ "$(uname -s)" != "Darwin" || "$(uname -m)" != "arm64" ]]; then
  echo "install-cli.sh publishes for Apple Silicon (osx-arm64) only; this machine is $(uname -s) $(uname -m)." >&2
  exit 1
fi

rm -rf "$out"
"$native/dotnet.sh" publish "$native/src/StemSplitter.Cli" \
  -c Release -r osx-arm64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false \
  -p:DebugType=none -p:GenerateDocumentationFile=false \
  -o "$out" --nologo -v q

[[ -x "$out/stem-splitter" ]] || { echo "The publish did not produce $out/stem-splitter." >&2; exit 1; }
for lib in libstemaudio.dylib libstemmodel.dylib; do
  [[ -f "$out/$lib" ]] || { echo "$lib is missing from $out. Build the shims first: native/gate.sh fast (or each native/shim/*/build.sh), then run this again." >&2; exit 1; }
done

mkdir -p "$link_dir"
ln -sfn "$out/stem-splitter" "$link_dir/stem-splitter"
echo "Published $out/stem-splitter"
echo "Linked    $link_dir/stem-splitter"
case ":$PATH:" in
  *":$link_dir:"*) ;;
  *) echo "Note: $link_dir is not on your PATH. Add it to your shell profile to run \`stem-splitter\` from anywhere." ;;
esac
"$link_dir/stem-splitter" --version
