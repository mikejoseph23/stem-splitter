"""The format 3 test library (``native/golden/library-v3/``) against its document.

``MiniReader`` below is written only from ``docs/library-format.md``. It shares nothing with
the generator or the product code, so when it agrees with ``expected.json`` the document says
enough for somebody else to write a reader.
"""

import hashlib
import json
import os
import re
import struct
import subprocess
import sys
import time
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parent.parent
GOLDEN = REPO / "native" / "golden" / "library-v3"
EXPECTED = json.loads((GOLDEN / "expected.json").read_text(encoding="utf-8"))
SONGS = [(lib, song) for lib, want in EXPECTED["libraries"].items() for song in want["songs"]]

SONG_ID = re.compile(r"([0-9a-f]{16}|live[0-9a-f]{12})-[A-Za-z0-9][A-Za-z0-9._-]{0,63}|parts[0-9a-f]{12}-none")
ITEM_FILE = re.compile(r"([0-9a-f]{12})\.json")


def sha(data):
    return hashlib.sha256(data).hexdigest()


def number(v):
    return v if type(v) in (int, float) else None


def whole(v):
    return int(v) if number(v) is not None and v == int(v) else None


def text(v):
    return v if isinstance(v, str) and v else None


def without_extension(name):
    """A dot at the very start or end does not begin an extension."""
    match = re.fullmatch(r"(.+)\.[^.]+", name or "", re.DOTALL)
    return match[1] if match else name


def load(path):
    """The JSON object in ``path``; None when it is missing or damaged."""
    try:
        value = json.loads(path.read_bytes().decode("utf-8"))
    except (FileNotFoundError, ValueError):
        return None
    return value if isinstance(value, dict) else None


def read_wav(path):
    """The sample bytes of an added part, or None when a reader must pass it over."""
    try:
        raw = path.read_bytes()
    except FileNotFoundError:
        return None
    if raw[:4] != b"RIFF" or raw[8:12] != b"WAVE":
        return None
    at, fmt = 12, None
    while at + 8 <= len(raw):
        tag, size = raw[at : at + 4], struct.unpack_from("<I", raw, at + 4)[0]
        body = raw[at + 8 : at + 8 + size]
        if tag == b"fmt ":
            fmt = body
        elif tag == b"data":
            if fmt is None or len(fmt) not in (16, 18, 40):
                return None
            kind, channels, rate, _, _, bits = struct.unpack_from("<HHIIHH", fmt)
            pcm = kind == 1 or (kind == 0xFFFE and fmt[24:26] == b"\x01\x00")
            body = body[: len(body) // 4 * 4]
            return body if pcm and (channels, rate, bits) == (2, 44100, 16) and body else None
        at += 8 + size + size % 2
    return None


class MiniReader:
    def __init__(self, root):
        self.root = root
        numbers = load(root / "library.json") or {}
        lib, reader, writer = (whole(numbers.get(k)) for k in ("library_format", "min_reader", "min_writer"))
        if None in (lib, reader, writer):
            self.open = "damaged"
        else:
            self.open = "too_new" if reader > 3 else "read_only" if writer > 3 else "read_write"

    def folders(self):
        songs = self.root / "songs"
        if self.open in ("damaged", "too_new") or not songs.is_dir():
            return []
        return [p for p in songs.iterdir() if p.is_dir() and SONG_ID.fullmatch(p.name)]

    def songs(self):
        return {p.name: s for p in self.folders() if (s := Song(p)).shown}


class Song:
    def __init__(self, folder):
        self.dir = folder
        meta, song = load(folder / "meta.json"), load(folder / "song.json")
        if meta and (meta.get("id") != folder.name or not (folder / "stems.i16").exists()):
            meta = None
        self.meta, self.song = meta, song or {}
        ready = meta["chunks_ready"] if meta else []
        lock = folder / "writer.lock"
        if (folder / "deleted").exists():
            self.state = "gone"
        elif meta and all(ready):
            self.state = "split"
        elif lock.exists() and time.time() - lock.stat().st_mtime <= 60:
            self.state = "splitting"
        else:
            self.state = "partly_split" if meta else "added" if song is not None else "damaged"
        self.shown = self.state not in ("gone", "damaged")
        if not self.shown:
            return
        self.source = self.find_source()
        self.source_name = text(self.song.get("source_name"))
        self.title = (text(self.song.get("title")) or text((meta or {}).get("title"))
                      or without_extension(self.source_name) or folder.name)
        created = number(self.song.get("created"))
        self.created = created if created is not None else number((meta or {}).get("created")) or 0
        self.kept = (folder / "keep").exists() or bool(meta and meta.get("pinned") is True)
        self.format = (meta or {}).get("format", 1)
        self.can_split = bool(self.source) and self.state != "split" and not folder.name.endswith("-none") and self.format <= 2
        word = folder / "decoder"
        self.decoder = word.read_text().strip().lower() if word.exists() else "ffmpeg"
        self.parts, self.ignored_parts = self.items("parts", self.read_part)
        self.mixes, self.ignored_mixes = self.items("mixes", lambda item, _: item)
        # What sounds, in mixing order: level key -> (first position, samples, reader of [left, right] at an index).
        self.sounds = {}
        if meta:
            self.stems = (folder / "stems.i16").read_bytes()
            for s, name in enumerate(meta["sources"]):
                self.sounds[f"stem:{name}"] = (0, meta["num_samples"], self.stem_reader(s))
        for part in self.parts:
            self.sounds[f"part:{part['id']}"] = (
                part["start"], part["frames"], lambda i, pcm=part["pcm"]: struct.unpack_from("<hh", pcm, i * 4))
        ends = [start + count for start, count, _ in self.sounds.values()]
        self.length = max(ends, default=0) if meta or not self.source else None

    def find_source(self):
        name = self.song.get("source")
        if isinstance(name, str) and re.fullmatch(r"source\.[A-Za-z0-9]+", name) and (self.dir / name).is_file():
            return name
        name = "source" + self.meta["source_ext"] if self.meta else ""
        return name if name and (self.dir / name).is_file() else None

    def items(self, folder, accept):
        good, bad = [], []
        for path in (self.dir / folder).glob("*.json"):
            if not (m := ITEM_FILE.fullmatch(path.name)):
                continue
            value = load(path)
            item = None
            if value is not None and value.get("id") == m[1]:
                item = {"id": m[1], "name": text(value.get("name")) or m[1], "created": number(value.get("created")) or 0,
                        "raw": value}
                item = accept(item, path)
            if item:
                good.append(item)
            else:
                bad.append(m[1])
        return sorted(good, key=lambda i: (i["created"], i["id"])), sorted(bad)

    def read_part(self, item, path):
        start, pcm = whole(item["raw"].get("start")), read_wav(path.with_suffix(".wav"))
        if start is None or start < 0 or pcm is None:
            return None
        return item | {"start": start, "pcm": pcm, "frames": len(pcm) // 4}

    def stem_reader(self, s):
        n, chunk, ready = self.meta["num_samples"], self.meta["chunk_samples"], self.meta["chunks_ready"]

        def read(i):
            if not ready[i // chunk]:
                return (0, 0)
            return tuple(struct.unpack_from("<h", self.stems, ((s * 2 + c) * n + i) * 2)[0] for c in range(2))

        return read

    def chunk_sha(self, i):
        n, chunk = self.meta["num_samples"], self.meta["chunk_samples"]
        if not self.meta["chunks_ready"][i]:
            return None
        a, b = i * chunk, min((i + 1) * chunk, n)
        runs = range(len(self.meta["sources"]) * 2)
        return sha(b"".join(self.stems[(run * n + a) * 2 : (run * n + b) * 2] for run in runs))

    def gains(self, mix):
        levels = mix["raw"].get("levels") if mix else {}
        levels = levels if isinstance(levels, dict) else {}
        out = {}
        for key in self.sounds:
            level = levels.get(key) if isinstance(levels.get(key), dict) else {}
            db = min(6, max(-60, number(level.get("gain_db")) or 0))
            out[key] = 0.0 if level.get("muted") is True or db <= -60 else 10 ** (db / 20)
        return out, sorted(set(levels) - set(self.sounds))

    def mix(self, gains, start, count, scale=32767):
        """The sum in plain doubles, on purpose: a different way of adding must still be within the tolerance."""
        out = [0.0] * (2 * count)
        for key, (first, length, read) in self.sounds.items():
            for p in range(max(start, first), min(start + count, first + length)):
                left, right = read(p - first)
                out[p - start] += left / scale * gains[key]
                out[count + p - start] += right / scale * gains[key]
        return out


def describe(song):
    """The song in the shape of ``expected.json`` (without ``state_with_live_lock``)."""
    meta = song.meta
    return {
        "state": song.state, "title": song.title, "artist": text(song.song.get("artist")),
        "source_name": song.source_name, "added_by": text(song.song.get("added_by")), "created": song.created,
        "kept": song.kept, "source_file": song.source,
        "source_sha256": sha((song.dir / song.source).read_bytes()) if song.source else None,
        "can_split": song.can_split, "length_samples": song.length, "decoder": song.decoder,
        "split": meta and {
            "format": song.format, "kind": meta.get("kind", "file"), "may_modify": song.format <= 2,
            "sources": meta["sources"], "num_samples": meta["num_samples"], "chunk_samples": meta["chunk_samples"],
            "chunks_ready": meta["chunks_ready"], "chunk_sha256": [song.chunk_sha(i) for i in range(meta["num_chunks"])],
        },
        "parts": [{k: p[k] for k in ("id", "name", "start", "frames", "created")} | {"sha256": sha(p["pcm"])}
                  for p in song.parts],
        "ignored_parts": song.ignored_parts,
        "mixes": [{k: m[k] for k in ("id", "name", "created")} | {"gains": pytest.approx(g, rel=1e-12), "unused_levels": u}
                  for m in song.mixes for g, u in [song.gains(m)]],
        "ignored_mixes": song.ignored_mixes,
    }


# ------------------------------------------------------------------------------------- tests


def test_generator_reproduces_the_committed_files():
    proc = subprocess.run([sys.executable, str(REPO / "scripts" / "make_golden_library_v3.py"), "--check"],
                          capture_output=True, text=True, cwd=REPO)
    assert proc.returncode == 0, proc.stdout + proc.stderr


def test_the_list_of_hashes_covers_every_file():
    found = {p.relative_to(GOLDEN).as_posix(): sha(p.read_bytes())
             for p in GOLDEN.rglob("*") if p.is_file() and p.name not in ("expected.json", ".DS_Store")}
    assert found == EXPECTED["files"]
    assert all(name.isascii() for name in found)


@pytest.mark.parametrize("library", sorted(EXPECTED["libraries"]))
def test_a_library_opens_and_lists_as_expected(library):
    want, reader = EXPECTED["libraries"][library], MiniReader(GOLDEN / library)
    assert reader.open == want["open"]
    assert set(reader.songs()) == set(want["songs"])
    names = {p.name for p in (GOLDEN / library / "songs").iterdir()} if reader.open.startswith("read") else set()
    assert names - set(want["songs"]) == set(want["hidden"])
    for name, why in want["hidden"].items():
        folder = GOLDEN / library / "songs" / name
        got = Song(folder).state if folder in reader.folders() else "not_a_song"
        assert got == {"deleted": "gone"}.get(why, why)


@pytest.mark.parametrize("library, song_id", SONGS)
def test_a_song_reads_as_expected(library, song_id):
    want = dict(EXPECTED["libraries"][library]["songs"][song_id])
    del want["state_with_live_lock"]
    assert describe(Song(GOLDEN / library / "songs" / song_id)) == want


def test_what_an_original_is_called_and_its_title():
    for want in EXPECTED["file_names"]:
        title = without_extension(want["source_name"])
        ending = want["source_name"][len(title) + 1 :]
        assert title == want["title"]
        assert want["source_file"] == ("source." + ending.lower() if re.fullmatch(r"[A-Za-z0-9]+", ending) else "source.bin")


@pytest.mark.parametrize("library, song_id", SONGS)
def test_a_live_lock_changes_the_state_and_an_old_one_does_not(library, song_id, tmp_path):
    want, folder = EXPECTED["libraries"][library]["songs"][song_id], tmp_path / song_id
    folder.mkdir()
    for path in (GOLDEN / library / "songs" / song_id).iterdir():
        if path.is_file():
            (folder / path.name).write_bytes(path.read_bytes())
    lock = folder / "writer.lock"
    lock.write_text("{}")
    assert Song(folder).state == want["state_with_live_lock"]
    old = time.time() - 61
    os.utime(lock, (old, old))
    assert Song(folder).state == want["state"]


@pytest.mark.parametrize("want", EXPECTED["mix_sections"], ids=lambda s: s["name"])
def test_a_mixed_section_is_within_the_tolerance(want):
    raw = (GOLDEN / want["file"]).read_bytes()
    assert sha(raw) == want["sha256"]
    reference = struct.unpack(f"<{2 * want['count']}f", raw)
    song = Song(GOLDEN / "main" / "songs" / want["song"])
    gains, _ = song.gains(next((m for m in song.mixes if m["id"] == want["mix"]), None))
    assert gains == pytest.approx(want["gains"], rel=1e-12)

    def worst(mixed):
        return max(abs(a - b) for a, b in zip(mixed, reference))

    assert worst(song.mix(gains, want["start"], want["count"])) <= EXPECTED["mix_tolerance"] / 2
    assert max(map(abs, reference)) == pytest.approx(want["peak"])
    # The tolerance still catches the usual mistake.
    assert worst(song.mix(gains, want["start"], want["count"], scale=32768)) > EXPECTED["mix_tolerance"]
