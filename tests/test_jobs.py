"""JobManager ordering, priority, switching, resume, errors and eviction.

Tracks are tiny ``.npy`` files (the injected decode is ``np.load``) cut into
chunks of 100 samples, so a ten-chunk track is 1000 samples and the whole
module runs in well under a second. A ``FakeSeparator`` subclass records every
chunk it computes as ``(marker, index)``, where the marker is the value of the
track's first sample times 1000.
"""

import os
import threading
import time

import numpy as np
import pytest

from stem_splitter.cache import StemCache, TrackNotFound, track_id_for_file
from stem_splitter.engine import FakeSeparator
from stem_splitter.jobs import CHUNK_READY, DONE, ERROR, JobManager

CHUNK = 100
TIMEOUT = 10


class RecordingSeparator(FakeSeparator):
    def __init__(self, **kw):
        super().__init__(name="rec", **kw)
        self.calls: list[tuple[int, int]] = []
        self.hook = None  # called as hook(marker, index) before each chunk
        self.fail_on: set[tuple[int, int]] = set()

    def separate_chunk(self, track, plan, index):
        marker = int(round(float(track.mix[0, 0]) * 1000))
        self.calls.append((marker, index))
        if self.hook:
            self.hook(marker, index)
        if (marker, index) in self.fail_on:
            raise RuntimeError(f"model blew up on chunk {index}")
        return super().separate_chunk(track, plan, index)


def make_file(tmp_path, marker, chunks=10, tail=0):
    n = chunks * CHUNK + tail
    wav = np.random.default_rng(marker).uniform(-0.5, 0.5, (2, n)).astype(np.float32)
    wav[0, 0] = marker / 1000
    path = tmp_path / f"track{marker}.npy"
    np.save(path, wav)
    return path, wav


def make_manager(tmp_path, sep=None, max_bytes=20 * 1024**3, cache_dir="cache"):
    cache = StemCache(tmp_path / cache_dir, max_bytes=max_bytes, recent_use_seconds=0)
    sep = sep or RecordingSeparator()
    jm = JobManager(cache, sep, chunk_samples=CHUNK, decode=np.load)
    return jm, cache, sep


@pytest.fixture
def mgr(tmp_path):
    jm, cache, sep = make_manager(tmp_path)
    yield jm, cache, sep
    jm.stop(TIMEOUT)


def collect(jm, track_id=None):
    events = []
    jm.subscribe(track_id, events.append)
    return events


def run(jm):
    jm.start()
    assert jm.wait_idle(TIMEOUT)


def order(sep, marker):
    return [i for m, i in sep.calls if m == marker]


# ----------------------------------------------------------- ordering


def test_default_order_and_event_sequence(tmp_path, mgr):
    jm, cache, sep = mgr
    path, wav = make_file(tmp_path, 1, chunks=4, tail=30)
    info = jm.submit(path, title="one")
    events = collect(jm, info["id"])
    assert info["title"] == "one" and info["num_chunks"] == 5 and info["complete"] is False
    run(jm)
    assert order(sep, 1) == [0, 1, 2, 3, 4]
    assert [(e.type, e.index) for e in events] == [(CHUNK_READY, i) for i in range(5)] + [(DONE, None)]
    final = cache.info(info["id"])
    assert final["complete"] and all(final["chunks_ready"])
    stems = np.concatenate([cache.read_chunk(info["id"], i) for i in range(5)], axis=2)
    assert stems.shape == (4, 2, 430)
    assert np.max(np.abs(stems.sum(axis=0) - wav)) <= 4 / 32767
    assert jm.status(info["id"]) == {"state": "done", "error": None}


def test_title_defaults_to_filename_stem(tmp_path, mgr):
    jm, _, _ = mgr
    path, _ = make_file(tmp_path, 1, chunks=1)
    assert jm.submit(path)["title"] == "track1"


def test_priority_before_start_jumps_then_wraps(tmp_path, mgr):
    jm, _, sep = mgr
    path, _ = make_file(tmp_path, 1)
    tid = jm.submit(path)["id"]
    jm.set_priority(tid, 6)
    run(jm)
    assert order(sep, 1) == [6, 7, 8, 9, 0, 1, 2, 3, 4, 5]


def test_priority_takes_effect_after_the_chunk_in_flight(tmp_path, mgr):
    jm, _, sep = mgr
    path, _ = make_file(tmp_path, 1)
    tid = jm.submit(path)["id"]
    sep.hook = lambda m, i: jm.set_priority(tid, 6) if i == 1 else None
    run(jm)
    # Chunk 1 was already being computed when the seek arrived; 6 comes next.
    assert order(sep, 1) == [0, 1, 6, 7, 8, 9, 2, 3, 4, 5]


def test_priority_skips_chunks_already_done(tmp_path, mgr):
    jm, _, sep = mgr
    path, _ = make_file(tmp_path, 1)
    tid = jm.submit(path)["id"]
    state = {"seeks": 0}

    def hook(m, i):
        if i == 3 and state["seeks"] == 0:
            state["seeks"] = 1
            jm.set_priority(tid, 1)  # 1 is already done; next missing at/after 1 is 4

    sep.hook = hook
    run(jm)
    assert order(sep, 1) == [0, 1, 2, 3, 4, 5, 6, 7, 8, 9]


def test_priority_is_clamped_and_unknown_track_raises(tmp_path, mgr):
    jm, _, sep = mgr
    path, _ = make_file(tmp_path, 1)
    tid = jm.submit(path)["id"]
    jm.set_priority(tid, 999)
    run(jm)
    assert order(sep, 1)[0] == 9
    with pytest.raises(TrackNotFound):
        jm.set_priority("ffffffffffffffff-rec", 0)


# ---------------------------------------------------------- switching


def test_new_track_preempts_and_previous_resumes_with_progress_kept(tmp_path, mgr):
    jm, cache, sep = mgr
    a_path, _ = make_file(tmp_path, 1)
    b_path, _ = make_file(tmp_path, 2, chunks=3)
    a = jm.submit(a_path)["id"]
    box = {}

    def hook(m, i):
        if (m, i) == (1, 2):
            box["b"] = jm.submit(b_path)["id"]  # arrives mid chunk 2 of A

    sep.hook = hook
    events = collect(jm)
    run(jm)
    # A finishes chunk 2, then B runs to completion, then A resumes at 3 (no redo).
    assert sep.calls == [(1, 0), (1, 1), (1, 2), (2, 0), (2, 1), (2, 2)] + [(1, i) for i in range(3, 10)]
    done = [e.track_id for e in events if e.type == DONE]
    assert done == [box["b"], a]
    assert cache.info(a)["complete"] and cache.info(box["b"])["complete"]


def test_prioritizing_another_track_switches_active(tmp_path, mgr):
    jm, _, sep = mgr
    a = jm.submit(make_file(tmp_path, 1)[0])["id"]
    b = jm.submit(make_file(tmp_path, 2)[0])["id"]
    assert jm.active_track() == b
    assert jm.status(a)["state"] == "queued" and jm.status(b)["state"] == "active"
    jm.set_priority(a, 5)
    assert jm.active_track() == a

    def hook(m, i):
        if (m, i) == (1, 6):
            jm.set_priority(b, 8)

    sep.hook = hook
    run(jm)
    assert sep.calls[:3] == [(1, 5), (1, 6), (2, 8)]
    assert order(sep, 1) == [5, 6, 7, 8, 9, 0, 1, 2, 3, 4]
    assert order(sep, 2)[:3] == [8, 9, 0]


def test_last_active_unfinished_track_resumes_first(tmp_path, mgr):
    jm, _, sep = mgr
    for marker in (1, 2, 3):
        jm.submit(make_file(tmp_path, marker, chunks=2)[0])
    run(jm)
    assert [m for m, _ in sep.calls] == [3, 3, 2, 2, 1, 1]


def test_resubmitting_same_file_does_not_duplicate_work(tmp_path, mgr):
    jm, _, sep = mgr
    path, _ = make_file(tmp_path, 1, chunks=3)
    first = jm.submit(path)
    again = jm.submit(path)
    assert first["id"] == again["id"]
    run(jm)
    assert order(sep, 1) == [0, 1, 2]
    hit = jm.submit(path)
    assert hit["complete"] is True
    assert jm.wait_idle(TIMEOUT)
    assert order(sep, 1) == [0, 1, 2]  # cache hit: nothing recomputed


def test_different_model_is_a_different_track(tmp_path):
    path, _ = make_file(tmp_path, 1, chunks=2)
    jm1, cache, _ = make_manager(tmp_path)
    other = JobManager(cache, FakeSeparator(name="other"), chunk_samples=CHUNK, decode=np.load)
    assert jm1.submit(path)["id"] != other.submit(path)["id"]


# ------------------------------------------------------ resume and stop


def test_resume_after_restart_only_computes_missing_chunks(tmp_path):
    path, _ = make_file(tmp_path, 1)
    jm1, cache1, sep1 = make_manager(tmp_path)
    tid = jm1.submit(path)["id"]
    sep1.hook = lambda m, i: jm1.stop() if i == 3 else None  # stop from inside chunk 3
    jm1.start()
    jm1._thread.join(TIMEOUT)
    assert order(sep1, 1) == [0, 1, 2, 3]
    assert cache1.info(tid)["chunks_ready"] == [True] * 4 + [False] * 6  # chunk 3 committed

    jm2, cache2, sep2 = make_manager(tmp_path)  # same cache dir, fresh process
    assert cache2.info(tid)["chunks_ready"] == [True] * 4 + [False] * 6
    info = jm2.submit(path)
    assert info["complete"] is False
    run(jm2)
    assert order(sep2, 1) == [4, 5, 6, 7, 8, 9]
    assert cache2.info(tid)["complete"]
    jm2.stop(TIMEOUT)


def test_resume_by_id_uses_cached_source(tmp_path):
    path, _ = make_file(tmp_path, 1, chunks=4)
    jm1, cache1, sep1 = make_manager(tmp_path)
    tid = jm1.submit(path)["id"]
    sep1.hook = lambda m, i: jm1.stop() if i == 1 else None
    jm1.start()
    jm1._thread.join(TIMEOUT)
    path.unlink()  # the original upload is gone; only the cached copy remains
    jm2, cache2, sep2 = make_manager(tmp_path)
    jm2.resume(tid)
    run(jm2)
    assert order(sep2, 1) == [2, 3]
    jm2.stop(TIMEOUT)


def test_stop_finishes_current_chunk_and_meta_is_consistent(tmp_path):
    path, _ = make_file(tmp_path, 1)
    jm, cache, sep = make_manager(tmp_path)
    tid = jm.submit(path)["id"]
    in_chunk = threading.Event()
    release = threading.Event()

    def hook(m, i):
        if i == 2:
            in_chunk.set()
            release.wait(TIMEOUT)

    sep.hook = hook
    jm.start()
    assert in_chunk.wait(TIMEOUT)
    stopper = threading.Thread(target=jm.stop, args=(TIMEOUT,))
    stopper.start()
    release.set()
    stopper.join(TIMEOUT)
    assert not jm._thread.is_alive()
    assert order(sep, 1) == [0, 1, 2]
    reread = StemCache(cache.root).info(tid)
    assert reread["chunks_ready"] == [True] * 3 + [False] * 7


# ---------------------------------------------------- errors and events


def test_model_error_is_isolated_to_its_track(tmp_path, mgr):
    jm, cache, sep = mgr
    bad = jm.submit(make_file(tmp_path, 1, chunks=5)[0])["id"]
    good = jm.submit(make_file(tmp_path, 2, chunks=3)[0])["id"]
    sep.fail_on = {(1, 2)}
    bad_events = collect(jm, bad)
    good_events = collect(jm, good)
    # Make the bad track active so it fails first.
    jm.set_priority(bad, 0)
    run(jm)
    assert [e.type for e in bad_events] == [CHUNK_READY, CHUNK_READY, ERROR]
    assert "blew up" in bad_events[-1].message
    assert [e.type for e in good_events] == [CHUNK_READY] * 3 + [DONE]
    assert jm.status(bad)["state"] == "error" and "blew up" in jm.status(bad)["error"]
    assert cache.info(bad)["chunks_ready"] == [True, True, False, False, False]  # partial kept
    # The worker survived: a later submission still gets processed.
    later = jm.submit(make_file(tmp_path, 3, chunks=2)[0])["id"]
    assert jm.wait_idle(TIMEOUT)
    assert cache.info(later)["complete"]


def test_failed_track_can_be_retried(tmp_path, mgr):
    jm, cache, sep = mgr
    path, _ = make_file(tmp_path, 1, chunks=4)
    tid = jm.submit(path)["id"]
    sep.fail_on = {(1, 2)}
    run(jm)
    assert jm.status(tid)["state"] == "error"
    sep.fail_on = set()
    jm.submit(path)
    assert jm.wait_idle(TIMEOUT)
    assert cache.info(tid)["complete"]
    assert order(sep, 1) == [0, 1, 2, 2, 3]  # earlier chunks kept, 2 retried
    assert jm.status(tid)["state"] == "done"


def test_bad_file_reports_error_event_and_raises(tmp_path, mgr):
    jm, cache, sep = mgr
    junk = tmp_path / "junk.npy"
    junk.write_bytes(b"this is not audio")
    events = collect(jm)
    with pytest.raises(Exception):
        jm.submit(junk)
    assert [e.type for e in events] == [ERROR]
    assert not cache.list_tracks()
    # Worker is unaffected.
    ok = jm.submit(make_file(tmp_path, 1, chunks=2)[0])["id"]
    run(jm)
    assert cache.info(ok)["complete"]


def test_prepare_failure_is_an_error_event(tmp_path):
    class BadPrepare(RecordingSeparator):
        def prepare(self, wav):
            raise ValueError("cannot normalize")

    jm, cache, sep = make_manager(tmp_path, sep=BadPrepare())
    tid = jm.submit(make_file(tmp_path, 1, chunks=2)[0])["id"]
    events = collect(jm, tid)
    run(jm)
    assert [e.type for e in events] == [ERROR]
    jm.stop(TIMEOUT)


def test_subscriptions_are_per_track_and_can_be_cancelled(tmp_path, mgr):
    jm, _, _ = mgr
    a = jm.submit(make_file(tmp_path, 1, chunks=2)[0])["id"]
    b = jm.submit(make_file(tmp_path, 2, chunks=3)[0])["id"]
    only_a, only_b, cancelled = collect(jm, a), collect(jm, b), []
    unsub = jm.subscribe(a, cancelled.append)
    unsub()
    unsub()  # idempotent
    run(jm)
    assert {e.track_id for e in only_a} == {a} and len(only_a) == 3
    assert {e.track_id for e in only_b} == {b} and len(only_b) == 4
    assert cancelled == []


def test_a_raising_subscriber_does_not_stop_delivery_or_worker(tmp_path, mgr):
    jm, cache, _ = mgr
    tid = jm.submit(make_file(tmp_path, 1, chunks=3)[0])["id"]

    def bad(event):
        raise RuntimeError("subscriber bug")

    jm.subscribe(tid, bad)
    after = collect(jm, tid)
    run(jm)
    assert len(after) == 4 and cache.info(tid)["complete"]


# ------------------------------------------------- eviction and deletion


def test_eviction_runs_after_completion_and_spares_the_active_track(tmp_path):
    a_path, _ = make_file(tmp_path, 1, chunks=3)
    b_path, _ = make_file(tmp_path, 2, chunks=3)
    jm, cache, _ = make_manager(tmp_path, max_bytes=1)  # cap smaller than any track
    a = jm.submit(a_path)["id"]
    run(jm)
    assert cache.has(a)  # active (last loaded) track is never evicted, even over the cap
    b = jm.submit(b_path)["id"]
    run(jm)
    assert cache.has(b) and not cache.has(a)  # a was least recently used and no longer active
    jm.stop(TIMEOUT)


def test_unfinished_tracks_are_not_evicted(tmp_path):
    jm, cache, sep = make_manager(tmp_path, max_bytes=1)
    a = jm.submit(make_file(tmp_path, 1)[0])["id"]
    b = jm.submit(make_file(tmp_path, 2, chunks=2)[0])["id"]
    seen = {}
    # A's first chunk runs right after B completed and eviction ran.
    sep.hook = lambda m, i: seen.setdefault("a_survived", cache.has(a)) if m == 1 else None
    events = collect(jm, a)
    run(jm)
    assert seen["a_survived"] is True
    assert [e.type for e in events].count(DONE) == 1  # a still finished, despite the cap
    jm.stop(TIMEOUT)


def test_delete_track_drops_job_and_cache(tmp_path, mgr):
    jm, cache, sep = mgr
    a = jm.submit(make_file(tmp_path, 1)[0])["id"]
    b = jm.submit(make_file(tmp_path, 2, chunks=2)[0])["id"]
    jm.delete_track(b)
    assert not cache.has(b) and jm.status(b)["state"] == "unknown"
    run(jm)
    assert order(sep, 2) == [] and cache.info(a)["complete"]


def test_delete_while_computing_does_not_kill_worker(tmp_path, mgr):
    jm, cache, sep = mgr
    a = jm.submit(make_file(tmp_path, 1)[0])["id"]
    sep.hook = lambda m, i: jm.delete_track(a) if i == 2 else None
    events = collect(jm, a)
    run(jm)
    assert not cache.has(a)
    assert [e.type for e in events] == [CHUNK_READY, CHUNK_READY]  # nothing after the delete
    b = jm.submit(make_file(tmp_path, 2, chunks=2)[0])["id"]
    assert jm.wait_idle(TIMEOUT) and cache.info(b)["complete"]


# ----------------------------------------------- following another process
#
# A second StemCache on the same root plays the other process: it creates the
# track, holds the writer lock and commits chunks. The manager under test must
# follow it, and take over if it goes away.


def wait_for(pred, timeout=TIMEOUT):
    deadline = time.time() + timeout
    while time.time() < deadline:
        if pred():
            return True
        time.sleep(0.01)
    return False


def start_foreign_writer(tmp_path, path, sep, chunks=10, heartbeat=3600.0):
    """The other process: creates the track and holds its lock; returns (cache, track_id)."""
    other = StemCache(tmp_path / "cache", recent_use_seconds=0, lock_heartbeat_seconds=heartbeat)
    tid = track_id_for_file(path, sep.name)
    other.create_track(
        tid, title="t", model=sep.name, sources=list(sep.sources),
        num_samples=chunks * CHUNK, source_path=path, chunk_samples=CHUNK,
    )
    return other, tid


def foreign_chunk(other, tid, i):
    start, end = other.chunk_bounds(tid, i)
    return np.full((4, 2, end - start), (i + 1) / 20, dtype=np.float32)


def follower_manager(tmp_path, sep):
    cache = StemCache(tmp_path / "cache", recent_use_seconds=0)
    jm = JobManager(cache, sep, chunk_samples=CHUNK, decode=np.load, follow_poll=0.02)
    return jm, cache


def test_follower_emits_events_as_the_other_process_commits_flags(tmp_path):
    path, _ = make_file(tmp_path, 1)
    sep = RecordingSeparator()
    other, tid = start_foreign_writer(tmp_path, path, sep)
    jm, cache = follower_manager(tmp_path, sep)
    events = collect(jm, tid)
    jm.submit(path)
    jm.start()
    assert wait_for(lambda: jm._jobs[tid].following)
    assert jm.status(tid)["state"] == "active"
    for i in (0, 1, 2):
        other.write_chunk(tid, i, foreign_chunk(other, tid, i))
    assert wait_for(lambda: len(events) == 3)
    for i in range(3, 10):
        other.write_chunk(tid, i, foreign_chunk(other, tid, i))
    assert wait_for(lambda: events and events[-1].type == DONE)
    assert [(e.type, e.index) for e in events] == [(CHUNK_READY, i) for i in range(10)] + [(DONE, None)]
    assert sep.calls == []  # nothing was computed here
    assert cache.info(tid)["complete"] and jm.status(tid)["state"] == "done"
    assert not (cache.root / tid / "writer.lock").exists()
    jm.stop(TIMEOUT)


def test_follower_does_not_replay_chunks_that_were_ready_before_it_started(tmp_path):
    path, _ = make_file(tmp_path, 1)
    sep = RecordingSeparator()
    other, tid = start_foreign_writer(tmp_path, path, sep)
    for i in (0, 1):
        other.write_chunk(tid, i, foreign_chunk(other, tid, i))
    jm, cache = follower_manager(tmp_path, sep)
    events = collect(jm, tid)
    jm.submit(path)
    jm.start()
    assert wait_for(lambda: jm._jobs[tid].following)
    for i in range(2, 10):
        other.write_chunk(tid, i, foreign_chunk(other, tid, i))
    assert wait_for(lambda: events and events[-1].type == DONE)
    assert [e.index for e in events if e.type == CHUNK_READY] == list(range(2, 10))
    jm.stop(TIMEOUT)


@pytest.mark.parametrize("how", ["goes stale", "lets go"])
def test_follower_takes_over_when_the_writer_goes_away(tmp_path, how):
    path, _ = make_file(tmp_path, 1)
    sep = RecordingSeparator()
    other, tid = start_foreign_writer(tmp_path, path, sep)
    jm, cache = follower_manager(tmp_path, sep)
    events = collect(jm, tid)
    jm.submit(path)
    jm.start()
    assert wait_for(lambda: jm._jobs[tid].following)
    for i in range(4):
        other.write_chunk(tid, i, foreign_chunk(other, tid, i))
    assert wait_for(lambda: len(events) == 4)
    if how == "goes stale":  # killed: the lock is simply never refreshed again
        old = time.time() - 120
        os.utime(cache.root / tid / "writer.lock", (old, old))
    else:  # clean exit with the track unfinished
        other.release_writer(tid)
    assert wait_for(lambda: events and events[-1].type == DONE)
    assert [(e.type, e.index) for e in events] == (
        [(CHUNK_READY, i) for i in range(10)] + [(DONE, None)]
    )
    assert order(sep, 1) == [4, 5, 6, 7, 8, 9]  # only the missing chunks were computed here
    assert cache.info(tid)["complete"]
    jm.stop(TIMEOUT)


def test_follower_follows_a_track_deleted_underneath_it(tmp_path):
    path, _ = make_file(tmp_path, 1)
    sep = RecordingSeparator()
    other, tid = start_foreign_writer(tmp_path, path, sep)
    jm, cache = follower_manager(tmp_path, sep)
    jm.submit(path)
    jm.start()
    assert wait_for(lambda: jm._jobs[tid].following)
    other.delete(tid)
    assert wait_for(lambda: tid not in jm._jobs)
    assert jm.status(tid)["state"] == "unknown"
    jm.stop(TIMEOUT)


def test_worker_computes_other_tracks_while_one_is_followed(tmp_path):
    a_path, _ = make_file(tmp_path, 1)
    b_path, _ = make_file(tmp_path, 2, chunks=3)
    sep = RecordingSeparator()
    other, a = start_foreign_writer(tmp_path, a_path, sep)
    jm, cache = follower_manager(tmp_path, sep)
    jm.submit(a_path)
    jm.start()
    assert wait_for(lambda: jm._jobs[a].following)
    b = jm.submit(b_path)["id"]  # the most recent track, so it is the active one
    assert jm.wait_idle(TIMEOUT)
    assert cache.info(b)["complete"] and order(sep, 2) == [0, 1, 2]
    assert order(sep, 1) == [] and jm.status(a)["state"] == "active"  # still followed, and current again
    jm.stop(TIMEOUT)


def test_stop_releases_locks_so_another_process_can_take_over(tmp_path):
    path, _ = make_file(tmp_path, 1)
    jm, cache, sep = make_manager(tmp_path)
    tid = jm.submit(path)["id"]
    assert (cache.root / tid / "writer.lock").is_file()  # held from the moment it was created
    jm.stop(TIMEOUT)
    assert not (cache.root / tid / "writer.lock").exists()
    assert StemCache(cache.root).acquire_writer(tid) is True


def test_finished_elsewhere_before_we_start_gives_done(tmp_path):
    path, _ = make_file(tmp_path, 1, chunks=3)
    sep = RecordingSeparator()
    other, tid = start_foreign_writer(tmp_path, path, sep, chunks=3)
    jm, cache = follower_manager(tmp_path, sep)
    jm.submit(path)  # queued, worker not started
    events = collect(jm, tid)
    for i in range(3):
        other.write_chunk(tid, i, foreign_chunk(other, tid, i))
    jm.start()
    assert wait_for(lambda: events and events[-1].type == DONE)
    assert sep.calls == []
    jm.stop(TIMEOUT)


@pytest.mark.parametrize("delta", [-7, 9])
def test_resume_pads_or_trims_a_decode_that_differs_from_the_stored_length(tmp_path, delta):
    path, wav = make_file(tmp_path, 1)  # 1000 samples
    jm1, cache1, sep1 = make_manager(tmp_path)
    tid = jm1.submit(path)["id"]
    jm1.stop(TIMEOUT)
    cache1.close()
    n = wav.shape[1] + delta
    other_decode = wav[:, :n] if delta < 0 else np.pad(wav, ((0, 0), (0, delta)))
    jm, cache, sep = make_manager(tmp_path)
    jm._decode = lambda p: other_decode.astype(np.float32)
    jm.resume(tid)
    run(jm)
    assert cache.info(tid)["num_samples"] == wav.shape[1] and cache.info(tid)["complete"]
    jm.stop(TIMEOUT)
