#!/usr/bin/env python3
"""Write the resampler golden files: test signals and ffmpeg's resampling of them.

The C# Resampler (native/src/StemSplitter.Core/Dsp/Resampler.cs) is checked against these: it must match ffmpeg's
resampler to 70 dB SNR or better below 18 kHz (lower for a source rate whose Nyquist is below that; see `band_hz`).

    .venv/bin/python scripts/make_golden_resampler.py            # write native/golden/resampler/
    .venv/bin/python scripts/make_golden_resampler.py --check    # regenerate in a temp folder and compare

Outputs (raw little-endian float32, interleaved) and cases.json are small and committed. ffmpeg is the user-installed
program (STEM_FFMPEG, else PATH, else /usr/local/bin or /opt/homebrew/bin), run as a separate process.
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "native" / "golden" / "resampler"
SECONDS = 0.3

# (name, input rate, output rate)
CASES = [
    ("48000-44100", 48000, 44100),
    ("96000-44100", 96000, 44100),
    ("32000-44100", 32000, 44100),
    ("44100-48000", 44100, 48000),
]


def find_ffmpeg() -> str:
    env = os.environ.get("STEM_FFMPEG")
    if env:
        return env
    found = shutil.which("ffmpeg")
    if found:
        return found
    for candidate in ("/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg"):
        if os.path.exists(candidate):
            return candidate
    sys.exit("ffmpeg not found (set STEM_FFMPEG or install it with `brew install ffmpeg`)")


def top_frequency(in_rate: int, out_rate: int) -> float:
    """Highest frequency the test signals carry: 20 kHz, or 85 percent of the lower Nyquist frequency."""
    return min(20000.0, 0.85 * min(in_rate, out_rate) / 2)


def band(in_rate: int, out_rate: int) -> float:
    """The comparison band: below 18 kHz, or below the signal's top frequency when that is lower."""
    return min(18000.0, top_frequency(in_rate, out_rate))


def sweep(rate: int, top: float) -> np.ndarray:
    """Mono exponential sine sweep from 20 Hz to `top`, amplitude 0.5, with 5 ms fades."""
    n = int(round(SECONDS * rate))
    t = np.arange(n) / rate
    f0, f1 = 20.0, top
    k = np.log(f1 / f0)
    phase = 2 * np.pi * f0 * SECONDS / k * (np.exp(t / SECONDS * k) - 1)
    x = 0.5 * np.sin(phase)
    fade = int(0.005 * rate)
    ramp = np.linspace(0, 1, fade)
    x[:fade] *= ramp
    x[-fade:] *= ramp[::-1]
    return x.astype(np.float32).reshape(n, 1)


def music_noise(rate: int, top: float, seed: int) -> np.ndarray:
    """Stereo music-like noise: pink-ish noise plus a few harmonic tones, band-limited to `top`, peak about 0.6."""
    rng = np.random.default_rng(seed)
    n = int(round(SECONDS * rate))
    out = np.zeros((n, 2))
    freqs = np.fft.rfftfreq(n, 1 / rate)
    for c in range(2):
        spectrum = np.fft.rfft(rng.standard_normal(n))
        shape = np.zeros_like(freqs)
        audible = (freqs >= 30) & (freqs <= top)
        shape[audible] = 1 / np.sqrt(freqs[audible])
        x = np.fft.irfft(spectrum * shape, n)
        t = np.arange(n) / rate
        for h, f in enumerate((110.0, 220.0, 330.0, 440.0 * (1 + c * 0.01), 1760.0)):
            if f < top:
                x += 0.02 * np.sin(2 * np.pi * f * t + h) * x.std() * 10
        out[:, c] = x
    out *= 0.6 / np.abs(out).max()
    fade = int(0.005 * rate)
    ramp = np.linspace(0, 1, fade)[:, None]
    out[:fade] *= ramp
    out[-fade:] *= ramp[::-1]
    return out.astype(np.float32)


def ffmpeg_resample(ffmpeg: str, x: np.ndarray, in_rate: int, out_rate: int, work: Path) -> np.ndarray:
    channels = x.shape[1]
    src = work / "in.f32"
    dst = work / "out.f32"
    x.astype("<f4").tofile(src)
    cmd = [
        ffmpeg, "-v", "error", "-nostdin", "-y",
        "-f", "f32le", "-ar", str(in_rate), "-ac", str(channels), "-i", str(src),
        "-af", f"aresample={out_rate}:resampler=swr",
        "-f", "f32le", "-ar", str(out_rate), "-ac", str(channels), str(dst),
    ]
    subprocess.run(cmd, check=True)
    return np.fromfile(dst, dtype="<f4").reshape(-1, channels)


def ffmpeg_version(ffmpeg: str) -> str:
    first = subprocess.run([ffmpeg, "-version"], check=True, capture_output=True, text=True).stdout.splitlines()[0]
    return first.split(" Copyright")[0]


def write(out: Path) -> None:
    ffmpeg = find_ffmpeg()
    out.mkdir(parents=True, exist_ok=True)
    cases = []
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp)
        for name, in_rate, out_rate in CASES:
            top = top_frequency(in_rate, out_rate)
            for signal, x in (("sweep", sweep(in_rate, top)), ("noise", music_noise(in_rate, top, seed=in_rate))):
                y = ffmpeg_resample(ffmpeg, x, in_rate, out_rate, work)
                stem = f"{name}-{signal}"
                x.astype("<f4").tofile(out / f"{stem}.in.f32")
                y.astype("<f4").tofile(out / f"{stem}.ffmpeg.f32")
                cases.append({
                    "name": stem,
                    "input_rate": in_rate,
                    "output_rate": out_rate,
                    "channels": int(x.shape[1]),
                    "input_frames": int(x.shape[0]),
                    "output_frames": int(y.shape[0]),
                    "band_hz": band(in_rate, out_rate),
                    "min_snr_db": 70.0,
                })
    manifest = {
        "about": "Signals (*.in.f32) and ffmpeg's resampling of them (*.ffmpeg.f32), raw little-endian float32, "
                 "interleaved. Made by scripts/make_golden_resampler.py.",
        "ffmpeg": ffmpeg_version(ffmpeg),
        "ffmpeg_filter": "aresample=<rate>:resampler=swr (defaults)",
        "cases": cases,
    }
    (out / "cases.json").write_text(json.dumps(manifest, indent=2) + "\n")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--check", action="store_true", help="regenerate in a temp folder and compare with the committed files")
    args = parser.parse_args()
    if not args.check:
        write(OUT)
        print(f"wrote {OUT}")
        return
    with tempfile.TemporaryDirectory() as tmp:
        fresh = Path(tmp) / "resampler"
        write(fresh)
        bad = [p.name for p in sorted(fresh.iterdir()) if not (OUT / p.name).exists() or (OUT / p.name).read_bytes() != p.read_bytes()]
        if bad:
            sys.exit("differs from the committed copy: " + ", ".join(bad))
        print("the committed resampler golden files are reproducible")


if __name__ == "__main__":
    main()
