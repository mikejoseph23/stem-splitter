"""Build the golden library: a tiny, deterministic library both versions must read.

    python scripts/make_golden_library.py            # rewrite native/golden/library/
    python scripts/make_golden_library.py --check    # rebuild in a temp folder and compare

Three tracks of synthetic audio, about half a second each, with small chunks so
the ready flags are exercised:

* a complete file track written as format 1 (no ``format``/``kind``/``pinned`` keys),
* a partial file track (format 2, flags ``[T, T, F, T, F]``) with an unknown
  ``meta.json`` key that every writer must preserve,
* a complete ``kind: "capture"`` track, ``pinned``.

``expected.json`` lists each track's TrackInfo, ``kind``/``pinned``/``format``, the
SHA-256 of every ready chunk's int16 samples (planar ``[S][2][start:end]``,
little-endian, ``null`` for a chunk that is not ready) and of the whole
``stems.i16``. Everything uses fixed timestamps and formulas (no random
numbers), so the output is reproducible. No lock files are left behind.

Native tests must copy the library to a temp folder before opening it: opening
touches each track's ``used`` file.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import shutil
import sys
import tempfile
import wave
from pathlib import Path

import numpy as np

REPO = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO))

from stem_splitter.cache import (  # noqa: E402
    KIND_CAPTURE,
    KIND_FILE,
    SAMPLERATE,
    StemCache,
    compute_peaks,
    float_to_int16,
    track_id_for_file,
)

DEFAULT_OUT = REPO / "native" / "golden" / "library"
MODEL = "htdemucs"
SOURCES = ["drums", "bass", "other", "vocals"]
MAX_BYTES = 2 * 1024 * 1024
FIXED_TIME = 1_760_000_000.0  # 2025-10-09T08:53:20Z


def synth_stems(num_samples: int, seed: int) -> np.ndarray:
    """Float32 ``[4, 2, N]``: one distinct tone pair per stem, slightly different per channel."""
    t = np.arange(num_samples, dtype=np.float64) / SAMPLERATE
    out = np.zeros((len(SOURCES), 2, num_samples), dtype=np.float32)
    for k in range(len(SOURCES)):
        f1 = 110.0 * (k + 1) + 7.0 * seed
        f2 = 331.0 * (k + 2) + 3.0 * seed
        envelope = 0.5 + 0.5 * np.sin(2 * math.pi * (1.5 + k) * t)
        for c in range(2):
            tone = np.sin(2 * math.pi * f1 * (1 + 0.01 * c) * t) + 0.5 * np.sin(2 * math.pi * f2 * t)
            out[k, c] = (0.18 * envelope * tone).astype(np.float32)
    return out


def write_source_wav(path: Path, mix_int16: np.ndarray) -> None:
    """16-bit stereo WAV from int16 ``[2, N]``."""
    with wave.open(str(path), "wb") as w:
        w.setnchannels(2)
        w.setsampwidth(2)
        w.setframerate(SAMPLERATE)
        w.writeframes(np.ascontiguousarray(mix_int16.T).astype("<i2").tobytes())


def chunk_sha256(stems_file: Path, num_sources: int, num_samples: int, start: int, end: int) -> str:
    mm = np.memmap(stems_file, dtype="<i2", mode="r", shape=(num_sources, 2, num_samples))
    digest = hashlib.sha256(np.ascontiguousarray(mm[:, :, start:end]).tobytes()).hexdigest()
    del mm
    return digest


def file_sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


# (title, seed, num_samples, chunk_samples, ready flags, kind, pinned, format, extra meta keys)
TRACKS = [
    ("Golden complete", 1, 22050, 5000, [True] * 5, KIND_FILE, False, 1, {}),
    ("Golden partial", 2, 20000, 4000, [True, True, False, True, False], KIND_FILE, False, 2,
     {"x_unknown": {"keep": "me", "n": 7}}),
    ("Golden capture", 3, 24000, 6000, [True] * 4, KIND_CAPTURE, True, 2, {}),
]
CAPTURE_ID = "live7f3a9c1e5b20-" + MODEL


def build(out: Path) -> dict:
    """Write the library into ``out`` (which must not exist) and return ``expected.json``'s content."""
    with tempfile.TemporaryDirectory() as tmp:
        tmp = Path(tmp)
        root = tmp / "library"
        cache = StemCache(root, recent_use_seconds=0)
        expected: dict[str, dict] = {}
        for title, seed, n, chunk, ready, kind, pinned, fmt, extra in TRACKS:
            stems = synth_stems(n, seed)
            mix = np.clip(stems.sum(axis=0), -1.0, 1.0)
            mix16 = float_to_int16(mix)
            src = tmp / f"src-{seed}.wav"
            write_source_wav(src, mix16)
            track_id = CAPTURE_ID if kind == KIND_CAPTURE else track_id_for_file(src, MODEL)
            info = cache.create_track(
                track_id,
                title=title,
                model=MODEL,
                sources=SOURCES,
                num_samples=n,
                source_path=src,
                chunk_samples=chunk,
                kind=kind,
                pinned=pinned,
            )
            cache.write_peaks(track_id, compute_peaks(mix16.astype(np.float32) / 32768.0))
            for i, is_ready in enumerate(ready):
                if is_ready:
                    start, end = cache.chunk_bounds(track_id, i)
                    cache.write_chunk(track_id, i, stems[:, :, start:end])
            cache.release_writer(track_id)
            # Fixed timestamps, and the exact key set each format version has.
            meta_path = root / track_id / "meta.json"
            meta = json.loads(meta_path.read_text(encoding="utf-8"))
            meta["created"] = FIXED_TIME
            meta["last_used"] = FIXED_TIME
            if fmt == 1:
                for key in ("format", "kind", "pinned"):
                    meta.pop(key, None)
            meta.update(extra)
            meta_path.write_text(json.dumps(meta), encoding="utf-8")
            info = cache.info(track_id)
            stems_file = root / track_id / "stems.i16"
            expected[track_id] = {
                "info": info,
                "format": fmt,
                "kind": kind,
                "pinned": pinned,
                "chunk_sha256": [
                    chunk_sha256(stems_file, len(SOURCES), n, *cache.chunk_bounds(track_id, i)) if r else None
                    for i, r in enumerate(ready)
                ],
                "stems_file_sha256": file_sha256(stems_file),
                "source_file": f"source{meta['source_ext']}",
                "source_file_sha256": file_sha256(root / track_id / f"source{meta['source_ext']}"),
            }
        cache.close()
        for lock in root.glob("*/writer.lock"):
            lock.unlink()
        (root / "expected.json").write_text(
            json.dumps({"tracks": dict(sorted(expected.items()))}, indent=2) + "\n", encoding="utf-8"
        )
        total = sum(f.stat().st_size for f in root.rglob("*") if f.is_file())
        if total >= MAX_BYTES:
            raise SystemExit(f"golden library is {total} bytes; the limit is {MAX_BYTES}")
        shutil.copytree(root, out)
    return expected


def tree_hashes(root: Path) -> dict[str, str]:
    return {str(p.relative_to(root)): file_sha256(p) for p in sorted(root.rglob("*")) if p.is_file()}


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--out", type=Path, default=DEFAULT_OUT)
    ap.add_argument("--check", action="store_true", help="rebuild in a temp folder and compare with --out")
    args = ap.parse_args()
    if args.check:
        with tempfile.TemporaryDirectory() as tmp:
            fresh = Path(tmp) / "library"
            build(fresh)
            same = tree_hashes(fresh) == tree_hashes(args.out)
        print("golden library is up to date" if same else "golden library differs from a fresh build")
        return 0 if same else 1
    if args.out.exists():
        if args.out.name != "library":
            raise SystemExit(f"refusing to replace {args.out}: not a folder named 'library'")
        shutil.rmtree(args.out)
    args.out.parent.mkdir(parents=True, exist_ok=True)
    build(args.out)
    size = sum(f.stat().st_size for f in args.out.rglob("*") if f.is_file())
    print(f"wrote {args.out} ({size / 1024:.0f} KiB)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
