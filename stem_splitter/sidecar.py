"""Window-model sidecar for the native app.

    .venv/bin/python -m stem_splitter.sidecar --model htdemucs [--device mps] [--fake]

A long-lived process that runs ONE model window per request. The native app
(`StemSplitter.Engine.Python`) starts it, sends windows and reads stems back,
so the portable C# grid (normalization, window offsets, blending) sits around
the same model code the web version uses. See "Sidecar protocol" in
``docs/stem-splitter-native-plan.md``.

Binary protocol on stdin and stdout; logs go to stderr. Each message is one
JSON line, optionally followed by a raw payload of little-endian float32:

=============  ====================  ==========================  ==================
request        payload in            reply                       payload out
=============  ====================  ==========================  ==================
``hello``      none                  model, sources, samplerate, none
                                     channels, segment_samples,
                                     device
``infer``      ``2 * seg * 4``       ``{"ok": true}`` or         ``S * 2 * seg * 4``
               bytes, planar         ``{"ok": false, "error"}``  bytes, planar
``quit``       none                  none (process exits 0)      none
=============  ====================  ==========================  ==================

Inference is ``apply_model(model, x, shifts=0, split=False, device=...)``
under ``torch.inference_mode()`` after one warm-up pass. ``--fake`` returns
``mix / S`` for every stem and never imports torch.

Stdout is reserved for the protocol: ``sys.stdout`` is pointed at stderr so a
stray ``print`` from a library cannot corrupt the stream.
"""

from __future__ import annotations

import argparse
import json
import sys
from typing import BinaryIO

import numpy as np

from stem_splitter.engine import CHANNELS, DEMUCS_SOURCES, PLAYER_MODEL, SAMPLERATE

#: Window length of the 4-stem Demucs models, 7.8 s at 44.1 kHz.
FAKE_SEGMENT_SAMPLES = 343980


class SidecarModel:
    """What the protocol loop needs from a model."""

    model: str
    sources: list[str]
    segment_samples: int
    device: str

    def infer(self, mix: np.ndarray) -> np.ndarray:
        """``mix``: float32 ``[2, seg]``, normalized. Returns float32 ``[S, 2, seg]``."""
        raise NotImplementedError


class FakeModel(SidecarModel):
    """``--fake``: every stem is ``mix / S``, so stems sum back to the input."""

    def __init__(self, model: str, segment_samples: int = FAKE_SEGMENT_SAMPLES) -> None:
        self.model = model
        self.sources = list(DEMUCS_SOURCES)
        self.segment_samples = segment_samples
        self.device = "fake"

    def infer(self, mix: np.ndarray) -> np.ndarray:
        s = np.float32(len(self.sources))
        part = mix / s
        return np.repeat(part[np.newaxis], len(self.sources), axis=0)


def _segment_samples(net) -> int:
    """Window length in samples. ``get_model`` returns a bag even for ``htdemucs`` (a bag of one)."""
    from demucs.apply import BagOfModels

    members = net.models if isinstance(net, BagOfModels) else [net]
    lengths = {int(m.samplerate * m.segment) for m in members}
    if len(lengths) != 1:
        raise ValueError(f"the models in this bag use different window lengths: {sorted(lengths)}")
    return lengths.pop()


class DemucsModel(SidecarModel):
    """The real model: loaded once, warmed up, then one window per call."""

    def __init__(self, model: str, device: str | None) -> None:
        import torch  # noqa: F401  (fail early with a clear import error)
        from demucs.pretrained import get_model

        from stem_splitter.engine import get_device

        self.model = model
        self.device = device or get_device()
        net = get_model(model)
        net.eval()
        net.to(self.device)
        if net.samplerate != SAMPLERATE or net.audio_channels != CHANNELS:
            raise ValueError(
                f"{model} expects {net.audio_channels} ch at {net.samplerate} Hz; "
                f"the engine works in {CHANNELS} ch at {SAMPLERATE} Hz"
            )
        self._net = net
        self.sources = list(net.sources)
        self.segment_samples = _segment_samples(net)
        self.infer(np.zeros((CHANNELS, self.segment_samples), dtype=np.float32))  # warm-up

    def infer(self, mix: np.ndarray) -> np.ndarray:
        import torch
        from demucs.apply import apply_model

        x = torch.from_numpy(np.array(mix, dtype=np.float32)).unsqueeze(0)  # a writable copy
        with torch.inference_mode():
            out = apply_model(self._net, x, shifts=0, split=False, device=self.device)
        return out[0].cpu().numpy()


# --------------------------------------------------------------------------
# Protocol loop
# --------------------------------------------------------------------------


def _log(message: str) -> None:
    print(f"sidecar: {message}", file=sys.stderr, flush=True)


def _read_exact(stream: BinaryIO, size: int) -> bytes | None:
    """``size`` bytes, or ``None`` if the stream ends first."""
    parts: list[bytes] = []
    remaining = size
    while remaining > 0:
        chunk = stream.read(remaining)
        if not chunk:
            return None
        parts.append(chunk)
        remaining -= len(chunk)
    return b"".join(parts)


def _reply(out: BinaryIO, message: dict, payload: bytes = b"") -> None:
    out.write(json.dumps(message, separators=(",", ":")).encode("utf-8") + b"\n")
    if payload:
        out.write(payload)
    out.flush()


def serve(model: SidecarModel, stdin: BinaryIO, stdout: BinaryIO) -> int:
    """Run the request loop until ``quit`` or the end of stdin. Returns the exit code."""
    seg = model.segment_samples
    in_bytes = CHANNELS * seg * 4
    while True:
        line = stdin.readline()
        if not line:  # the app closed our stdin: it is gone
            return 0
        line = line.strip()
        if not line:
            continue
        try:
            request = json.loads(line)
            op = request.get("op") if isinstance(request, dict) else None
        except ValueError:
            _reply(stdout, {"ok": False, "error": "request is not valid JSON"})
            continue

        if op == "hello":
            _reply(stdout, {
                "ok": True, "model": model.model, "sources": model.sources,
                "samplerate": SAMPLERATE, "channels": CHANNELS,
                "segment_samples": seg, "device": model.device,
            })
        elif op == "infer":
            raw = _read_exact(stdin, in_bytes)
            if raw is None:
                _log("input ended in the middle of an infer payload")
                return 1
            try:
                mix = np.frombuffer(raw, dtype="<f4").reshape(CHANNELS, seg)
                stems = model.infer(mix)
                payload = np.ascontiguousarray(stems, dtype="<f4").tobytes()
            except Exception as exc:  # report it; the protocol stays in sync
                _log(f"infer failed: {exc!r}")
                _reply(stdout, {"ok": False, "error": f"{type(exc).__name__}: {exc}"})
                continue
            _reply(stdout, {"ok": True}, payload)
        elif op == "quit":
            return 0
        else:
            _reply(stdout, {"ok": False, "error": f"unknown op {op!r}"})


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="python -m stem_splitter.sidecar",
        description="Run one Demucs window per request over a binary stdin/stdout protocol.",
    )
    parser.add_argument("--model", default=PLAYER_MODEL, help=f"model name (default {PLAYER_MODEL})")
    parser.add_argument("--device", default=None, help="torch device (default: best available)")
    parser.add_argument("--fake", action="store_true",
                        help="return mix / S for every stem; never imports torch")
    parser.add_argument("--segment-samples", type=int, default=FAKE_SEGMENT_SAMPLES,
                        help="window length for --fake (tests use a short one)")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    # Take the binary streams, then point text output at stderr.
    stdin, stdout = sys.stdin.buffer, sys.stdout.buffer
    sys.stdout = sys.stderr
    try:
        if args.fake:
            model: SidecarModel = FakeModel(args.model, args.segment_samples)
        else:
            _log(f"loading {args.model}")
            model = DemucsModel(args.model, args.device)
        _log(f"ready: {model.model} on {model.device}, {len(model.sources)} stems, "
             f"window {model.segment_samples} samples")
    except Exception as exc:
        _log(f"could not start: {type(exc).__name__}: {exc}")
        return 2
    return serve(model, stdin, stdout)


if __name__ == "__main__":
    sys.exit(main())
