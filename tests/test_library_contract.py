"""The library format contract (``docs/library-format.md``) from the Python side.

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
import threading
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


# ============================================================================
# Cross-language conformance (M8, slow lane).
#
# The C# side is LibraryProbe (native/tests/tools/LibraryProbe), the Python side
# is native/tests/tools/library_peer.py. They take the same commands and print
# the same JSON lines, so any test can give either one any role. The xUnit twin
# of this section is native/tests/StemSplitter.Core.Tests/Conformance/.
# ============================================================================

import os  # noqa: E402
import queue  # noqa: E402

PEER = REPO / "native" / "tests" / "tools" / "library_peer.py"
NATIVE = REPO / "native"
slow = pytest.mark.slow


def _load_peer():
    import importlib.util

    spec = importlib.util.spec_from_file_location("library_peer", PEER)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


peer_module = _load_peer()


class Session:
    """A running peer or probe: its JSON lines are collected as they arrive."""

    def __init__(self, argv, env):
        self.argv = argv
        self.proc = subprocess.Popen(
            argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, env=env,
        )
        self.events = []
        self._queue = queue.Queue()
        self._reader = threading.Thread(target=self._read, daemon=True)
        self._reader.start()

    def _read(self):
        for line in self.proc.stdout:
            line = line.strip()
            if line:
                event = json.loads(line)
                self.events.append(event)
                self._queue.put(event)
        self._queue.put(None)

    def wait_for(self, name, timeout=TIMEOUT):
        deadline = time.time() + timeout
        while True:
            try:
                event = self._queue.get(timeout=max(0.01, deadline - time.time()))
            except queue.Empty:
                event = "timeout"
            if event == "timeout" or time.time() > deadline and event is None:
                raise AssertionError(f"{self.argv[-1]}: no {name!r} event in {timeout}s; got {self.events}; stderr {self.stderr()}")
            if event is None:
                raise AssertionError(f"{self.argv}: exited before {name!r}; got {self.events}; stderr {self.stderr()}")
            if event["event"] == name:
                return event

    def send(self, line="go"):
        self.proc.stdin.write(line + "\n")
        self.proc.stdin.flush()

    def finish(self, timeout=TIMEOUT):
        """Waits for the program to exit; returns every event it printed."""
        try:
            self.proc.stdin.close()
        except OSError:
            pass
        code = self.proc.wait(timeout)
        self._reader.join(timeout)
        assert code == 0, f"{self.argv} exited {code}: {self.stderr()}; events {self.events}"
        return self.events

    def stderr(self):
        try:
            return self.proc.stderr.read() if self.proc.poll() is not None else "(still running)"
        except ValueError:
            return ""

    def kill(self):
        if self.proc.poll() is None:
            self.proc.kill()
        self.proc.wait()


class Program:
    def __init__(self, name, prefix, cache_dir):
        self.name = name
        self.prefix = prefix
        self.env = {**os.environ, "STEM_CACHE_DIR": str(cache_dir), "PATH": "/usr/local/bin:/opt/homebrew/bin:/usr/bin:/bin"}

    def argv(self, command, **options):
        argv = [*self.prefix, command]
        for key, value in options.items():
            if value is None or value is False:
                continue
            argv.append("--" + key.replace("_", "-"))
            if value is not True:
                argv.append(str(value))
        return argv

    def start(self, command, **options):
        return Session(self.argv(command, **options), self.env)

    def run(self, command, **options):
        session = self.start(command, **options)
        try:
            return session.finish()
        finally:
            session.kill()

    def last(self, command, event, **options):
        return [e for e in self.run(command, **options) if e["event"] == event][-1]


@pytest.fixture(scope="session")
def probe_binary():
    """Builds LibraryProbe (a no-op when current) and returns the apphost."""
    dotnet = NATIVE / "dotnet.sh"
    project = NATIVE / "tests" / "tools" / "LibraryProbe"
    built = subprocess.run([str(dotnet), "build", str(project), "-v", "q", "--nologo"], capture_output=True, text=True, cwd=NATIVE)
    if built.returncode != 0:
        pytest.fail("LibraryProbe did not build:\n" + built.stdout[-3000:] + built.stderr[-1000:])
    binary = NATIVE / "artifacts" / "bin" / "LibraryProbe" / "debug" / "LibraryProbe"
    assert binary.exists(), binary
    return binary


@pytest.fixture
def world(tmp_path, probe_binary):
    """A library root (never the real one) and both programs pointed at it."""
    root = tmp_path / "library"
    root.mkdir()
    (tmp_path / "song.bin").write_bytes(b"conformance source bytes")
    programs = {
        "python": Program("python", [str(REPO / ".venv" / "bin" / "python"), "-I", str(PEER)], root),
        "csharp": Program("csharp", [str(probe_binary)], root),
    }
    return type("World", (), {"root": root, "source": tmp_path / "song.bin", **programs, "programs": programs})


SHAPES = {
    "four-stems-ragged": dict(stems=4, samples=4500, chunk=1000, ready="0,2,4", seed=3, peaks=True),
    "two-stems-complete": dict(stems=2, samples=5000, chunk=1000, ready="all", seed=5, peaks=True),
    "pinned-capture-partial": dict(stems=4, samples=3000, chunk=2000, ready="1", seed=2, kind="capture", pinned=True),
    "shorter-than-a-chunk": dict(stems=4, samples=700, chunk=10000, ready="all", seed=9, peaks=True),
    "no-chunks-yet": dict(stems=1, samples=2500, chunk=1000, ready="none", seed=1, peaks=True),
}


def expected_hashes(shape):
    """chunk_sha256 as the formula says it must be, computed with numpy here (not by either program)."""
    from stem_splitter.cache import float_to_int16

    n, chunk = shape["samples"], shape["chunk"]
    ready = peer_module.parse_chunks(shape["ready"], -(-n // chunk))
    out = []
    for index in range(-(-n // chunk)):
        if index not in ready:
            out.append(None)
            continue
        start, end = index * chunk, min((index + 1) * chunk, n)
        samples = float_to_int16(peer_module.formula_stems(shape["stems"], start, end - start, shape["seed"]))
        out.append(hashlib.sha256(np.ascontiguousarray(samples).tobytes()).hexdigest())
    return out


def comparable(dump):
    """Everything in a dump except the lock state, which depends on who is asking."""
    return {k: v for k, v in dump.items() if k != "lock"}


@slow
@pytest.mark.parametrize("creator", ["python", "csharp"])
@pytest.mark.parametrize("shape_name", sorted(SHAPES))
def test_both_languages_describe_a_track_the_same_way(world, creator, shape_name):
    shape = SHAPES[shape_name]
    track_id = f"conf-{shape_name}-htdemucs"
    options = {k: v for k, v in shape.items()}
    finished = world.programs[creator].last(
        "create", "finished", root=world.root, id=track_id, source=world.source, title=f"made by {creator}", **options
    )["dump"]
    from_python = world.python.last("dump", "dump", root=world.root, id=track_id)["dump"]
    from_csharp = world.csharp.last("dump", "dump", root=world.root, id=track_id)["dump"]

    assert comparable(from_python) == comparable(from_csharp)
    assert comparable(finished) == comparable(from_python)
    assert from_python["lock"] == from_csharp["lock"] == "none"  # the creator let go
    assert from_python["chunk_sha256"] == expected_hashes(shape)
    # reading through each library's own chunk reader gives the same float32 bytes as the raw int16 says
    ready = [h is not None for h in from_python["chunk_sha256"]]
    assert [h is not None for h in from_python["read_chunk_sha256"]] == ready
    assert from_python["info"]["title"] == f"made by {creator}"
    assert from_python["info"]["chunks_ready"] == ready
    assert from_python["info"]["complete"] == all(ready)
    assert from_python["format"] == 2
    assert from_python["kind"] == shape.get("kind", "file")
    assert from_python["pinned"] == shape.get("pinned", False)
    if shape.get("peaks"):
        want = peer_module.compute_peaks(peer_module.formula_mix(shape["samples"]))
        assert from_python["peaks"] == want
    else:
        assert from_python["peaks"] is None
    assert world.python.last("list", "list", root=world.root)["tracks"] == world.csharp.last("list", "list", root=world.root)["tracks"]


@slow
@pytest.mark.parametrize("first,second", [("python", "csharp"), ("csharp", "python")])
def test_one_language_finishes_what_the_other_started(world, first, second):
    shape = SHAPES["four-stems-ragged"]
    track_id = "conf-handover-htdemucs"
    world.programs[first].run("create", root=world.root, id=track_id, source=world.source, **{**shape, "ready": "0,1"})
    mid = world.programs[second].last("dump", "dump", root=world.root, id=track_id)["dump"]
    assert mid["info"]["chunks_ready"] == [True, True, False, False, False]
    assert mid["lock"] == "none"

    world.programs[second].run("write", root=world.root, id=track_id, seed=shape["seed"], ready="2-4")
    done = world.programs[first].last("dump", "dump", root=world.root, id=track_id)["dump"]
    assert done["info"]["complete"]
    assert done["chunk_sha256"] == expected_hashes({**shape, "ready": "all"})
    assert done["chunk_sha256"][:2] == mid["chunk_sha256"][:2]  # the first language's chunks were left alone


def lines(session, kind):
    return [e for e in session.events if e["event"] == kind]


@slow
@pytest.mark.parametrize("writer,follower", [("csharp", "python"), ("python", "csharp")])
def test_a_follower_in_the_other_language_sees_every_chunk_and_computes_none(world, writer, follower):
    """Two processes, one track: the writer separates, the follower (the real job manager) only watches."""
    chunks = 8
    track_id = f"conf-follow-{writer}-htdemucs"
    w = world.programs[writer].start(
        "create", root=world.root, id=track_id, source=world.source, stems=4, samples=chunks * 1000, chunk=1000,
        seed=7, ready="all", peaks=True, delay_ms=120, await_go=True, title="written while followed",
    )
    f = None
    try:
        w.wait_for("waiting")
        f = world.programs[follower].start("follow", root=world.root, id=track_id, poll_ms=50, timeout_s=30)
        f.wait_for("started")
        time.sleep(0.4)  # the follower's worker has found the writer's lock and is polling
        w.send("go")
        finished = f.wait_for("finished", timeout=30)
        w.wait_for("finished", timeout=30)
    finally:
        w.kill()
        if f is not None:
            f.kill()

    jobs = [(e["type"], e.get("index")) for e in lines(f, "job")]
    assert jobs == [("chunk_ready", i) for i in range(chunks)] + [("done", None)]
    assert finished["computed"] == []  # never recomputed a chunk
    assert [e["index"] for e in lines(w, "chunk")] == list(range(chunks))  # written once each

    shape = dict(stems=4, samples=chunks * 1000, chunk=1000, seed=7, ready="all")
    assert finished["dump"]["chunk_sha256"] == expected_hashes(shape)
    assert finished["dump"]["info"]["complete"]
    assert comparable(finished["dump"]) == comparable(world.programs[writer].last("dump", "dump", root=world.root, id=track_id)["dump"])
    assert not (world.root / track_id / "writer.lock").exists()


@slow
@pytest.mark.parametrize("writer,follower", [("csharp", "python"), ("python", "csharp")])
def test_the_other_language_is_refused_while_the_writer_lives_and_finishes_the_rest_after(world, writer, follower):
    """A live writer's lock keeps the other language out; once it lets go, the other language writes exactly the missing chunks."""
    track_id = f"conf-takeover-{writer}-htdemucs"
    w = world.programs[writer].start(
        "create", root=world.root, id=track_id, source=world.source, stems=2, samples=4000, chunk=1000, seed=4, ready="0-1",
        keep_lock=True,
    )
    try:
        w.wait_for("holding")
        # a second process cannot write while the first is alive and refreshing its lock
        blocked = subprocess.run([*world.programs[follower].prefix, "write", "--root", str(world.root), "--id", track_id, "--seed", "4"],
                                 capture_output=True, text=True, env=world.programs[follower].env)
        assert blocked.returncode == 2, blocked.stdout + blocked.stderr
        w.finish()
    finally:
        w.kill()
    # the writer let go with chunks 2 and 3 missing; the other language can write exactly those
    world.programs[follower].run("write", root=world.root, id=track_id, seed=4, ready="2-3")
    dump = world.programs[writer].last("dump", "dump", root=world.root, id=track_id)["dump"]
    assert dump["info"]["complete"]
    assert dump["chunk_sha256"] == expected_hashes(dict(stems=2, samples=4000, chunk=1000, seed=4, ready="all"))
