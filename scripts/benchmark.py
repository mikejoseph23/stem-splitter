#!/usr/bin/env python
"""Benchmark Demucs separation speed for the stem player.

One invocation measures one (model, device) pair in a fresh process, so peak
memory is not polluted by earlier runs. Results print as a readable summary
and as a final machine-readable ``RESULT {json}`` line.

Measured (default "profile" mode):

* model load time (weights already on disk, includes moving to the device)
* cold chunk: the very first separation after load
* warm chunk: median of several later chunks at different positions
* whole-file separation wall time and realtime factor (audio s per wall s)
* peak resident memory (max RSS) after load, after chunks and after the file

``--sweep`` instead times chunk length x context margin combinations and
reports overhead against the same chunk length with no margin. ``--quality``
scores chunked output against a whole-file pass (SNR) for the same grid.

Examples::

    .venv/bin/python scripts/benchmark.py --model htdemucs --device cpu
    PYTORCH_ENABLE_MPS_FALLBACK=1 .venv/bin/python scripts/benchmark.py \\
        --model htdemucs --device mps --no-whole
    .venv/bin/python scripts/benchmark.py --model htdemucs --device cpu --sweep

The input defaults to the first file in ``test-tracks/``; if that folder is
empty a 4 minute synthetic signal is used. Audio is decoded with ``ffmpeg`` to
float32 stereo 44.1 kHz.
"""

from __future__ import annotations

import argparse
import json
import os
import resource
import statistics
import subprocess
import sys
import time
from pathlib import Path

import numpy as np
import torch

SAMPLERATE = 44100
CHANNELS = 2
REPO_ROOT = Path(__file__).resolve().parent.parent
TEST_TRACKS = REPO_ROOT / "test-tracks"
AUDIO_EXTS = {".m4a", ".mp3", ".wav", ".flac", ".aac", ".ogg", ".aiff", ".aif"}

SWEEP_CHUNKS = (5.0, 10.0, 20.0)
SWEEP_MARGINS = (0.0, 0.5, 1.0, 2.0)  # 0.0 is the no-context baseline


# --------------------------------------------------------------------------
# Input
# --------------------------------------------------------------------------


def find_default_input() -> Path | None:
    if not TEST_TRACKS.is_dir():
        return None
    files = sorted(
        p for p in TEST_TRACKS.iterdir() if p.suffix.lower() in AUDIO_EXTS and p.is_file()
    )
    return files[0] if files else None


def decode(path: Path) -> torch.Tensor:
    """Decode any ffmpeg-readable file to float32 [2, N] at 44.1 kHz."""
    cmd = [
        "ffmpeg", "-v", "error", "-i", str(path),
        "-f", "f32le", "-acodec", "pcm_f32le",
        "-ac", str(CHANNELS), "-ar", str(SAMPLERATE), "-",
    ]
    proc = subprocess.run(cmd, capture_output=True)
    if proc.returncode != 0:
        raise RuntimeError(f"ffmpeg failed: {proc.stderr.decode(errors='replace')}")
    data = np.frombuffer(proc.stdout, dtype=np.float32).reshape(-1, CHANNELS).T
    return torch.from_numpy(np.ascontiguousarray(data))


def synthetic(seconds: float = 240.0, seed: int = 0) -> torch.Tensor:
    """A 4 minute stand-in: a few tones, a noisy percussive pulse and drifting noise."""
    rng = np.random.default_rng(seed)
    n = int(seconds * SAMPLERATE)
    t = np.arange(n, dtype=np.float32) / SAMPLERATE
    bass = 0.3 * np.sin(2 * np.pi * 55.0 * t)
    lead = 0.2 * np.sin(2 * np.pi * (440.0 + 20.0 * np.sin(2 * np.pi * 0.2 * t)) * t)
    pulse = (np.sin(2 * np.pi * 2.0 * t) > 0.95).astype(np.float32)
    kick = pulse * rng.standard_normal(n).astype(np.float32) * 0.5
    hiss = 0.02 * rng.standard_normal(n).astype(np.float32)
    left = bass + lead + kick + hiss
    right = bass + 0.8 * lead + kick + 0.02 * rng.standard_normal(n).astype(np.float32)
    return torch.from_numpy(np.stack([left, right]).astype(np.float32))


# --------------------------------------------------------------------------
# Measurement helpers
# --------------------------------------------------------------------------


def max_rss_mb() -> float:
    # macOS reports bytes, Linux kilobytes.
    raw = resource.getrusage(resource.RUSAGE_SELF).ru_maxrss
    return raw / (1024 * 1024) if sys.platform == "darwin" else raw / 1024


def mps_driver_mb() -> float | None:
    if not torch.backends.mps.is_available():
        return None
    try:
        return torch.mps.driver_allocated_memory() / (1024 * 1024)
    except Exception:  # noqa: BLE001
        return None


def sync(device: str) -> None:
    if device == "mps":
        torch.mps.synchronize()


def normalize(wav: torch.Tensor) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor]:
    """Whole-track normalization, same as the CLI: (wav - mean) / std of the mono mix."""
    ref = wav.mean(0)
    mean, std = ref.mean(), ref.std()
    return (wav - mean) / std, mean, std


def separate(model, mix: torch.Tensor, device: str, shifts: int) -> torch.Tensor:
    """Separate [2, N] (already normalized) and return CPU sources [S, 2, N]."""
    from demucs.apply import apply_model

    with torch.inference_mode():
        out = apply_model(
            model, mix.unsqueeze(0), device=device, shifts=shifts, split=True,
            overlap=0.25, progress=False,
        )
    out = out[0].cpu()  # .cpu() also forces completion of queued device work
    sync(device)
    return out


def separate_chunk(model, norm: torch.Tensor, start: int, length: int, margin: int,
                   device: str, shifts: int) -> torch.Tensor:
    """Separate [start, start+length) using up to ``margin`` samples of context each side."""
    n = norm.shape[1]
    end = min(start + length, n)
    lo = max(0, start - margin)
    hi = min(n, end + margin)
    out = separate(model, norm[:, lo:hi], device, shifts)
    return out[:, :, start - lo : start - lo + (end - start)]


def timed_chunk(model, norm, start_s, chunk_s, margin_s, device, shifts) -> float:
    start = int(start_s * SAMPLERATE)
    t0 = time.perf_counter()
    separate_chunk(model, norm, start, int(chunk_s * SAMPLERATE), int(margin_s * SAMPLERATE),
                   device, shifts)
    return time.perf_counter() - t0


def chunk_positions(total_s: float, chunk_s: float, count: int, first: float = 30.0) -> list[float]:
    """Spread ``count`` chunk start times through the track, avoiding the very edges."""
    last = max(first, total_s - chunk_s - 5.0)
    if count == 1:
        return [first]
    step = (last - first) / (count - 1)
    return [round(first + i * step, 3) for i in range(count)]


# --------------------------------------------------------------------------
# Modes
# --------------------------------------------------------------------------


def run_profile(args, model, norm, total_s) -> dict:
    res: dict = {}
    positions = chunk_positions(total_s, args.chunk, args.warm_chunks + 1)
    res["chunk_seconds"] = args.chunk
    res["margin_seconds"] = args.margin
    res["cold_chunk_s"] = timed_chunk(model, norm, positions[0], args.chunk, args.margin,
                                      args.device, args.shifts)
    warm = [timed_chunk(model, norm, p, args.chunk, args.margin, args.device, args.shifts)
            for p in positions[1:]]
    res["warm_chunk_s_all"] = warm
    res["warm_chunk_s"] = statistics.median(warm)
    res["max_rss_mb_after_chunks"] = max_rss_mb()
    if not args.no_whole:
        t0 = time.perf_counter()
        separate(model, norm, args.device, args.shifts)
        wall = time.perf_counter() - t0
        res["whole_file_s"] = wall
        res["realtime_factor"] = total_s / wall
        res["max_rss_mb_after_whole"] = max_rss_mb()
    res["mps_driver_mb"] = mps_driver_mb() if args.device == "mps" else None
    return res


def run_sweep(args, model, norm, total_s) -> dict:
    # One warm-up so the first timed config is not the cold one.
    timed_chunk(model, norm, 30.0, 10.0, 1.0, args.device, args.shifts)
    rows = []
    baseline: dict[float, float] = {}
    for chunk_s in SWEEP_CHUNKS:
        positions = chunk_positions(total_s, chunk_s, args.sweep_reps)
        for margin_s in SWEEP_MARGINS:
            times = [timed_chunk(model, norm, p, chunk_s, margin_s, args.device, args.shifts)
                     for p in positions]
            med = statistics.median(times)
            if margin_s == 0.0:
                baseline[chunk_s] = med
            rows.append({
                "chunk_s": chunk_s,
                "margin_s": margin_s,
                "median_s": med,
                "min_s": min(times),
                "max_s": max(times),
                "audio_fed_s": chunk_s + 2 * margin_s,
                "realtime_factor": chunk_s / med,
                "overhead_vs_no_margin": med / baseline[chunk_s] - 1.0,
            })
    return {"sweep": rows}


def run_quality(args, model, norm, total_s) -> dict:
    """Agreement between chunked and whole-file separation, per chunk length x margin.

    The reference is one whole-file pass. Chunks tile a 60 s span starting at 60 s
    (clamped to the track) and are scored against the same span of the reference.
    This is a quick guide for choosing a margin; M2 owns the formal seam test.
    """
    span_start = min(60.0, max(0.0, total_s - 60.0))
    span_len = min(60.0, total_s - span_start)
    ref = separate(model, norm, args.device, args.shifts)
    a = int(span_start * SAMPLERATE)
    b = a + int(span_len * SAMPLERATE)
    ref_span = ref[:, :, a:b]
    rows = []
    for chunk_s in SWEEP_CHUNKS:
        step = int(chunk_s * SAMPLERATE)
        for margin_s in SWEEP_MARGINS:
            pieces = [
                separate_chunk(model, norm, s, step, int(margin_s * SAMPLERATE),
                               args.device, args.shifts)
                for s in range(a, b, step)
            ]
            got = torch.cat(pieces, dim=2)[:, :, : b - a]
            err = (got - ref_span).pow(2).sum(dim=(1, 2))
            sig = ref_span.pow(2).sum(dim=(1, 2))
            snr = (10 * torch.log10(sig / err.clamp_min(1e-20))).tolist()
            rows.append({
                "chunk_s": chunk_s, "margin_s": margin_s,
                "snr_db_per_stem": dict(zip(model.sources, snr)),
                "snr_db_min": min(snr), "snr_db_mean": sum(snr) / len(snr),
            })
    return {"quality": rows, "quality_span_s": [span_start, span_start + span_len]}


# --------------------------------------------------------------------------
# Output
# --------------------------------------------------------------------------

def print_quality(r: dict) -> None:
    print(f"\n== chunked vs whole-file agreement: {r['model']} on {r['device']} "
          f"(span {r['quality_span_s'][0]:.0f}-{r['quality_span_s'][1]:.0f} s) ==")
    print(f"{'chunk':>6} {'margin':>7} {'min SNR':>9} {'mean SNR':>9}  per stem")
    for row in r["quality"]:
        per = "  ".join(f"{k}={v:.1f}" for k, v in row["snr_db_per_stem"].items())
        print(f"{row['chunk_s']:>5.0f}s {row['margin_s']:>6.1f}s {row['snr_db_min']:>8.1f}  "
              f"{row['snr_db_mean']:>8.1f}  {per}")


def print_profile(r: dict) -> None:
    print(f"\n== {r['model']} on {r['device']} (torch {r['torch']}, "
          f"MPS fallback={r['mps_fallback']}) ==")
    print(f"input            {r['input']}  ({r['audio_seconds']:.1f} s)")
    print(f"model load       {r['load_s']:.2f} s")
    print(f"cold chunk       {r['cold_chunk_s']:.2f} s   "
          f"({r['chunk_seconds']:.0f} s chunk, {r['margin_seconds']} s margin each side)")
    print(f"warm chunk       {r['warm_chunk_s']:.2f} s   "
          f"(median of {len(r['warm_chunk_s_all'])}: "
          f"{', '.join(f'{x:.2f}' for x in r['warm_chunk_s_all'])})")
    if "whole_file_s" in r:
        print(f"whole file       {r['whole_file_s']:.1f} s   -> {r['realtime_factor']:.2f}x realtime")
    print(f"peak RSS         {r['max_rss_mb_after_load']:.0f} MB after load, "
          f"{r['max_rss_mb_after_chunks']:.0f} MB after chunks"
          + (f", {r['max_rss_mb_after_whole']:.0f} MB after whole file"
             if "max_rss_mb_after_whole" in r else ""))
    if r.get("mps_driver_mb") is not None:
        print(f"MPS driver mem   {r['mps_driver_mb']:.0f} MB")


def print_sweep(r: dict) -> None:
    print(f"\n== sweep: {r['model']} on {r['device']} (torch {r['torch']}) ==")
    print(f"{'chunk':>6} {'margin':>7} {'fed':>6} {'median':>8} {'rtf':>7} {'overhead':>9}")
    for row in r["sweep"]:
        print(f"{row['chunk_s']:>5.0f}s {row['margin_s']:>6.1f}s {row['audio_fed_s']:>5.1f}s "
              f"{row['median_s']:>7.2f}s {row['realtime_factor']:>6.2f}x "
              f"{row['overhead_vs_no_margin'] * 100:>8.1f}%")


# --------------------------------------------------------------------------
# Main
# --------------------------------------------------------------------------


def parse_args(argv=None) -> argparse.Namespace:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("input", nargs="?", type=Path,
                   help="audio file (default: first file in test-tracks/, else synthetic)")
    p.add_argument("--model", default="htdemucs", help="htdemucs, htdemucs_ft or htdemucs_6s")
    p.add_argument("--device", choices=["cpu", "mps"], default="cpu")
    p.add_argument("--shifts", type=int, default=0,
                   help="random-shift averaging passes (0 = off; the old CLI used the library default of 1)")
    p.add_argument("--chunk", type=float, default=10.0, help="profile chunk length, seconds")
    p.add_argument("--margin", type=float, default=1.0, help="profile context margin each side, seconds")
    p.add_argument("--warm-chunks", type=int, default=5, help="warm chunk samples in profile mode")
    p.add_argument("--no-whole", action="store_true", help="skip the whole-file run")
    p.add_argument("--sweep", action="store_true", help="chunk length x margin sweep instead of profile")
    p.add_argument("--quality", action="store_true",
                   help="score chunked vs whole-file output (SNR) per chunk length x margin")
    p.add_argument("--sweep-reps", type=int, default=4, help="chunks timed per sweep cell")
    p.add_argument("--max-seconds", type=float, default=None,
                   help="truncate the input to this many seconds (whole-file runs on slow configs)")
    return p.parse_args(argv)


def main(argv=None) -> int:
    args = parse_args(argv)

    if args.input is not None:
        source = str(args.input)
        wav = decode(args.input)
    else:
        default = find_default_input()
        if default is not None:
            source = str(default.relative_to(REPO_ROOT))
            wav = decode(default)
        else:
            source = "synthetic 240 s"
            wav = synthetic()
    if args.max_seconds:
        wav = wav[:, : int(args.max_seconds * SAMPLERATE)]
    total_s = wav.shape[1] / SAMPLERATE
    norm, _mean, _std = normalize(wav)

    result: dict = {
        "model": args.model,
        "device": args.device,
        "torch": torch.__version__,
        "mps_fallback": os.environ.get("PYTORCH_ENABLE_MPS_FALLBACK", "0"),
        "shifts": args.shifts,
        "input": source,
        "audio_seconds": total_s,
        "threads": torch.get_num_threads(),
    }

    try:
        from demucs.pretrained import get_model

        t0 = time.perf_counter()
        model = get_model(args.model)
        model.eval()
        model.to(args.device)
        sync(args.device)
        result["load_s"] = time.perf_counter() - t0
        result["max_rss_mb_after_load"] = max_rss_mb()
        result["segment_s"] = float(model.models[0].segment) if hasattr(model, "models") else None
        result["sources"] = list(model.sources)
        result["num_submodels"] = len(model.models) if hasattr(model, "models") else 1

        if args.quality:
            result.update(run_quality(args, model, norm, total_s))
        elif args.sweep:
            result.update(run_sweep(args, model, norm, total_s))
        else:
            result.update(run_profile(args, model, norm, total_s))
        result["ok"] = True
    except Exception as exc:  # noqa: BLE001
        result["ok"] = False
        result["error"] = f"{type(exc).__name__}: {str(exc)[:400]}"

    if not result["ok"]:
        print(f"\n== {args.model} on {args.device} FAILED (torch {result['torch']}, "
              f"MPS fallback={result['mps_fallback']}) ==\n{result['error']}")
    elif args.quality:
        print_quality(result)
    elif args.sweep:
        print_sweep(result)
    else:
        print_profile(result)
    print("RESULT " + json.dumps(result))
    return 0 if result["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
