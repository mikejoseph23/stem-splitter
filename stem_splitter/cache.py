"""On-disk stem cache.

One folder per track id under the cache root::

    <root>/<track_id>/
        meta.json    title, model, sources, chunk plan, per-chunk ready flags, last-used
        source.<ext> the original file (kept so an interrupted track can resume)
        stems.i16    int16 memmap shaped [S, 2, N] (sources, channels, samples)
        peaks.json   waveform overview of the original mix

Crash safety: a chunk's samples are written and flushed to ``stems.i16`` first.
Only then is its ready flag set, by writing a temp file and renaming it over
``meta.json``. A crash can leave samples without a flag (recomputed on resume)
but never a flag without samples.

This module never imports torch.
"""

from __future__ import annotations

import hashlib
import json
import math
import os
import shutil
import struct
import threading
import time
from pathlib import Path
from typing import Iterator, Optional

import numpy as np

SAMPLERATE = 44100
CHANNELS = 2
DEFAULT_CHUNK_SAMPLES = 10 * SAMPLERATE
DEFAULT_MAX_BYTES = 20 * 1024**3
PEAK_BUCKETS = 2000
ID_HASH_CHARS = 16

_INT16_SCALE = 32767.0
_TOUCH_PERSIST_SECONDS = 60.0


class TrackNotFound(KeyError):
    """The track id is not in the cache."""


class ChunkNotReady(Exception):
    """The requested chunk has not been separated yet."""


class TrackIncomplete(Exception):
    """The operation needs every chunk separated first."""


# ---------------------------------------------------------------- ids and math


def make_track_id(sha256_hex: str, model: str) -> str:
    """Track id from a full SHA-256 hex digest: first 16 hex chars plus ``-<model>``."""
    return f"{sha256_hex[:ID_HASH_CHARS]}-{model}"


def track_id_for_file(path: str | os.PathLike, model: str) -> str:
    """Track id for the bytes of ``path`` (streamed, so large files are fine)."""
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            digest.update(block)
    return make_track_id(digest.hexdigest(), model)


def float_to_int16(x: np.ndarray) -> np.ndarray:
    """Float audio in [-1, 1] to int16. Out-of-range samples are clamped."""
    scaled = np.clip(x, -1.0, 1.0) * _INT16_SCALE
    return np.rint(scaled).astype(np.int16)


def int16_to_float(x: np.ndarray) -> np.ndarray:
    """int16 audio back to float32 in [-1, 1]."""
    return (x.astype(np.float32) / np.float32(_INT16_SCALE)).astype(np.float32, copy=False)


def compute_peaks(wav: np.ndarray, buckets: int = PEAK_BUCKETS) -> dict:
    """Min and max of the mix (channel mean) in ``buckets`` equal slices.

    ``wav`` is float32 ``[channels, N]``. A track shorter than ``buckets``
    samples gets one bucket per sample instead, so no bucket is empty.
    """
    wav = np.asarray(wav, dtype=np.float32)
    mix = wav.mean(axis=0) if wav.ndim == 2 else wav
    n = mix.shape[0]
    count = min(buckets, n)
    if count <= 0:
        return {"buckets": 0, "min": [], "max": []}
    edges = np.linspace(0, n, count + 1).astype(np.int64)
    starts = edges[:-1]
    mins = np.minimum.reduceat(mix, starts)
    maxs = np.maximum.reduceat(mix, starts)
    return {
        "buckets": int(count),
        "min": [round(float(v), 4) for v in mins],
        "max": [round(float(v), 4) for v in maxs],
    }


def default_cache_root() -> Path:
    env = os.environ.get("STEM_CACHE_DIR")
    if env:
        return Path(env).expanduser()
    return Path.home() / "Library" / "Caches" / "stem-splitter"


def _write_json_atomic(path: Path, data: dict) -> None:
    tmp = path.with_name(path.name + ".tmp")
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(data, f)
        f.flush()
        os.fsync(f.fileno())
    os.replace(tmp, path)


# ----------------------------------------------------------------------- cache


class StemCache:
    """Disk cache of separated stems. Safe to share between threads."""

    def __init__(
        self,
        root: str | os.PathLike | None = None,
        max_bytes: int = DEFAULT_MAX_BYTES,
    ):
        self.root = Path(root).expanduser() if root is not None else default_cache_root()
        self.max_bytes = max_bytes
        self.root.mkdir(parents=True, exist_ok=True)
        self._lock = threading.RLock()
        self._meta: dict[str, dict] = {}
        self._persisted_used: dict[str, float] = {}
        self._scan()

    # -- discovery

    def _scan(self) -> None:
        for d in self.root.iterdir():
            meta_path = d / "meta.json"
            if not d.is_dir() or not meta_path.is_file():
                continue
            try:
                meta = json.loads(meta_path.read_text(encoding="utf-8"))
                if meta["id"] != d.name or not (d / "stems.i16").is_file():
                    continue
            except (OSError, ValueError, KeyError):
                continue
            self._meta[d.name] = meta
            self._persisted_used[d.name] = meta.get("last_used", 0.0)

    def _dir(self, track_id: str) -> Path:
        return self.root / track_id

    def _get(self, track_id: str) -> dict:
        meta = self._meta.get(track_id)
        if meta is None:
            raise TrackNotFound(track_id)
        return meta

    def _save(self, track_id: str) -> None:
        _write_json_atomic(self._dir(track_id) / "meta.json", self._meta[track_id])
        self._persisted_used[track_id] = self._meta[track_id]["last_used"]

    def has(self, track_id: str) -> bool:
        with self._lock:
            return track_id in self._meta

    # -- creation and info

    def create_track(
        self,
        track_id: str,
        *,
        title: str,
        model: str,
        sources: list[str],
        num_samples: int,
        source_path: str | os.PathLike,
        chunk_samples: int = DEFAULT_CHUNK_SAMPLES,
        samplerate: int = SAMPLERATE,
        channels: int = CHANNELS,
    ) -> dict:
        """Register a new track (or return the existing one) and return its TrackInfo.

        Copies the source file into the track folder and pre-allocates
        ``stems.i16``. ``meta.json`` is written last, so a half-created folder is
        invisible to ``_scan``.
        """
        if num_samples <= 0:
            raise ValueError("cannot cache an empty track")
        if chunk_samples <= 0:
            raise ValueError("chunk_samples must be positive")
        with self._lock:
            if track_id in self._meta:
                return self.info(track_id)
            d = self._dir(track_id)
            if d.exists():
                shutil.rmtree(d)  # leftover from an interrupted create
            d.mkdir(parents=True)
            try:
                ext = Path(source_path).suffix.lower() or ".bin"
                tmp_src = d / f"source{ext}.tmp"
                shutil.copyfile(source_path, tmp_src)
                os.replace(tmp_src, d / f"source{ext}")
                with open(d / "stems.i16", "wb") as f:
                    f.truncate(len(sources) * channels * num_samples * 2)
                num_chunks = math.ceil(num_samples / chunk_samples)
                now = time.time()
                meta = {
                    "id": track_id,
                    "title": title,
                    "model": model,
                    "sources": list(sources),
                    "samplerate": samplerate,
                    "channels": channels,
                    "num_samples": int(num_samples),
                    "chunk_samples": int(chunk_samples),
                    "num_chunks": num_chunks,
                    "chunks_ready": [False] * num_chunks,
                    "source_ext": ext,
                    "created": now,
                    "last_used": now,
                }
                self._meta[track_id] = meta
                self._save(track_id)
            except BaseException:
                self._meta.pop(track_id, None)
                shutil.rmtree(d, ignore_errors=True)
                raise
            return self.info(track_id)

    def info(self, track_id: str) -> dict:
        """TrackInfo dict exactly as in the HTTP contract."""
        with self._lock:
            m = self._get(track_id)
            ready = list(m["chunks_ready"])
            return {
                "id": m["id"],
                "title": m["title"],
                "model": m["model"],
                "sources": list(m["sources"]),
                "samplerate": m["samplerate"],
                "channels": m["channels"],
                "num_samples": m["num_samples"],
                "duration": m["num_samples"] / m["samplerate"],
                "chunk_samples": m["chunk_samples"],
                "num_chunks": m["num_chunks"],
                "chunks_ready": ready,
                "complete": all(ready),
            }

    def list_tracks(self) -> list[dict]:
        """TrackInfo for every cached track, most recently used first."""
        with self._lock:
            ids = sorted(self._meta, key=lambda t: self._meta[t]["last_used"], reverse=True)
            return [self.info(t) for t in ids]

    def touch(self, track_id: str) -> None:
        """Mark the track as just used. Persisted at most once a minute."""
        with self._lock:
            meta = self._get(track_id)
            now = time.time()
            meta["last_used"] = now
            if now - self._persisted_used.get(track_id, 0.0) >= _TOUCH_PERSIST_SECONDS:
                self._save(track_id)

    def source_path(self, track_id: str) -> Path:
        with self._lock:
            m = self._get(track_id)
            return self._dir(track_id) / f"source{m['source_ext']}"

    def is_complete(self, track_id: str) -> bool:
        with self._lock:
            return all(self._get(track_id)["chunks_ready"])

    def missing_chunks(self, track_id: str) -> list[int]:
        with self._lock:
            return [i for i, r in enumerate(self._get(track_id)["chunks_ready"]) if not r]

    def chunk_bounds(self, track_id: str, index: int) -> tuple[int, int]:
        with self._lock:
            m = self._get(track_id)
        if not 0 <= index < m["num_chunks"]:
            raise IndexError(f"chunk {index} out of range for {track_id}")
        start = index * m["chunk_samples"]
        return start, min(start + m["chunk_samples"], m["num_samples"])

    # -- stems

    def _memmap(self, track_id: str, mode: str) -> np.memmap:
        m = self._get(track_id)
        return np.memmap(
            self._dir(track_id) / "stems.i16",
            dtype=np.int16,
            mode=mode,
            shape=(len(m["sources"]), m["channels"], m["num_samples"]),
        )

    def write_chunk(self, track_id: str, index: int, stems: np.ndarray) -> None:
        """Commit one chunk: samples first, flush, then the ready flag.

        ``stems`` is float32 ``[S, channels, n]`` with ``n`` equal to the chunk's
        length. Clamped to [-1, 1] on the way to int16.
        """
        with self._lock:
            m = self._get(track_id)
            start, end = self.chunk_bounds(track_id, index)
            expected = (len(m["sources"]), m["channels"], end - start)
            if tuple(stems.shape) != expected:
                raise ValueError(f"chunk {index}: expected shape {expected}, got {tuple(stems.shape)}")
            data = float_to_int16(stems)
            mm = self._memmap(track_id, "r+")
            mm[:, :, start:end] = data
            mm.flush()
            del mm
            m["chunks_ready"][index] = True
            m["last_used"] = time.time()
            try:
                self._save(track_id)
            except BaseException:
                m["chunks_ready"][index] = False
                raise

    def read_chunk(self, track_id: str, index: int) -> np.ndarray:
        """Float32 ``[S, channels, n]`` samples of a separated chunk."""
        with self._lock:
            m = self._get(track_id)
            if not 0 <= index < m["num_chunks"]:
                raise IndexError(f"chunk {index} out of range for {track_id}")
            if not m["chunks_ready"][index]:
                raise ChunkNotReady(f"{track_id} chunk {index}")
            start, end = self.chunk_bounds(track_id, index)
            mm = self._memmap(track_id, "r")
            out = int16_to_float(np.asarray(mm[:, :, start:end]))
            del mm
            self.touch(track_id)
            return out

    # -- peaks

    def write_peaks(self, track_id: str, peaks: dict) -> None:
        with self._lock:
            self._get(track_id)
            _write_json_atomic(self._dir(track_id) / "peaks.json", peaks)

    def has_peaks(self, track_id: str) -> bool:
        with self._lock:
            self._get(track_id)
            return (self._dir(track_id) / "peaks.json").is_file()

    def read_peaks(self, track_id: str) -> dict:
        with self._lock:
            self._get(track_id)
            path = self._dir(track_id) / "peaks.json"
        if not path.is_file():
            raise FileNotFoundError(f"no peaks for {track_id}")
        return json.loads(path.read_text(encoding="utf-8"))

    # -- WAV export

    def _stem_index(self, track_id: str, stem: str) -> int:
        m = self._get(track_id)
        try:
            return m["sources"].index(stem)
        except ValueError:
            raise KeyError(f"{track_id} has no stem {stem!r}") from None

    def stem_wav_size(self, track_id: str, stem: str) -> int:
        """Byte length of the WAV that ``iter_stem_wav`` yields (for Content-Length)."""
        with self._lock:
            self._stem_index(track_id, stem)
            m = self._get(track_id)
            return 44 + m["num_samples"] * m["channels"] * 2

    def iter_stem_wav(
        self, track_id: str, stem: str, block_samples: int = 1 << 18
    ) -> Iterator[bytes]:
        """Yield a 16-bit PCM WAV of one full stem, straight from the memmap.

        Raises ``TrackIncomplete`` before yielding anything unless every chunk is
        ready. Memory use is one block, not the whole stem.
        """
        with self._lock:
            idx = self._stem_index(track_id, stem)
            m = self._get(track_id)
            if not all(m["chunks_ready"]):
                raise TrackIncomplete(track_id)
            channels, n, rate = m["channels"], m["num_samples"], m["samplerate"]
            mm = self._memmap(track_id, "r")
        data_bytes = n * channels * 2
        header = (
            b"RIFF" + struct.pack("<I", 36 + data_bytes) + b"WAVE"
            + b"fmt " + struct.pack("<IHHIIHH", 16, 1, channels, rate, rate * channels * 2, channels * 2, 16)
            + b"data" + struct.pack("<I", data_bytes)
        )
        yield header
        for start in range(0, n, block_samples):
            block = np.asarray(mm[idx, :, start : start + block_samples])
            yield np.ascontiguousarray(block.T).astype("<i2", copy=False).tobytes()
        del mm

    def export_stem_wav(
        self, track_id: str, stem: str, dest: str | os.PathLike
    ) -> Path:
        """Write one full stem of a completed track to ``dest`` as a WAV file."""
        dest = Path(dest)
        tmp = dest.with_name(dest.name + ".tmp")
        try:
            with open(tmp, "wb") as f:
                for block in self.iter_stem_wav(track_id, stem):
                    f.write(block)
            os.replace(tmp, dest)
        finally:
            tmp.unlink(missing_ok=True)
        return dest

    # -- removal and eviction

    def delete(self, track_id: str) -> None:
        with self._lock:
            self._get(track_id)
            del self._meta[track_id]
            self._persisted_used.pop(track_id, None)
            shutil.rmtree(self._dir(track_id), ignore_errors=True)

    def track_bytes(self, track_id: str) -> int:
        d = self._dir(track_id)
        total = 0
        for f in d.iterdir():
            try:
                total += f.stat().st_size
            except OSError:
                pass
        return total

    def total_bytes(self) -> int:
        with self._lock:
            return sum(self.track_bytes(t) for t in self._meta)

    def evict(self, protect: Optional[set[str] | frozenset[str] | list[str]] = None) -> list[str]:
        """Delete least recently used tracks until the cache fits ``max_bytes``.

        Tracks in ``protect`` (the active track, anything still being separated)
        are never removed, even if that leaves the cache over its cap. Returns
        the ids removed, oldest first.
        """
        protected = set(protect or ())
        removed: list[str] = []
        with self._lock:
            sizes = {t: self.track_bytes(t) for t in self._meta}
            total = sum(sizes.values())
            for t in sorted(self._meta, key=lambda t: self._meta[t]["last_used"]):
                if total <= self.max_bytes:
                    break
                if t in protected:
                    continue
                total -= sizes[t]
                self.delete(t)
                removed.append(t)
        return removed
