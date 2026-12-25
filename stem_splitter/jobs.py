"""Job manager: one worker thread that owns the Separator.

Scheduling rules:

* Only one chunk is computed at a time, by a single worker thread.
* The active track is the one most recently loaded or prioritized. Its next
  chunk is the first missing chunk at or after its priority index, wrapping to
  the start when it runs off the end.
* Switching to another track pauses the previous one (progress is kept in the
  cache). When the active track completes, the most recently active unfinished
  track resumes automatically.
* ``set_priority`` takes effect once the chunk currently being computed has
  been committed; the worker picks each next chunk fresh.
* A failure in one track becomes an ``error`` event for that track and the
  worker carries on with the others.
* Several processes may share a library. Before computing a track the worker
  takes its writer lock. If another process holds it, the track is *followed*
  instead: a small thread re-reads ``meta.json`` about twice a second and emits
  ``chunk_ready`` (in index order) and ``done`` as the other process commits
  flags. If that lock goes stale or is released with the track unfinished, this
  process takes over and computes the rest.

Subscriber callbacks run on the worker thread, the follower thread (or the
caller's thread for a decode failure in ``submit``), so they must be quick and
thread-safe. Bridge to asyncio with ``loop.call_soon_threadsafe``.

This module never imports torch; the Separator arrives already constructed.
"""

from __future__ import annotations

import logging
import os
import threading
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, Optional

import numpy as np

from stem_splitter.cache import (
    DEFAULT_CHUNK_SAMPLES,
    StemCache,
    TrackNotFound,
    WriterLockHeld,
    WriterLockLost,
    compute_peaks,
    fit_length,
    track_id_for_file,
)

log = logging.getLogger(__name__)

CHUNK_READY = "chunk_ready"
DONE = "done"
ERROR = "error"

FOLLOW_POLL_SECONDS = 0.5


@dataclass(frozen=True)
class JobEvent:
    type: str  # CHUNK_READY, DONE or ERROR
    track_id: str
    index: Optional[int] = None  # chunk index, for CHUNK_READY
    message: Optional[str] = None  # for ERROR


class _Job:
    def __init__(self, track_id: str, wav: np.ndarray, plan):
        self.track_id = track_id
        self.wav = wav
        self.plan = plan
        self.prepared = None
        self.priority = 0
        self.following = False  # another process is the writer
        self.reported: set[int] = set()  # chunks already announced while following


Subscriber = Callable[[JobEvent], None]


class JobManager:
    def __init__(
        self,
        cache: StemCache,
        separator,
        *,
        chunk_samples: int = DEFAULT_CHUNK_SAMPLES,
        decode: Optional[Callable[[str | os.PathLike], np.ndarray]] = None,
        follow_poll: float = FOLLOW_POLL_SECONDS,
    ):
        self.cache = cache
        self.follow_poll = follow_poll
        self._follower: Optional[threading.Thread] = None
        self.separator = separator
        self.chunk_samples = chunk_samples
        self._decode = decode
        self._cond = threading.Condition(threading.RLock())
        self._jobs: dict[str, _Job] = {}
        self._order: list[str] = []  # least to most recently activated
        self._focus: Optional[str] = None  # last loaded/prioritized track, even if complete
        self._errors: dict[str, str] = {}
        self._subs: list[tuple[Optional[str], Subscriber]] = []
        self._thread: Optional[threading.Thread] = None
        self._stop = False
        self._busy = False
        self._done_elsewhere: list[str] = []  # finished by another process before we began

    # ------------------------------------------------------------ lifecycle

    def start(self) -> None:
        """Start the worker thread (idempotent). Jobs queued earlier begin now."""
        with self._cond:
            if self._thread is not None and self._thread.is_alive():
                return
            self._stop = False
            self._thread = threading.Thread(target=self._run, name="stem-jobs", daemon=True)
            self._thread.start()
            if any(j.following for j in self._jobs.values()):
                self._ensure_follower_locked()

    def stop(self, timeout: Optional[float] = None) -> None:
        """Let the chunk in flight finish and commit, then stop the worker.

        ``meta.json`` is consistent afterwards: a chunk is either fully
        committed or not flagged at all. Queued jobs stay in the cache and
        resume on the next ``submit``/``resume`` after a restart.
        """
        with self._cond:
            self._stop = True
            self._cond.notify_all()
            thread = self._thread
            follower = self._follower
        for t in (thread, follower):
            if t is not None and t is not threading.current_thread():
                t.join(timeout)
        if thread is None or not thread.is_alive():
            with self._cond:
                self._release_locks_locked()

    def _release_locks_locked(self) -> None:
        """Give up every writer lock so another process can take the tracks over promptly."""
        for track_id in list(self._jobs):
            self.cache.release_writer(track_id)

    def wait_idle(self, timeout: Optional[float] = None) -> bool:
        """Block until nothing is runnable and no chunk is in flight."""
        with self._cond:
            return self._cond.wait_for(
                lambda: self._pick_locked() is None and not self._busy, timeout
            )

    # ---------------------------------------------------------- public API

    def submit(
        self,
        source_path: str | os.PathLike,
        title: Optional[str] = None,
        track_id: Optional[str] = None,
        song: Optional[dict] = None,
    ) -> dict:
        """Register a file, queue it, make it the active track; return its TrackInfo.

        A track that is already complete is returned immediately with no job.
        Decoding (ffmpeg) runs on the calling thread so the caller can return
        ``num_samples`` and friends right away; a decode failure emits an
        ``error`` event for the track and re-raises. ``track_id`` may be passed
        when the caller already hashed the bytes (e.g. while streaming an upload).
        ``song`` may give ``title``, ``artist`` and ``source_name`` on their own, for the
        ``song.json`` of a format 3 library.
        """
        source_path = Path(source_path)
        if track_id is None:
            track_id = track_id_for_file(source_path, self.separator.name)
        with self._cond:
            known = self._known_locked(track_id)
        if known:
            self._put_back_original(track_id, source_path, title, song)
            with self._cond:
                if self._known_locked(track_id):
                    return self._activate_locked(track_id)
        self.cache.require_writable()
        wav = self._decode_or_report(track_id, source_path)
        info = self.cache.create_track(
            track_id,
            title=title if title is not None else source_path.stem,
            model=self.separator.name,
            sources=list(self.separator.sources),
            num_samples=wav.shape[1],
            source_path=source_path,
            chunk_samples=self.chunk_samples,
            song=song,
        )
        wav = fit_length(wav, info["num_samples"])  # an existing track keeps its stored length
        self._ensure_peaks(track_id, wav)
        return self._register(track_id, wav, info)

    def _put_back_original(self, track_id: str, source_path: Path, title: Optional[str], song: Optional[dict]) -> None:
        """Adding a song again gives it back a lost original. Opening it never fails because of that."""
        try:
            if self.cache.can_write():
                self.cache.add_song(track_id, **{"title": title or source_path.stem, "source_path": source_path, **(song or {})})
        except Exception as exc:
            log.warning("the original of %s was not put back: %s", track_id, exc)

    def resume(self, track_id: str) -> dict:
        """Make a cached track active, restarting its separation from the cached source."""
        with self._cond:
            if not self.cache.has(track_id):
                raise TrackNotFound(track_id)
            if self._known_locked(track_id):
                return self._activate_locked(track_id)
        wav = self._decode_or_report(track_id, self.cache.source_path(track_id))
        info = self.cache.info(track_id)
        wav = fit_length(wav, info["num_samples"])  # trim or zero-pad to the stored length
        self._ensure_peaks(track_id, wav)
        return self._register(track_id, wav, info)

    def set_priority(self, track_id: str, chunk: int) -> None:
        """Separate from ``chunk`` onward next, and make the track active."""
        info = self.resume(track_id)  # also activates; no-op decode if already queued
        if info["complete"]:
            return
        with self._cond:
            job = self._jobs.get(track_id)
            if job is not None:
                job.priority = max(0, min(int(chunk), info["num_chunks"] - 1))
                self._cond.notify_all()

    def subscribe(self, track_id: Optional[str], fn: Subscriber) -> Callable[[], None]:
        """Receive ``JobEvent``s for one track (or every track if ``track_id`` is None).

        Returns an unsubscribe function.
        """
        entry = (track_id, fn)
        with self._cond:
            self._subs.append(entry)

        def unsubscribe() -> None:
            with self._cond:
                if entry in self._subs:
                    self._subs.remove(entry)

        return unsubscribe

    def status(self, track_id: str) -> dict:
        """``{"state": ..., "error": ...}`` for a late SSE subscriber's first message.

        State is one of ``active`` (being worked on), ``queued`` (paused behind
        the active track), ``done`` (complete), ``error``, ``idle`` (cached,
        incomplete, no job) or ``unknown``.
        """
        with self._cond:
            if track_id in self._errors:
                return {"state": "error", "error": self._errors[track_id]}
            if track_id in self._jobs:
                state = "active" if self._current_locked() == track_id else "queued"
                return {"state": state, "error": None}
            if self.cache.has(track_id):
                done = self.cache.is_complete(track_id)
                return {"state": "done" if done else "idle", "error": None}
            return {"state": "unknown", "error": None}

    def active_track(self) -> Optional[str]:
        """The track the worker is on (or would be on): most recent unfinished one."""
        with self._cond:
            return self._current_locked()

    def delete_track(self, track_id: str) -> None:
        """Drop any job for the track and remove it from the cache."""
        self.cache.require_writable()
        with self._cond:
            self._drop_locked(track_id)
            self._errors.pop(track_id, None)
            if self._focus == track_id:
                self._focus = None
            self.cache.delete(track_id)
            self._cond.notify_all()

    # ------------------------------------------------------------ internals

    def _known_locked(self, track_id: str) -> bool:
        """True when submit can skip decoding: queued already, or complete in cache."""
        if track_id in self._jobs:
            return True
        return self.cache.has(track_id) and self.cache.is_complete(track_id)

    def _decode_or_report(self, track_id: str, path: Path) -> np.ndarray:
        try:
            decode = self._decode
            if decode is None:
                from stem_splitter.audio import decode as decode  # M2
            return decode(path)
        except Exception as exc:
            self._fail(track_id, exc)
            raise

    def _ensure_peaks(self, track_id: str, wav: np.ndarray) -> None:
        if not self.cache.has_peaks(track_id):
            self.cache.write_peaks(track_id, compute_peaks(wav))

    def _register(self, track_id: str, wav: np.ndarray, info: dict) -> dict:
        from stem_splitter.engine import ChunkPlan

        with self._cond:
            self._errors.pop(track_id, None)
            if info["complete"]:
                return self._activate_locked(track_id)
            if track_id not in self._jobs:
                plan = ChunkPlan(num_samples=info["num_samples"], chunk_samples=info["chunk_samples"])
                self._jobs[track_id] = _Job(track_id, wav, plan)
            return self._activate_locked(track_id)

    def _activate_locked(self, track_id: str) -> dict:
        self._focus = track_id
        if track_id in self._jobs:
            if track_id in self._order:
                self._order.remove(track_id)
            self._order.append(track_id)
        self.cache.touch(track_id)
        self._cond.notify_all()
        return self.cache.info(track_id)

    def _current_locked(self) -> Optional[str]:
        for track_id in reversed(self._order):
            if track_id in self._jobs:
                return track_id
        return None

    def _drop_locked(self, track_id: str) -> None:
        job = self._jobs.pop(track_id, None)
        if job is not None:
            job.wav = None  # release the decoded audio
            job.prepared = None
            self.cache.release_writer(track_id)
        if track_id in self._order:
            self._order.remove(track_id)

    def _pick_locked(self) -> Optional[tuple[_Job, int]]:
        """The most recently activated job this process can compute, and its next chunk."""
        for track_id in reversed(self._order):
            job = self._jobs.get(track_id)
            if job is None or job.following:
                continue
            try:
                missing = self.cache.missing_chunks(track_id)
            except TrackNotFound:
                self._drop_locked(track_id)
                return self._pick_locked()
            if not missing:
                # Completed elsewhere (another process, or a duplicate job).
                self._drop_locked(track_id)
                self._done_elsewhere.append(track_id)
                self._cond.notify_all()
                return self._pick_locked()
            at_or_after = [i for i in missing if i >= job.priority]
            return job, (at_or_after[0] if at_or_after else missing[0])
        return None

    def _emit(self, event: JobEvent) -> None:
        with self._cond:
            targets = [fn for tid, fn in self._subs if tid is None or tid == event.track_id]
        for fn in targets:
            try:
                fn(event)
            except Exception:
                log.exception("job subscriber failed")

    def _fail(self, track_id: str, exc: BaseException) -> None:
        message = str(exc) or exc.__class__.__name__
        with self._cond:
            self._drop_locked(track_id)
            self._errors[track_id] = message
        self._emit(JobEvent(ERROR, track_id, message=message))

    def _protected(self) -> set[str]:
        with self._cond:
            protected = set(self._jobs)
            if self._focus is not None:
                protected.add(self._focus)
            return protected

    # --------------------------------------------------------------- worker

    def _run(self) -> None:
        while True:
            pick = None
            with self._cond:
                while not self._stop:
                    pick = self._pick_locked()
                    if pick is not None or self._done_elsewhere:
                        break
                    self._cond.notify_all()  # wake wait_idle
                    self._cond.wait()
                if self._stop:
                    self._release_locks_locked()
                    self._cond.notify_all()
                    return
                finished, self._done_elsewhere = self._done_elsewhere, []
                if pick is not None:
                    self._busy = True
            for track_id in finished:
                self._emit(JobEvent(DONE, track_id))
            if pick is None:
                continue
            job, index = pick
            try:
                self._process(job, index)
            except Exception:  # last line of defence: never kill the worker
                log.exception("unexpected job failure")
                self._fail(job.track_id, RuntimeError("internal error"))
            finally:
                with self._cond:
                    self._busy = False
                    self._cond.notify_all()

    def _process(self, job: _Job, index: int) -> None:
        track_id = job.track_id
        try:
            if not self.cache.acquire_writer(track_id):
                self._start_following(job)  # another process is separating it
                return
            self.cache.claim_decoder(track_id)
            if job.prepared is None:
                job.prepared = self.separator.prepare(job.wav)
            stems = self.separator.separate_chunk(job.prepared, job.plan, index)
            with self._cond:
                if self._jobs.get(track_id) is not job:
                    return  # deleted or replaced while computing
                self.cache.write_chunk(track_id, index, stems)
                complete = self.cache.is_complete(track_id)
                if complete:
                    self._drop_locked(track_id)
        except TrackNotFound:
            with self._cond:
                self._drop_locked(track_id)
            return
        except (WriterLockHeld, WriterLockLost):
            self._start_following(job)  # someone took the track over underneath us
            return
        except Exception as exc:
            log.warning("separation failed for %s: %s", track_id, exc)
            self._fail(track_id, exc)
            return
        self._emit(JobEvent(CHUNK_READY, track_id, index=index))
        if complete:
            self._emit(JobEvent(DONE, track_id))
            try:
                self.cache.evict(protect=self._protected())
            except Exception:
                log.exception("cache eviction failed")

    # ------------------------------------------------------------- following

    def _ensure_follower_locked(self) -> None:
        if self._follower is None and not self._stop:
            self._follower = threading.Thread(target=self._follow_loop, name="stem-follow", daemon=True)
            self._follower.start()

    def _start_following(self, job: _Job) -> None:
        """Another process writes this track: watch ``meta.json`` instead of computing."""
        track_id = job.track_id
        try:
            ready = self.cache.info(track_id)["chunks_ready"]
        except TrackNotFound:
            with self._cond:
                if self._jobs.get(track_id) is job:
                    self._drop_locked(track_id)
            return
        with self._cond:
            if self._jobs.get(track_id) is not job:
                return
            job.reported = {i for i, r in enumerate(ready) if r}
            job.following = True
            self._ensure_follower_locked()
            self._cond.notify_all()

    def _follow_loop(self) -> None:
        while True:
            with self._cond:
                followers = [j for j in self._jobs.values() if j.following]
                if self._stop or not followers:
                    self._follower = None
                    return
            for job in followers:
                try:
                    self._poll_follower(job)
                except Exception:
                    log.exception("following %s failed", job.track_id)
            with self._cond:
                if not self._stop:
                    self._cond.wait(self.follow_poll)

    def _announce(self, job: _Job, info: dict) -> None:
        """Emit ``chunk_ready`` for flags that appeared since the last look, in index order."""
        new = [i for i, r in enumerate(info["chunks_ready"]) if r and i not in job.reported]
        job.reported.update(new)
        for i in new:
            self._emit(JobEvent(CHUNK_READY, job.track_id, index=i))

    def _finish_followed(self, job: _Job) -> None:
        with self._cond:
            if self._jobs.get(job.track_id) is not job:
                return
            self._drop_locked(job.track_id)
        self._emit(JobEvent(DONE, job.track_id))
        try:
            self.cache.evict(protect=self._protected())
        except Exception:
            log.exception("cache eviction failed")

    def _poll_follower(self, job: _Job) -> None:
        track_id = job.track_id
        try:
            info = self.cache.info(track_id)
            self._announce(job, info)
            if info["complete"]:
                return self._finish_followed(job)
            if self.cache.lock_state(track_id) not in ("none", "stale"):
                return  # the other process is still at it
            if not self.cache.acquire_writer(track_id):
                return
            info = self.cache.info(track_id)  # flags committed just before it let go
            self._announce(job, info)
            if info["complete"]:
                self.cache.release_writer(track_id)
                return self._finish_followed(job)
        except TrackNotFound:  # deleted by the other process
            with self._cond:
                if self._jobs.get(track_id) is job:
                    self._drop_locked(track_id)
            return
        with self._cond:  # we are the writer now: the worker takes it from here
            if self._jobs.get(track_id) is job:
                job.following = False
                self._cond.notify_all()
