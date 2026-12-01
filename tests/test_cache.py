import hashlib
import json
import os
import sys
import threading
import time
import wave

import numpy as np
import pytest

from stem_splitter import cache as cache_mod
from stem_splitter.cache import (
    ChunkNotReady,
    StemCache,
    TrackIncomplete,
    TrackNotFound,
    WriterLockHeld,
    WriterLockLost,
    compute_peaks,
    default_cache_root,
    fit_length,
    float_to_int16,
    int16_to_float,
    make_track_id,
    track_id_for_file,
)

SOURCES = ["drums", "bass", "other", "vocals"]
CHUNK = 100
N = 250  # 3 chunks: 100, 100, 50


def make_source(tmp_path, name="song.wav", payload=b"fake audio bytes"):
    p = tmp_path / name
    p.write_bytes(payload)
    return p


def new_track(cache, tmp_path, track_id="aaaaaaaaaaaaaaaa-test", n=N, chunk=CHUNK, title="song"):
    return cache.create_track(
        track_id,
        title=title,
        model="test",
        sources=SOURCES,
        num_samples=n,
        source_path=make_source(tmp_path, f"{track_id}.wav"),
        chunk_samples=chunk,
    )


def chunk_data(cache, track_id, index, seed=0):
    start, end = cache.chunk_bounds(track_id, index)
    rng = np.random.default_rng(seed + index)
    return (rng.uniform(-0.9, 0.9, (len(SOURCES), 2, end - start))).astype(np.float32)


@pytest.fixture
def cache(tmp_path):
    # recent_use_seconds=0: the eviction tests run seconds after the tracks were made.
    return StemCache(tmp_path / "cache", recent_use_seconds=0)


# ------------------------------------------------------------------ ids


def test_track_id_is_sha256_prefix_plus_model(tmp_path):
    f = make_source(tmp_path, payload=b"hello")
    expected = hashlib.sha256(b"hello").hexdigest()[:16]
    assert track_id_for_file(f, "htdemucs") == f"{expected}-htdemucs"
    assert make_track_id(hashlib.sha256(b"hello").hexdigest(), "htdemucs") == f"{expected}-htdemucs"


def test_track_id_depends_on_bytes_and_model_not_name(tmp_path):
    a = make_source(tmp_path, "a.wav", b"same")
    b = make_source(tmp_path, "b.mp3", b"same")
    c = make_source(tmp_path, "c.wav", b"other")
    assert track_id_for_file(a, "m") == track_id_for_file(b, "m")
    assert track_id_for_file(a, "m") != track_id_for_file(c, "m")
    assert track_id_for_file(a, "m") != track_id_for_file(a, "m2")


# --------------------------------------------------------- int16 conversion


def test_int16_roundtrip_within_tolerance():
    x = np.random.default_rng(1).uniform(-1, 1, 10000).astype(np.float32)
    back = int16_to_float(float_to_int16(x))
    assert back.dtype == np.float32
    assert np.max(np.abs(back - x)) <= 1 / 32767


def test_int16_clamps_out_of_range():
    x = np.array([2.5, -3.0, 1.0, -1.0, 0.0], dtype=np.float32)
    out = float_to_int16(x)
    assert out.dtype == np.int16
    assert out.tolist() == [32767, -32767, 32767, -32767, 0]


# ----------------------------------------------------------------- root dir


def test_cache_root_env_arg_and_default(tmp_path, monkeypatch):
    monkeypatch.setenv("STEM_CACHE_DIR", str(tmp_path / "from-env"))
    assert StemCache().root == tmp_path / "from-env"
    assert (tmp_path / "from-env").is_dir()
    assert StemCache(tmp_path / "explicit").root == tmp_path / "explicit"
    monkeypatch.delenv("STEM_CACHE_DIR")
    assert str(default_cache_root()).endswith("Library/Caches/stem-splitter")


# --------------------------------------------------------- layout and info


def test_create_track_layout_and_info(cache, tmp_path):
    info = new_track(cache, tmp_path)
    d = cache.root / info["id"]
    assert sorted(p.name for p in d.iterdir()) == [
        "meta.json", "source.wav", "stems.i16", "used", "writer.lock",
    ]
    assert (d / "stems.i16").stat().st_size == 4 * 2 * N * 2
    assert info == {
        "id": "aaaaaaaaaaaaaaaa-test",
        "title": "song",
        "model": "test",
        "sources": SOURCES,
        "samplerate": 44100,
        "channels": 2,
        "num_samples": N,
        "duration": N / 44100,
        "chunk_samples": CHUNK,
        "num_chunks": 3,
        "chunks_ready": [False, False, False],
        "complete": False,
    }
    meta = json.loads((d / "meta.json").read_text())
    assert meta["chunks_ready"] == [False] * 3 and "last_used" in meta
    assert cache.source_path(info["id"]).read_bytes() == b"fake audio bytes"


def test_create_existing_track_is_a_hit(cache, tmp_path):
    info = new_track(cache, tmp_path)
    cache.write_chunk(info["id"], 0, chunk_data(cache, info["id"], 0))
    again = new_track(cache, tmp_path)
    assert again["chunks_ready"] == [True, False, False]


def test_unknown_track_raises(cache):
    with pytest.raises(TrackNotFound):
        cache.info("nope")


def test_half_created_folder_is_ignored_on_scan(tmp_path):
    root = tmp_path / "cache"
    (root / "dead-beef").mkdir(parents=True)
    (root / "dead-beef" / "stems.i16").write_bytes(b"\0" * 10)
    c = StemCache(root)
    assert c.list_tracks() == []


# ------------------------------------------------------------ chunk commit


def test_chunk_roundtrip_including_short_last_chunk(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    for i in range(3):
        cache.write_chunk(tid, i, chunk_data(cache, tid, i))
    assert cache.is_complete(tid)
    assert cache.info(tid)["complete"] is True
    for i in range(3):
        got = cache.read_chunk(tid, i)
        want = chunk_data(cache, tid, i)
        assert got.dtype == np.float32 and got.shape == want.shape
        assert np.max(np.abs(got - want)) <= 1 / 32767
    assert cache.read_chunk(tid, 2).shape == (4, 2, 50)


def test_write_clamps_loud_chunks(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    cache.write_chunk(tid, 0, np.full((4, 2, 100), 5.0, dtype=np.float32))
    assert cache.read_chunk(tid, 0).max() == pytest.approx(1.0)


def test_read_unready_chunk_and_bad_shape(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    with pytest.raises(ChunkNotReady):
        cache.read_chunk(tid, 1)
    with pytest.raises(ValueError):
        cache.write_chunk(tid, 0, np.zeros((4, 2, 99), dtype=np.float32))
    with pytest.raises(IndexError):
        cache.read_chunk(tid, 3)
    assert cache.missing_chunks(tid) == [0, 1, 2]


def test_progress_survives_reopen(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    cache.write_chunk(tid, 1, chunk_data(cache, tid, 1))
    reopened = StemCache(cache.root)
    assert reopened.info(tid)["chunks_ready"] == [False, True, False]
    assert np.max(np.abs(reopened.read_chunk(tid, 1) - chunk_data(reopened, tid, 1))) <= 1 / 32767


def test_samples_without_flag_are_treated_as_missing(cache, tmp_path):
    """Crash between sample write and flag commit: the chunk is recomputed."""
    tid = new_track(cache, tmp_path)["id"]
    cache.write_chunk(tid, 0, chunk_data(cache, tid, 0))
    # Simulate a crash mid-commit of chunk 1: samples hit the disk, flag does not.
    mm = np.memmap(cache.root / tid / "stems.i16", dtype=np.int16, mode="r+", shape=(4, 2, N))
    mm[:, :, 100:200] = 1234
    mm.flush()
    del mm
    resumed = StemCache(cache.root)
    assert resumed.missing_chunks(tid) == [1, 2]
    with pytest.raises(ChunkNotReady):
        resumed.read_chunk(tid, 1)


def test_failed_meta_replace_leaves_no_flag(cache, tmp_path, monkeypatch):
    tid = new_track(cache, tmp_path)["id"]

    def boom(path, data):
        raise OSError("disk full")

    monkeypatch.setattr(cache_mod, "_write_json_atomic", boom)
    with pytest.raises(OSError):
        cache.write_chunk(tid, 0, chunk_data(cache, tid, 0))
    assert cache.missing_chunks(tid) == [0, 1, 2]  # in memory
    monkeypatch.undo()
    assert StemCache(cache.root).missing_chunks(tid) == [0, 1, 2]  # on disk


def test_meta_is_replaced_atomically_without_temp_leftovers(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    cache.write_chunk(tid, 0, chunk_data(cache, tid, 0))
    assert not list((cache.root / tid).glob("*.tmp"))


# --------------------------------------------------------------- library


def test_list_tracks_most_recently_used_first(cache, tmp_path):
    a = new_track(cache, tmp_path, "aaaaaaaaaaaaaaaa-test")["id"]
    time.sleep(0.01)
    b = new_track(cache, tmp_path, "bbbbbbbbbbbbbbbb-test")["id"]
    time.sleep(0.01)
    c = new_track(cache, tmp_path, "cccccccccccccccc-test")["id"]
    assert [t["id"] for t in cache.list_tracks()] == [c, b, a]
    time.sleep(0.01)
    cache.touch(a)
    assert [t["id"] for t in cache.list_tracks()] == [a, c, b]


# ------------------------------------------------------------------ peaks


def test_peaks_bucket_count_and_bounds():
    rng = np.random.default_rng(3)
    wav = rng.uniform(-1, 1, (2, 50000)).astype(np.float32)
    peaks = compute_peaks(wav)
    assert peaks["buckets"] == 2000
    assert len(peaks["min"]) == len(peaks["max"]) == 2000
    mix = wav.mean(axis=0)
    assert max(peaks["max"]) == pytest.approx(mix.max(), abs=1e-4)
    assert min(peaks["min"]) == pytest.approx(mix.min(), abs=1e-4)
    edges = np.linspace(0, 50000, 2001).astype(int)
    for i in (0, 777, 1999):
        seg = mix[edges[i] : edges[i + 1]]
        assert peaks["min"][i] <= seg.min() + 1e-4 and peaks["max"][i] >= seg.max() - 1e-4


def test_peaks_short_track_has_no_empty_buckets():
    wav = np.linspace(-1, 1, 30, dtype=np.float32)[np.newaxis].repeat(2, axis=0)
    peaks = compute_peaks(wav)
    assert peaks["buckets"] == 30
    assert peaks["min"] == peaks["max"]


def test_peaks_persist(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    assert not cache.has_peaks(tid)
    cache.write_peaks(tid, compute_peaks(np.zeros((2, 500), dtype=np.float32)))
    assert cache.read_peaks(tid)["buckets"] == 500
    assert StemCache(cache.root).has_peaks(tid)


# ------------------------------------------------------------ WAV export


def test_stem_wav_export(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    parts = [chunk_data(cache, tid, i) for i in range(3)]
    for i, p in enumerate(parts):
        cache.write_chunk(tid, i, p)
    out = cache.export_stem_wav(tid, "bass", tmp_path / "bass.wav")
    with wave.open(str(out), "rb") as w:
        assert (w.getnchannels(), w.getframerate(), w.getsampwidth(), w.getnframes()) == (2, 44100, 2, N)
        pcm = np.frombuffer(w.readframes(N), dtype="<i2").reshape(N, 2).T
    full = np.concatenate([p[1] for p in parts], axis=1)
    assert np.max(np.abs(pcm / 32767.0 - full)) <= 1 / 32767
    assert out.stat().st_size == cache.stem_wav_size(tid, "bass")


def test_stem_wav_blocks_equal_whole(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    for i in range(3):
        cache.write_chunk(tid, i, chunk_data(cache, tid, i))
    small = b"".join(cache.iter_stem_wav(tid, "drums", block_samples=7))
    big = b"".join(cache.iter_stem_wav(tid, "drums"))
    assert small == big


def test_stem_wav_needs_complete_track_and_known_stem(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    cache.write_chunk(tid, 0, chunk_data(cache, tid, 0))
    with pytest.raises(TrackIncomplete):
        cache.export_stem_wav(tid, "bass", tmp_path / "x.wav")
    assert not (tmp_path / "x.wav").exists()
    with pytest.raises(KeyError):
        cache.stem_wav_size(tid, "kazoo")


# --------------------------------------------------------------- eviction


def fill(cache, tmp_path, track_id, complete=True):
    tid = new_track(cache, tmp_path, track_id)["id"]
    for i in range(3 if complete else 1):
        cache.write_chunk(tid, i, chunk_data(cache, tid, i))
    return tid


def test_eviction_removes_oldest_first_until_under_cap(cache, tmp_path):
    ids = []
    for ch in "abcd":
        ids.append(fill(cache, tmp_path, f"{ch * 16}-test"))
        time.sleep(0.01)
    per_track = cache.track_bytes(ids[0])
    cache.max_bytes = int(per_track * 2.5)
    removed = cache.evict()
    assert removed == ids[:2]
    assert [t["id"] for t in cache.list_tracks()] == [ids[3], ids[2]]
    assert cache.total_bytes() <= cache.max_bytes
    assert not (cache.root / ids[0]).exists()


def test_eviction_respects_recent_use(cache, tmp_path):
    a = fill(cache, tmp_path, "a" * 16 + "-test")
    time.sleep(0.01)
    b = fill(cache, tmp_path, "b" * 16 + "-test")
    time.sleep(0.01)
    cache.touch(a)
    cache.max_bytes = cache.track_bytes(a) + 10
    assert cache.evict() == [b]


def test_eviction_never_removes_protected_tracks(cache, tmp_path):
    a = fill(cache, tmp_path, "a" * 16 + "-test")
    time.sleep(0.01)
    b = fill(cache, tmp_path, "b" * 16 + "-test")
    cache.max_bytes = 1  # impossible to satisfy
    assert cache.evict(protect={a}) == [b]
    assert cache.has(a)
    assert cache.evict(protect=[a]) == []


def test_delete_removes_folder_and_listing(cache, tmp_path):
    tid = fill(cache, tmp_path, "a" * 16 + "-test")
    cache.delete(tid)
    assert not cache.has(tid) and not (cache.root / tid).exists()
    with pytest.raises(TrackNotFound):
        cache.delete(tid)


# ------------------------------------------------- shared library (two processes)
#
# Two StemCache instances on one root stand in for two processes: nothing is
# shared between them but the files.


def age(path, seconds):
    """Move a file's modification time ``seconds`` into the past."""
    t = time.time() - seconds
    os.utime(path, (t, t))


def test_second_instance_sees_tracks_created_after_it_started(cache, tmp_path):
    other = StemCache(cache.root, recent_use_seconds=0)
    assert other.list_tracks() == []
    tid = new_track(cache, tmp_path)["id"]
    assert not other.has("not-there")
    assert other.has(tid)  # a miss in has() looks on disk
    assert [t["id"] for t in other.list_tracks()] == [tid]
    tid2 = new_track(cache, tmp_path, "bbbbbbbbbbbbbbbb-test")["id"]
    assert other.info(tid2)["id"] == tid2  # a miss in info() too
    cache.delete(tid)
    assert [t["id"] for t in other.list_tracks()] == [tid2]  # and deletions disappear


def test_reader_sees_the_writers_flags_as_they_are_committed(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    reader = StemCache(cache.root)
    assert reader.info(tid)["chunks_ready"] == [False] * 3
    cache.write_chunk(tid, 1, chunk_data(cache, tid, 1))
    assert reader.info(tid)["chunks_ready"] == [False, True, False]
    assert reader.missing_chunks(tid) == [0, 2]
    assert np.max(np.abs(reader.read_chunk(tid, 1) - chunk_data(cache, tid, 1))) <= 1 / 32767


def test_reader_touching_a_track_does_not_disturb_the_writer(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    cache.write_chunk(tid, 0, chunk_data(cache, tid, 0))
    meta_path = cache.root / tid / "meta.json"
    before = (meta_path.read_bytes(), meta_path.stat().st_mtime_ns)
    reader = StemCache(cache.root)
    age(cache.root / tid / "used", 1000)
    reader.touch(tid)
    reader.read_chunk(tid, 0)
    assert (meta_path.read_bytes(), meta_path.stat().st_mtime_ns) == before  # meta.json untouched
    assert time.time() - (cache.root / tid / "used").stat().st_mtime < 5  # the touch landed
    cache.write_chunk(tid, 1, chunk_data(cache, tid, 1))
    assert reader.info(tid)["chunks_ready"] == [True, True, False]
    assert cache.info(tid)["chunks_ready"] == [True, True, False]


def test_used_file_orders_the_listing_and_meta_is_the_fallback(cache, tmp_path):
    a = new_track(cache, tmp_path, "aaaaaaaaaaaaaaaa-test")["id"]
    b = new_track(cache, tmp_path, "bbbbbbbbbbbbbbbb-test")["id"]
    age(cache.root / a / "used", 100)
    age(cache.root / b / "used", 200)
    assert [t["id"] for t in cache.list_tracks()] == [a, b]
    # A track written by an older version has no `used` file: meta.json's last_used stands in.
    (cache.root / a / "used").unlink()
    meta_path = cache.root / a / "meta.json"
    meta = json.loads(meta_path.read_text())
    meta["last_used"] = time.time() - 500
    meta_path.write_text(json.dumps(meta))
    assert [t["id"] for t in StemCache(cache.root).list_tracks()] == [b, a]


def test_touch_creates_a_missing_used_file(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    (cache.root / tid / "used").unlink()
    cache.touch(tid)
    assert (cache.root / tid / "used").is_file()


def test_new_tracks_carry_format_kind_and_pinned(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    meta = cache.track_meta(tid)
    assert (meta["format"], meta["kind"], meta["pinned"]) == (2, "file", False)
    assert "kind" not in cache.info(tid)  # the HTTP TrackInfo is unchanged


def test_format_1_meta_without_new_keys_is_readable_and_unknown_keys_survive(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    cache.release_writer(tid)
    meta_path = cache.root / tid / "meta.json"
    meta = json.loads(meta_path.read_text())
    for key in ("format", "kind", "pinned"):
        del meta[key]
    meta["x_future"] = {"a": [1, 2]}
    meta_path.write_text(json.dumps(meta))
    fresh = StemCache(cache.root)
    assert fresh.info(tid)["chunks_ready"] == [False] * 3
    assert fresh.is_pinned(tid) is False
    fresh.write_chunk(tid, 0, chunk_data(fresh, tid, 0))
    after = json.loads(meta_path.read_text())
    assert after["x_future"] == {"a": [1, 2]} and after["chunks_ready"][0] is True
    assert "format" not in after  # a writer does not rewrite what it was not asked to


# ------------------------------------------------------------ writer lock


def lock_file(cache, tid):
    return cache.root / tid / "writer.lock"


def test_creator_holds_the_lock_and_it_is_released_on_completion(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    body = json.loads(lock_file(cache, tid).read_text())
    assert body["pid"] == os.getpid() and set(body) == {"pid", "app", "started"}
    assert cache.lock_state(tid) == "mine"
    for i in range(3):
        cache.write_chunk(tid, i, chunk_data(cache, tid, i))
    assert not lock_file(cache, tid).exists()
    assert cache.lock_state(tid) == "none"


def test_lock_excludes_another_writer(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    other = StemCache(cache.root)
    assert other.lock_state(tid) == "other"
    assert other.acquire_writer(tid) is False
    with pytest.raises(WriterLockHeld):
        other.write_chunk(tid, 0, chunk_data(other, tid, 0))
    assert cache.info(tid)["chunks_ready"] == [False] * 3
    assert cache.acquire_writer(tid) is True  # re-entrant for the holder
    cache.release_writer(tid)
    assert other.acquire_writer(tid) is True
    other.write_chunk(tid, 0, chunk_data(other, tid, 0))
    assert cache.info(tid)["chunks_ready"] == [True, False, False]


def test_release_never_removes_someone_elses_lock(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    other = StemCache(cache.root)
    other.release_writer(tid)  # not the holder: nothing happens
    assert lock_file(cache, tid).is_file()
    cache.release_writer(tid)
    cache.release_writer(tid)  # idempotent
    assert not lock_file(cache, tid).exists()


def test_holder_refreshes_the_lock_in_the_background(tmp_path):
    cache = StemCache(tmp_path / "cache", lock_heartbeat_seconds=0.05)
    tid = new_track(cache, tmp_path)["id"]
    age(lock_file(cache, tid), 30)
    deadline = time.time() + 5
    while time.time() < deadline and time.time() - lock_file(cache, tid).stat().st_mtime > 5:
        time.sleep(0.02)
    assert time.time() - lock_file(cache, tid).stat().st_mtime < 5
    assert StemCache(cache.root).lock_state(tid) == "other"


def test_stale_lock_is_taken_over_and_flags_are_reread(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    cache.write_chunk(tid, 0, chunk_data(cache, tid, 0))
    taker = StemCache(cache.root)
    assert taker.info(tid)["chunks_ready"] == [True, False, False]
    cache.write_chunk(tid, 1, chunk_data(cache, tid, 1))  # taker has not looked since
    age(lock_file(cache, tid), 61)
    assert taker.lock_state(tid) == "stale"
    assert taker.acquire_writer(tid) is True
    assert taker.info(tid)["chunks_ready"] == [True, True, False]  # re-read on takeover
    taker.write_chunk(tid, 2, chunk_data(taker, tid, 2))
    assert StemCache(cache.root).info(tid)["complete"] is True


def test_a_lock_just_inside_the_stale_age_is_still_live(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    age(lock_file(cache, tid), 50)
    other = StemCache(cache.root)
    assert other.lock_state(tid) == "other"
    assert other.acquire_writer(tid) is False


def test_displaced_writer_cannot_replace_meta(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]
    age(lock_file(cache, tid), 120)
    taker = StemCache(cache.root)
    assert taker.acquire_writer(tid)
    taker.write_chunk(tid, 0, chunk_data(taker, tid, 0))
    with pytest.raises(WriterLockHeld):  # the old holder cannot get it back while the new one is live
        cache.write_chunk(tid, 1, chunk_data(cache, tid, 1))
    with pytest.raises(WriterLockLost):  # and if it had passed that check a moment earlier
        cache._save(tid)
    assert StemCache(cache.root).info(tid)["chunks_ready"] == [True, False, False]
    assert lock_file(cache, tid).is_file()  # the old holder did not remove the new holder's lock


def test_close_releases_every_lock(cache, tmp_path):
    a = new_track(cache, tmp_path, "aaaaaaaaaaaaaaaa-test")["id"]
    b = new_track(cache, tmp_path, "bbbbbbbbbbbbbbbb-test")["id"]
    cache.close()
    assert not lock_file(cache, a).exists() and not lock_file(cache, b).exists()


def test_create_waits_for_a_creator_in_flight_then_returns_its_track(tmp_path):
    root = tmp_path / "cache"
    tid = "cccccccccccccccc-test"
    donor = StemCache(tmp_path / "donor")
    new_track(donor, tmp_path, tid)
    donor.release_writer(tid)
    waiter = StemCache(root)
    (root / tid).mkdir()  # another process has made the folder and its lock, but not meta.json
    (root / tid / "writer.lock").write_text("{}")

    def land():
        time.sleep(0.3)
        for name in ("source.wav", "stems.i16", "used", "meta.json"):
            (root / tid / name).write_bytes((tmp_path / "donor" / tid / name).read_bytes())

    t = threading.Thread(target=land)
    t.start()
    info = new_track(waiter, tmp_path, tid)
    t.join()
    assert info["id"] == tid and info["chunks_ready"] == [False] * 3


def test_create_replaces_a_stale_leftover_folder(tmp_path):
    root = tmp_path / "cache"
    tid = "dddddddddddddddd-test"
    (root / tid).mkdir(parents=True)
    (root / tid / "stems.i16").write_bytes(b"junk")
    (root / tid / "writer.lock").write_text("{}")
    age(root / tid / "writer.lock", 120)
    c = StemCache(root)
    info = new_track(c, tmp_path, tid)
    assert info["chunks_ready"] == [False] * 3
    assert (root / tid / "stems.i16").stat().st_size == 4 * 2 * N * 2


# --------------------------------------------------- pinned, recent, locked


def test_pinned_tracks_are_never_evicted(cache, tmp_path):
    pinned = cache.create_track(
        "pppppppppppppppp-test", title="live", model="test", sources=SOURCES, num_samples=N,
        source_path=make_source(tmp_path, "p.wav"), chunk_samples=CHUNK, kind="capture", pinned=True,
    )["id"]
    for i in range(3):
        cache.write_chunk(pinned, i, chunk_data(cache, pinned, i))
    other = fill(cache, tmp_path, "a" * 16 + "-test")
    age(cache.root / pinned / "used", 10_000)
    age(cache.root / other / "used", 10)
    cache.max_bytes = 1
    assert cache.evict() == [other]
    assert cache.has(pinned) and cache.track_meta(pinned)["kind"] == "capture"


def test_recently_used_tracks_are_not_evicted(tmp_path):
    cache = StemCache(tmp_path / "cache")  # the default 5 minute window
    old = fill(cache, tmp_path, "a" * 16 + "-test")
    fresh = fill(cache, tmp_path, "b" * 16 + "-test")
    age(cache.root / old / "used", 301)
    age(cache.root / fresh / "used", 299)
    cache.max_bytes = 1
    assert cache.evict() == [old]
    assert cache.has(fresh)


def test_tracks_with_a_live_writer_are_not_evicted_but_stale_ones_are(cache, tmp_path):
    tid = new_track(cache, tmp_path)["id"]  # we hold the lock
    done = fill(cache, tmp_path, "b" * 16 + "-test")
    age(cache.root / tid / "used", 1000)
    age(cache.root / done / "used", 900)
    cache.max_bytes = 1
    other = StemCache(cache.root, max_bytes=1, recent_use_seconds=0)
    assert other.evict() == [done]  # the live lock protects tid, from either process
    age(lock_file(cache, tid), 120)
    assert other.evict() == [tid]


def test_eviction_sees_tracks_another_process_made(cache, tmp_path):
    other = StemCache(cache.root, recent_use_seconds=0)
    tid = fill(other, tmp_path, "a" * 16 + "-test")
    cache.max_bytes = 1
    assert cache.evict() == [tid]


# ------------------------------------------------------ roots and lengths


def test_default_root_per_os(monkeypatch, tmp_path):
    monkeypatch.delenv("STEM_CACHE_DIR", raising=False)
    monkeypatch.setenv("HOME", str(tmp_path))
    monkeypatch.setenv("USERPROFILE", str(tmp_path))
    monkeypatch.setattr(sys, "platform", "darwin")
    assert default_cache_root() == tmp_path / "Library" / "Caches" / "stem-splitter"
    monkeypatch.setattr(sys, "platform", "win32")
    monkeypatch.setenv("LOCALAPPDATA", str(tmp_path / "Local"))
    assert default_cache_root() == tmp_path / "Local" / "stem-splitter" / "cache"
    monkeypatch.setattr(sys, "platform", "linux")
    monkeypatch.setenv("XDG_CACHE_HOME", str(tmp_path / "xdg"))
    assert default_cache_root() == tmp_path / "xdg" / "stem-splitter"
    monkeypatch.delenv("XDG_CACHE_HOME")
    assert default_cache_root() == tmp_path / ".cache" / "stem-splitter"
    monkeypatch.setenv("STEM_CACHE_DIR", str(tmp_path / "forced"))
    assert default_cache_root() == tmp_path / "forced"


def test_fit_length_trims_and_zero_pads():
    wav = np.arange(20, dtype=np.float32).reshape(2, 10) + 1
    assert fit_length(wav, 10) is wav
    trimmed = fit_length(wav, 6)
    assert trimmed.shape == (2, 6) and np.array_equal(trimmed, wav[:, :6])
    padded = fit_length(wav, 13)
    assert padded.shape == (2, 13) and np.array_equal(padded[:, :10], wav)
    assert not padded[:, 10:].any() and padded.dtype == np.float32
