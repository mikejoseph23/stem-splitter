#!/usr/bin/env python
"""Build the M1 reference set with the Python engine.

For each clip (a 20 s synthetic signal and the first 60 s of every file in
``test-tracks/``) this writes, under ``native/spikes/engine/ref/``:

* ``<name>.mix.f32``    decoded mix, float32 planar [2, N] (not normalized)
* ``<name>.stems.f32``  stems from ``DemucsSeparator.separate_whole``,
                        float32 planar [4, 2, N] (denormalized, like the cache)
* ``window.in.f32`` / ``window.out.f32``: one raw model window (normalized
  input [2, 343980] and output [4, 2, 343980]) for direct model parity checks
* ``whole1.mix.f32``: all of ``test-tracks/1.m4a``, decoded, for speed runs
* ``index.json``: clip names, sample counts, sources, device

Run with the repo venv (MPS, torch 2.6.0), from the repo root::

    .venv/bin/python native/spikes/engine/make_reference.py
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

import numpy as np

REPO = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(REPO))
sys.path.insert(0, str(REPO / "scripts"))

from seam_quality import synthetic  # noqa: E402
from stem_splitter.audio import decode  # noqa: E402
from stem_splitter.engine import SAMPLERATE, DemucsSeparator  # noqa: E402

OUT = Path(__file__).resolve().parent / "ref"
CLIP_SECONDS = 60


def main() -> None:
    OUT.mkdir(exist_ok=True)
    sep = DemucsSeparator(name="htdemucs")
    clips: dict[str, np.ndarray] = {"synthetic20": synthetic(20.0)}
    for f in sorted((REPO / "test-tracks").glob("*.m4a")):
        clips[f.stem] = decode(f)[:, : CLIP_SECONDS * SAMPLERATE]
    index = {"device": sep.device, "model": sep.name, "sources": sep.sources, "clips": []}
    for name, wav in clips.items():
        wav = np.ascontiguousarray(wav, dtype=np.float32)
        track = sep.prepare(wav)
        stems = sep.separate_whole(track)
        wav.tofile(OUT / f"{name}.mix.f32")
        np.ascontiguousarray(stems, dtype=np.float32).tofile(OUT / f"{name}.stems.f32")
        index["clips"].append({"name": name, "samples": int(wav.shape[1]),
                               "mean": track.mean, "std": track.std})
        print(f"{name}: {wav.shape[1]} samples, stems {stems.shape}")

    # One raw window: the first full window of the first real clip, normalized.
    import torch
    from demucs.apply import apply_model

    first = next((c for c in clips if c != "synthetic20"), "synthetic20")
    mix = sep.prepare(np.ascontiguousarray(clips[first], dtype=np.float32)).mix
    seg = 343980
    win = np.ascontiguousarray(mix[:, :seg])
    with torch.inference_mode():
        out = apply_model(sep._model, torch.from_numpy(win)[None], shifts=0, split=False,
                          device=sep.device)[0].cpu().numpy()
    win.tofile(OUT / "window.in.f32")
    np.ascontiguousarray(out, dtype=np.float32).tofile(OUT / "window.out.f32")
    index["window"] = {"clip": first, "offset": 0, "samples": seg}

    # The whole first track, decoded, for the harness's realtime-factor run.
    whole = REPO / "test-tracks" / "1.m4a"
    if whole.is_file():
        full = np.ascontiguousarray(decode(whole), dtype=np.float32)
        full.tofile(OUT / "whole1.mix.f32")
        index["whole"] = {"name": "whole1", "samples": int(full.shape[1])}
    (OUT / "index.json").write_text(json.dumps(index, indent=2))
    print(f"wrote {OUT}")


if __name__ == "__main__":
    main()
