#!/usr/bin/env bash
# Builds libstemcaller (who is on the other end of a local API connection, and what is its signature) into
# native/src/StemSplitter.Platform/runtimes/<rid>/native/ (gitignored).
#
#   native/shim/stemcaller-mac/build.sh
#   native/shim/stemcaller-mac/build.sh osx-x64     # the Intel library, built on either kind of Mac
#   native/shim/stemcaller-mac/build.sh --force     # rebuild even when the library is newer than its source
#
# Incremental, no admin rights, no install step. Needs the Xcode command line tools (clang).
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/../.." && pwd)"
force=0
want=""
for arg in "$@"; do
  case "$arg" in
    --force) force=1 ;;
    *) want="$arg" ;;
  esac
done

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "stemcaller-mac: macOS only; nothing to build on $(uname -s)"
  exit 0
fi
case "$(uname -m)" in arm64) host_rid=osx-arm64 ;; *) host_rid=osx-x64 ;; esac
rid="${want:-$host_rid}"
case "$rid" in
  osx-arm64) arch=arm64 ;;
  osx-x64)   arch=x86_64 ;;
  *) echo "stemcaller-mac: unsupported RID '$rid' (osx-arm64 or osx-x64)" >&2; exit 2 ;;
esac

out_dir="$native/src/StemSplitter.Platform/runtimes/$rid/native"
out="$out_dir/libstemcaller.dylib"
if [[ $force -eq 0 && -f "$out" && "$out" -nt "$here/StemCaller.c" && "$out" -nt "$here/build.sh" ]]; then
  echo "libstemcaller ($rid) is up to date"
  exit 0
fi

mkdir -p "$out_dir"
tmp="$out.tmp.$$"
"${CC:-clang}" -std=c11 -O2 -shared -arch "$arch" -mmacosx-version-min=14.2 -fvisibility=hidden -Wall -Wextra -Werror \
  -install_name @rpath/libstemcaller.dylib -o "$tmp" "$here/StemCaller.c" \
  -framework CoreFoundation -framework Security
mv -f "$tmp" "$out"
echo "built $out"
