"""The Python side of the cross-language library tests (M8): the mirror of ``LibraryProbe``.

Same commands, same options and the same JSON lines on stdout, so a test can put either program in either role
(writer, follower, inspector) and compare what they report. ``LibraryProbe`` is the C# one
(``native/tests/tools/LibraryProbe``). The formulas below are the same ones as ``Formula.cs`` there; change both or
neither.

    create  --root R --id ID --source FILE [--title T] [--stems N] [--samples N] [--chunk C] [--seed S]
            [--kind file|capture] [--pinned] [--ready all|none|0,2,4|0-3] [--peaks] [--delay-ms D]
            [--await-go] [--keep-lock]
    write   --root R --id ID [--seed S] [--ready ...] [--delay-ms D] [--await-go] [--keep-lock]
    add     --root R --id ID --source FILE [--title T] [--keep] [--await-go]
    list    --root R
    dump    --root R --id ID
    follow  --root R --id ID [--poll-ms 50] [--timeout-s 60]
    split   --root R --source FILE [--ready all|0-2] [--chunk C] [--keep-lock]   (peer only: the real model, on MPS)

``--shared`` (all commands) opens R as a format 3 library instead of a plain folder.

Run it with the repo's interpreter: ``.venv/bin/python native/tests/tools/library_peer.py <command> ...``. It also
imports cleanly (``tests/test_library_contract.py`` uses ``formula_stems`` and ``dump_track``).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import sys
import threading
from pathlib import Path

import numpy as np

REPO = Path(__file__).resolve().parents[3]
if str(REPO) not in sys.path:
    sys.path.insert(0, str(REPO))

from stem_splitter.cache import StemCache, compute_peaks  # noqa: E402
from stem_splitter.jobs import DONE, ERROR, JobManager  # noqa: E402

SOURCES = ["drums", "bass", "other", "vocals", "guitar", "piano"]


def formula_stems(stems: int, start: int, n: int, seed: int) -> np.ndarray:
    """Float32 ``[stems, 2, n]`` for absolute samples ``start .. start + n``; the same values as ``Formula.Stems``."""
    idx = np.arange(start, start + n, dtype=np.int64)
    out = np.zeros((stems, 2, n), dtype=np.float32)
    for s in range(stems):
        for c in range(2):
            out[s, c] = ((seed * 7 + s * 13 + c * 5 + idx) % 200 - 100).astype(np.float32) / np.float32(250)
    return out


def formula_mix(samples: int) -> np.ndarray:
    """Float32 ``[2, samples]``; the same values as ``Formula.Mix``."""
    idx = np.arange(samples, dtype=np.int64)
    wav = np.zeros((2, samples), dtype=np.float32)
    for c in range(2):
        wav[c] = ((idx * 31 + c * 17) % 200 - 100).astype(np.float32) / np.float32(250)
    return wav


def emit(event: str, **fields) -> None:
    print(json.dumps({"event": event, **fields}), flush=True)


def dump_track(cache: StemCache, track_id: str) -> dict:
    """The canonical description both languages produce (see ``TrackDump.cs``)."""
    info = cache.info(track_id)
    meta = cache.track_meta(track_id)
    folder = cache.songs_root / track_id
    n, s_count, ch = info["num_samples"], len(info["sources"]), info["channels"]
    chunk_hashes, read_hashes = [], []
    mm = np.memmap(folder / "stems.i16", dtype="<i2", mode="r", shape=(s_count, ch, n))
    for index, ready in enumerate(info["chunks_ready"]):
        if not ready:
            chunk_hashes.append(None)
            read_hashes.append(None)
            continue
        start, end = cache.chunk_bounds(track_id, index)
        chunk_hashes.append(hashlib.sha256(np.ascontiguousarray(mm[:, :, start:end]).tobytes()).hexdigest())
        read_hashes.append(hashlib.sha256(np.ascontiguousarray(cache.read_chunk(track_id, index), dtype="<f4").tobytes()).hexdigest())
    del mm
    source = sorted(p for p in folder.glob("source.*") if not p.name.endswith(".tmp"))[0]
    return {
        "info": info,
        "format": meta.get("format", 1),
        "kind": meta.get("kind", "file"),
        "pinned": bool(meta.get("pinned", False)),
        "chunk_sha256": chunk_hashes,
        "read_chunk_sha256": read_hashes,
        "stems_file_sha256": hashlib.sha256((folder / "stems.i16").read_bytes()).hexdigest(),
        "source_file": source.name,
        "source_file_sha256": hashlib.sha256(source.read_bytes()).hexdigest(),
        "peaks": cache.read_peaks(track_id) if cache.has_peaks(track_id) else None,
        "lock": cache.lock_state(track_id),
    }


def parse_chunks(spec: str, num_chunks: int) -> list[int]:
    if spec == "all":
        return list(range(num_chunks))
    if spec == "none":
        return []
    out: list[int] = []
    for part in spec.split(","):
        if not part:
            continue
        if "-" in part:
            a, b = part.split("-")
            out.extend(range(int(a), int(b) + 1))
        else:
            out.append(int(part))
    return out


def write_chunks(cache: StemCache, args, track_id: str) -> None:
    info = cache.info(track_id)
    chunks = parse_chunks(args.ready, info["num_chunks"])
    if args.await_go:
        emit("waiting")
        sys.stdin.readline()
    for index in chunks:
        start, end = cache.chunk_bounds(track_id, index)
        cache.write_chunk(track_id, index, formula_stems(len(info["sources"]), start, end - start, args.seed))
        emit("chunk", index=index)
        if args.delay_ms:
            threading.Event().wait(args.delay_ms / 1000)


def finish(cache: StemCache, args, track_id: str) -> int:
    if args.keep_lock:
        emit("holding")
        while sys.stdin.readline():
            pass
    cache.release_writer(track_id)
    emit("finished", dump=dump_track(cache, track_id))
    return 0


def open_cache(args) -> StemCache:
    return StemCache(args.root, recent_use_seconds=0, shared=args.shared)


def cmd_add(args) -> int:
    cache = open_cache(args)
    if args.await_go:
        emit("waiting")
        sys.stdin.readline()
    emit("added", new=cache.add_song(args.id, title=args.title, source_path=args.source, keep=args.keep))
    return 0


def cmd_create(args) -> int:
    cache = open_cache(args)
    sources = SOURCES[: args.stems]
    info = cache.create_track(
        args.id, title=args.title, model="htdemucs", sources=sources, num_samples=args.samples,
        source_path=args.source, chunk_samples=args.chunk, kind=args.kind, pinned=args.pinned,
    )
    emit("created", info=info)
    if args.peaks:
        cache.write_peaks(args.id, compute_peaks(formula_mix(args.samples)))
    write_chunks(cache, args, args.id)
    return finish(cache, args, args.id)


def cmd_write(args) -> int:
    cache = open_cache(args)
    if not cache.acquire_writer(args.id):
        print(f"library_peer: another process holds the writer lock of {args.id}", file=sys.stderr)
        return 2
    write_chunks(cache, args, args.id)
    return finish(cache, args, args.id)


def cmd_list(args) -> int:
    cache = open_cache(args)
    emit("list", tracks=sorted(cache.list_tracks(), key=lambda t: t["id"]))
    return 0


def cmd_dump(args) -> int:
    cache = open_cache(args)
    emit("dump", dump=dump_track(cache, args.id))
    return 0


class CountingSeparator:
    """A separator that must never run: a follower that computes has failed its job."""

    name = "htdemucs"

    def __init__(self, sources):
        self.sources = list(sources)
        self.computed: list[int] = []

    def prepare(self, wav):  # pragma: no cover - only reached when following has failed
        from stem_splitter.engine import PreparedTrack

        return PreparedTrack(mix=wav, mean=0.0, std=1.0)

    def separate_chunk(self, track, plan, index):  # pragma: no cover
        self.computed.append(index)
        start, end = plan.bounds(index)
        return np.zeros((len(self.sources), 2, end - start), dtype=np.float32)


def cmd_follow(args) -> int:
    cache = open_cache(args)
    info = cache.info(args.id)
    separator = CountingSeparator(info["sources"])
    manager = JobManager(
        cache, separator, chunk_samples=info["chunk_samples"], follow_poll=args.poll_ms / 1000,
        decode=lambda path: np.zeros((2, info["num_samples"]), dtype=np.float32),
    )
    finished = threading.Event()

    def on_event(event) -> None:
        fields = {"type": event.type}
        if event.index is not None:
            fields["index"] = event.index
        if event.message is not None:
            fields["message"] = event.message
        emit("job", **fields)
        if event.type in (DONE, ERROR):
            finished.set()

    manager.subscribe(args.id, on_event)
    manager.resume(args.id)
    manager.start()
    emit("started")
    if not finished.wait(args.timeout_s):
        emit("timeout")
        return 3
    manager.stop(5)
    emit("finished", computed=separator.computed, dump=dump_track(cache, args.id))
    return 0


def cmd_split(args) -> int:
    """Separates a real file with the real model, the way the web version does (decode, peaks, chunk by chunk)."""
    import time

    from stem_splitter.audio import decode
    from stem_splitter.cache import DEFAULT_CHUNK_SAMPLES, track_id_for_file
    from stem_splitter.engine import ChunkPlan, DemucsSeparator

    loading = time.perf_counter()
    separator = DemucsSeparator()
    emit("loaded", seconds=time.perf_counter() - loading, device=separator.device)
    cache = open_cache(args)
    track_id = args.id or track_id_for_file(args.source, separator.name)
    started = time.perf_counter()
    wav = decode(args.source)
    info = cache.create_track(
        track_id, title=Path(args.source).stem, model=separator.name, sources=list(separator.sources),
        num_samples=wav.shape[1], source_path=args.source, chunk_samples=args.chunk or DEFAULT_CHUNK_SAMPLES,
    )
    cache.write_peaks(track_id, compute_peaks(wav))
    emit("created", info=info, id=track_id)
    plan = ChunkPlan(num_samples=info["num_samples"], chunk_samples=info["chunk_samples"])
    prepared = separator.prepare(wav)
    first = None
    for index in parse_chunks(args.ready, plan.num_chunks):
        cache.write_chunk(track_id, index, separator.separate_chunk(prepared, plan, index))
        first = first if first is not None else time.perf_counter() - started
        emit("chunk", index=index)
    emit("timing", first_chunk_seconds=first, total_seconds=time.perf_counter() - started, audio_seconds=wav.shape[1] / 44100)
    return finish(cache, args, track_id)


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="library_peer")
    sub = parser.add_subparsers(dest="command", required=True)

    def add(name, fn, *, writer=False, create=False):
        p = sub.add_parser(name)
        p.add_argument("--root", required=True)
        p.add_argument("--shared", action="store_true")
        if name != "list":
            p.add_argument("--id", required=True)
        if create:
            p.add_argument("--source", required=True)
            p.add_argument("--title", default="From Python")
            p.add_argument("--stems", type=int, default=4)
            p.add_argument("--samples", type=int, default=5000)
            p.add_argument("--chunk", type=int, default=1000)
            p.add_argument("--kind", default="file", choices=["file", "capture"])
            p.add_argument("--pinned", action="store_true")
            p.add_argument("--peaks", action="store_true")
        if writer:
            p.add_argument("--seed", type=int, default=1)
            p.add_argument("--ready", default="all")
            p.add_argument("--delay-ms", dest="delay_ms", type=int, default=0)
            p.add_argument("--await-go", dest="await_go", action="store_true")
            p.add_argument("--keep-lock", dest="keep_lock", action="store_true")
        if name == "follow":
            p.add_argument("--poll-ms", dest="poll_ms", type=int, default=50)
            p.add_argument("--timeout-s", dest="timeout_s", type=float, default=60)
        p.set_defaults(fn=fn)
        return p

    add("create", cmd_create, writer=True, create=True)
    adding = add("add", cmd_add)
    adding.add_argument("--source", required=True)
    adding.add_argument("--title", default="From Python")
    adding.add_argument("--keep", action="store_true")
    adding.add_argument("--await-go", dest="await_go", action="store_true")
    add("write", cmd_write, writer=True)
    add("list", cmd_list)
    add("dump", cmd_dump)
    add("follow", cmd_follow)
    split = sub.add_parser("split")
    split.add_argument("--root", required=True)
    split.add_argument("--source", required=True)
    split.add_argument("--id", default=None)
    split.add_argument("--ready", default="all")
    split.add_argument("--chunk", type=int, default=0)
    split.add_argument("--keep-lock", dest="keep_lock", action="store_true")
    split.set_defaults(fn=cmd_split, await_go=False, shared=False)
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    return args.fn(args)


if __name__ == "__main__":
    sys.exit(main())
