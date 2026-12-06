#!/usr/bin/env bash
# Measures beat-grid detection on real songs: splits each song into a temporary library (never the real one), runs
# TempoBench over it, prints a Markdown table and writes native/artifacts/bench/tempo-<date>.json.
#
#   native/tests/tools/tempo-bench.sh [--truth FILE.csv] SONG...
#   native/tests/tools/tempo-bench.sh [--truth FILE.csv] --library DIR      # a library folder already split
#
# --truth is a CSV with a header line: file,bpm,category,note (file name with or without its extension; bpm empty
# when not known). native/tests/tools/TempoBench/corpus.csv is the provisional corpus. The temp library and data
# folder are deleted at the end unless --keep is given (then their paths are printed, and --library DIR reuses them).
#
# Splitting uses the stem-splitter CLI (STEM_SPLITTER, else the one on PATH, else native/artifacts/cli/stem-splitter)
# with the model from native/artifacts/test-data/models (the slow lane's copy) when it exists, else the installed one.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/../.." && pwd)"

truth=""
library=""
keep=0
songs=()
while [[ $# -gt 0 ]]; do
  case "$1" in
    --truth) truth="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"; shift 2 ;;
    --library) library="$2"; shift 2 ;;
    --keep) keep=1; shift ;;
    -h|--help) sed -n '2,14p' "$0"; exit 0 ;;
    *) songs+=("$1"); shift ;;
  esac
done
if [[ -z "$library" && ${#songs[@]} -eq 0 ]]; then
  echo "tempo-bench.sh: give songs to split, or --library DIR." >&2
  exit 2
fi

if [[ -z "$library" ]]; then
  tmp="$(mktemp -d "${TMPDIR:-/tmp}/tempo-bench.XXXXXX")"
  if [[ $keep -eq 0 ]]; then trap 'rm -rf "$tmp"' EXIT; fi
  mkdir -p "$tmp/library" "$tmp/data" "$tmp/out"
  models="$native/artifacts/test-data/models"
  [[ -d "$models" ]] || models="$HOME/Library/Application Support/stem-splitter/models"
  if [[ ! -d "$models" ]]; then
    echo "tempo-bench.sh: no model found (run the slow lane once, or install the model in the app)." >&2
    exit 1
  fi
  ln -s "$models" "$tmp/data/models"
  cli="${STEM_SPLITTER:-$(command -v stem-splitter || true)}"
  cli="${cli:-$native/artifacts/cli/stem-splitter}"
  if [[ ! -x "$cli" ]]; then
    echo "tempo-bench.sh: no stem-splitter CLI (run native/build/install-cli.sh, or set STEM_SPLITTER)." >&2
    exit 1
  fi
  for song in "${songs[@]}"; do
    echo "[tempo-bench] splitting $(basename "$song")" >&2
    if ! STEM_CACHE_DIR="$tmp/library" STEM_DATA_DIR="$tmp/data" "$cli" split "$song" --output-dir "$tmp/out" >"$tmp/split.log" 2>&1; then
      cat "$tmp/split.log" >&2
      exit 1
    fi
    rm -rf "$tmp/out"/*   # only the library copy is measured
  done
  library="$tmp/library"
  if [[ $keep -eq 1 ]]; then echo "[tempo-bench] kept: library $tmp/library, data $tmp/data" >&2; fi
fi

args=(--library "$library")
[[ -n "$truth" ]] && args+=(--truth "$truth")
if ! "$native/dotnet.sh" build "$native/tests/tools/TempoBench/TempoBench.csproj" -c Release -v quiet -nologo >"${TMPDIR:-/tmp}/tempo-bench-build.log" 2>&1; then
  cat "${TMPDIR:-/tmp}/tempo-bench-build.log" >&2
  exit 1
fi
"$native/artifacts/bin/TempoBench/release/TempoBench" "${args[@]}"
