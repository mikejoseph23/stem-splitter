#!/usr/bin/env python
"""Measure chunk seam quality of DemucsSeparator against a whole-file pass.

For each seam mode the track is separated chunk by chunk, reassembled and
compared with one whole-file ``apply_model`` reference:

* SNR per stem of the reassembled track against the reference.
* Sample-to-sample discontinuity ``|x[i+1] - x[i]|`` at the seams (the step
  from the last sample of one chunk to the first of the next):

  - ``ratio``: median seam step over the median step at every non-seam
    position of the track (the plan's literal criterion, limit 1.5x).
  - ``local``: each seam step over the median step within 50 ms around it,
    then the median over seams. Robust to loud and quiet passages.
  - ``ref`` columns: the same numbers for the whole-file reference at the
    same positions. Music alone can push the literal ratio past 1.5x (the
    reference does on some tracks), so a mode passes when both its ratios
    stay within 1.5x of the reference's.
* Order independence: chunk 7 computed first equals chunk 7 computed last.

Usage, from the repo root::

    .venv/bin/python scripts/seam_quality.py                 # first file in test-tracks/
    .venv/bin/python scripts/seam_quality.py song.m4a --modes crossfade
"""

from __future__ import annotations

import argparse
import sys
import time
from pathlib import Path

import numpy as np

REPO_ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO_ROOT))

from stem_splitter.audio import decode  # noqa: E402
from stem_splitter.engine import SAMPLERATE, ChunkPlan, DemucsSeparator  # noqa: E402

LIMIT = 1.5
AUDIO_EXTS = {".m4a", ".mp3", ".wav", ".flac", ".aac", ".ogg", ".aiff", ".aif"}


def default_input() -> Path | None:
    folder = REPO_ROOT / "test-tracks"
    if not folder.is_dir():
        return None
    files = sorted(p for p in folder.iterdir() if p.suffix.lower() in AUDIO_EXTS)
    return files[0] if files else None


def synthetic(seconds: float = 120.0, seed: int = 0) -> np.ndarray:
    rng = np.random.default_rng(seed)
    n = int(seconds * SAMPLERATE)
    t = np.arange(n, dtype=np.float32) / SAMPLERATE
    bass = 0.3 * np.sin(2 * np.pi * 55.0 * t)
    lead = 0.2 * np.sin(2 * np.pi * (440.0 + 20.0 * np.sin(2 * np.pi * 0.2 * t)) * t)
    kick = (np.sin(2 * np.pi * 2.0 * t) > 0.95) * rng.standard_normal(n) * 0.5
    left = bass + lead + kick + 0.02 * rng.standard_normal(n)
    right = bass + 0.8 * lead + kick + 0.02 * rng.standard_normal(n)
    return np.stack([left, right]).astype(np.float32)


def snr_db(ref: np.ndarray, est: np.ndarray) -> float:
    sig = float(np.sum(ref.astype(np.float64) ** 2))
    err = float(np.sum((ref.astype(np.float64) - est) ** 2))
    return float("inf") if err == 0 else 10 * np.log10(sig / max(err, 1e-30))


def seam_steps(stem: np.ndarray, plan: ChunkPlan) -> tuple[np.ndarray, np.ndarray]:
    """(steps at seams, steps everywhere else) for one stem [2, N], channels pooled."""
    d = np.abs(np.diff(stem, axis=1))  # d[:, i] is the step from i to i+1
    seams = np.array([plan.bounds(k)[0] - 1 for k in range(1, plan.num_chunks)])
    mask = np.ones(d.shape[1], dtype=bool)
    mask[seams] = False
    return d[:, seams].ravel(), d[:, mask].ravel()


def local_ratios(stem: np.ndarray, plan: ChunkPlan, half: int = 2205) -> np.ndarray:
    """Step at each seam over the median step within +-50 ms around it (channels pooled)."""
    d = np.abs(np.diff(stem, axis=1))
    out = []
    for k in range(1, plan.num_chunks):
        p = plan.bounds(k)[0] - 1
        lo, hi = max(0, p - half), min(d.shape[1], p + half + 1)
        for ch in range(d.shape[0]):
            around = np.delete(d[ch, lo:hi], p - lo)
            out.append(d[ch, p] / max(float(np.median(around)), 1e-12))
    return np.array(out)


def measure(sep: DemucsSeparator, track, plan: ChunkPlan, ref: np.ndarray) -> dict:
    probe = min(7, plan.num_chunks - 1)
    t0 = time.perf_counter()
    first = sep.separate_chunk(track, plan, probe)
    pieces = [sep.separate_chunk(track, plan, i) for i in range(plan.num_chunks)]
    elapsed = time.perf_counter() - t0
    last = sep.separate_chunk(track, plan, probe)
    est = np.concatenate(pieces, axis=2)
    assert est.shape == ref.shape, (est.shape, ref.shape)

    rows = []
    for s, name in enumerate(sep.sources):
        seam, other = seam_steps(est[s], plan)
        ref_seam, ref_other = seam_steps(ref[s], plan)
        med_other = float(np.median(other))
        local = local_ratios(est[s], plan)
        rows.append({
            "local_ratio": float(np.median(local)),
            "ref_local_ratio": float(np.median(local_ratios(ref[s], plan))),
            "stem": name,
            "snr_db": snr_db(ref[s], est[s]),
            "seam_median": float(np.median(seam)),
            "nonseam_median": med_other,
            "ratio": float(np.median(seam)) / med_other,
            "ratio_max": float(seam.max()) / med_other,
            "ref_ratio": float(np.median(ref_seam)) / float(np.median(ref_other)),
        })
    return {
        "rows": rows,
        "identical_to_reference": bool(np.array_equal(est, ref)),
        "literal_pass": all(r["ratio"] <= LIMIT for r in rows),
        "pass": all(r["ratio"] <= LIMIT * r["ref_ratio"]
                    and r["local_ratio"] <= LIMIT * r["ref_local_ratio"] for r in rows),
        "chunk_s_per_chunk": elapsed / (plan.num_chunks + 1),
        "order_max_abs_diff": float(np.abs(first - last).max()),
        "order_equal": bool(np.array_equal(first, last)),
        "probe": probe,
    }


def report(mode: str, r: dict) -> None:
    print(f"\n== seam mode: {mode}: {'PASS' if r['pass'] else 'FAIL'} against the reference; "
          f"literal criterion {'pass' if r['literal_pass'] else 'fail'} (limit {LIMIT}x) ==")
    print(f"{'stem':<8} {'SNR dB':>8} {'seam med':>10} {'other med':>10} "
          f"{'ratio':>7} {'max/med':>8} {'ref ratio':>10} {'local':>7} {'ref local':>10}")
    for row in r["rows"]:
        print(f"{row['stem']:<8} {row['snr_db']:>8.1f} {row['seam_median']:>10.2e} "
              f"{row['nonseam_median']:>10.2e} {row['ratio']:>7.2f} {row['ratio_max']:>8.1f} "
              f"{row['ref_ratio']:>10.2f} {row['local_ratio']:>7.2f} {row['ref_local_ratio']:>10.2f}")
    if r["identical_to_reference"]:
        print("reassembled track is bit-identical to the whole-file reference")
    print(f"time per chunk {r['chunk_s_per_chunk']:.2f} s;  chunk {r['probe']} first vs last: "
          f"{'identical' if r['order_equal'] else 'max abs diff %.2e' % r['order_max_abs_diff']}")


def main(argv=None) -> int:
    p = argparse.ArgumentParser(description=__doc__,
                                formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("input", nargs="?", type=Path)
    p.add_argument("--model", default="htdemucs")
    p.add_argument("--device", default=None, help="default: engine.get_device()")
    p.add_argument("--modes", nargs="+", default=["margin", "crossfade"])
    p.add_argument("--margin", type=float, default=0.5, help="margin mode context, seconds")
    args = p.parse_args(argv)

    path = args.input or default_input()
    if path is not None:
        wav, source = decode(path), str(path)
    else:
        wav, source = synthetic(), "synthetic 120 s"
    print(f"input {source}: {wav.shape[1] / SAMPLERATE:.1f} s")

    ok = True
    ref = None
    for mode in args.modes:
        sep = DemucsSeparator(args.model, device=args.device, seam=mode,
                              margin_seconds=args.margin)
        track = sep.prepare(wav)
        plan = ChunkPlan.for_track(track.num_samples)
        if ref is None:
            t0 = time.perf_counter()
            ref = sep.separate_whole(track)
            print(f"model {args.model} on {sep.device}; {plan.num_chunks} chunks; "
                  f"whole-file reference {time.perf_counter() - t0:.1f} s")
        result = measure(sep, track, plan, ref)
        report(mode, result)
        ok = ok and result["pass"]
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
