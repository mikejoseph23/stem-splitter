"""Reading and changing the files of a song, by ``docs/library-format.md``, Part 2.

``cache.py`` holds the library itself (locks, splitting, deleting, cleaning up). This module
knows one folder at a time: which names are songs, where a song stands, its added parts and
saved versions, and how they are mixed. The C# counterparts are ``LibraryIo``, ``SongReader``
and ``PartMixer`` in ``native/src/StemSplitter.Core/Library/``.
"""

from __future__ import annotations

import json
import os
import re
import secrets
import struct
import sys
import time
from dataclasses import dataclass, field
from pathlib import Path
from typing import Callable, Optional

import numpy as np

LIBRARY_VERSION = 3  # the newest library format this version was written for
FORMAT_VERSION = 2  # of meta.json: written into new tracks; 1 (key absent) and 2 may be changed
LOCK_STALE_SECONDS = 60.0

LIBRARY_FILE = "library.json"
READ_ME_FILE = "Read me.txt"
SHARING_FILE = "sharing-on"  # empty; written by the app when the person turns sharing on, never here
READ_ME = (
    "Shared Song Library\n\nStem Splitter and Play Music Online keep your songs here.\n"
    "Please don't rename, move or edit anything in this folder. Use the apps instead.\n"
)
SONGS_FOLDER = "songs"
SONG_FILE = "song.json"
META_FILE = "meta.json"
STEMS_FILE = "stems.i16"
DECODER_FILE = "decoder"
LOCK_FILE = "writer.lock"
KEEP_FILE = "keep"
DELETED_FILE = "deleted"
PARTS_FOLDER = "parts"
MIXES_FOLDER = "mixes"
NEW_PREFIX = ".new-"
TRASH_PREFIX = ".trash-"

_SONG_ID = re.compile(r"(?:[0-9a-f]{16}|live[0-9a-f]{12})-[A-Za-z0-9][A-Za-z0-9._-]{0,63}|parts[0-9a-f]{12}-none")
_ITEM_ID = re.compile(r"[0-9a-f]{12}")
_SOURCE = re.compile(r"source\.[A-Za-z0-9]+")
_WINDOWS = sys.platform.startswith("win")
_PATIENCE = 1.0  # how long a refused rename or open is tried again


def split_name(name: str) -> tuple[str, str]:
    """A file name without its extension, and the extension with its dot. A dot at the very start or end begins none."""
    dot = name.rfind(".")
    return (name[:dot], name[dot:]) if 0 < dot < len(name) - 1 else (name, "")


def source_name_for(name: str) -> str:
    """What an original called ``name`` is called in the song's folder.

    ``source.bin`` when its extension is missing or has other characters than letters and digits.
    """
    stored = "source" + split_name(name)[1]
    return stored.lower() if _SOURCE.fullmatch(stored) else "source.bin"


def is_song_id(name: str) -> bool:
    return _SONG_ID.fullmatch(name) is not None


# ------------------------------------------------------------------------------- files


def _busy(exc: OSError) -> bool:
    """On Windows: somebody has the file open the wrong way, usually for a moment."""
    return _WINDOWS and getattr(exc, "winerror", None) in (5, 32, 33)


def retry(action: Callable, give_up: Callable[[], bool] = lambda: False):
    """Runs ``action``, again for up to a second while Windows refuses it as busy."""
    deadline, pause = time.monotonic() + _PATIENCE, 0.005
    while True:
        try:
            return action()
        except OSError as exc:
            if not _busy(exc) or time.monotonic() > deadline or give_up():
                raise
        time.sleep(pause)
        pause = min(pause * 2, 0.08)


if _WINDOWS:  # pragma: no cover - only on Windows
    import ctypes
    import msvcrt
    from ctypes import wintypes

    _k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    _k32.CreateFileW.restype = wintypes.HANDLE
    _k32.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
                                 wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
    _k32.SetFileInformationByHandle.argtypes = [wintypes.HANDLE, ctypes.c_int, wintypes.LPVOID, wintypes.DWORD]
    _k32.DeviceIoControl.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPVOID, wintypes.DWORD,
                                     wintypes.LPVOID, wintypes.DWORD, wintypes.LPVOID, wintypes.LPVOID]
    _k32.CloseHandle.argtypes = [wintypes.HANDLE]
    _SHARE_ALL, _OPEN_EXISTING = 7, 3
    _READ, _WRITE, _DELETE, _SYNCHRONIZE = 0x80000000, 0x40000000, 0x00010000, 0x00100000

    def _open_handle(path, access):
        handle = _k32.CreateFileW(str(path), access, _SHARE_ALL, None, _OPEN_EXISTING, 0, None)
        if handle == wintypes.HANDLE(-1).value:
            raise ctypes.WinError(ctypes.get_last_error())
        return handle

    def open_shared(path, writable: bool = False):
        """Open an existing file so that others can still write, rename and delete it."""
        handle = _open_handle(path, _READ | (_WRITE if writable else 0))
        fd = msvcrt.open_osfhandle(handle, os.O_BINARY | (os.O_RDWR if writable else os.O_RDONLY))
        return os.fdopen(fd, "r+b" if writable else "rb", buffering=0)

    def replace(temp, target) -> None:
        """Rename over ``target`` also while others read it (FileRenameInfoEx, POSIX semantics)."""
        handle = _open_handle(temp, _DELETE | _SYNCHRONIZE)
        try:
            name = str(Path(target).absolute()).encode("utf-16-le")
            size = ctypes.sizeof(ctypes.c_void_p)
            info = struct.pack("<I", 3).ljust(size, b"\0") + b"\0" * size + struct.pack("<I", len(name)) + name + b"\0\0"
            if _k32.SetFileInformationByHandle(handle, 22, info, len(info)):
                return
            error = ctypes.get_last_error()
        finally:
            _k32.CloseHandle(handle)
        if error not in (1, 50, 87):  # a drive format without that kind of rename
            raise ctypes.WinError(error)
        os.replace(temp, target)

    def mark_sparse(file) -> None:
        got = wintypes.DWORD()
        _k32.DeviceIoControl(msvcrt.get_osfhandle(file.fileno()), 0x000900C4, None, 0, None, 0, ctypes.byref(got), None)

else:

    def open_shared(path, writable: bool = False):
        """Open an existing file so that others can still write, rename and delete it."""
        return open(path, "r+b" if writable else "rb", buffering=0)

    replace = os.replace

    def mark_sparse(file) -> None:
        """Files are sparse here without being asked."""


def read_bytes(path) -> bytes:
    def read():
        with open_shared(path) as f:
            return f.readall()

    return retry(read)


def temp_for(path: Path) -> Path:
    return path.with_name(f"{path.name}.{os.getpid()}.{secrets.token_hex(4)}.tmp")


def write_atomic(path: Path, content: bytes) -> None:
    """A temp file in the same folder, flushed to disk, then renamed over the target."""
    tmp = temp_for(path)
    try:
        with open(tmp, "xb") as f:
            f.write(content)
            f.flush()
            os.fsync(f.fileno())
        retry(lambda: replace(tmp, path))
    finally:
        tmp.unlink(missing_ok=True)


def load_json(path: Path) -> tuple[Optional[dict], str]:
    """The object in a small file and ``ok``, ``missing``, ``damaged`` or ``busy`` (there, but not to be opened now)."""
    try:
        value = json.loads(read_bytes(path).decode("utf-8"))
    except (FileNotFoundError, NotADirectoryError):
        return None, "missing"
    except OSError:
        return None, "busy"
    except (ValueError, RecursionError):
        return None, "damaged"
    return (value, "ok") if isinstance(value, dict) else (None, "damaged")


def number(v):
    return v if type(v) in (int, float) and v == v and abs(v) != float("inf") else None


def whole(v) -> Optional[int]:
    return int(v) if number(v) is not None and v == int(v) else None


def text(v) -> Optional[str]:
    return v if isinstance(v, str) and v else None


# ------------------------------------------------------------------------------- songs


def usable_meta(folder: Path) -> tuple[Optional[dict], str]:
    """``meta.json`` when it describes this folder and ``stems.i16`` is all there, and how reading it went."""
    meta, how = load_json(folder / META_FILE)
    if meta is None:
        return None, how
    try:
        n, chunk, count = (whole(meta[k]) for k in ("num_samples", "chunk_samples", "num_chunks"))
        ready, sources = meta["chunks_ready"], meta["sources"]
        good = (meta["id"] == folder.name and min(n, chunk, count, whole(meta["samplerate"])) > 0
                and count == -(-n // chunk) and len(ready) == count and all(type(r) is bool for r in ready)
                and sources and all(isinstance(s, str) for s in sources)
                and (folder / STEMS_FILE).stat().st_size >= len(sources) * whole(meta["channels"]) * n * 2)
    except (KeyError, TypeError, OSError):
        return None, "damaged"
    return (meta, "ok") if good else (None, "damaged")


def meta_format(meta: Optional[dict]) -> int:
    return whole((meta or {}).get("format")) or 1


def named_original(song: Optional[dict], meta: Optional[dict]) -> Optional[str]:
    """The name the song gives its original, whether the file is there or not."""
    name = (song or {}).get("source")
    if isinstance(name, str) and _SOURCE.fullmatch(name):
        return name
    name = f"source{(meta or {}).get('source_ext')}"
    return name if _SOURCE.fullmatch(name) else None


def find_original(folder: Path, song: Optional[dict], meta: Optional[dict]) -> Optional[str]:
    """File name of the original, or None."""
    name = (song or {}).get("source")
    if isinstance(name, str) and _SOURCE.fullmatch(name) and (folder / name).is_file():
        return name
    ext = text((meta or {}).get("source_ext"))
    name = f"source{ext}" if ext and not re.search(r"[/\\]", ext) else None
    return name if name and (folder / name).is_file() else None


def song_title(track_id: str, song: Optional[dict], meta: Optional[dict]) -> str:
    song = song or {}
    return (text(song.get("title")) or text((meta or {}).get("title"))
            or split_name(text(song.get("source_name")) or "")[0] or track_id)


def song_label(track_id: str, song: Optional[dict], meta: Optional[dict]) -> str:
    """``Artist - Title`` in one line. The title in ``meta.json`` often has the artist already."""
    title, artist = text((song or {}).get("title")), text((song or {}).get("artist"))
    return f"{artist} - {title}" if title and artist else song_title(track_id, song, meta)


def is_kept(folder: Path, meta: Optional[dict]) -> bool:
    return (folder / KEEP_FILE).exists() or (meta or {}).get("pinned") is True


def decoder_word(folder: Path) -> str:
    """The word in the ``decoder`` file; ``ffmpeg`` when there is none. An unknown word is returned as it is."""
    try:
        return read_bytes(folder / DECODER_FILE).decode("utf-8", "replace").strip().lower()
    except FileNotFoundError:
        return "ffmpeg"


@dataclass
class Part:
    id: str
    name: str
    start: int
    frames: int
    created: float
    path: Path
    offset: int  # where the samples start in the WAV file

    def read(self, at: int, count: int) -> np.ndarray:
        """int16 ``[2, count]`` from sample ``at`` of the part on."""
        with open_shared(self.path) as f:
            f.seek(self.offset + at * 4)
            return np.frombuffer(read_exactly(f, count * 4), dtype="<i2").reshape(-1, 2).T


@dataclass
class Mix:
    id: str
    name: str
    created: float
    levels: dict[str, dict]


@dataclass
class Song:
    id: str
    folder: Path
    state: str  # gone, split, splitting, partly_split, added or damaged
    title: str = ""
    artist: Optional[str] = None
    source_name: Optional[str] = None
    added_by: Optional[str] = None
    created: float = 0
    kept: bool = False
    source_file: Optional[str] = None
    can_split: bool = False
    length_samples: Optional[int] = None
    decoder: str = "ffmpeg"
    meta: Optional[dict] = None
    parts: list[Part] = field(default_factory=list)
    ignored_parts: list[str] = field(default_factory=list)
    mixes: list[Mix] = field(default_factory=list)
    ignored_mixes: list[str] = field(default_factory=list)


def lock_is_live(folder: Path, stale_seconds: float = LOCK_STALE_SECONDS) -> bool:
    try:
        return time.time() - (folder / LOCK_FILE).stat().st_mtime <= stale_seconds
    except OSError:
        return False


def read_song(folder: Path) -> Song:
    """Everything in a song's folder. Never writes."""
    track_id = folder.name
    if not folder.is_dir() or (folder / DELETED_FILE).exists():
        return Song(track_id, folder, "gone")
    meta, _ = usable_meta(folder)
    song, _ = load_json(folder / SONG_FILE)
    if meta and all(meta["chunks_ready"]):
        state = "split"
    elif lock_is_live(folder):
        state = "splitting"
    else:
        state = "partly_split" if meta else "added" if song is not None else "damaged"
    names = song or {}
    source = find_original(folder, song, meta)
    parts, ignored_parts = _items(folder / PARTS_FOLDER, _read_part)
    mixes, ignored_mixes = _items(folder / MIXES_FOLDER, _read_mix)
    created = number(names.get("created"))
    if created is None:
        created = number((meta or {}).get("created")) or 0
    ends = [p.start + p.frames for p in parts] + ([meta["num_samples"]] if meta else [])
    newer = meta_format(meta or load_json(folder / META_FILE)[0]) > FORMAT_VERSION
    return Song(
        track_id, folder, state, song_title(track_id, song, meta), text(names.get("artist")), text(names.get("source_name")),
        text(names.get("added_by")), created, is_kept(folder, meta), source,
        bool(source) and state != "split" and not track_id.endswith("-none") and not newer,
        max(ends, default=0) if meta or not source else None, decoder_word(folder), meta,
        parts, ignored_parts, mixes, ignored_mixes)


def _items(folder: Path, read: Callable) -> tuple[list, list[str]]:
    good, ignored = [], []
    for path in folder.glob("*.json"):
        if not _ITEM_ID.fullmatch(path.stem):
            continue
        value, _ = load_json(path)
        item = read(path, value) if value is not None and value.get("id") == path.stem else None
        if item is None:
            ignored.append(path.stem)
        else:
            good.append(item)
    return sorted(good, key=lambda i: (i.created, i.id)), sorted(ignored)


def _read_part(path: Path, value: dict) -> Optional[Part]:
    start, audio = whole(value.get("start")), find_wav_samples(path.with_suffix(".wav"))
    if start is None or start < 0 or audio is None:
        return None
    return Part(path.stem, text(value.get("name")) or path.stem, start, audio[1], number(value.get("created")) or 0,
                path.with_suffix(".wav"), audio[0])


def _read_mix(path: Path, value: dict) -> Mix:
    levels = value.get("levels")
    return Mix(path.stem, text(value.get("name")) or path.stem, number(value.get("created")) or 0,
               levels if isinstance(levels, dict) else {})


def find_wav_samples(path: Path) -> Optional[tuple[int, int]]:
    """Where an added part's samples start and how many there are per channel; None when it is not usable."""
    try:
        with open_shared(path) as f:
            size_of_file = os.fstat(f.fileno()).st_size
            head = f.read(12)
            if head[:4] != b"RIFF" or head[8:12] != b"WAVE":
                return None
            fits, at = False, 12
            while True:
                f.seek(at)
                head = f.read(8)
                if len(head) < 8:
                    return None
                size = struct.unpack("<I", head[4:])[0]
                if head[:4] == b"fmt ":
                    fmt = f.read(size) if size in (16, 18, 40) else b""
                    if len(fmt) < 16 or len(fmt) != size:
                        return None
                    kind, channels, rate, _, _, bits = struct.unpack_from("<HHIIHH", fmt)
                    pcm = kind == 1 or (kind == 0xFFFE and fmt[24:26] == b"\x01\x00")
                    fits = pcm and (channels, rate, bits) == (2, 44100, 16)
                elif head[:4] == b"data":
                    frames = min(size, size_of_file - at - 8) // 4
                    return (at + 8, frames) if fits and frames > 0 else None
                at += 8 + size + size % 2
    except OSError:
        return None


def read_exactly(f, count: int) -> bytes:
    data = b""
    while len(data) < count:
        block = f.read(count - len(data))
        if not block:
            raise EOFError(f"{f.name} is shorter than expected")
        data = data + block if data else block
    return data


# ------------------------------------------------------------------------------ mixing


def gains_for(song: Song, mix: Optional[Mix]) -> dict[str, float]:
    """One gain per thing that sounds, in mixing order: split parts, then added parts."""
    keys = [f"stem:{s}" for s in (song.meta or {}).get("sources", [])] + [f"part:{p.id}" for p in song.parts]
    gains = {}
    for key in keys:
        level = (mix.levels if mix else {}).get(key)
        level = level if isinstance(level, dict) else {}
        db = min(6.0, max(-60.0, number(level.get("gain_db")) or 0))
        gains[key] = 0.0 if level.get("muted") is True or db <= -60 else 10 ** (db / 20)
    return gains


def mix_section(song: Song, gains: dict[str, float], start: int, count: int) -> np.ndarray:
    """Float32 ``[2, count]`` of the song from position ``start``: every part times its gain, added in order, not clipped."""
    out = np.zeros((2, count), dtype=np.float32)

    def add(key: str, first: int, length: int, read: Callable[[int, int], np.ndarray]) -> None:
        a, b, gain = max(start, first), min(start + count, first + length), np.float32(gains[key])
        if gain != 0 and a < b:
            out[:, a - start : b - start] += read(a - first, b - a).astype(np.float32) / np.float32(32767) * gain

    meta = song.meta
    for index, name in enumerate(meta["sources"] if meta else []):
        def stem(at: int, n: int, index=index) -> np.ndarray:
            samples = read_stems(song.folder / STEMS_FILE, meta, at, at + n, index, index + 1)[0].copy()
            ready = np.array(meta["chunks_ready"])[np.arange(at, at + n) // meta["chunk_samples"]]
            samples[:, ~ready] = 0
            return samples

        add(f"stem:{name}", 0, meta["num_samples"], stem)
    for part in song.parts:
        add(f"part:{part.id}", part.start, part.frames, part.read)
    return out


def read_stems(path: Path, meta: dict, start: int, end: int, first: int = 0, last: Optional[int] = None) -> np.ndarray:
    """int16 ``[stems, channels, end - start]`` of ``stems.i16``, read by position (never mapped into memory)."""
    channels, n = meta["channels"], meta["num_samples"]
    stems = range(first, len(meta["sources"]) if last is None else last)
    out = np.empty((len(stems), channels, end - start), dtype="<i2")
    with open_shared(path) as f:
        for i, s in enumerate(stems):
            for c in range(channels):
                f.seek(((s * channels + c) * n + start) * 2)
                out[i, c] = np.frombuffer(read_exactly(f, (end - start) * 2), dtype="<i2")
    return out


def write_stems(path: Path, meta: dict, start: int, data: np.ndarray) -> None:
    """Writes int16 ``[stems, channels, n]`` at ``start`` and flushes it to disk."""
    channels, n = meta["channels"], meta["num_samples"]
    with open_shared(path, writable=True) as f:
        for s in range(data.shape[0]):
            for c in range(channels):
                f.seek(((s * channels + c) * n + start) * 2)
                view = memoryview(np.ascontiguousarray(data[s, c], dtype="<i2")).cast("B")
                while view:
                    view = view[f.write(view) :]
        os.fsync(f.fileno())
