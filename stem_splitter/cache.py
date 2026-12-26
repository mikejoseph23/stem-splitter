"""On-disk stem cache.

One folder per track id under the cache root::

    <root>/<track_id>/
        meta.json    title, model, sources, chunk plan, per-chunk ready flags
        source.<ext> the original file (kept so an interrupted track can resume)
        stems.i16    int16 samples shaped [S, 2, N] (sources, channels, samples)
        peaks.json   waveform overview of the original mix
        used         empty file; its modification time is the last-used time
        writer.lock  present while one process is separating the track

In a format 3 library (``STEM_LIBRARY_DIR``) the song folders are in ``<root>/songs/`` and
``library.json`` says who may write. A song may then also have ``song.json``, ``keep``,
``deleted``, added parts and saved versions (``library.py``), and it may be there without
being split: a folder without ``meta.json`` is never a leftover to delete.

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

from stem_splitter import library as lib
from stem_splitter.library import FORMAT_VERSION, LOCK_FILE, LOCK_STALE_SECONDS, META_FILE, STEMS_FILE

SAMPLERATE = 44100
CHANNELS = 2
DEFAULT_CHUNK_SAMPLES = 10 * SAMPLERATE
DEFAULT_MAX_BYTES = 20 * 1024**3
PEAK_BUCKETS = 2000
ID_HASH_CHARS = 16

KIND_FILE = "file"
KIND_CAPTURE = "capture"

PEAKS_FILE = "peaks.json"
USED_FILE = "used"

LOCK_APP = "stem-splitter-python"
LOCK_REFRESH_SECONDS = 10.0  # a holder refreshes at least this often (we use half)
RECENT_USE_SECONDS = 300.0  # eviction spares tracks used this recently
_CREATE_WAIT_SECONDS = 5.0  # a plain folder with no lock, song.json or meta.json this young is a create in flight
DELETE_GRACE_SECONDS = 3.0  # how long a deleted song's folder stays in a format 3 library, so every app can let go
_DELETE_RETRY_SECONDS = 30.0
_ADD_WAIT_SECONDS = 10.0  # adding a deleted song waits this long before finishing the deletion itself
_LEFTOVER_SECONDS = 24 * 3600.0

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


class LibraryUnavailable(Exception):
    """The library, or one song in it, may not be used as asked; the message says why."""


_REFUSALS = {
    "read_only": "A newer app has updated the song library, so this version can open songs but not change anything. Update Stem Splitter.",
    "too_new": "A newer app has updated the song library, and this version can't open it. Update Stem Splitter.",
    "damaged": "The song library can't be read because its library.json is damaged or can't be opened.",
}
_NEWER_SONG = "This song was made by a newer version of Stem Splitter. It can be played, but not changed. Update Stem Splitter."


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


def default_library() -> tuple[Path, bool]:
    """The library root, and whether it is a format 3 library.

    ``STEM_CACHE_DIR`` (a plain folder of songs) wins over ``STEM_LIBRARY_DIR`` (a format 3
    library), because tests set it to stay away from the real one. With only ``STEM_DATA_DIR``: a plain
    folder there, as in the app. Without any of them: the older
    folder until the person shares the songs in the app, and after that the shared library's
    usual folder, or still the older one while it holds more split songs. Only the app turns
    sharing on and moves songs, so until it has run they are all still in the older one.
    """
    if os.environ.get("STEM_CACHE_DIR"):
        return default_cache_root(), False
    if os.environ.get("STEM_LIBRARY_DIR"):
        return Path(os.environ["STEM_LIBRARY_DIR"]).expanduser(), True
    if os.environ.get("STEM_DATA_DIR"):  # an experiment with the app: its own library, not the real one
        return Path(os.environ["STEM_DATA_DIR"]).expanduser() / "library", False
    shared, older = default_shared_root(), default_cache_root()
    shared_songs = _split_songs(shared / lib.SONGS_FOLDER)
    # A split song there means sharing as well as the file does: only this program writes one, and only once it is on.
    sharing = shared_songs > 0 or (shared / lib.SHARING_FILE).is_file()
    if not sharing or _split_songs(older) > shared_songs:
        return older, False
    return shared, True


def _split_songs(folder: Path) -> int:
    try:
        return sum(lib.is_song_id(f.name) and not (f / lib.DELETED_FILE).exists() and lib.usable_meta(f)[0] is not None
                   for f in folder.iterdir())
    except OSError:
        return 0


def default_shared_root() -> Path:
    """The shared library's usual folder on this OS (``docs/library-format.md``)."""
    if sys.platform == "darwin":
        return Path.home() / "Music" / "Shared Song Library"
    if sys.platform.startswith("win"):
        base = os.environ.get("LOCALAPPDATA")
        return (Path(base) if base else Path.home() / "AppData" / "Local") / "Shared Song Library"
    xdg = Path(os.environ.get("XDG_DATA_HOME") or "")
    return (xdg if xdg.is_absolute() else Path.home() / ".local" / "share") / "shared-song-library"


def default_cache_root() -> Path:
    """The plain folder of songs: ``STEM_CACHE_DIR``, else the usual folder of versions up to 2.1.1."""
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
    lib.write_atomic(path, json.dumps(data).encode("utf-8"))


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
        shared: bool = False,
        delete_grace_seconds: Optional[float] = None,
        add_wait_seconds: float = _ADD_WAIT_SECONDS,
    ):
        """``root`` is a plain folder of songs, or a format 3 library when ``shared``; None asks the environment."""
        if root is None:
            self.root, shared = default_library()
        else:
            self.root = Path(root).expanduser()
        self.shared = shared
        self.songs_root = self.root / lib.SONGS_FOLDER if shared else self.root
        self.add_wait_seconds = add_wait_seconds
        self.delete_grace_seconds = delete_grace_seconds if delete_grace_seconds is not None else DELETE_GRACE_SECONDS if shared else 0.0
        self.access = "read_write"  # or read_only, too_new, damaged: from library.json
        self._library_sig: Optional[tuple] = None
        self._access_known = False
        self._doomed: dict[str, float] = {}  # deleted songs whose folder is still there, and when to try
        self._doom_timer: Optional[threading.Timer] = None
        self._labels: dict[str, tuple] = {}  # track id -> (song.json signature, line to show)
        self._closed = False
        self.max_bytes = max_bytes
        self.recent_use_seconds = recent_use_seconds
        self.lock_stale_seconds = lock_stale_seconds
        self.lock_heartbeat_seconds = lock_heartbeat_seconds
        if not shared:
            self.root.mkdir(parents=True, exist_ok=True)
        self._lock = threading.RLock()
        self._meta: dict[str, dict] = {}
        self._sigs: dict[str, tuple] = {}  # meta.json signature when last read or written
        self._held: dict[str, tuple[int, int]] = {}  # track id -> (dev, inode) of our lock file
        self._hb_stop: Optional[threading.Event] = None
        self._hb_thread: Optional[threading.Thread] = None
        _live_caches.add(self)
        with self._lock:
            self._refresh_access()
            if self.access == "read_write":
                self._remove_leftovers()
            self._rescan()

    # -- library.json

    def _refresh_access(self) -> None:
        if not self.shared:
            return
        path = self.root / lib.LIBRARY_FILE
        for _ in range(4):
            self._library_sig = _sig_of(path)
            numbers, how = lib.load_json(path)
            if how != "missing":
                break
            self._create_library(path)
        if how == "busy" and self._access_known:
            return  # keep what was known
        self._access_known = True
        known = [lib.whole((numbers or {}).get(k)) for k in ("library_format", "min_reader", "min_writer")]
        if None in known:
            self.access = "damaged"
        elif known[1] > lib.LIBRARY_VERSION:
            self.access = "too_new"
        else:
            self.access = "read_only" if known[2] > lib.LIBRARY_VERSION else "read_write"

    def _create_library(self, path: Path) -> None:
        """Make the library, never writing over a file another app made at the same moment."""
        self.root.mkdir(parents=True, exist_ok=True)
        v = lib.LIBRARY_VERSION
        numbers = json.dumps({"library_format": v, "min_reader": v, "min_writer": v})
        for target, content in ((path, numbers), (self.root / lib.READ_ME_FILE, lib.READ_ME)):
            tmp = lib.temp_for(target)
            try:
                with open(tmp, "xb") as f:
                    f.write(content.encode("utf-8"))
                    f.flush()
                    os.fsync(f.fileno())
                if os.name == "nt":
                    os.rename(tmp, target)  # refused there when the target exists
                else:
                    os.link(tmp, target)
            except FileExistsError:
                pass
            except OSError:  # a drive without hard links
                if not target.exists():
                    os.replace(tmp, target)
            finally:
                tmp.unlink(missing_ok=True)

    def can_write(self) -> bool:
        """Whether this version may change the library; looks at ``library.json`` again if it changed."""
        with self._lock:
            if self.shared:
                sig = _sig_of(self.root / lib.LIBRARY_FILE)
                if sig is None or sig != self._library_sig:
                    self._refresh_access()
            return self.access == "read_write"

    def require_writable(self) -> None:
        if not self.can_write():
            raise LibraryUnavailable(_REFUSALS[self.access])

    def _require_changeable(self, track_id: str) -> None:
        meta = self._meta.get(track_id) or lib.load_json(self._dir(track_id) / META_FILE)[0]
        if lib.meta_format(meta) > FORMAT_VERSION:
            raise LibraryUnavailable(_NEWER_SONG)

    # -- discovery

    def _dir(self, track_id: str) -> Path:
        return self.songs_root / track_id

    def _valid(self, name: str) -> bool:
        """In a format 3 library only a song id; in a plain folder any harmless folder name."""
        if self.shared:
            return lib.is_song_id(name)
        return bool(name) and not name.startswith(".") and not any(c in name for c in "/\\\0")

    def _is_deleted(self, track_id: str) -> bool:
        return (self._dir(track_id) / lib.DELETED_FILE).exists()

    def _is_added(self, track_id: str) -> bool:
        """In the library by its ``song.json``."""
        return (self._valid(track_id) and not self._is_deleted(track_id)
                and lib.load_json(self._dir(track_id) / lib.SONG_FILE)[1] in ("ok", "busy"))

    def _load_meta(self, track_id: str) -> Optional[tuple[dict, tuple]]:
        """Read a track's ``meta.json`` from disk; None if it is not a usable track."""
        d = self._dir(track_id)
        sig = _sig_of(d / META_FILE)
        meta, how = lib.usable_meta(d)
        if how == "busy":
            raise _Busy(track_id)
        return (meta, sig) if meta is not None and sig is not None else None

    def _song_folders(self) -> list[str]:
        if self.access in ("too_new", "damaged"):
            return []
        try:
            return [d.name for d in self.songs_root.iterdir() if self._valid(d.name) and d.is_dir()]
        except OSError:
            return []

    def _rescan(self) -> None:
        """Pick up tracks other processes created or deleted, and refresh the rest."""
        with self._lock:
            self._refresh_access()
            found: set[str] = set()
            for name in self._song_folders():
                try:
                    self._get(name)
                    found.add(name)
                except TrackNotFound:
                    pass  # added, damaged, or a create in flight
            for gone in set(self._meta) - found:
                self._forget(gone)

    def _forget(self, track_id: str) -> None:
        self._meta.pop(track_id, None)
        self._sigs.pop(track_id, None)
        self._labels.pop(track_id, None)
        if track_id in self._held and self.lock_state(track_id) != "mine":  # a lock of ours still on disk stays ours
            self._held.pop(track_id, None)

    def _let_go(self, track_id: str) -> None:
        self._release_locked(track_id)
        self._forget(track_id)

    def _get(self, track_id: str) -> dict:
        """The track's meta. Re-read from disk unless this process is the writer."""
        with self._lock:
            if not self._valid(track_id) or self.access in ("too_new", "damaged"):
                raise TrackNotFound(track_id)
            if self._is_deleted(track_id):
                self._let_go(track_id)  # gone for everybody: the folder follows in a moment
                raise TrackNotFound(track_id)
            meta = self._meta.get(track_id)
            if meta is not None and track_id in self._held:
                return meta
            try:
                loaded = self._load_meta(track_id)
            except _Busy:
                if meta is not None:
                    return meta
                loaded = None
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
            self.require_writable()
            self._get(track_id)
            self._require_changeable(track_id)
            if track_id in self._held:
                if self.lock_state(track_id) == "mine":
                    return True
                self._held.pop(track_id, None)
            if not self._create_lock(track_id):
                return False
            try:
                loaded = None if self._is_deleted(track_id) else self._load_meta(track_id)
            except _Busy:
                self._release_locked(track_id)
                raise
            if loaded is None:
                self._let_go(track_id)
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
        if held is None or self.access != "read_write":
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
            if self.access != "read_write":
                return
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
            self._closed = True
            if self._doom_timer is not None:
                self._doom_timer.cancel()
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
        song: Optional[dict] = None,
    ) -> dict:
        """Register a new track (or return the existing one) and return its TrackInfo.

        In a format 3 library the song is added first (``add_song``; ``song`` may give its own
        ``title``, ``artist`` and ``source_name``), then split; in a plain folder the source is
        copied into the track folder. ``stems.i16`` is pre-allocated and ``meta.json`` written
        last. A newly created track leaves this cache holding its writer lock
        (``release_writer`` gives it up).

        A folder without ``meta.json`` is an added song, or one whose split failed. It is
        finished as it is and never deleted, whatever is in it. If another process is
        preparing the same track, its result is waited for and returned.
        """
        if num_samples <= 0:
            raise ValueError("cannot cache an empty track")
        if chunk_samples <= 0:
            raise ValueError("chunk_samples must be positive")
        if not self._valid(track_id):
            raise ValueError(f"not a valid track id: {track_id}")
        with self._lock:
            self.require_writable()
            there = self.has(track_id)
        if there or self.shared:  # one that is there may have lost its original
            self.add_song(track_id, **{"title": title, "source_path": source_path, **(song or {})})
        meta = {
            "id": track_id,
            "title": title,
            "model": model,
            "sources": list(sources),
            "samplerate": samplerate,
            "channels": channels,
            "num_samples": int(num_samples),
            "chunk_samples": int(chunk_samples),
            "num_chunks": math.ceil(num_samples / chunk_samples),
            "kind": kind,
            "pinned": bool(pinned),
        }
        deadline = time.monotonic() + self.lock_stale_seconds + self.add_wait_seconds
        while True:
            with self._lock:
                info = self._try_create(track_id, dict(meta), Path(source_path))
            if info is not None:
                return info
            if time.monotonic() > deadline:
                raise WriterLockHeld(track_id)
            time.sleep(0.05)  # outside the lock: everything else goes on

    def _try_create(self, track_id: str, meta: dict, source_path: Path) -> Optional[dict]:
        """One attempt. None while another process is at this track, or a deleted one is still going."""
        d = self._dir(track_id)
        if self._is_deleted(track_id) and not self._finish_deletion(track_id):
            return None
        if self.has(track_id):
            return self.info(track_id)
        made = False
        if not d.exists():
            if self.shared:
                raise TrackNotFound(track_id)  # removed again since it was added
            d.mkdir(parents=True)
            made = True
        elif not self._is_added(track_id) and self.lock_state(track_id) == "none":
            try:
                if time.time() - d.stat().st_mtime < _CREATE_WAIT_SECONDS:
                    return None  # a create in flight that has not come to its lock
            except OSError:
                return None
        # The exclusive create of writer.lock is what settles two creators that both made the folder.
        if not self._create_lock(track_id):
            return None
        written = []
        try:
            if self._is_deleted(track_id):
                raise TrackNotFound(track_id)
            loaded = self._load_meta(track_id)
            if loaded is not None:  # somebody else was faster
                self._meta[track_id], self._sigs[track_id] = loaded
                self._release_locked(track_id)
                return self.info(track_id)
            self._require_changeable(track_id)
            source = lib.find_original(d, lib.load_json(d / lib.SONG_FILE)[0], None)
            if source is None:
                source = lib.source_name_for(source_path.name)
                _copy_in(source_path, d / source)
            size = len(meta["sources"]) * meta["channels"] * meta["num_samples"] * 2
            if shutil.disk_usage(d).free < size:
                raise LibraryUnavailable(f"There isn't enough free space to split this song. It needs {size / 1e9:.1f} GB.")
            written = [d / STEMS_FILE, d / lib.DECODER_FILE]
            with open(d / STEMS_FILE, "wb") as f:
                lib.mark_sparse(f)
                f.truncate(size)
            (d / lib.DECODER_FILE).unlink(missing_ok=True)  # this version decodes with ffmpeg, which is what no file means
            now = time.time()
            personal = {"kind": meta.pop("kind"), "pinned": meta.pop("pinned")}
            meta.update(chunks_ready=[False] * meta["num_chunks"], source_ext=Path(source).suffix, created=now, last_used=now,
                        format=FORMAT_VERSION, **personal)
            self._meta[track_id] = meta
            self._write_used(track_id)
            self._save(track_id)
            self._start_heartbeat()
        except BaseException:
            self._meta.pop(track_id, None)
            for path in written:
                path.unlink(missing_ok=True)
            self._release_locked(track_id)
            self._forget(track_id)
            if made and d.is_dir() and all(p.name == "used" or p.name.startswith("source.") for p in d.iterdir()):
                _discard(self.songs_root, d)  # a plain folder this call made itself
            raise
        return self.info(track_id)

    # -- adding and keeping

    def add_song(
        self, track_id: str, *, title: str, source_path: str | os.PathLike, artist: Optional[str] = None,
        source_name: Optional[str] = None, keep: bool = False,
    ) -> bool:
        """Put a file into the library without splitting it. True when it was added, False when it was there.

        Nobody ever sees half a song: it is built beside the others and renamed. An existing
        song keeps its title, parts and saved versions; a missing original is put back, and a
        damaged song repaired. No folder is ever deleted. A song that was just deleted is waited for.
        """
        if not self._valid(track_id):
            raise ValueError(f"not a valid song id: {track_id}")
        source_path, d = Path(source_path), self._dir(track_id)
        song = {"version": 1, "title": title}
        if artist:
            song["artist"] = artist
        source_name = source_name or source_path.name
        song.update(source=lib.source_name_for(source_name), source_name=source_name,
                    added_by="stem-splitter", created=int(time.time()))
        deadline = time.monotonic() + self.add_wait_seconds
        while True:
            self.require_writable()
            if not d.exists():
                if self._build_song(d, song, source_path, keep):
                    return True
            elif self._is_deleted(track_id):
                if time.monotonic() < deadline:
                    time.sleep(0.05)
                elif not self._finish_deletion(track_id):
                    raise LibraryUnavailable("This song is still being deleted. Try again in a moment.")
            else:
                try:
                    self._use_existing(d, song, source_path, keep)
                except FileNotFoundError:
                    if d.exists() or not source_path.exists():
                        raise
                if d.exists() and not self._is_deleted(track_id):
                    return False

    def _build_song(self, d: Path, song: dict, source_path: Path, keep: bool) -> bool:
        build = self.songs_root / f"{lib.NEW_PREFIX}{secrets.token_hex(6)}"
        build.mkdir(parents=True)
        try:
            _copy_in(source_path, build / song["source"])
            for name in [USED_FILE] + [lib.KEEP_FILE] * keep:
                (build / name).touch()
            _write_json_atomic(build / lib.SONG_FILE, song)
            lib.retry(lambda: os.rename(build, d), give_up=d.exists)
            return True
        except BaseException as exc:
            shutil.rmtree(build, ignore_errors=True)
            if isinstance(exc, OSError) and d.exists():
                return False  # somebody else was faster
            raise

    def _use_existing(self, d: Path, song: dict, source_path: Path, keep: bool) -> None:
        if keep:
            (d / lib.KEEP_FILE).touch()
        there, how = lib.load_json(d / lib.SONG_FILE)
        loaded = self._load_meta(d.name)
        if how == "busy":
            raise _Busy(d.name)
        # Beside a split in a newer format the original is not this version's to write.
        newer = lib.meta_format(lib.load_json(d / META_FILE)[0]) > FORMAT_VERSION
        if there is not None or loaded is not None:
            if not newer:
                self._put_back_original(d, there, loaded[0] if loaded else None, song["source"], source_path)
            return
        if not (d / song["source"]).exists():
            if newer:
                song = {k: v for k, v in song.items() if k != "source"}
            else:
                _copy_in(source_path, d / song["source"])
        _write_json_atomic(d / lib.SONG_FILE, song)

    def _put_back_original(self, d: Path, song: Optional[dict], meta: Optional[dict], name: str, source_path: Path) -> None:
        """Give a song that lost its original the same file again, under the name the song already says.

        Only when it says none does ``song.json`` get one, with every other key as it was.
        """
        if lib.find_original(d, song, meta) is not None:
            return
        known = lib.named_original(song, meta)
        if known is None and (song is None or (lib.whole(song.get("version")) or 1) > 1):
            return  # nowhere to write its name
        _copy_in(source_path, d / (known or name))
        if known is None:
            fresh, _ = lib.load_json(d / lib.SONG_FILE)
            if fresh is not None:
                _write_json_atomic(d / lib.SONG_FILE, fresh | {"source": name})

    def set_keep(self, track_id: str, keep: bool) -> None:
        """Keep a song out of the clean-up, or stop keeping it. Keeping needs no lock, so it works during a split."""
        with self._lock:
            self.require_writable()
            d = self._dir(track_id)
            if not self._valid(track_id) or not d.is_dir() or self._is_deleted(track_id):
                raise TrackNotFound(track_id)
            if keep:
                try:
                    (d / lib.KEEP_FILE).touch()
                except FileNotFoundError:
                    raise TrackNotFound(track_id) from None
                return
            (d / lib.KEEP_FILE).unlink(missing_ok=True)
            if self.has(track_id) and self._get(track_id).get("pinned") is True:
                already = self.holds_writer(track_id)
                if not self.acquire_writer(track_id):
                    raise WriterLockHeld(track_id)
                try:
                    self._get(track_id)["pinned"] = False
                    self._save(track_id)
                finally:
                    if not already:
                        self._release_locked(track_id)

    def songs(self) -> list[lib.Song]:
        """Every song to show, split or not; ``list_tracks`` has only those split at least in part."""
        with self._lock:
            self._refresh_access()
            found = [lib.read_song(self._dir(name)) for name in self._song_folders()]
        return [s for s in found if s.state not in ("gone", "damaged")]

    # -- decoder

    def uses_ffmpeg(self, track_id: str) -> bool:
        """Whether the chunks on disk were made with ffmpeg, the only decoder this version has."""
        self._get(track_id)
        return lib.decoder_word(self._dir(track_id)) == "ffmpeg"

    def claim_decoder(self, track_id: str) -> None:
        """Before separating, holding the writer lock: refuse to finish chunks made with another decoder.

        Another decoder can start a few hundred samples earlier or later, so the rest would not
        line up. A track with no chunk yet is free to change: no file means ffmpeg.
        """
        with self._lock:
            if self.uses_ffmpeg(track_id):
                return
            if any(self._get(track_id)["chunks_ready"]):
                raise LibraryUnavailable(
                    "Part of this song was split with another audio decoder, so the rest wouldn't line up. "
                    "Finish it in the Stem Splitter app.")
            lib.retry(lambda: (self._dir(track_id) / lib.DECODER_FILE).unlink(missing_ok=True))

    # -- info

    def _label(self, track_id: str, meta: dict) -> str:
        """The title to show: from ``song.json`` when there is one."""
        path = self._dir(track_id) / lib.SONG_FILE
        sig = _sig_of(path)
        known = self._labels.get(track_id)
        if known is None or known[0] != sig:
            song, how = lib.load_json(path) if sig else (None, "missing")
            if how == "busy":
                return meta["title"]
            known = self._labels[track_id] = (sig, lib.song_label(track_id, song, meta))
        return known[1]

    def info(self, track_id: str) -> dict:
        """TrackInfo dict exactly as in the HTTP contract."""
        with self._lock:
            m = self._get(track_id)
            ready = list(m["chunks_ready"])
            return {
                "id": m["id"],
                "title": self._label(track_id, m),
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
        if not self.can_write():
            return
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
            d = self._dir(track_id)
            return d / (lib.find_original(d, lib.load_json(d / lib.SONG_FILE)[0], m) or f"source{m['source_ext']}")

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
            self._assert_held(track_id)  # no samples under a lock that was taken over
            lib.write_stems(self._dir(track_id) / STEMS_FILE, m, start, data)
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
            out = int16_to_float(lib.read_stems(self._dir(track_id) / STEMS_FILE, m, start, end))
            self.touch(track_id)
            return out

    # -- peaks

    def write_peaks(self, track_id: str, peaks: dict) -> None:
        with self._lock:
            if lib.meta_format(self._get(track_id)) > FORMAT_VERSION or not self.can_write():
                return  # neither may be changed by this version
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
        return json.loads(lib.read_bytes(path))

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
        """Yield a 16-bit PCM WAV of one full stem, straight from ``stems.i16``.

        Raises ``TrackIncomplete`` before yielding anything unless every chunk is
        ready. Memory use is one block, not the whole stem.
        """
        with self._lock:
            idx = self._stem_index(track_id, stem)
            m = self._get(track_id)
            if not all(m["chunks_ready"]):
                raise TrackIncomplete(track_id)
            channels, n, rate = m["channels"], m["num_samples"], m["samplerate"]
            path = self._dir(track_id) / STEMS_FILE
        data_bytes = n * channels * 2
        header = (
            b"RIFF" + struct.pack("<I", 36 + data_bytes) + b"WAVE"
            + b"fmt " + struct.pack("<IHHIIHH", 16, 1, channels, rate, rate * channels * 2, channels * 2, 16)
            + b"data" + struct.pack("<I", data_bytes)
        )
        yield header
        for start in range(0, n, block_samples):
            block = lib.read_stems(path, m, start, min(start + block_samples, n), idx, idx + 1)[0]
            yield np.ascontiguousarray(block.T).astype("<i2", copy=False).tobytes()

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
        """Delete a song, also while it is split or played, here or in another app.

        It is gone at once for everybody; the folder follows when all have had time to close
        their files (at once in a plain folder). A folder that cannot go yet is tried again
        later and at the next start.
        """
        with self._lock:
            self.require_writable()
            if not self.has(track_id) and not self._is_added(track_id):
                raise TrackNotFound(track_id)
            try:
                (self._dir(track_id) / lib.DELETED_FILE).touch()
            except FileNotFoundError:
                pass  # somebody else just removed it
            self._let_go(track_id)
            if self.delete_grace_seconds > 0:
                self._delete_later(track_id, self.delete_grace_seconds)
            elif not self._finish_deletion(track_id):
                self._delete_later(track_id, _DELETE_RETRY_SECONDS)

    def _finish_deletion(self, track_id: str) -> bool:
        """Rename and remove the folder of a deleted song. False when that is refused; it stays marked."""
        d = self._dir(track_id)
        if not self._is_deleted(track_id):
            return True
        try:
            trash = _to_trash(self.songs_root, d)
        except FileNotFoundError:
            return True
        except OSError:
            return False
        if not (trash / lib.DELETED_FILE).exists():  # deleted and added again by others in this very moment
            lib.retry(lambda: os.rename(trash, d))
            return True
        shutil.rmtree(trash, ignore_errors=True)
        return True

    def _delete_later(self, track_id: str, wait: float) -> None:
        self._doomed[track_id] = time.monotonic() + wait
        self._schedule_deletions()

    def _schedule_deletions(self) -> None:
        if self._doom_timer is not None:
            self._doom_timer.cancel()
            self._doom_timer = None
        if self._doomed and not self._closed:
            ref = weakref.ref(self)
            self._doom_timer = threading.Timer(max(0.0, min(self._doomed.values()) - time.monotonic()), _finish_deletions, (ref,))
            self._doom_timer.daemon = True
            self._doom_timer.start()

    def _finish_due_deletions(self) -> None:
        with self._lock:
            if self._closed:
                return
            allowed = self.can_write()
            for track_id, due in list(self._doomed.items()):
                if due > time.monotonic():
                    continue
                if allowed and self._finish_deletion(track_id):
                    del self._doomed[track_id]
                else:
                    self._doomed[track_id] = time.monotonic() + _DELETE_RETRY_SECONDS
            self._schedule_deletions()

    def _remove_leftovers(self) -> None:
        """At the start: finish what an interrupted deletion, adding or writing left behind."""
        try:
            folders = [d for d in self.songs_root.iterdir() if d.is_dir() and not d.is_symlink()]
        except OSError:
            return
        for d in folders:
            try:
                if d.name.startswith(lib.TRASH_PREFIX):
                    shutil.rmtree(d, ignore_errors=True)
                elif d.name.startswith(lib.NEW_PREFIX):
                    if _age(d) > _LEFTOVER_SECONDS:
                        shutil.rmtree(d, ignore_errors=True)
                elif not self._valid(d.name):
                    continue
                elif (d / lib.DELETED_FILE).exists():
                    left = self.delete_grace_seconds - _age(d / lib.DELETED_FILE)
                    if left > 0:
                        self._delete_later(d.name, min(left, self.delete_grace_seconds))
                    elif not self._finish_deletion(d.name):
                        self._delete_later(d.name, _DELETE_RETRY_SECONDS)
                elif (d / META_FILE).exists() or (d / lib.SONG_FILE).exists():
                    self._remove_old_temporaries(d)
            except OSError:
                pass  # the next start tries again

    @staticmethod
    def _remove_old_temporaries(d: Path) -> None:
        for place in (d, d / lib.PARTS_FOLDER, d / lib.MIXES_FOLDER):
            for f in list(place.iterdir()) if place.is_dir() else []:
                orphan = place.name == lib.PARTS_FOLDER and f.suffix == ".wav" and not f.with_suffix(".json").exists()
                if (f.suffix == ".tmp" or orphan) and f.is_file() and _age(f) > _LEFTOVER_SECONDS:
                    f.unlink(missing_ok=True)

    def track_bytes(self, track_id: str) -> int:
        """Sum of the lengths of all files of the song, added parts and saved versions included."""
        total = 0
        for folder, _, names in os.walk(self._dir(track_id)):
            for name in names:
                try:
                    total += os.stat(os.path.join(folder, name), follow_symlinks=False).st_size
                except OSError:
                    pass
        return total

    def total_bytes(self) -> int:
        with self._lock:
            return sum(self.track_bytes(t) for t in self._meta)

    def _in_library(self, track_id: str) -> bool:
        return track_id in self._meta or self._is_added(track_id)

    def _evictable(self, track_id: str, now: float) -> bool:
        """Everything that keeps a song from being cleaned up, asked at the moment it would go."""
        d = self._dir(track_id)
        meta = self._get(track_id) if self.has(track_id) else None
        if _is_personal(d, meta) or lib.meta_format(meta or lib.load_json(d / META_FILE)[0]) > FORMAT_VERSION:
            return False
        if self.lock_state(track_id) in ("mine", "other"):
            return False
        return now - self._used_time(track_id) >= self.recent_use_seconds

    def evict(self, protect: Optional[set[str] | frozenset[str] | list[str]] = None) -> list[str]:
        """Delete least recently used songs until those that are not kept fit ``max_bytes``.

        Songs in ``protect`` (the active track, anything still being separated) are never
        removed, nor is a kept or pinned one, one with added parts or saved versions, one with
        a live writer lock, one in a newer format, or one used within ``recent_use_seconds``,
        even if that leaves the cache over its cap. Returns the ids removed, oldest first.
        """
        protected = set(protect or ())
        removed: list[str] = []
        with self._lock:
            self._rescan()
            if not self.can_write():
                return removed
            sizes = {t: self.track_bytes(t) for t in self._song_folders()
                     if self._in_library(t) and not lib.is_kept(self._dir(t), self._meta.get(t))}
            total = sum(sizes.values())
            for t in sorted(sizes, key=self._used_time):
                if total <= self.max_bytes:
                    break
                if t in protected or not self._evictable(t, time.time()) or not self._clean_up(t):
                    continue
                total -= sizes[t]
                removed.append(t)
        return removed

    def _clean_up(self, track_id: str) -> bool:
        """Rename the folder, look once more whether somebody began to keep the song, then remove it."""
        d = self._dir(track_id)
        try:
            trash = _to_trash(self.songs_root, d)
        except FileNotFoundError:
            return True
        except OSError:
            return False  # in use: it stays, whole
        self._before_last_look(trash)
        if _is_personal(trash, None) or lib.lock_is_live(trash, self.lock_stale_seconds):
            lib.retry(lambda: os.rename(trash, d))
            return False
        self._forget(track_id)
        shutil.rmtree(trash, ignore_errors=True)
        return True

    def _before_last_look(self, trash: Path) -> None:
        """Tests put a file into the folder here."""


class _Busy(OSError):
    """The file is there but cannot be opened just now: neither missing nor damaged."""


def _finish_deletions(ref: "weakref.ref[StemCache]") -> None:
    cache = ref()
    if cache is not None:
        cache._finish_due_deletions()


def _sig_of(path: Path) -> Optional[tuple]:
    try:
        return _file_sig(path.stat())
    except OSError:
        return None


def _age(path: Path) -> float:
    return time.time() - path.stat().st_mtime


def _copy_in(source: Path, target: Path) -> None:
    """Copy a file of the person's under a temporary name, flush it and rename it into place.

    Not with ``shutil.copy2``: a copy with the file's old date could be taken for a leftover.
    """
    tmp = lib.temp_for(target)
    try:
        shutil.copyfile(source, tmp)
        with open(tmp, "r+b") as f:
            os.fsync(f.fileno())
        lib.retry(lambda: lib.replace(tmp, target))
    finally:
        tmp.unlink(missing_ok=True)


def _to_trash(songs: Path, d: Path) -> Path:
    trash = songs / f"{lib.TRASH_PREFIX}{d.name}-{secrets.token_hex(4)}"
    os.rename(d, trash)
    return trash


def _discard(songs: Path, d: Path) -> None:
    """A folder is renamed before it is deleted, never deleted where it stands."""
    try:
        shutil.rmtree(_to_trash(songs, d), ignore_errors=True)
    except OSError:
        pass


def _is_personal(d: Path, meta: Optional[dict]) -> bool:
    """Kept, or holding a person's own work."""
    def anything(folder: Path) -> bool:
        try:
            return any(folder.iterdir())
        except FileNotFoundError:
            return False
        except OSError:
            return True

    return lib.is_kept(d, meta) or anything(d / lib.PARTS_FOLDER) or anything(d / lib.MIXES_FOLDER)
