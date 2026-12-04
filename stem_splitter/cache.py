"""On-disk stem cache.

One folder per track id under the cache root::

    <root>/<track_id>/
        meta.json    title, model, sources, chunk plan, per-chunk ready flags
        source.<ext> the original file (kept so an interrupted track can resume)
        stems.i16    int16 memmap shaped [S, 2, N] (sources, channels, samples)
        peaks.json   waveform overview of the original mix
        used         empty file; its modification time is the last-used time
        writer.lock  present while one process is separating the track

The on-disk contract, shared with the native app, is ``docs/library-format.md``.

Crash safety: a chunk's samples are written and flushed to ``stems.i16`` first.
Only then is its ready flag set, by writing a temp file and renaming it over
``meta.json``. A crash can leave samples without a flag (recomputed on resume)
but never a flag without samples.

Several processes may share one root. Only the process holding a track's
``writer.lock`` replaces its ``meta.json``; everyone else re-reads it.

This module never imports torch.
"""

from __future__ import annotations

import atexit
import hashlib
import json
import math
import os
import secrets
import shutil
import struct
import sys
import threading
import time
import weakref
from pathlib import Path
from typing import Iterator, Optional

import numpy as np

SAMPLERATE = 44100
CHANNELS = 2
DEFAULT_CHUNK_SAMPLES = 10 * SAMPLERATE
DEFAULT_MAX_BYTES = 20 * 1024**3
PEAK_BUCKETS = 2000
ID_HASH_CHARS = 16

FORMAT_VERSION = 2  # written into new tracks; 1 (key absent) and 2 are both readable
KIND_FILE = "file"
KIND_CAPTURE = "capture"

META_FILE = "meta.json"
STEMS_FILE = "stems.i16"
PEAKS_FILE = "peaks.json"
USED_FILE = "used"
LOCK_FILE = "writer.lock"

LOCK_APP = "stem-splitter-python"
LOCK_REFRESH_SECONDS = 10.0  # a holder refreshes at least this often (we use half)
LOCK_STALE_SECONDS = 60.0  # a lock not refreshed for this long may be taken over
RECENT_USE_SECONDS = 300.0  # eviction spares tracks used this recently
_CREATE_WAIT_SECONDS = 5.0  # a folder with no lock and no meta.json this young is a create in flight

_INT16_SCALE = 32767.0


class TrackNotFound(KeyError):
    """The track id is not in the cache."""


class ChunkNotReady(Exception):
    """The requested chunk has not been separated yet."""


class TrackIncomplete(Exception):
    """The operation needs every chunk separated first."""


class WriterLockHeld(Exception):
    """Another process holds this track's writer lock."""


class WriterLockLost(Exception):
    """This process held the track's writer lock but no longer does."""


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
    """The library root: ``STEM_CACHE_DIR``, else the per-OS default."""
    env = os.environ.get("STEM_CACHE_DIR")
    if env:
        return Path(env).expanduser()
    if sys.platform == "darwin":
        return Path.home() / "Library" / "Caches" / "stem-splitter"
    if sys.platform.startswith("win"):
        base = os.environ.get("LOCALAPPDATA")
        base_path = Path(base) if base else Path.home() / "AppData" / "Local"
        return base_path / "stem-splitter" / "cache"
    xdg = os.environ.get("XDG_CACHE_HOME")
    base_path = Path(xdg).expanduser() if xdg else Path.home() / ".cache"
    return base_path / "stem-splitter"


def fit_length(wav: np.ndarray, num_samples: int) -> np.ndarray:
    """Trim or zero-pad a decoded ``[channels, N]`` array to ``num_samples``.

    A track resumed from its stored source is decoded again; if that decode is
    a few samples off the original length (a different ffmpeg build), the
    stored track length wins.
    """
    n = wav.shape[1]
    if n == num_samples:
        return wav
    if n > num_samples:
        return np.ascontiguousarray(wav[:, :num_samples])
    pad = np.zeros((wav.shape[0], num_samples - n), dtype=wav.dtype)
    return np.concatenate([wav, pad], axis=1)


def _write_json_atomic(path: Path, data: dict) -> None:
    tmp = path.with_name(f"{path.name}.{os.getpid()}.{secrets.token_hex(4)}.tmp")
    try:
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(data, f)
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, path)
    finally:
        tmp.unlink(missing_ok=True)


def _file_sig(st: os.stat_result) -> tuple[int, int, int]:
    return (st.st_mtime_ns, st.st_size, st.st_ino)


# Locks still held at interpreter exit are released so a restart does not have
# to wait for them to go stale.
_live_caches: "weakref.WeakSet[StemCache]" = weakref.WeakSet()


@atexit.register
def _release_all_locks() -> None:
    for cache in list(_live_caches):
        try:
            cache.close()
        except Exception:
            pass


def _heartbeat_loop(ref: "weakref.ref[StemCache]", stop: threading.Event, period: float) -> None:
    while not stop.wait(period):
        cache = ref()
        if cache is None:
            return
        try:
            if not cache._heartbeat():
                return
        except Exception:
            pass
        del cache


# ----------------------------------------------------------------------- cache


class StemCache:
    """Disk cache of separated stems. Safe to share between threads and processes."""

    def __init__(
        self,
        root: str | os.PathLike | None = None,
        max_bytes: int = DEFAULT_MAX_BYTES,
        *,
        recent_use_seconds: float = RECENT_USE_SECONDS,
        lock_stale_seconds: float = LOCK_STALE_SECONDS,
        lock_heartbeat_seconds: float = LOCK_REFRESH_SECONDS / 2,
    ):
        self.root = Path(root).expanduser() if root is not None else default_cache_root()
        self.max_bytes = max_bytes
        self.recent_use_seconds = recent_use_seconds
        self.lock_stale_seconds = lock_stale_seconds
        self.lock_heartbeat_seconds = lock_heartbeat_seconds
        self.root.mkdir(parents=True, exist_ok=True)
        self._lock = threading.RLock()
        self._meta: dict[str, dict] = {}
        self._sigs: dict[str, tuple] = {}  # meta.json signature when last read or written
        self._held: dict[str, tuple[int, int]] = {}  # track id -> (dev, inode) of our lock file
        self._hb_stop: Optional[threading.Event] = None
        self._hb_thread: Optional[threading.Thread] = None
        _live_caches.add(self)
        self._rescan()

    # -- discovery

    def _dir(self, track_id: str) -> Path:
        return self.root / track_id

    def _load_meta(self, track_id: str) -> Optional[tuple[dict, tuple]]:
        """Read a track's ``meta.json`` from disk; None if it is not a usable track."""
        d = self._dir(track_id)
        meta_path = d / META_FILE
        try:
            st = meta_path.stat()
            meta = json.loads(meta_path.read_text(encoding="utf-8"))
            if meta["id"] != track_id or not (d / STEMS_FILE).is_file():
                return None
        except (OSError, ValueError, KeyError, TypeError):
            return None
        return meta, _file_sig(st)

    def _rescan(self) -> None:
        """Pick up tracks other processes created or deleted, and refresh the rest."""
        with self._lock:
            found: set[str] = set()
            try:
                entries = list(self.root.iterdir())
            except OSError:
                entries = []
            for d in entries:
                if d.name.startswith(".") or not d.is_dir():
                    continue
                try:
                    self._get(d.name)
                    found.add(d.name)
                except TrackNotFound:
                    pass
            for gone in set(self._meta) - found:
                self._forget(gone)

    def _forget(self, track_id: str) -> None:
        self._meta.pop(track_id, None)
        self._sigs.pop(track_id, None)
        self._held.pop(track_id, None)

    def _get(self, track_id: str) -> dict:
        """The track's meta. Re-read from disk unless this process is the writer."""
        with self._lock:
            meta = self._meta.get(track_id)
            if meta is not None and track_id in self._held:
                return meta
            loaded = self._load_meta(track_id)
            if loaded is None:
                self._forget(track_id)
                raise TrackNotFound(track_id)
            fresh, sig = loaded
            if meta is None or self._sigs.get(track_id) != sig:
                self._meta[track_id] = meta = fresh
                self._sigs[track_id] = sig
            return meta

    def _save(self, track_id: str) -> None:
        """Replace ``meta.json``. Only the writer-lock holder may."""
        self._assert_held(track_id)
        path = self._dir(track_id) / META_FILE
        _write_json_atomic(path, self._meta[track_id])
        try:
            self._sigs[track_id] = _file_sig(path.stat())
        except OSError:
            self._sigs.pop(track_id, None)

    def has(self, track_id: str) -> bool:
        try:
            self._get(track_id)
            return True
        except TrackNotFound:
            return False

    # -- writer lock

    def _lock_path(self, track_id: str) -> Path:
        return self._dir(track_id) / LOCK_FILE

    def lock_state(self, track_id: str) -> str:
        """``"none"``, ``"mine"``, ``"other"`` (live, someone else's) or ``"stale"``."""
        with self._lock:
            path = self._lock_path(track_id)
            try:
                st = path.stat()
            except OSError:
                return "none"
            if track_id in self._held and self._held[track_id] == (st.st_dev, st.st_ino):
                return "mine"
            if time.time() - st.st_mtime > self.lock_stale_seconds:
                return "stale"
            return "other"

    def holds_writer(self, track_id: str) -> bool:
        with self._lock:
            return track_id in self._held and self.lock_state(track_id) == "mine"

    def _create_lock(self, track_id: str) -> bool:
        """Exclusive-create ``writer.lock``, taking over a stale one. True if we hold it."""
        path = self._lock_path(track_id)
        for _ in range(3):
            try:
                fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o644)
            except FileExistsError:
                if not self._take_over_stale(path):
                    return False
                continue
            try:
                body = {"pid": os.getpid(), "app": LOCK_APP, "started": time.time()}
                os.write(fd, json.dumps(body).encode("utf-8"))
            finally:
                os.close(fd)
            st = path.stat()
            self._held[track_id] = (st.st_dev, st.st_ino)
            return True
        return False

    def _take_over_stale(self, path: Path) -> bool:
        """Remove ``path`` if it is stale. True when the caller should retry creating it."""
        try:
            st = path.stat()
        except FileNotFoundError:
            return True  # it just went away
        if time.time() - st.st_mtime <= self.lock_stale_seconds:
            return False
        # Rename first: of several processes taking over, only one rename succeeds.
        grave = path.with_name(f"{path.name}.stale.{os.getpid()}.{secrets.token_hex(4)}")
        try:
            os.rename(path, grave)
        except FileNotFoundError:
            return True
        try:
            if time.time() - grave.stat().st_mtime <= self.lock_stale_seconds:
                # We raced a fresh lock and moved it. Put it back if the name is free.
                try:
                    os.link(grave, path)
                except FileExistsError:
                    pass
                return False
        finally:
            grave.unlink(missing_ok=True)
        return True

    def acquire_writer(self, track_id: str) -> bool:
        """Become the track's writer. False if another process holds a live lock.

        Re-entrant for this cache. Taking over (or taking a free lock) re-reads
        ``meta.json`` first, since the previous holder may have committed flags.
        Raises ``TrackNotFound`` for an unknown track.
        """
        with self._lock:
            self._get(track_id)
            if track_id in self._held:
                if self.lock_state(track_id) == "mine":
                    return True
                self._held.pop(track_id, None)
            if not self._create_lock(track_id):
                return False
            loaded = self._load_meta(track_id)
            if loaded is None:
                self._release_locked(track_id)
                self._forget(track_id)
                raise TrackNotFound(track_id)
            self._meta[track_id], self._sigs[track_id] = loaded
            self._start_heartbeat()
            return True

    def release_writer(self, track_id: str) -> None:
        """Give the lock up (no-op if this cache does not hold it)."""
        with self._lock:
            self._release_locked(track_id)

    def _release_locked(self, track_id: str) -> None:
        held = self._held.pop(track_id, None)
        if held is None:
            return
        path = self._lock_path(track_id)
        try:
            st = path.stat()
            if (st.st_dev, st.st_ino) == held:  # never remove someone else's lock
                path.unlink()
        except OSError:
            pass

    def _assert_held(self, track_id: str) -> None:
        """Raise ``WriterLockLost`` unless our lock file is still ours; refresh it."""
        with self._lock:
            held = self._held.get(track_id)
            path = self._lock_path(track_id)
            try:
                st = path.stat()
            except OSError:
                st = None
            if held is None or st is None or (st.st_dev, st.st_ino) != held:
                self._held.pop(track_id, None)
                raise WriterLockLost(track_id)
            try:
                os.utime(path, None)
            except OSError:
                pass

    def _start_heartbeat(self) -> None:
        if self._hb_thread is not None and self._hb_thread.is_alive():
            return
        self._hb_stop = threading.Event()
        self._hb_thread = threading.Thread(
            target=_heartbeat_loop,
            args=(weakref.ref(self), self._hb_stop, self.lock_heartbeat_seconds),
            name="stem-lock-heartbeat",
            daemon=True,
        )
        self._hb_thread.start()

    def _heartbeat(self) -> bool:
        """Refresh every held lock. False once nothing is held (the thread then exits)."""
        with self._lock:
            for track_id in list(self._held):
                try:
                    self._assert_held(track_id)
                except WriterLockLost:
                    pass
            if not self._held:
                self._hb_thread = None
                return False
            return True

    def close(self) -> None:
        """Release every writer lock and stop the heartbeat."""
        with self._lock:
            for track_id in list(self._held):
                self._release_locked(track_id)
            if self._hb_stop is not None:
                self._hb_stop.set()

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
        kind: str = KIND_FILE,
        pinned: bool = False,
    ) -> dict:
        """Register a new track (or return the existing one) and return its TrackInfo.

        Copies the source file into the track folder and pre-allocates
        ``stems.i16``. ``meta.json`` is written last, so a half-created folder is
        invisible to a scan. A newly created track leaves this cache holding its
        writer lock (``release_writer`` gives it up).
        """
        if num_samples <= 0:
            raise ValueError("cannot cache an empty track")
        if chunk_samples <= 0:
            raise ValueError("chunk_samples must be positive")
        with self._lock:
            if self.has(track_id):
                return self.info(track_id)
            d = self._dir(track_id)
            try:
                d.mkdir(parents=True)
            except FileExistsError:
                if self._await_foreign_create(track_id):
                    return self.info(track_id)
                shutil.rmtree(d, ignore_errors=True)  # leftover from an interrupted create
                d.mkdir(parents=True)
            try:
                if not self._create_lock(track_id):
                    raise WriterLockHeld(track_id)
                ext = Path(source_path).suffix.lower() or ".bin"
                tmp_src = d / f"source{ext}.tmp"
                shutil.copyfile(source_path, tmp_src)
                os.replace(tmp_src, d / f"source{ext}")
                with open(d / STEMS_FILE, "wb") as f:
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
                    "format": FORMAT_VERSION,
                    "kind": kind,
                    "pinned": bool(pinned),
                }
                self._meta[track_id] = meta
                self._write_used(track_id)
                self._save(track_id)
                self._start_heartbeat()
            except BaseException:
                self._release_locked(track_id)
                self._forget(track_id)
                shutil.rmtree(d, ignore_errors=True)
                raise
            return self.info(track_id)

    def _await_foreign_create(self, track_id: str) -> bool:
        """The folder exists with no readable meta. Wait for a creator that is still at it.

        True once ``meta.json`` appears. False when no live creator is evident
        (no lock and the folder is not brand new, or the lock is stale).
        """
        d = self._dir(track_id)
        deadline = time.time() + self.lock_stale_seconds
        while time.time() < deadline:
            if self._load_meta(track_id) is not None:
                return True
            state = self.lock_state(track_id)
            if state == "stale":
                return False
            if state == "none":
                try:
                    young = time.time() - d.stat().st_mtime < _CREATE_WAIT_SECONDS
                except OSError:
                    return False
                if not young:
                    return False
            time.sleep(0.05)
        return False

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

    def track_meta(self, track_id: str) -> dict:
        """A copy of the raw ``meta.json`` (including ``kind``, ``pinned`` and unknown keys)."""
        with self._lock:
            return json.loads(json.dumps(self._get(track_id)))

    def is_pinned(self, track_id: str) -> bool:
        return self.track_meta(track_id).get("pinned") is True

    def _used_time(self, track_id: str) -> float:
        """Last-used time: the ``used`` file's mtime, else ``last_used`` from ``meta.json``."""
        try:
            return (self._dir(track_id) / USED_FILE).stat().st_mtime
        except OSError:
            return float(self._meta.get(track_id, {}).get("last_used", 0.0))

    def list_tracks(self) -> list[dict]:
        """TrackInfo for every cached track, most recently used first."""
        with self._lock:
            self._rescan()
            ids = sorted(self._meta, key=self._used_time, reverse=True)
            return [self.info(t) for t in ids]

    def _write_used(self, track_id: str) -> None:
        path = self._dir(track_id) / USED_FILE
        try:
            os.utime(path, None)
        except FileNotFoundError:
            try:
                path.touch()
            except OSError:
                pass
        except OSError:
            pass

    def touch(self, track_id: str) -> None:
        """Mark the track as just used (the ``used`` file's mtime; ``meta.json`` is not written)."""
        with self._lock:
            self._get(track_id)
            self._write_used(track_id)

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

        Needs the track's writer lock; it is taken here if this cache does not
        hold it yet (``WriterLockHeld`` if another process does) and given up
        when the last chunk is committed. ``WriterLockLost`` means a stale
        takeover happened underneath us and nothing was flagged.
        """
        with self._lock:
            self._get(track_id)
            if not self.acquire_writer(track_id):
                raise WriterLockHeld(track_id)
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
            if all(m["chunks_ready"]):
                self._release_locked(track_id)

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
            self._forget(track_id)  # drops our lock record; the folder goes with the file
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

    def _evictable(self, track_id: str, now: float) -> bool:
        """Not pinned, no live writer, not used within ``recent_use_seconds``."""
        if self._meta[track_id].get("pinned") is True:
            return False
        if self.lock_state(track_id) in ("mine", "other"):
            return False
        return now - self._used_time(track_id) >= self.recent_use_seconds

    def evict(self, protect: Optional[set[str] | frozenset[str] | list[str]] = None) -> list[str]:
        """Delete least recently used tracks until the cache fits ``max_bytes``.

        Tracks in ``protect`` (the active track, anything still being separated)
        are never removed, nor is a pinned track, one with a live writer lock or
        one used within ``recent_use_seconds``, even if that leaves the cache
        over its cap. Returns the ids removed, oldest first.
        """
        protected = set(protect or ())
        removed: list[str] = []
        with self._lock:
            self._rescan()
            now = time.time()
            sizes = {t: self.track_bytes(t) for t in self._meta}
            total = sum(sizes.values())
            for t in sorted(self._meta, key=self._used_time):
                if total <= self.max_bytes:
                    break
                if t in protected or not self._evictable(t, now):
                    continue
                total -= sizes[t]
                self.delete(t)
                removed.append(t)
        return removed
