"""The library format contract (``library-format.md``) from the Python side.

* the committed golden library loads and matches ``expected.json``,
* the generator reproduces it,
* a real second process writes a track while an in-process follower watches.
"""

import hashlib
import json
import shutil
import subprocess
import sys
import textwrap
import time
from pathlib import Path

import numpy as np
import pytest

from stem_splitter.cache import ChunkNotReady, StemCache, int16_to_float, track_id_for_file
from stem_splitter.engine import FakeSeparator
from stem_splitter.jobs import CHUNK_READY, DONE, JobManager

REPO = Path(__file__).resolve().parent.parent
GOLDEN = REPO / "native" / "golden" / "library"
EXPECTED = json.loads((GOLDEN / "expected.json").read_text())["tracks"]
TIMEOUT = 15


@pytest.fixture
def golden(tmp_path):
    """A scratch copy: opening a track touches its ``used`` file."""
    root = tmp_path / "library"
    shutil.copytree(GOLDEN, root)
    return StemCache(root, recent_use_seconds=0)


# ------------------------------------------------------------- golden library


def test_golden_library_lists_every_track_as_expected(golden):
    assert {t["id"] for t in golden.list_tracks()} == set(EXPECTED)
    assert not list(golden.root.glob("*/writer.lock"))
    assert sum(f.stat().st_size for f in GOLDEN.rglob("*") if f.is_file()) < 2 * 1024 * 1024


@pytest.mark.parametrize("track_id", sorted(EXPECTED))
def test_golden_track_matches_expected_json(golden, track_id):
    want = EXPECTED[track_id]
    assert golden.info(track_id) == want["info"]
    meta = golden.track_meta(track_id)
    assert meta.get("format", 1) == want["format"]
    assert meta.get("kind", "file") == want["kind"]
    assert meta.get("pinned", False) == want["pinned"]
    d = golden.root / track_id
    info = want["info"]
    mm = np.memmap(
        d / "stems.i16", dtype="<i2", mode="r",
        shape=(len(info["sources"]), 2, info["num_samples"]),
    )
    for i, expected_hash in enumerate(want["chunk_sha256"]):
        start = i * info["chunk_samples"]
        end = min(start + info["chunk_samples"], info["num_samples"])
        if expected_hash is None:
            assert info["chunks_ready"][i] is False
            with pytest.raises(ChunkNotReady):
                golden.read_chunk(track_id, i)
            continue
        samples = np.ascontiguousarray(mm[:, :, start:end])
        assert hashlib.sha256(samples.tobytes()).hexdigest() == expected_hash
        assert np.array_equal(golden.read_chunk(track_id, i), int16_to_float(samples))
    del mm
    assert hashlib.sha256((d / "stems.i16").read_bytes()).hexdigest() == want["stems_file_sha256"]
    assert hashlib.sha256((d / want["source_file"]).read_bytes()).hexdigest() == want["source_file_sha256"]
    assert (golden.read_peaks(track_id))["buckets"] > 0


def test_golden_file_track_ids_are_the_source_hash(golden):
    for track_id, want in EXPECTED.items():
        if want["kind"] == "file":
            assert track_id == track_id_for_file(golden.root / track_id / want["source_file"], "htdemucs")
        else:
            assert track_id.startswith("live") and len(track_id.split("-")[0]) == 16


def test_golden_capture_track_is_pinned_and_survives_eviction(golden):
    golden.max_bytes = 1
    removed = golden.evict()
    capture = next(t for t, w in EXPECTED.items() if w["kind"] == "capture")
    assert capture not in removed and golden.has(capture)
    assert set(removed) == set(EXPECTED) - {capture}


def test_writing_to_the_golden_partial_track_keeps_unknown_keys(golden):
    partial = next(t for t, w in EXPECTED.items() if not w["info"]["complete"])
    assert golden.acquire_writer(partial)
    for i in golden.missing_chunks(partial):
        start, end = golden.chunk_bounds(partial, i)
        golden.write_chunk(partial, i, np.zeros((4, 2, end - start), dtype=np.float32))
    meta = json.loads((golden.root / partial / "meta.json").read_text())
    assert meta["x_unknown"] == {"keep": "me", "n": 7}
    assert all(meta["chunks_ready"])
    assert not (golden.root / partial / "writer.lock").exists()


def test_generator_reproduces_the_committed_library():
    proc = subprocess.run(
        [sys.executable, str(REPO / "scripts" / "make_golden_library.py"), "--check"],
        capture_output=True, text=True, cwd=REPO,
    )
    assert proc.returncode == 0, proc.stdout + proc.stderr


# ------------------------------------------------- a real second process


WRITER = textwrap.dedent(
    """
    import sys, time
    import numpy as np
    from stem_splitter.cache import StemCache

    root, track_id, source, chunks, chunk = sys.argv[1], sys.argv[2], sys.argv[3], int(sys.argv[4]), int(sys.argv[5])
    cache = StemCache(root, recent_use_seconds=0)
    cache.create_track(
        track_id, title="from a subprocess", model="rec", sources=["drums", "bass", "other", "vocals"],
        num_samples=chunks * chunk, source_path=source, chunk_samples=chunk,
    )
    print("created", flush=True)
    sys.stdin.readline()  # the follower is attached
    for i in range(chunks):
        cache.write_chunk(track_id, i, np.full((4, 2, chunk), (i + 1) / 20, dtype=np.float32))
        time.sleep(0.12)
    print("finished", flush=True)
    """
)


def test_follower_watches_a_subprocess_writer(tmp_path):
    chunks, chunk = 6, 100
    wav = np.random.default_rng(3).uniform(-0.5, 0.5, (2, chunks * chunk)).astype(np.float32)
    source = tmp_path / "song.npy"
    np.save(source, wav)
    sep = FakeSeparator(name="rec")
    track_id = track_id_for_file(source, sep.name)
    root = tmp_path / "library"
    proc = subprocess.Popen(
        [sys.executable, "-c", WRITER, str(root), track_id, str(source), str(chunks), str(chunk)],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, cwd=REPO,
    )
    try:
        assert proc.stdout.readline().strip() == "created"
        cache = StemCache(root, recent_use_seconds=0)
        jm = JobManager(cache, sep, chunk_samples=chunk, decode=np.load, follow_poll=0.05)
        events = []
        jm.subscribe(track_id, events.append)
        jm.submit(source)
        jm.start()
        deadline = time.time() + TIMEOUT
        while not jm._jobs[track_id].following and time.time() < deadline:
            time.sleep(0.01)
        proc.stdin.write("go\n")
        proc.stdin.flush()
        while not (events and events[-1].type == DONE) and time.time() < deadline:
            time.sleep(0.02)
        assert [(e.type, e.index) for e in events] == [(CHUNK_READY, i) for i in range(chunks)] + [(DONE, None)]
        assert proc.stdout.readline().strip() == "finished"
        assert proc.wait(TIMEOUT) == 0
        info = cache.info(track_id)
        assert info["complete"] and info["title"] == "from a subprocess"
        for i in range(chunks):
            assert np.allclose(cache.read_chunk(track_id, i), (i + 1) / 20, atol=1 / 32767)
        assert not (root / track_id / "writer.lock").exists()
        jm.stop(TIMEOUT)
    finally:
        if proc.poll() is None:
            proc.kill()
        proc.wait()
