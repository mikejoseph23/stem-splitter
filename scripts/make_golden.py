"""Golden files for the engine: language-neutral vectors a C# or Swift port is checked against.

    python scripts/make_golden.py --small            # rewrite native/golden/engine/ (committed, small)
    python scripts/make_golden.py --small --check    # rebuild in a temp folder and compare
    python scripts/make_golden.py --model            # real-model set into native/golden/generated/ (gitignored)
    python scripts/make_golden.py --spectral         # HTDemucs _spec / _ispec vectors into native/golden/dsp/ (committed)

``--small`` needs no model: everything comes from ``stem_splitter/engine.py``
(the normative reference), with a tiny fake torch model standing in for Demucs
so the real ``DemucsSeparator`` grid code runs end to end on a short signal.
Everything uses fixed formulas (no random generators), so the output is
reproducible. The file formats and tolerances are in ``native/golden/README.md``.

``--model`` runs the real ``htdemucs`` through ``DemucsSeparator.separate_chunk``
(10 s chunks) on a 20 s synthetic clip and the first 60 s of each file in
``test-tracks/`` (never committed). It takes a minute or two on a GPU.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import sys
import tempfile
from fractions import Fraction
from pathlib import Path

import numpy as np

REPO = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO))

from stem_splitter.engine import (  # noqa: E402
    CHANNELS,
    DEMUCS_SOURCES,
    PLAYER_MODEL,
    SAMPLERATE,
    ChunkPlan,
    DemucsSeparator,
    PreparedTrack,
    _denormalize,
    normalize,
)

SMALL_OUT = REPO / "native" / "golden" / "engine"
MODEL_OUT = REPO / "native" / "golden" / "generated"
MAX_SMALL_BYTES = 5 * 1024 * 1024
REAL_SEGMENT = 343980
OVERLAP = 0.25
TRACKS_DIR = REPO / "test-tracks"
MODEL_CLIP_SECONDS = 60
SYNTH_SECONDS = 20


# --------------------------------------------------------------------------
# Deterministic signals (formulas and integer hashing, no random generators)
# --------------------------------------------------------------------------


def _hash_noise(n: int, salt: int) -> np.ndarray:
    """Uniform noise in [-1, 1) from a 32-bit integer hash of the sample index."""
    x = (np.arange(n, dtype=np.uint64) + np.uint64(salt * 0x9E3779B9)) & np.uint64(0xFFFFFFFF)
    x = (x ^ (x >> np.uint64(16))) * np.uint64(0x45D9F3B) & np.uint64(0xFFFFFFFF)
    x = (x ^ (x >> np.uint64(16))) * np.uint64(0x45D9F3B) & np.uint64(0xFFFFFFFF)
    x = x ^ (x >> np.uint64(16))
    return (x.astype(np.float64) / 2147483648.0 - 1.0)


def synth(num_samples: int, seed: int = 0, amplitude: float = 0.4) -> np.ndarray:
    """Float32 ``[2, N]``: a few tones with a slow envelope plus a little noise, different per channel."""
    t = np.arange(num_samples, dtype=np.float64) / SAMPLERATE
    env = 0.6 + 0.4 * np.sin(2 * np.pi * 0.7 * t + seed)
    out = np.empty((CHANNELS, num_samples), dtype=np.float64)
    for ch in range(CHANNELS):
        f = 220.0 * (1.0 + 0.25 * ch) * (1.0 + 0.1 * seed)
        tone = np.sin(2 * np.pi * f * t) + 0.5 * np.sin(2 * np.pi * 3.01 * f * t + 1.0)
        out[ch] = amplitude * env * tone + 0.05 * _hash_noise(num_samples, seed * 2 + ch + 1)
    return out.astype(np.float32)


def write_f32(path: Path, array: np.ndarray) -> str:
    """Write little-endian float32, C order; return the SHA-256 of the bytes."""
    data = np.ascontiguousarray(array, dtype="<f4")
    data.tofile(path)
    return hashlib.sha256(data.tobytes()).hexdigest()


def write_json(path: Path, value: object) -> None:
    path.write_text(json.dumps(value, indent=1) + "\n", encoding="utf-8")


# --------------------------------------------------------------------------
# ChunkPlan cases
# --------------------------------------------------------------------------

CHUNK_CASES = [
    (0, 10), (1, 10), (9, 10), (10, 10), (11, 10), (25, 10), (30, 10), (42, 100), (101, 100),
    (300, 100), (1, 441000), (441000, 441000), (441001, 441000), (10_584_123, 441000),
    (14_949_000, 441000), (5_000_000, 343980),
]
CHUNK_INVALID = [(10, 0), (10, -5), (-1, 10)]


def chunk_plan_cases() -> dict:
    cases = []
    for num_samples, chunk_samples in CHUNK_CASES:
        plan = ChunkPlan(num_samples, chunk_samples)
        n = plan.num_chunks
        probes = sorted({0, num_samples - 1, chunk_samples - 1, chunk_samples, chunk_samples + 1,
                         num_samples // 2, num_samples // 3} if num_samples else set())
        probes = [s for s in probes if 0 <= s < num_samples]
        cases.append({
            "num_samples": num_samples,
            "chunk_samples": chunk_samples,
            "num_chunks": n,
            "bounds": [list(plan.bounds(i)) for i in range(n)],
            "chunk_at": [[s, plan.chunk_at(s)] for s in probes],
            # Indexes and samples that must be rejected.
            "bounds_out_of_range": [-1, n, n + 1],
            "chunk_at_out_of_range": [-1, num_samples, num_samples + 1],
        })
    invalid = []
    for num_samples, chunk_samples in CHUNK_INVALID:
        try:
            ChunkPlan(num_samples, chunk_samples)
        except ValueError:
            invalid.append({"num_samples": num_samples, "chunk_samples": chunk_samples})
        else:  # pragma: no cover
            raise AssertionError(f"ChunkPlan({num_samples}, {chunk_samples}) should be invalid")
    return {"cases": cases, "invalid": invalid}


# --------------------------------------------------------------------------
# Normalization cases
# --------------------------------------------------------------------------


def _norm_signals() -> list[tuple[str, np.ndarray]]:
    long_noise = (_hash_noise(30000, 11) * 0.2).astype(np.float32)
    long_noise2 = (_hash_noise(30000, 12) * 0.2).astype(np.float32)
    left_only = np.stack([synth(1500, 3)[0], np.zeros(1500, dtype=np.float32)])
    return [
        ("sines", synth(2000, 1)),
        ("noise-long", np.stack([long_noise, long_noise2])),
        ("loud-offset", (synth(1200, 2) * 3.0 + 0.7).astype(np.float32)),
        ("left-only", left_only.astype(np.float32)),
        ("silent", np.zeros((2, 500), dtype=np.float32)),
        ("dc", np.full((2, 640), 0.25, dtype=np.float32)),
        ("one-sample", np.array([[0.5], [-0.25]], dtype=np.float32)),
        ("two-samples", np.array([[0.5, 0.1], [-0.25, 0.3]], dtype=np.float32)),
        ("tiny", (synth(800, 4) * 1e-8).astype(np.float32)),
    ]


def normalization_cases(out: Path) -> dict:
    cases = []
    for name, wav in _norm_signals():
        mix, mean, std = normalize(wav)
        track = PreparedTrack(mix=mix, mean=mean, std=std)
        restored = _denormalize(mix, track)
        write_f32(out / f"norm-{name}.in.f32", wav)
        write_f32(out / f"norm-{name}.out.f32", mix)
        write_f32(out / f"norm-{name}.restored.f32", restored)
        cases.append({
            "name": name, "channels": CHANNELS, "num_samples": int(wav.shape[1]),
            "mean": mean, "std": std,
            "input": f"norm-{name}.in.f32",
            "normalized": f"norm-{name}.out.f32",
            "restored": f"norm-{name}.restored.f32",
        })
    return {"cases": cases}


# --------------------------------------------------------------------------
# Window grid cases
# --------------------------------------------------------------------------


def stride_for(seg: int) -> int:
    return int((1 - OVERLAP) * seg)


def window_geometry(n: int, offset: int, seg: int) -> dict:
    """Geometry of the window at ``offset`` on a track of ``n`` samples (see Contracts, Window grid)."""
    length = min(seg, n - offset)
    delta = seg - length
    input_start = offset - delta // 2
    return {
        "offset": offset,
        "length": length,
        "input_start": input_start,
        "pad_left": max(0, -input_start),
        "pad_right": max(0, input_start + seg - n),
        "trim_left": delta // 2,
    }


def chunk_windows(n: int, start: int, end: int, seg: int) -> tuple[int, list[dict]]:
    """First window index and the windows ``DemucsSeparator._grid_one`` runs for ``[start, end)``."""
    stride = stride_for(seg)
    first = max(0, (start - seg) // stride + 1)
    windows = [window_geometry(n, offset, seg) for offset in range(first * stride, end, stride)]
    return first, windows


def verify_geometry_against_demucs(n: int, seg: int, windows: list[dict]) -> None:
    """The geometry above must equal what demucs' own ``TensorChunk.padded`` does."""
    import torch
    from demucs.apply import TensorChunk, center_trim

    marker = torch.arange(1, n + 1, dtype=torch.float32).view(1, 1, n)  # 0 means "padding"
    for w in windows:
        padded = TensorChunk(marker, w["offset"], seg).padded(seg)[0, 0].numpy()
        left, right = w["pad_left"], w["pad_right"]
        assert (padded[:left] == 0).all() and (padded[seg - right:] == 0).all(), w
        real = padded[left:seg - right]
        want = np.arange(w["input_start"] + left + 1, w["input_start"] + seg - right + 1, dtype=np.float32)
        assert np.array_equal(real, want), w
        trimmed = center_trim(torch.arange(seg).view(1, 1, seg), w["length"])[0, 0]
        assert int(trimmed[0]) == w["trim_left"] and trimmed.numel() == w["length"], w


GRID_CASES = [
    # (segment, [track lengths], [chunk sizes]); a chunk size of 0 means one chunk for the whole track
    (REAL_SEGMENT, [1, 100_000, 343_979, 343_980, 343_981, 600_000, 1_000_000, 2_646_000],
     [441_000, 0]),
    (1000, [1, 700, 999, 1000, 1001, 1750, 2500, 2999, 3000, 3750, 5000, 6001],
     [400, 1000, 1500, 0]),
]


def grid_cases() -> dict:
    out = []
    for seg, lengths, chunk_sizes in GRID_CASES:
        for n in lengths:
            for cs in chunk_sizes:
                chunk = cs or n
                plan = ChunkPlan(n, chunk)
                chunks = []
                for index in range(plan.num_chunks):
                    start, end = plan.bounds(index)
                    first, windows = chunk_windows(n, start, end, seg)
                    verify_geometry_against_demucs(n, seg, windows)
                    chunks.append({"index": index, "start": start, "end": end,
                                   "first_window": first, "windows": windows})
                out.append({"segment": seg, "stride": stride_for(seg), "num_samples": n,
                            "chunk_samples": chunk, "chunks": chunks})
    return {"overlap": OVERLAP, "cases": out}


# --------------------------------------------------------------------------
# Blend cases: the real DemucsSeparator grid code over a tiny fake torch model
# --------------------------------------------------------------------------

BLEND_SEGMENT = 1000
BLEND_LENGTHS = [700, 1000, 1001, 2500, 3750, 6001]
BLEND_CHUNKS = [400, 1000, 1500]


def positional_fake_model(seg: int):
    """A torch module the Demucs grid code accepts, whose output depends on where the sample sits in the window.

    ``y[k, c, i] = x[c, i] * a[k] + b[k] * t[i]`` with ``a[k] = f32((k + 1) * 0.1)``,
    ``b[k] = f32((k + 1) * 0.01)`` and ``t[i] = f32(i mod 97)``. Neighbouring windows therefore
    disagree about the same sample, so the weights, the centered short window and the trim all show up
    in the result (a model that only scales its input would hide them).
    """
    import torch

    class PositionalFake(torch.nn.Module):
        def __init__(self) -> None:
            super().__init__()
            self.sources = list(DEMUCS_SOURCES)
            self.samplerate = SAMPLERATE
            self.audio_channels = CHANNELS
            self.segment = Fraction(seg, SAMPLERATE)
            n_src = len(self.sources)
            self.a = torch.tensor([(k + 1) * 0.1 for k in range(n_src)], dtype=torch.float32).view(1, n_src, 1, 1)
            self.b = torch.tensor([(k + 1) * 0.01 for k in range(n_src)], dtype=torch.float32).view(1, n_src, 1, 1)
            self.t = torch.tensor([float(i % 97) for i in range(seg)], dtype=torch.float32).view(1, 1, 1, seg)

        def valid_length(self, length: int) -> int:
            return seg

        def forward(self, x):
            return x.unsqueeze(1) * self.a + self.b * self.t

    return PositionalFake()


def fake_grid_separator(seg: int) -> DemucsSeparator:
    """A ``DemucsSeparator`` wired to the fake model, skipping the real model load."""
    sep = object.__new__(DemucsSeparator)
    sep.name = "positional-fake"
    sep.device = "cpu"
    sep.margin_seconds = 0.5
    sep.seam = "crossfade"
    sep.shifts = 0
    sep.overlap = OVERLAP
    sep.warmup = False
    sep.sources = list(DEMUCS_SOURCES)
    sep.margin_samples = 0
    sep._model = positional_fake_model(seg)
    return sep


def separate_all(sep: DemucsSeparator, wav: np.ndarray, chunk_samples: int) -> tuple[np.ndarray, float, float]:
    track = sep.prepare(wav)
    plan = ChunkPlan(wav.shape[1], chunk_samples)
    parts = [sep.separate_chunk(track, plan, i) for i in range(plan.num_chunks)]
    return np.concatenate(parts, axis=2), track.mean, track.std


def blend_cases(out: Path) -> dict:
    import torch

    torch.set_num_threads(1)
    sep = fake_grid_separator(BLEND_SEGMENT)
    cases = []
    for n in BLEND_LENGTHS:
        wav = synth(n, seed=n % 7, amplitude=0.5)
        whole, mean, std = separate_all(sep, wav, n)
        for cs in BLEND_CHUNKS:
            chunked, _, _ = separate_all(sep, wav, cs)
            assert np.array_equal(chunked, whole), f"python chunked != whole for N={n} chunk={cs}"
        name = f"blend-{n}"
        write_f32(out / f"{name}.in.f32", wav)
        write_f32(out / f"{name}.stems.f32", whole)
        cases.append({
            "name": name, "segment": BLEND_SEGMENT, "num_samples": n, "sources": len(DEMUCS_SOURCES),
            "chunk_sizes": BLEND_CHUNKS, "mean": mean, "std": std,
            "input": f"{name}.in.f32", "stems": f"{name}.stems.f32",
        })
    return {
        "model": {
            "kind": "positional-fake", "segment": BLEND_SEGMENT, "sources": list(DEMUCS_SOURCES),
            "formula": "y[k,c,i] = x[c,i]*a[k] + b[k]*t[i]; a[k]=f32((k+1)*0.1), b[k]=f32((k+1)*0.01), t[i]=f32(i mod 97)",
        },
        "cases": cases,
    }


# --------------------------------------------------------------------------
# Drivers
# --------------------------------------------------------------------------


def make_small(out: Path) -> None:
    out.mkdir(parents=True, exist_ok=True)
    for old in out.iterdir():
        if old.is_file():
            old.unlink()
    write_json(out / "chunkplan.json", chunk_plan_cases())
    write_json(out / "normalization.json", normalization_cases(out))
    write_json(out / "grid.json", grid_cases())
    write_json(out / "blend.json", blend_cases(out))
    total = sum(p.stat().st_size for p in out.iterdir() if p.is_file())
    if total > MAX_SMALL_BYTES:
        raise SystemExit(f"golden/engine is {total} bytes, over the {MAX_SMALL_BYTES} limit")
    print(f"wrote {sum(1 for _ in out.iterdir())} files, {total / 1024:.0f} KiB, to {out}")


def check_small() -> int:
    with tempfile.TemporaryDirectory() as tmp:
        fresh = Path(tmp) / "engine"
        make_small(fresh)
        mine = {p.name: p.read_bytes() for p in fresh.iterdir()}
    have = {p.name: p.read_bytes() for p in SMALL_OUT.iterdir() if p.is_file()} if SMALL_OUT.exists() else {}
    bad = sorted(k for k in set(mine) | set(have) if mine.get(k) != have.get(k))
    if bad:
        print("golden/engine differs from a fresh build:", ", ".join(bad), file=sys.stderr)
        return 1
    print("golden/engine matches a fresh build")
    return 0


def make_model(out: Path) -> None:
    from stem_splitter.audio import decode

    out.mkdir(parents=True, exist_ok=True)
    sep = DemucsSeparator(name=PLAYER_MODEL)
    clips: list[tuple[str, np.ndarray]] = [
        ("synthetic-20s", synth(SYNTH_SECONDS * SAMPLERATE, seed=5, amplitude=0.45)),
    ]
    for path in sorted(TRACKS_DIR.glob("*")) if TRACKS_DIR.is_dir() else []:
        if path.is_file() and not path.name.startswith("."):
            wav = decode(path)[:, : MODEL_CLIP_SECONDS * SAMPLERATE]
            clips.append((f"track-{path.stem}", np.ascontiguousarray(wav, dtype=np.float32)))
    if len(clips) == 1:
        print("note: test-tracks/ is empty or missing; only the synthetic clip was written", file=sys.stderr)
    for name, wav in clips:
        n = wav.shape[1]
        chunk_samples = ChunkPlan.for_track(n).chunk_samples
        stems, mean, std = separate_all(sep, wav, chunk_samples)
        write_f32(out / f"{name}.mix.f32", wav)
        write_f32(out / f"{name}.stems.f32", stems)
        write_json(out / f"{name}.json", {
            "name": name, "model": sep.name, "device": sep.device, "sources": sep.sources,
            "samplerate": SAMPLERATE, "channels": CHANNELS, "num_samples": n,
            "chunk_samples": chunk_samples, "mean": mean, "std": std,
            "mix": f"{name}.mix.f32", "stems": f"{name}.stems.f32",
        })
        print(f"{name}: {n} samples, {n / SAMPLERATE:.1f} s, {-(-n // chunk_samples)} chunks")


# --------------------------------------------------------------------------
# Spectral vectors (native engine, M6): HTDemucs' _spec and _ispec
# --------------------------------------------------------------------------

SPECTRAL_OUT = REPO / "native" / "golden" / "dsp"
MAX_SPECTRAL_BYTES = 4 * 1024 * 1024
NFFT = 4096
HOP = NFFT // 4


class _SpecGeometry:
    """Stands in for an HTDemucs instance: _spec, _ispec, _magnitude and _mask read only these attributes."""

    hop_length = HOP
    nfft = NFFT
    cac = True
    wiener_iters = 0


def _demucs_spec(wav: np.ndarray) -> np.ndarray:
    """float32 [2, L] -> [4, NFFT / 2, ceil(L / HOP)], exactly HTDemucs._spec then _magnitude (cac)."""
    import torch
    from demucs.htdemucs import HTDemucs

    x = torch.from_numpy(np.ascontiguousarray(wav, dtype=np.float32))[None]
    with torch.inference_mode():
        z = HTDemucs._spec(_SpecGeometry, x)
        return HTDemucs._magnitude(_SpecGeometry, z)[0].numpy()


def _demucs_ispec(spec_out: np.ndarray, length: int) -> np.ndarray:
    """float32 [S, 4, NFFT / 2, T] -> [S, 2, length], exactly HTDemucs._mask (cac) then _ispec."""
    import torch
    from demucs.htdemucs import HTDemucs

    m = torch.from_numpy(np.ascontiguousarray(spec_out, dtype=np.float32))[None]
    with torch.inference_mode():
        z = HTDemucs._mask(_SpecGeometry, None, m)
        return HTDemucs._ispec(_SpecGeometry, z, length)[0].numpy()


def spectral_cases(out: Path) -> dict:
    """Spec of two signals (one short, one long enough for three blocks of frames in the C# code), the inverse
    of each, and the inverse of an arbitrary two-source spectrogram with a non-zero imaginary DC part (ignored)."""
    cases = []
    for name, length, seed in [("short", 9000, 3), ("blocks", 33000, 4)]:
        wav = synth(length, seed=seed, amplitude=0.5)
        spec = _demucs_spec(wav)
        wave = _demucs_ispec(spec[None], length)
        write_f32(out / f"spectral-{name}.mix.f32", wav)
        write_f32(out / f"spectral-{name}.spec.f32", spec)
        write_f32(out / f"spectral-{name}.ispec.f32", wave)
        cases.append({"name": name, "segment_samples": length, "sources": 1, "frames": int(spec.shape[-1]),
                      "mix": f"spectral-{name}.mix.f32", "spec": f"spectral-{name}.spec.f32",
                      "ispec_input": f"spectral-{name}.spec.f32", "ispec": f"spectral-{name}.ispec.f32"})

    length, sources = 9000, 2
    frames = -(-length // HOP)
    count = sources * 4 * (NFFT // 2) * frames
    spec_out = (0.02 * _hash_noise(count, 77)).astype(np.float32).reshape(sources, 4, NFFT // 2, frames)
    wave = _demucs_ispec(spec_out, length)
    write_f32(out / "spectral-noise.specout.f32", spec_out)
    write_f32(out / "spectral-noise.ispec.f32", wave)
    cases.append({"name": "noise", "segment_samples": length, "sources": sources, "frames": frames,
                  "ispec_input": "spectral-noise.specout.f32", "ispec": "spectral-noise.ispec.f32"})
    return {"nfft": NFFT, "hop": HOP, "bins": NFFT // 2,
            "layout": "spec [4, bins, frames]: channel 2c real, 2c+1 imaginary of audio channel c; "
                      "ispec input [S, 4, bins, frames]; ispec output and mix planar [S or 1, 2, L]",
            "cases": cases}


def make_spectral(out: Path) -> None:
    out.mkdir(parents=True, exist_ok=True)
    for old in out.glob("spectral*"):
        old.unlink()
    write_json(out / "spectral.json", spectral_cases(out))
    total = sum(p.stat().st_size for p in out.glob("spectral*"))
    if total > MAX_SPECTRAL_BYTES:
        raise SystemExit(f"golden/dsp is {total} bytes, over the {MAX_SPECTRAL_BYTES} limit")
    print(f"wrote the spectral vectors, {total / 1024:.0f} KiB, to {out}")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--spectral", action="store_true",
                        help="write HTDemucs' _spec and _ispec vectors to native/golden/dsp/ (committed, needs demucs)")
    parser.add_argument("--small", action="store_true", help="write the committed vectors to native/golden/engine/")
    parser.add_argument("--model", action="store_true",
                        help="write the real-model set to native/golden/generated/ (gitignored)")
    parser.add_argument("--check", action="store_true", help="with --small: compare against a fresh build, write nothing")
    parser.add_argument("--out", type=Path, default=None, help="override the output folder (one mode at a time)")
    args = parser.parse_args(argv)
    if args.spectral:
        if args.small or args.model or args.check:
            parser.error("--spectral runs on its own")
        make_spectral(args.out or SPECTRAL_OUT)
        return 0
    if not (args.small or args.model):
        parser.error("choose --small, --model or both")
    if args.out and args.small and args.model:
        parser.error("--out works with one mode at a time")
    if args.check:
        if not args.small or args.model:
            parser.error("--check goes with --small only")
        return check_small()
    if args.small:
        make_small(args.out or SMALL_OUT)
    if args.model:
        make_model(args.out or MODEL_OUT)
    return 0


if __name__ == "__main__":
    sys.exit(main())
