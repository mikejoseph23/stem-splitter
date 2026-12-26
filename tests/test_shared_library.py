"""The song library shared by several apps (format 3) through the product code.

``test_library_v3_golden.py`` checks the test library against its document with a reader of its
own; here ``stem_splitter`` has to say the same, and to add, split, delete, keep and clean up by
the same rules. Moments between two steps are reached with hooks or a second process.
"""

import hashlib
import json
import os
import shutil
import subprocess
import sys
import threading
import time
from pathlib import Path

import numpy as np
import pytest
from fastapi.testclient import TestClient

from stem_splitter import cache as cache_mod
from stem_splitter import library as lib
from stem_splitter.cache import LibraryUnavailable, StemCache, TrackNotFound, default_library
from stem_splitter.engine import FakeSeparator
from stem_splitter.jobs import ERROR, JobManager
from stem_splitter.server import create_app

REPO = Path(__file__).resolve().parent.parent
GOLDEN = REPO / "native" / "golden" / "library-v3"
EXPECTED = json.loads((GOLDEN / "expected.json").read_text(encoding="utf-8"))
SONGS = [(name, song) for name, want in EXPECTED["libraries"].items() for song in want["songs"]]
SONG = "aaaaaaaaaaaaaaaa-fake"
OTHER = "bbbbbbbbbbbbbbbb-fake"
CHUNK, N = 100, 250


def sha(data):
    return hashlib.sha256(data).hexdigest()


def snapshot(root):
    return {p.relative_to(root).as_posix(): (sha(p.read_bytes()), p.stat().st_mtime_ns) if p.is_file() else None
            for p in root.rglob("*")}


def copy_golden(name, tmp_path):
    return Path(shutil.copytree(GOLDEN / name, tmp_path / name))


@pytest.fixture
def source(tmp_path):
    path = tmp_path / "My Song.npy"
    wav = np.random.default_rng(1).uniform(-0.5, 0.5, (2, N)).astype(np.float32)
    np.save(path, wav)
    return path


@pytest.fixture
def make(tmp_path):
    made = []

    def open_library(root=None, **options):
        options = {"shared": True, "recent_use_seconds": 0, "delete_grace_seconds": 0, "add_wait_seconds": 0.2} | options
        made.append(StemCache(root or tmp_path / "library", **options))
        return made[-1]

    yield open_library
    for cache in made:
        cache.close()


def split(cache, source, track_id=SONG, chunks=3, **options):
    cache.create_track(track_id, title="My Song", model="fake", sources=["a", "b", "c", "d"], num_samples=N,
                       source_path=source, chunk_samples=CHUNK, **options)
    for i in range(chunks):
        start, end = cache.chunk_bounds(track_id, i)
        cache.write_chunk(track_id, i, np.full((4, 2, end - start), 0.25, dtype=np.float32))
    cache.release_writer(track_id)
    return cache.songs_root / track_id


def wait_until(condition, timeout=10):
    deadline = time.monotonic() + timeout
    while not condition():
        assert time.monotonic() < deadline, "timed out"
        time.sleep(0.01)


# ------------------------------------------------------------------------ the test library


def describe(song):
    meta = song.meta

    def chunk_sha(i):
        if not meta["chunks_ready"][i]:
            return None
        start = i * meta["chunk_samples"]
        end = min(start + meta["chunk_samples"], meta["num_samples"])
        return sha(lib.read_stems(song.folder / "stems.i16", meta, start, end).tobytes())

    def mix(m):
        gains = lib.gains_for(song, m)
        return {"id": m.id, "name": m.name, "created": m.created, "gains": pytest.approx(gains, rel=1e-12),
                "unused_levels": sorted(set(m.levels) - set(gains))}

    return {
        "state": song.state, "title": song.title, "artist": song.artist, "source_name": song.source_name,
        "added_by": song.added_by, "created": song.created, "kept": song.kept, "source_file": song.source_file,
        "source_sha256": sha((song.folder / song.source_file).read_bytes()) if song.source_file else None,
        "can_split": song.can_split, "length_samples": song.length_samples, "decoder": song.decoder,
        "split": meta and {
            "format": lib.meta_format(meta), "kind": meta.get("kind", "file"),
            "may_modify": lib.meta_format(meta) <= lib.FORMAT_VERSION,
            "sources": meta["sources"], "num_samples": meta["num_samples"], "chunk_samples": meta["chunk_samples"],
            "chunks_ready": meta["chunks_ready"], "chunk_sha256": [chunk_sha(i) for i in range(meta["num_chunks"])],
        },
        "parts": [{"id": p.id, "name": p.name, "start": p.start, "frames": p.frames, "created": p.created,
                   "sha256": sha(p.read(0, p.frames).T.tobytes())} for p in song.parts],
        "ignored_parts": song.ignored_parts,
        "mixes": [mix(m) for m in song.mixes],
        "ignored_mixes": song.ignored_mixes,
    }


@pytest.mark.parametrize("name", sorted(EXPECTED["libraries"]))
def test_a_library_opens_and_lists_as_expected(name, make, tmp_path):
    want, cache = EXPECTED["libraries"][name], make(copy_golden(name, tmp_path))
    assert cache.access == want["open"]
    assert {s.id for s in cache.songs()} == set(want["songs"])
    assert {t["id"] for t in cache.list_tracks()} == {i for i, s in want["songs"].items() if s["split"]}
    for hidden, why in want["hidden"].items():
        if why == "not_a_song":
            assert not lib.is_song_id(hidden) or not (GOLDEN / name / "songs" / hidden).is_dir()
        else:
            assert lib.read_song(GOLDEN / name / "songs" / hidden).state == {"deleted": "gone"}.get(why, why)


@pytest.mark.parametrize("name, song_id", SONGS)
def test_a_song_reads_as_expected(name, song_id, tmp_path):
    want = dict(EXPECTED["libraries"][name]["songs"][song_id])
    live = want.pop("state_with_live_lock")
    folder = shutil.copytree(GOLDEN / name / "songs" / song_id, tmp_path / song_id)
    assert describe(lib.read_song(folder)) == want
    (folder / "writer.lock").write_text("{}")
    assert lib.read_song(folder).state == live
    os.utime(folder / "writer.lock", (time.time() - 61,) * 2)
    assert lib.read_song(folder).state == want["state"]


@pytest.mark.parametrize("want", EXPECTED["file_names"], ids=lambda n: ascii(n["source_name"]))
def test_what_an_original_is_called_and_its_title(want, make, tmp_path):
    (tmp_path / "in").mkdir()
    source = tmp_path / "in" / "x"
    source.write_bytes(b"audio")
    cache = make()
    cache.add_song(SONG, title="T", source_path=source, source_name=want["source_name"])
    song = json.loads((cache.songs_root / SONG / "song.json").read_text())
    assert (song["source"], song["source_name"]) == (want["source_file"], want["source_name"])
    assert (cache.songs_root / SONG / want["source_file"]).read_bytes() == b"audio"
    assert lib.song_title(SONG, {"source_name": want["source_name"]}, None) == want["title"]


@pytest.mark.parametrize("want", EXPECTED["mix_sections"], ids=lambda s: s["name"])
def test_a_mixed_section_is_within_the_tolerance(want):
    song = lib.read_song(GOLDEN / "main" / "songs" / want["song"])
    gains = lib.gains_for(song, next((m for m in song.mixes if m.id == want["mix"]), None))
    assert gains == pytest.approx(want["gains"], rel=1e-12)
    reference = np.fromfile(GOLDEN / want["file"], dtype="<f4").reshape(2, -1)
    mixed = lib.mix_section(song, gains, want["start"], want["count"])
    assert np.max(np.abs(mixed - reference)) <= EXPECTED["mix_tolerance"]


@pytest.mark.parametrize("name", ["newer-writer", "newer-reader", "damaged"])
def test_a_library_that_may_not_be_written_stays_byte_for_byte(name, make, tmp_path, source):
    root = copy_golden(name, tmp_path)
    before = snapshot(root)
    cache = make(root, max_bytes=0)
    song = next(iter(EXPECTED["libraries"][name]["songs"]), SONG)
    for change in (lambda: cache.add_song(SONG, title="x", source_path=source), lambda: split(cache, source),
                   lambda: cache.delete(song), lambda: cache.set_keep(song, True)):
        with pytest.raises(LibraryUnavailable):
            change()
    assert cache.evict() == []
    for track in cache.list_tracks():
        cache.read_chunk(track["id"], track["chunks_ready"].index(True))
        cache.write_peaks(track["id"], {})
    with TestClient(create_app(cache=cache, separator=FakeSeparator())) as client:
        assert client.get("/api/tracks").status_code == 200
        reply = client.post("/api/tracks", files={"file": ("a.wav", b"some bytes")})
        assert reply.status_code == 409 and "song library" in reply.json()["detail"]
        if song != SONG:
            assert client.delete(f"/api/tracks/{song}").status_code == 409
    cache.close()
    assert snapshot(root) == before


def test_a_library_that_a_newer_app_upgrades_meanwhile_is_not_written(make, source):
    cache = make()
    folder = split(cache, source, chunks=1)
    assert cache.acquire_writer(SONG)
    numbers = {"library_format": 4, "min_reader": 3, "min_writer": 4}
    lib.write_atomic(cache.root / "library.json", json.dumps(numbers).encode())
    before = snapshot(folder)
    with pytest.raises(LibraryUnavailable):
        cache.write_chunk(SONG, 1, np.zeros((4, 2, CHUNK), dtype=np.float32))
    cache.read_chunk(SONG, 0)
    cache.close()
    assert snapshot(folder) == before


def test_a_song_in_a_newer_format_is_never_changed(make, tmp_path, source):
    cache = make(max_bytes=0)
    folder = split(cache, source, chunks=1)
    meta = json.loads((folder / "meta.json").read_text()) | {"format": 3}
    (folder / "meta.json").write_text(json.dumps(meta))
    before = snapshot(folder)
    with pytest.raises(LibraryUnavailable):
        cache.acquire_writer(SONG)
    cache.write_peaks(SONG, {})
    assert cache.evict() == []
    assert snapshot(folder) == before


# --------------------------------------------------------------------------- opening


def test_a_new_library_is_made_with_its_two_files(make):
    cache = make()
    assert json.loads((cache.root / "library.json").read_text()) == {"library_format": 3, "min_reader": 3, "min_writer": 3}
    assert (cache.root / "Read me.txt").read_bytes() == (GOLDEN / "main" / "Read me.txt").read_bytes()


def test_which_folder_is_used(monkeypatch, tmp_path):
    monkeypatch.delenv("STEM_CACHE_DIR", raising=False)
    monkeypatch.delenv("STEM_LIBRARY_DIR", raising=False)
    monkeypatch.delenv("STEM_DATA_DIR", raising=False)
    monkeypatch.setenv("HOME", str(tmp_path))
    monkeypatch.setenv("USERPROFILE", str(tmp_path))
    for name in ("LOCALAPPDATA", "XDG_CACHE_HOME", "XDG_DATA_HOME"):
        monkeypatch.delenv(name, raising=False)
    assert default_library() == (cache_mod.default_cache_root(), False)
    monkeypatch.setenv("STEM_DATA_DIR", str(tmp_path / "data"))
    assert default_library() == (tmp_path / "data" / "library", False)
    monkeypatch.setenv("STEM_LIBRARY_DIR", "~/shared")
    assert default_library() == (tmp_path / "shared", True)
    monkeypatch.setenv("STEM_CACHE_DIR", str(tmp_path / "plain"))
    assert default_library() == (tmp_path / "plain", False)


def test_the_shared_librarys_usual_folder(monkeypatch, tmp_path):
    monkeypatch.setenv("HOME", str(tmp_path))
    monkeypatch.setenv("USERPROFILE", str(tmp_path))
    monkeypatch.setattr(sys, "platform", "darwin")
    assert cache_mod.default_shared_root() == tmp_path / "Music" / "Shared Song Library"
    monkeypatch.setattr(sys, "platform", "win32")
    monkeypatch.setenv("LOCALAPPDATA", str(tmp_path / "Local"))
    assert cache_mod.default_shared_root() == tmp_path / "Local" / "Shared Song Library"
    monkeypatch.setattr(sys, "platform", "linux")
    monkeypatch.setenv("XDG_DATA_HOME", str(tmp_path / "xdg"))
    assert cache_mod.default_shared_root() == tmp_path / "xdg" / "shared-song-library"
    for ignored in ("", "relative"):
        monkeypatch.setenv("XDG_DATA_HOME", ignored)
        assert cache_mod.default_shared_root() == tmp_path / ".local" / "share" / "shared-song-library"


def test_songs_the_app_has_not_moved_yet_are_not_hidden(monkeypatch, tmp_path):
    """While sharing is on the folder with more split songs is used, and looking makes or moves nothing."""
    monkeypatch.delenv("STEM_CACHE_DIR")
    monkeypatch.setenv("HOME", str(tmp_path))
    monkeypatch.setenv("USERPROFILE", str(tmp_path))
    monkeypatch.delenv("STEM_DATA_DIR", raising=False)
    for name in ("LOCALAPPDATA", "XDG_CACHE_HOME", "XDG_DATA_HOME"):
        monkeypatch.delenv(name, raising=False)
    shared, older = cache_mod.default_shared_root(), cache_mod.default_cache_root()

    def split(cache, letter):
        track_id = letter * 16 + "-test"
        cache.create_track(track_id, title=letter, model="test", sources=["a", "b"], num_samples=10,
                           source_path=tmp_path / "x.mp3", chunk_samples=10)
        cache.close()

    (tmp_path / "x.mp3").write_bytes(b"x")
    shared.mkdir(parents=True)
    (shared / "sharing-on").touch()
    split(StemCache(older), "a")
    (older / ("b" * 16 + "-test")).mkdir()  # not a song
    assert default_library() == (older, False)
    assert [f.name for f in shared.iterdir()] == ["sharing-on"]
    assert [t["id"] for t in StemCache().list_tracks()] == ["a" * 16 + "-test"]

    split(StemCache(shared, shared=True), "c")
    assert default_library() == (shared, True)  # as many in each: the shared one


@pytest.mark.parametrize("platform", ["darwin", "win32", "linux"])
@pytest.mark.parametrize("there, sharing", [("nothing", False), ("folder", False), ("added", False), ("file", True), ("split", True)])
def test_the_shared_library_is_used_only_while_sharing_is_on(monkeypatch, tmp_path, platform, there, sharing):
    """The same cases as LibrarySharingTests in C#. Choosing makes nothing."""
    monkeypatch.delenv("STEM_CACHE_DIR", raising=False)
    for name in ("STEM_LIBRARY_DIR", "STEM_DATA_DIR", "LOCALAPPDATA", "XDG_CACHE_HOME", "XDG_DATA_HOME"):
        monkeypatch.delenv(name, raising=False)
    monkeypatch.setenv("HOME", str(tmp_path))
    monkeypatch.setenv("USERPROFILE", str(tmp_path))
    monkeypatch.setattr(sys, "platform", platform)
    shared, older = cache_mod.default_shared_root(), cache_mod.default_cache_root()
    (tmp_path / "x.mp3").write_bytes(b"x")
    if there == "folder":
        (shared / "songs").mkdir(parents=True)
    elif there == "file":
        shared.mkdir(parents=True)
        (shared / "sharing-on").touch()
    elif there != "nothing":
        cache = StemCache(shared, shared=True)
        if there == "added":
            cache.add_song("a" * 16 + "-test", title="From another app", source_path=tmp_path / "x.mp3")
        else:
            cache.create_track("a" * 16 + "-test", title="a", model="test", sources=["a", "b"], num_samples=10,
                               source_path=tmp_path / "x.mp3", chunk_samples=10)
        cache.close()
    before = sorted(tmp_path.rglob("*"))
    assert default_library() == ((shared, True) if sharing else (older, False))
    assert sorted(tmp_path.rglob("*")) == before


# ---------------------------------------------------------------------- adding and splitting


def test_adding_then_splitting(make, source):
    cache = make()
    assert cache.add_song(SONG, title="My Song", artist="Me", source_path=source, keep=True)
    assert not cache.add_song(SONG, title="Another name", source_path=source)
    song = cache.songs()[0]
    assert (song.state, song.title, song.artist, song.kept, song.can_split) == ("added", "My Song", "Me", True, True)
    assert cache.list_tracks() == []
    (song.folder / "parts").mkdir()
    (song.folder / "parts" / "mine.wav").write_bytes(b"x")
    split(cache, source)
    assert cache.info(SONG)["title"] == "Me - My Song" and cache.is_complete(SONG)
    assert (song.folder / "parts" / "mine.wav").exists() and (song.folder / "keep").exists()
    assert not list(cache.songs_root.glob(".new-*"))


def test_an_added_song_survives_a_split_that_fails_before_meta_json(make, source, monkeypatch):
    cache = make()
    cache.add_song(SONG, title="My Song", source_path=source)
    folder = cache.songs_root / SONG
    before = {p.name: p.read_bytes() for p in folder.iterdir()}

    def full(path, data):
        assert (folder / "stems.i16").exists()
        raise OSError("disk full")

    monkeypatch.setattr(cache_mod, "_write_json_atomic", full)
    with pytest.raises(OSError, match="disk full"):
        split(cache, source)
    monkeypatch.undo()
    assert {p.name: p.read_bytes() for p in folder.iterdir()} == before
    split(cache, source)
    assert cache.is_complete(SONG)


@pytest.mark.parametrize("shared", [True, False])
def test_a_folder_without_meta_json_is_finished_and_never_deleted(make, source, shared):
    cache = make(shared=shared)
    folder = cache.songs_root / SONG
    folder.mkdir(parents=True)
    (folder / "somebody's.txt").write_text("precious")
    os.utime(folder, (time.time() - 60,) * 2)
    split(cache, source)
    assert (folder / "somebody's.txt").read_text() == "precious" and cache.is_complete(SONG)


@pytest.mark.parametrize("described", ["song.json", "no source", "meta.json", "damaged"])
def test_adding_the_file_again_puts_a_missing_original_back(make, tmp_path, source, described):
    cache = make()
    folder = split(cache, source) if described in ("meta.json", "damaged") else None
    if folder is None:
        cache.add_song(SONG, title="My Song", source_path=source)
        folder = cache.songs_root / SONG
    path = folder / "song.json"
    song = json.loads(path.read_text()) | {"title": "Mine", "x_future": [1]}
    if described == "no source":
        del song["source"]
    path.write_text(json.dumps(song))
    if described == "meta.json":
        path.unlink()
    elif described == "damaged":
        path.write_text("{ cut o")
    (folder / "parts").mkdir()
    (folder / "parts" / "x").write_text("mine")
    before = {n: v[0] if v else None for n, v in snapshot(folder).items() if n != "used"}
    original = folder / "source.npy"
    original.unlink()
    again = tmp_path / "Same bytes.WAV"  # the name may be another one today
    again.write_bytes(source.read_bytes())

    assert not cache.add_song(SONG, title="Not mine", source_path=again)
    found = lib.read_song(folder)
    assert found.source_file and (folder / found.source_file).read_bytes() == source.read_bytes()
    after = {n: v[0] if v else None for n, v in snapshot(folder).items() if n != "used"}
    if described == "no source":
        assert found.source_file == "source.wav"
        assert json.loads(path.read_text()) == song | {"source": "source.wav"}
        before, after = ({n: v for n, v in d.items() if n != "song.json" and not n.startswith("source.")} for d in (before, after))
    assert after == before


def test_opening_a_finished_song_again_puts_its_original_back(make, source):
    cache = make()
    original = split(cache, source) / "source.npy"
    original.unlink()
    jobs = JobManager(cache, FakeSeparator(), chunk_samples=CHUNK, decode=np.load)
    assert jobs.submit(source, track_id=SONG)["complete"]
    assert original.read_bytes() == source.read_bytes()


def test_a_copy_in_progress_looks_new(make, source, monkeypatch):
    os.utime(source, (time.time() - 48 * 3600,) * 2)
    ages, rename = [], lib.replace

    def look(temp, target):
        ages.append(time.time() - Path(temp).stat().st_mtime)
        rename(temp, target)

    monkeypatch.setattr(lib, "replace", look)
    make().add_song(SONG, title="T", source_path=source)
    assert len(ages) == 2 and max(ages) < 3600  # the original and song.json


def test_a_persons_own_files_may_be_written_beside_a_newer_split(make, source):
    cache = make()
    folder = split(cache, source, chunks=1)
    meta = json.loads((folder / "meta.json").read_text()) | {"format": 3}
    (folder / "meta.json").write_text(json.dumps(meta))
    (folder / "source.npy").unlink()
    fixed = {n: v for n, v in snapshot(folder).items() if n not in ("keep", "song.json")}
    cache.set_keep(SONG, True)
    assert (folder / "keep").exists()
    cache.set_keep(SONG, False)
    assert not cache.add_song(SONG, title="T", source_path=source, keep=True)
    assert (folder / "keep").exists()
    (folder / "song.json").unlink()
    meta["num_chunks"] = "?"  # not usable either, so the song is damaged and gets a new song.json
    (folder / "meta.json").write_text(json.dumps(meta))
    fixed["meta.json"] = snapshot(folder)["meta.json"]
    assert not cache.add_song(SONG, title="Repaired", source_path=source)
    song = json.loads((folder / "song.json").read_text())
    assert song["title"] == "Repaired" and "source" not in song
    assert {n: v for n, v in snapshot(folder).items() if n not in ("keep", "song.json")} == fixed


def test_two_processes_adding_the_same_file_make_one_song(make, tmp_path, source):
    cache = make()
    peer = [sys.executable, str(REPO / "native" / "tests" / "tools" / "library_peer.py"), "add", "--shared", "--await-go",
            "--root", str(cache.root), "--id", SONG, "--source", str(source)]
    adding = [subprocess.Popen(peer, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) for _ in range(2)]
    for p in adding:
        assert "waiting" in p.stdout.readline()
    for p in adding:
        p.stdin.write("go\n")
        p.stdin.flush()
    new = [json.loads(p.communicate(timeout=60)[0])["new"] for p in adding]
    assert sorted(new) == [False, True]
    assert sorted(p.name for p in cache.songs_root.iterdir()) == [SONG]
    assert (cache.songs_root / SONG / "source.npy").read_bytes() == source.read_bytes()


# ---------------------------------------------------------------------------- the web version


class Gate(FakeSeparator):
    """Stops inside the chunk ``at`` until told to go on."""

    def __init__(self, at):
        super().__init__(name="fake")
        self.at, self.computed, self.reached, self.go = at, [], threading.Event(), threading.Event()

    def separate_chunk(self, track, plan, index):
        self.computed.append(index)
        if index == self.at:
            self.reached.set()
            assert self.go.wait(10)
        return super().separate_chunk(track, plan, index)


@pytest.fixture
def splitting(make, source):
    """A split that stands still inside its second chunk."""
    cache, gate = make(), Gate(1)
    jobs = JobManager(cache, gate, chunk_samples=CHUNK, decode=np.load)
    jobs.submit(source, track_id=SONG)
    jobs.start()
    assert gate.reached.wait(10)
    yield cache, gate, jobs
    gate.go.set()
    jobs.stop(10)


def test_keeping_during_a_split(splitting, make):
    cache, gate, jobs = splitting
    make().set_keep(SONG, True)  # as another process would
    gate.go.set()
    assert jobs.wait_idle(10)
    assert cache.is_complete(SONG) and cache.songs()[0].kept


@pytest.mark.parametrize("elsewhere", [True, False])
def test_deleting_during_a_split(splitting, make, elsewhere):
    cache, gate, jobs = splitting
    make().delete(SONG) if elsewhere else jobs.delete_track(SONG)
    gate.go.set()
    assert jobs.wait_idle(10)
    assert gate.computed == [0, 1]  # nothing after the chunk in flight
    assert not cache.has(SONG) and not (cache.songs_root / SONG).exists()


def test_deleting_during_playback_leaves_the_files_for_a_moment(make, source):
    cache = make(delete_grace_seconds=0.3)
    folder = split(cache, source)
    playing = make(delete_grace_seconds=0.3)
    playing.read_chunk(SONG, 0)
    cache.delete(SONG)
    assert (folder / "stems.i16").exists()  # still there for whoever has it open
    for library in (cache, playing):
        assert library.list_tracks() == []
        with pytest.raises(TrackNotFound):
            library.read_chunk(SONG, 0)
    wait_until(lambda: not folder.exists())
    wait_until(lambda: not list(cache.songs_root.iterdir()))


def test_the_next_start_finishes_a_deletion(make, source):
    cache = make(delete_grace_seconds=60)
    folder = split(cache, source)
    cache.delete(SONG)
    cache.close()
    make(delete_grace_seconds=60)
    assert folder.exists()  # not over yet
    os.utime(folder / "deleted", (time.time() - 61,) * 2)
    make(delete_grace_seconds=60)
    assert not folder.exists()


def test_a_deleted_song_can_be_added_again(make, source):
    cache = make(delete_grace_seconds=0.1, add_wait_seconds=10)
    split(cache, source)
    cache.delete(SONG)
    assert cache.add_song(SONG, title="Again", source_path=source)
    assert cache.songs()[0].state == "added"


@pytest.mark.parametrize("ready, word", [(1, "builtin"), (1, "tomorrow"), (0, "builtin")])
def test_chunks_of_another_decoder_are_not_continued(make, source, ready, word):
    cache = make()
    folder = split(cache, source, chunks=ready)
    (folder / "decoder").write_text(word)
    jobs = JobManager(cache, FakeSeparator(), chunk_samples=CHUNK, decode=np.load)
    events = []
    jobs.subscribe(SONG, events.append)
    jobs.resume(SONG)
    jobs.start()
    assert jobs.wait_idle(10)
    jobs.stop(10)
    if ready:
        assert [e.type for e in events] == [ERROR] and "decoder" in events[0].message
        assert cache.missing_chunks(SONG) == [1, 2] and (folder / "decoder").read_text() == word
    else:
        assert cache.is_complete(SONG) and not (folder / "decoder").exists()


# --------------------------------------------------------------------------------- clean-up


def test_clean_up_removes_only_what_nobody_keeps(make, source):
    cache = make(max_bytes=0)
    ids = {k: f"{k * 16}-fake" for k in "abcdef"}
    for track_id in ids.values():
        split(cache, source, track_id, pinned=track_id.startswith("b"))
    songs = cache.songs_root
    (songs / ids["a"] / "keep").touch()
    (songs / ids["c"] / "parts").mkdir()
    (songs / ids["c"] / "parts" / "000000000001.wav").write_bytes(b"x")
    (songs / ids["d"] / "writer.lock").write_text("{}")
    assert cache.evict(protect=[ids["e"]]) == [ids["f"]]
    assert {p.name for p in songs.iterdir()} == {ids[k] for k in "abcde"}


def test_kept_songs_do_not_count_towards_the_limit(make, source):
    cache = make()
    split(cache, source)
    split(cache, source, OTHER)
    cache.set_keep(OTHER, True)
    cache.max_bytes = cache.track_bytes(SONG)
    assert cache.evict() == []


@pytest.mark.parametrize("mark", ["keep", "writer.lock"])
def test_a_song_that_is_kept_during_the_clean_up_comes_back(make, source, mark):
    cache = make(max_bytes=0)
    folder = split(cache, source)
    before = snapshot(folder)
    cache._before_last_look = lambda trash: (trash / mark).touch()
    assert cache.evict() == []
    assert folder.is_dir() and snapshot(folder).items() >= before.items()
    assert cache.has(SONG) and not list(cache.songs_root.glob(".trash-*"))


def test_sizes_include_added_parts(make, source):
    cache = make()
    folder = split(cache, source)
    before = cache.track_bytes(SONG)
    (folder / "parts").mkdir()
    (folder / "parts" / "000000000001.wav").write_bytes(b"12345")
    assert cache.track_bytes(SONG) == before + 5


def test_leftovers_go_at_the_start_when_they_are_old(make, source):
    cache = make()
    folder = split(cache, source)
    old = time.time() - 25 * 3600
    for name, age in ((".new-000000000001", old), (".new-000000000002", None), (f".trash-{OTHER}-00000000", None), ("stranger", old)):
        (cache.songs_root / name).mkdir()
        if age:
            os.utime(cache.songs_root / name, (age, age))
    (folder / "meta.json.1.ab.tmp").write_text("")
    os.utime(folder / "meta.json.1.ab.tmp", (old, old))
    (folder / "song.json.1.ab.tmp").write_text("")
    make()
    assert {p.name for p in cache.songs_root.iterdir()} == {SONG, ".new-000000000002", "stranger"}
    assert {p.name for p in folder.glob("*.tmp")} == {"song.json.1.ab.tmp"}


# ------------------------------------------------------------------------------ over HTTP


def test_the_web_version_in_a_shared_library(make, tmp_path):
    wav = tmp_path / "tone.wav"
    subprocess.run(["ffmpeg", "-loglevel", "error", "-f", "lavfi", "-i", "sine=d=0.2:r=44100", "-metadata", "title=Tone",
                    "-metadata", "artist=Lab", str(wav)], check=True)
    cache = make()
    with TestClient(create_app(cache=cache, separator=FakeSeparator())) as client:
        info = client.post("/api/tracks", files={"file": ("tone.wav", wav.read_bytes())}).json()
        wait_until(lambda: client.get(f"/api/tracks/{info['id']}").json()["complete"])
        assert [t["title"] for t in client.get("/api/tracks").json()] == ["Lab - Tone"]
        song = json.loads((cache.songs_root / info["id"] / "song.json").read_text())
        assert (song["title"], song["artist"], song["source_name"]) == ("Tone", "Lab", "tone.wav")
        other = client.post("/api/tracks", files={"file": ("Take 1.wav~", wav.read_bytes() + b"x")}).json()
        song = json.loads((cache.songs_root / other["id"] / "song.json").read_text())
        assert (song["source"], song["source_name"]) == ("source.bin", "Take 1.wav~")
        client.delete(f"/api/tracks/{other['id']}")
        assert client.delete(f"/api/tracks/{info['id']}").status_code == 204
        assert client.get("/api/tracks").json() == []
    assert {p.name for p in cache.root.iterdir()} == {"library.json", "Read me.txt", "songs"}
