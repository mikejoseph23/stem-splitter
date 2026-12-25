"""Build ``native/golden/library-v3/``: small format 3 libraries every implementation must read the same way.

    python scripts/make_golden_library_v3.py            # rewrite native/golden/library-v3/
    python scripts/make_golden_library_v3.py --check    # rebuild in a temp folder and compare

The contract is ``docs/library-format.md`` (the format 3 part); the folder is described in
``native/golden/README.md``. Audio is made of integer triangle waves, times are fixed, and
nothing is random, so every machine writes the same bytes. This script does not import the
product code: the files are written straight from the document.

Git keeps no empty folders and no file times, and some systems rewrite accented file names.
So every folder here holds a file, nothing expected depends on a file time (there is no
``writer.lock``; a test makes its own), and every file name is plain ASCII: accents, emoji
and Japanese are inside the JSON files only. ``.gitattributes`` stops Git changing line
ends, and is part of the folder so that a copy in another repo keeps it.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import struct
import sys
import tempfile
from pathlib import Path

import numpy as np

REPO = Path(__file__).resolve().parent.parent
DEFAULT_OUT = REPO / "native" / "golden" / "library-v3"
FOLDER_NAME = "library-v3"
MAX_BYTES = 2 * 1024 * 1024
RATE = 44100
T0 = 1_798_230_000  # 2026-12-25T20:20:00Z
SOURCES = ["drums", "bass", "other", "vocals"]
MIX_TOLERANCE = 1e-6

README_TEXT = """Shared Song Library

Stem Splitter and Play Music Online keep your songs here.
Please don't rename, move or edit anything in this folder. Use the apps instead.
"""


# ---------------------------------------------------------------------- audio (integers only)


def triangle(n: int, period: int, amp: int, shift: int) -> np.ndarray:
    """int16 triangle wave between -amp and amp, integer arithmetic only."""
    phase = (np.arange(n, dtype=np.int64) + shift) % period
    up = np.where(2 * phase < period, 2 * phase, 2 * (period - phase))
    return ((2 * amp * up) // period - amp).astype(np.int16)


def stereo(n: int, seed: int, amp: int) -> np.ndarray:
    """int16 ``[2, n]``, the two channels different."""
    return np.stack([triangle(n, 97 + 31 * seed, amp, 5 * seed), triangle(n, 101 + 31 * seed, amp - 700, 11 * seed)])


def make_stems(n: int, seed: int) -> np.ndarray:
    return np.stack([stereo(n, seed + 3 * k, 6000 + 900 * k) for k in range(len(SOURCES))])


# ----------------------------------------------------------------------------- WAV variants


def chunk(tag: bytes, body: bytes) -> bytes:
    return tag + struct.pack("<I", len(body)) + body + (b"\0" if len(body) % 2 else b"")


def wav_bytes(pcm: np.ndarray, variant: str = "plain", rate: int = RATE) -> bytes:
    """A 16-bit stereo WAV of int16 ``[2, n]``. ``variant`` picks a header a reader must accept."""
    data = pcm.T.astype("<i2").tobytes()
    fmt = struct.pack("<HHIIHH", 1, 2, rate, rate * 4, 4, 16)
    before = after = b""
    if variant == "extra-chunks":
        before, after = chunk(b"LIST", b"INFOxyz"), chunk(b"junk", b"after the audio")  # both of odd length
    elif variant == "fmt18":
        fmt += struct.pack("<H", 0)
    elif variant == "extensible":
        guid = bytes.fromhex("0100000000001000800000aa00389b71")
        fmt = struct.pack("<HHIIHH", 0xFFFE, 2, rate, rate * 4, 4, 16) + struct.pack("<HHI", 22, 16, 3) + guid
    elif variant == "half-frame":
        data += b"\x11\x22"  # half a frame at the end, to be dropped
    data_chunk = chunk(b"data", data)
    if variant == "size-unknown":
        data_chunk = b"data" + struct.pack("<I", 0xFFFFFFFF) + data
    body = b"WAVE" + chunk(b"fmt ", fmt) + before + data_chunk + after
    size = 0xFFFFFFFF if variant == "size-unknown" else len(body)
    return b"RIFF" + struct.pack("<I", size) + body


# ---------------------------------------------------------------------------------- helpers


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def put(path: Path, data: bytes | str = b"") -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data.encode("utf-8") if isinstance(data, str) else data)


def put_json(path: Path, value: dict, *, ascii_only: bool = False, indent: int | None = None) -> None:
    put(path, json.dumps(value, ensure_ascii=ascii_only, indent=indent))


def db_to_gain(db: float) -> float:
    db = min(6.0, max(-60.0, float(db)))
    return 0.0 if db <= -60.0 else 10.0 ** (db / 20.0)


def split_name(name: str) -> tuple[str, str]:
    """A file name without its extension, and the extension with its dot (or nothing)."""
    dot = name.rfind(".")
    return (name[:dot], name[dot:]) if 0 < dot < len(name) - 1 else (name, "")


def stored_name(name: str) -> str:
    """What the original called ``name`` is called in a song's folder."""
    ending = split_name(name)[1][1:]
    return f"source.{ending.lower()}" if ending.isascii() and ending.isalnum() else "source.bin"


# Names of originals: without an extension, with one that cannot be used, with dots in odd places.
FILE_NAMES = [
    "Song.m4a", "SONG.MP3", "README", ".demo", ".demo.wav", "Ends with a dot.", "Mix v1.2", "Take 1.wav~", "Take 2.wav backup",
    "archive.tar.gz", "Musik.t\u00f6ne", "A - B. C.flac", "...",
]


class Song:
    """Writes one song folder and keeps what a reader should find in it."""

    def __init__(self, songs: Path, *, seed: int = 0, song_id: str | None = None, n: int = 0, source: bool = True,
                 source_file: str = "source.wav"):
        self.stems = make_stems(n, seed) if n else None
        mix = np.clip(self.stems.astype(np.int64).sum(axis=0), -32767, 32767).astype(np.int16) if n else stereo(900, seed, 9000)
        source_bytes = wav_bytes(mix)
        self.id = song_id or f"{sha(source_bytes)[:16]}-htdemucs"
        self.dir = songs / self.id
        self.audio: dict[str, tuple[int, np.ndarray]] = {}  # level key -> (start, int16 [2, n]), in mixing order
        self.want: dict = {
            "state": "added", "state_with_live_lock": "splitting", "title": self.id, "artist": None,
            "source_name": None, "added_by": None, "created": 0, "kept": False,
            "source_file": None, "source_sha256": None, "can_split": source, "length_samples": None if source else 0,
            "decoder": "ffmpeg", "split": None, "parts": [], "ignored_parts": [], "mixes": [], "ignored_mixes": [],
        }
        if source:
            put(self.dir / source_file, source_bytes)
            self.want |= {"source_file": source_file, "source_sha256": sha(source_bytes)}

    def song_json(self, title: str | None, artist: str | None = None, source_name: str | None = None, *, added_by: str = "pmo",
                  created: float = T0, extra: dict | None = None, **how) -> None:
        """Without a title the file has none, and a reader takes ``source_name``."""
        value: dict = {"version": 1} | ({} if title is None else {"title": title})
        if artist is not None:
            value["artist"] = artist
        if self.want["source_file"]:
            value |= {"source": self.want["source_file"], "source_name": source_name}
        value |= {"added_by": added_by, "created": created} | (extra or {})
        put_json(self.dir / "song.json", value, **how)
        self.want |= {"title": title or split_name(source_name)[0], "artist": artist, "source_name": source_name, "added_by": added_by, "created": created}

    def split(self, title: str, chunk_samples: int, ready: list[bool], *, fmt: int = 2, kind: str = "file",
              pinned: bool = False, extra: dict | None = None) -> None:
        n = self.stems.shape[2]
        bounds = [(i, min(i + chunk_samples, n)) for i in range(0, n, chunk_samples)]
        assert len(bounds) == len(ready)
        stored = self.stems.copy()
        for (a, b), ok in zip(bounds, ready):
            if not ok:
                stored[:, :, a:b] = 0
                stored[:, :, a : a + (b - a) // 2] = 12345  # a half-written chunk: must not be read as audio
        put(self.dir / "stems.i16", stored.astype("<i2").tobytes())
        meta = {
            "id": self.id, "title": title, "model": self.id.split("-", 1)[1], "sources": SOURCES, "samplerate": RATE,
            "channels": 2, "num_samples": n, "chunk_samples": chunk_samples, "num_chunks": len(bounds),
            "chunks_ready": ready, "source_ext": ".wav", "created": float(T0 - 1000), "last_used": float(T0 - 500),
        }
        if fmt > 1:
            meta |= {"format": fmt, "kind": kind, "pinned": pinned}
        put_json(self.dir / "meta.json", meta | (extra or {}))
        if fmt > 1:
            put(self.dir / "used")
        done = all(ready)
        self.want |= {
            "state": "split" if done else "partly_split", "state_with_live_lock": "split" if done else "splitting",
            "can_split": not done and fmt <= 2, "length_samples": n, "kept": pinned,
            "split": {
                "format": fmt, "kind": kind, "may_modify": fmt <= 2, "sources": SOURCES, "num_samples": n,
                "chunk_samples": chunk_samples, "chunks_ready": ready,
                "chunk_sha256": [sha(self.stems[:, :, a:b].astype("<i2").tobytes()) if ok else None
                                 for (a, b), ok in zip(bounds, ready)],
            },
        }
        if self.want["title"] == self.id:
            self.want |= {"title": title, "created": T0 - 1000}
        for k, name in enumerate(SOURCES):
            self.audio[f"stem:{name}"] = (0, self.stems[k])

    def keep(self) -> None:
        put(self.dir / "keep")
        self.want["kept"] = True

    def part(self, part_id: str, name: str, start: int, pcm: np.ndarray, *, variant: str = "plain", created: float = T0,
             samples: int | None = None, extra: dict | None = None, **how) -> None:
        """Call in ``created`` order: that is the order of the list and of the mix."""
        n = pcm.shape[1]
        put(self.dir / "parts" / f"{part_id}.wav", wav_bytes(pcm, variant))
        put_json(self.dir / "parts" / f"{part_id}.json",
                 {"version": 1, "id": part_id, "name": name, "start": start, "samples": samples or n, "created": created}
                 | (extra or {}), **how)
        self.want["parts"].append({"id": part_id, "name": name, "start": start, "frames": n, "created": created,
                                   "sha256": sha(pcm.T.astype("<i2").tobytes())})
        self.audio[f"part:{part_id}"] = (start, pcm)
        if self.want["length_samples"] is not None:
            self.want["length_samples"] = max(self.want["length_samples"], start + n)

    def mix(self, mix_id: str, name: str, levels: dict, effective: dict[str, tuple[float, bool]] | None = None, *,
            created: float = T0, extra: dict | None = None, **how) -> None:
        """``effective`` is what a reader makes of the levels: key to (dB, muted). Default: the levels as written."""
        put_json(self.dir / "mixes" / f"{mix_id}.json",
                 {"version": 1, "id": mix_id, "name": name, "created": created, "levels": levels} | (extra or {}), **how)
        if effective is None:
            effective = {k: (v["gain_db"], v["muted"]) for k, v in levels.items()}
        gains = {k: 0.0 if effective.get(k, (0, False))[1] else db_to_gain(effective.get(k, (0, False))[0]) for k in self.audio}
        self.want["mixes"].append({"id": mix_id, "name": name, "created": created, "gains": gains,
                                   "unused_levels": sorted(k for k in levels if k not in self.audio)})

    def section(self, mix_id: str | None, start: int, count: int) -> tuple[np.ndarray, dict]:
        """The reference mix: float32 ``[2, count]``, every operation rounded to float32, not clamped."""
        gains = next(m["gains"] for m in self.want["mixes"] if m["id"] == mix_id) if mix_id else {k: 1.0 for k in self.audio}
        out = np.zeros((2, count), dtype=np.float32)
        for key, (at, pcm) in self.audio.items():
            a, b = max(start, at), min(start + count, at + pcm.shape[1])
            if a >= b or gains[key] == 0.0:
                continue
            x = pcm[:, a - at : b - at].astype(np.float32) / np.float32(32767)
            out[:, a - start : b - start] += x * np.float32(gains[key])
        assert out.dtype == np.float32
        return out, gains


# -------------------------------------------------------------------------------- the libraries


def build_main(root: Path, reference: Path) -> tuple[dict, list[dict]]:
    songs = root / "songs"
    put_json(root / "library.json", {"library_format": 3, "min_reader": 3, "min_writer": 3})
    put(root / "Read me.txt", README_TEXT)
    want: dict[str, dict] = {}
    hidden: dict[str, str] = {}

    # A song from today's version: format 1, no song.json, no used file.
    old = Song(songs, seed=1, n=4000)
    old.split("The Oldies - From before", 1500, [True, True, True], fmt=1)

    # A finished split with everything on it.
    full = Song(songs, seed=2, n=6000)
    full.split("Zo\u00eb & Bj\u00f6rk - Caf\u00e9 (tag title)", 2500, [True, True, True])
    full.song_json("Caf\u00e9 d\u00e9j\u00e0 vu", "Zo\u00eb & Bj\u00f6rk", "Caf\u00e9 d\u00e9j\u00e0 vu.m4a")
    full.keep()
    full.part("4f2a91c07b3e", "Rhodes", 0, stereo(3000, 21, 7000), created=T0 + 1)
    full.part("0c11aa22bb33", "Second guitar", 2200, stereo(5000, 22, 6500), created=T0 + 2)  # ends after the split parts
    full.part("a0b1c2d3e4f5", "Outro", 6500, stereo(500, 23, 8000), created=T0 + 3)  # starts after they end
    full.mix("0000000000a1", "Everything", {}, created=T0 + 10)
    full.mix("91c07b3e4f2a", "No bass", {"stem:bass": {"gain_db": 0, "muted": True},
                                         "part:4f2a91c07b3e": {"gain_db": -3, "muted": False}}, created=T0 + 11)
    full.mix("0000000000a3", "Names a part that is gone", {
        "part:deadbeef0000": {"gain_db": -6, "muted": True}, "stem:vocals": {"gain_db": -7.5, "muted": False},
        "part:4f2a91c07b3e": {"gain_db": 2.25, "muted": False}}, created=T0 + 12)
    full.mix("0000000000a4", "Too loud", {k: {"gain_db": 6, "muted": False} for k in full.audio}, created=T0 + 13)
    full.mix("0000000000a5", "Only the outro", {
        k: {"gain_db": 0, "muted": k != "part:a0b1c2d3e4f5"} for k in full.audio}, created=T0 + 13)  # same time: id decides

    # A partial split by the built-in decoder, with an unknown key and an unfinished temporary file.
    partial = Song(songs, seed=3, n=5000)
    partial.split("Half way", 1100, [True, True, False, True, False], extra={"x_unknown": {"keep": "me", "n": 7}})
    partial.song_json("Half way", None, "half way.wav", added_by="stem-splitter")
    put(partial.dir / "decoder", "builtin\n")
    partial.want["decoder"] = "builtin"
    put(partial.dir / "meta.json.4242.0badf00d.tmp", '{"id": "' + partial.id + '", "chunks_rea')

    # Added, not split. Japanese as UTF-8.
    added = Song(songs, seed=4)
    added.song_json("\u304d\u3089\u304d\u3089\u661f", "\u5c71\u7530\u592a\u90ce", "\u304d\u3089\u304d\u3089\u661f.wav")
    added.keep()

    # Added with an emoji (as JSON escapes) and a title in decomposed form ("e" plus a combining accent).
    emoji = Song(songs, seed=5)
    emoji.song_json("Re\u0301sume\u0301 \U0001f3b8\U0001f469\u200d\U0001f3a4", "\U0001f525", "\U0001f3b8.wav", ascii_only=True)

    # Made only of parts, one per WAV header a reader must accept.
    parts = Song(songs, song_id="parts7f3a9c1e5b20-none", source=False)
    parts.song_json("Logic export", "Me")
    parts.keep()
    extremes = stereo(1200, 31, 9000)
    extremes[:, 0], extremes[:, 1] = -32768, 32767  # a copied 16-bit file may hold -32768
    parts.part("000000000001", "Dr\u00fcms", 0, extremes, created=T0 + 1)
    parts.part("000000000002", "Bass \U0001f3b8", 300, stereo(2000, 32, 5000), variant="extra-chunks", created=T0 + 2)
    parts.part("000000000003", "\u6b4c", 1999, stereo(1, 33, 9000), variant="fmt18", created=T0 + 3)
    parts.part("000000000004", "Keys", 1000, stereo(700, 34, 6000), variant="extensible", created=T0 + 4)
    parts.part("000000000005", "Strings", 2500, stereo(900, 35, 7000), variant="size-unknown", created=T0 + 5)
    parts.part("000000000006", "Horns", 50, stereo(333, 36, 7000), variant="half-frame", created=T0 + 6)
    parts.mix("0000000000b1", "Quiet keys", {"part:000000000004": {"gain_db": -12.5, "muted": False},
                                             "part:000000000002": {"gain_db": 1, "muted": True}})

    # Marked as deleted: gone, whatever else is in the folder.
    gone = Song(songs, seed=6)
    gone.song_json("Deleted", None, "deleted.wav")
    gone.keep()
    put(gone.dir / "deleted")
    hidden[gone.id] = "deleted"

    # song.json is damaged but meta.json is fine: the title comes from meta.json.
    broken = Song(songs, seed=7, n=2000)
    broken.split("Title from meta.json", 2000, [True])
    put(broken.dir / "song.json", '{"version": 1, "title": "cut of')

    # song.json is damaged and there is no split: not shown, never removed.
    lost = Song(songs, seed=8)
    put(lost.dir / "song.json", "not json")
    hidden[lost.id] = "damaged"

    # Unknown files, keys and values, and parts and mixes that must be passed over.
    odd = Song(songs, seed=9, n=3000)
    odd.split("Odd", 1000, [True, True, True])
    odd.song_json("Odd but fine", None, "odd.wav", extra={"artist": 12, "x_future": [1, {"a": None}]}, indent=2)
    put(odd.dir / "notes.txt", "A file nobody knows.\n")
    put(odd.dir / "extras" / "more.bin", bytes(range(16)))
    odd.part("00000000000a", "Good", 100, stereo(800, 41, 6000), created=T0 + 1, samples=999,
             extra={"color": "red", "start": 100.0})
    folder = odd.dir / "parts"
    tiny = stereo(50, 42, 5000)

    def bad_part(part_id: str, wav: bytes | None, **change) -> None:
        if wav is not None:
            put(folder / f"{part_id}.wav", wav)
        put_json(folder / f"{part_id}.json", {"version": 1, "id": part_id, "name": "Bad", "start": 0, "samples": 50,
                                               "created": T0} | change)
        odd.want["ignored_parts"].append(part_id)

    bad_part("0000000000c1", None)                                   # no WAV
    bad_part("0000000000c2", wav_bytes(tiny, rate=48000))            # not 44.1 kHz
    bad_part("0000000000c3", wav_bytes(tiny), start=-1)              # before the song
    bad_part("0000000000c4", wav_bytes(tiny), id="0000000000ff")     # the id is another file's
    bad_part("0000000000c5", b"RIFF")                                # not a whole header
    bad_part("0000000000c6", wav_bytes(tiny), start=1.5)             # not a whole number
    put(folder / "0000000000c7.wav", wav_bytes(tiny))                # damaged description
    put(folder / "0000000000c7.json", "[]")
    odd.want["ignored_parts"].append("0000000000c7")
    put(folder / "0000000000c8.wav", wav_bytes(tiny))                # a WAV with no description: not a part at all
    put(folder / "00000000000a copy.json", (folder / "00000000000a.json").read_bytes())  # copied by hand
    put(folder / "0000000000c9.wav.77.aa.tmp", wav_bytes(tiny)[:60])

    odd.mix("0000000000d1", "Odd levels", {
        "stem:drums": {"gain_db": -60, "muted": False}, "stem:bass": {"gain_db": 40, "muted": False, "solo": True},
        "stem:other": {"gain_db": "-3", "muted": 1}, "stem:vocals": {"gain_db": True},
        "part:00000000000a": "loud", "stem:kazoo": {"gain_db": 0, "muted": False}, "bus:reverb": {"send": 0.5},
    }, {"stem:drums": (-60, False), "stem:bass": (6, False)}, created=T0 + 1, extra={"x_future": True})
    put_json(odd.dir / "mixes" / "0000000000d2.json", {"version": 1, "id": "0000000000d2", "created": T0 + 2, "levels": []})
    odd.want["mixes"].append({"id": "0000000000d2", "name": "0000000000d2", "created": T0 + 2,
                              "gains": {k: 1.0 for k in odd.audio}, "unused_levels": []})
    put(odd.dir / "mixes" / "0000000000d3.json", '{"version": 1, "id": "0000000000d3"')
    odd.want["ignored_mixes"].append("0000000000d3")

    # A kept live session: pinned in meta.json, which also counts as kept.
    live = Song(songs, seed=10, n=2400, song_id="live7f3a9c1e5b20-htdemucs")
    live.split("Live session", 1200, [True, True], kind="capture", pinned=True)

    # meta.json from a later format: may be read, must not be changed, so it can't be finished here.
    newer = Song(songs, seed=11, n=2100)
    newer.split("From a later version", 700, [True, False, True], fmt=3, extra={"x_future": 1})

    # No title anywhere: the original's name, which has no extension to take off.
    plain_name = Song(songs, seed=14, source_file="source.bin")
    plain_name.song_json(None, None, "README")
    dotted = Song(songs, seed=15, source_file="source.bin")
    dotted.song_json(None, "Me", ".demo")

    # An extension with a character that is not a letter or digit: stored as source.bin, whatever source_name says.
    odd_ending = Song(songs, seed=16, source_file="source.bin")
    odd_ending.song_json(None, None, "Take 1.wav~")

    # Times with fractions. By whole seconds, or by id, the order would be another one.
    quick = Song(songs, song_id="parts0a1b2c3d4e5f-none", source=False)
    quick.song_json("Added in one go", None, created=T0 + 0.5)
    quick.keep()
    quick.part("ffffffffff01", "First", 0, stereo(60, 51, 5000), created=T0 + 1.25)
    quick.part("888888888802", "Second", 20, stereo(60, 52, 5000), created=T0 + 1.5)
    quick.part("000000000d03", "Third", 40, stereo(60, 53, 5000), created=T0 + 1.75)
    quick.mix("ffffffffffb1", "First version", {}, created=T0 + 2.0625)
    quick.mix("0000000000e2", "Second version", {"part:888888888802": {"gain_db": -6, "muted": False}}, created=T0 + 2.125)

    # A later meta.json with a person's own work beside it, which any app may write.
    personal = Song(songs, seed=17, n=1400)
    personal.split("Title in meta.json", 700, [True, False], fmt=3)
    personal.song_json("My own title", "Me", "newer.wav")
    personal.keep()
    personal.part("0000000000e1", "Clap", 1300, stereo(200, 54, 5000), created=T0 + 1)
    personal.mix("0000000000e3", "Without drums", {"stem:drums": {"gain_db": 0, "muted": True}}, created=T0 + 2)

    for song in (old, full, partial, added, emoji, parts, broken, odd, live, newer, plain_name, dotted, odd_ending, quick, personal):
        want[song.id] = song.want

    # Not songs.
    put(songs / ".new-5d1e0c9b8a77" / "song.json", '{"version": 1, "title": "Still being added"}')
    put(songs / ".new-5d1e0c9b8a77" / "keep")
    trash = f".trash-{gone.id}-1b2c3d4e"
    put(songs / trash / "deleted")
    put_json(songs / trash / "song.json", {"version": 1, "title": "Being removed"})
    put_json(songs / f"{added.id} copy" / "song.json", {"version": 1, "title": "Copied by hand"})
    put(songs / "empty-name" / "note.txt", "Not a song.\n")
    put(songs / "stray.txt", "Not a song.\n")
    put(root / ".moving" / old.id / "source.wav", b"RIFF")
    for name in (".new-5d1e0c9b8a77", trash, f"{added.id} copy", "empty-name", "stray.txt"):
        hidden[name] = "not_a_song"

    sections = []
    for name, song, mix_id, start, count in [
        ("full-no-mix-first-chunks", full, None, 1900, 1000),       # chunk border at 2500, a part starting at 2200
        ("full-no-bass", full, "91c07b3e4f2a", 2600, 800),          # a part ending at 3000
        ("full-missing-part", full, "0000000000a3", 0, 600),
        ("full-end-of-split", full, "0000000000a1", 5700, 1700),    # the split ends at 6000, the song at 7200
        ("full-too-loud", full, "0000000000a4", 2200, 800),         # goes over full scale
        ("full-only-outro", full, "0000000000a5", 6300, 800),
        ("parts-no-mix", parts, None, 0, 1100),
        ("parts-quiet-keys", parts, "0000000000b1", 900, 2600),
        ("odd-levels", odd, "0000000000d1", 700, 700),
        ("partial-ready-chunks", partial, None, 1000, 1200),        # chunks 0 and 1, both ready
    ]:
        out, gains = song.section(mix_id, start, count)
        raw = out.astype("<f4").tobytes()
        put(reference / f"{name}.f32", raw)
        sections.append({
            "name": name, "song": song.id, "mix": mix_id, "start": start, "count": count,
            "file": f"reference/{name}.f32", "sha256": sha(raw), "gains": gains, "peak": float(np.abs(out).max()),
        })
    return {"open": "read_write", "songs": dict(sorted(want.items())), "hidden": dict(sorted(hidden.items()))}, sections


def build(out: Path) -> None:
    """Write the whole folder into ``out``, which must not exist."""
    put(out / ".gitattributes", "* -text\n")
    main, sections = build_main(out / "main", out / "reference")
    libraries = {"main": main}

    # A later version raised min_writer: read, change nothing.
    root = out / "newer-writer"
    put_json(root / "library.json", {"library_format": 4, "min_reader": 3, "min_writer": 4, "x_future": True})
    song = Song(root / "songs", seed=12)
    song.song_json("Readable", "Later version", "readable.wav")
    libraries["newer-writer"] = {"open": "read_only", "songs": {song.id: song.want}, "hidden": {}}

    # A later version raised min_reader: don't open. The song is there to show that it is not listed.
    root = out / "newer-reader"
    put_json(root / "library.json", {"library_format": 4, "min_reader": 4, "min_writer": 4})
    Song(root / "songs", seed=13).song_json("Must not be listed", None, "no.wav")
    libraries["newer-reader"] = {"open": "too_new", "songs": {}, "hidden": {}}

    put(out / "damaged" / "library.json", '{"library_format": 3, "min_re')
    libraries["damaged"] = {"open": "damaged", "songs": {}, "hidden": {}}

    expected = {
        "about": "Written by scripts/make_golden_library_v3.py. See native/golden/README.md and docs/library-format.md.",
        "reader_format": 3,
        "mix_tolerance": MIX_TOLERANCE,
        "file_names": [{"source_name": n, "source_file": stored_name(n), "title": split_name(n)[0]} for n in FILE_NAMES],
        "libraries": libraries,
        "mix_sections": sections,
        "files": tree_hashes(out),
    }
    put(out / "expected.json", json.dumps(expected, indent=1, ensure_ascii=True) + "\n")
    total = sum(f.stat().st_size for f in out.rglob("*") if f.is_file())
    if total >= MAX_BYTES:
        raise SystemExit(f"{FOLDER_NAME} is {total} bytes; the limit is {MAX_BYTES}")


def tree_hashes(root: Path) -> dict[str, str]:
    """Path (with ``/``) to SHA-256, for every file. Finder's ``.DS_Store`` is not ours."""
    files = {p.relative_to(root).as_posix(): p for p in root.rglob("*") if p.is_file() and p.name != ".DS_Store"}
    return {name: sha(files[name].read_bytes()) for name in sorted(files)}


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--out", type=Path, default=DEFAULT_OUT)
    ap.add_argument("--check", action="store_true", help="rebuild in a temp folder and compare with --out")
    args = ap.parse_args()
    with tempfile.TemporaryDirectory() as tmp:
        fresh = Path(tmp) / FOLDER_NAME
        build(fresh)
        if args.check:
            new, old = tree_hashes(fresh), tree_hashes(args.out)
            different = sorted(n for n in new.keys() | old.keys() if new.get(n) != old.get(n))
            for name in different[:20]:
                print(f"differs: {name}")
            print(f"{FOLDER_NAME} differs from a fresh build" if different else f"{FOLDER_NAME} is up to date")
            return 1 if different else 0
        if args.out.exists():
            if args.out.name != FOLDER_NAME:
                raise SystemExit(f"refusing to replace {args.out}: not a folder named '{FOLDER_NAME}'")
            shutil.rmtree(args.out)
        shutil.copytree(fresh, args.out)
    files = [f for f in args.out.rglob("*") if f.is_file()]
    print(f"wrote {args.out} ({len(files)} files, {sum(f.stat().st_size for f in files) / 1024:.0f} KiB)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
