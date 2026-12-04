"""Chunked, stateless stem separation.

A track is cut into fixed-length chunks (``ChunkPlan``). A ``Separator``
normalizes the whole track once (``prepare``) and then separates any chunk on
its own (``separate_chunk``), in any order, with the same result whatever ran
before. That is what lets the job manager serve seeks, resume and reprioritize.

Torch and Demucs are imported lazily, inside ``DemucsSeparator`` and
``get_device``, so ``ChunkPlan`` and ``FakeSeparator`` never pull them in.
"""

from __future__ import annotations

import operator
import re
import time
from dataclasses import dataclass, field
from typing import Protocol, runtime_checkable

import numpy as np

SAMPLERATE = 44100
CHANNELS = 2

#: Player default model (M1, FU1). The CLI keeps its own default.
PLAYER_MODEL = "htdemucs"
#: Chunk length and context margin each side, from docs/benchmark-results.md.
DEFAULT_CHUNK_SECONDS = 10.0
DEFAULT_MARGIN_SECONDS = 0.5
#: Source names of the 4-stem Demucs models, in model order.
DEMUCS_SOURCES = ["drums", "bass", "other", "vocals"]

#: First torch release that runs Demucs on MPS (docs/benchmark-results.md, FU8).
MIN_MPS_TORCH = (2, 6)


# --------------------------------------------------------------------------
# Chunk plan
# --------------------------------------------------------------------------


@dataclass(frozen=True)
class ChunkPlan:
    """Fixed-size chunks over a track. The last chunk may be shorter."""

    num_samples: int
    chunk_samples: int  # fixed for a track; last chunk may be shorter

    def __post_init__(self) -> None:
        if self.chunk_samples <= 0:
            raise ValueError(f"chunk_samples must be positive, got {self.chunk_samples}")
        if self.num_samples < 0:
            raise ValueError(f"num_samples must not be negative, got {self.num_samples}")

    @classmethod
    def for_track(
        cls,
        num_samples: int,
        chunk_seconds: float = DEFAULT_CHUNK_SECONDS,
        samplerate: int = SAMPLERATE,
    ) -> "ChunkPlan":
        return cls(num_samples=num_samples, chunk_samples=round(chunk_seconds * samplerate))

    @property
    def num_chunks(self) -> int:
        return -(-self.num_samples // self.chunk_samples)

    def bounds(self, index: int) -> tuple[int, int]:
        """``[start, end)`` in samples for chunk ``index``."""
        index = operator.index(index)
        if not 0 <= index < self.num_chunks:
            raise IndexError(f"chunk {index} out of range (track has {self.num_chunks})")
        start = index * self.chunk_samples
        return start, min(start + self.chunk_samples, self.num_samples)

    def chunk_at(self, sample: int) -> int:
        """Index of the chunk holding ``sample`` (for seeks)."""
        sample = operator.index(sample)
        if not 0 <= sample < self.num_samples:
            raise IndexError(f"sample {sample} outside track of {self.num_samples}")
        return sample // self.chunk_samples


# --------------------------------------------------------------------------
# Separator protocol
# --------------------------------------------------------------------------


@dataclass(frozen=True, eq=False)
class PreparedTrack:
    """A track ready for chunked separation.

    ``mix`` is what the separator feeds its model, float32 ``[2, N]``; for
    Demucs that is the whole-track normalized mix. Output is mapped back with
    ``out * std + mean``.
    """

    mix: np.ndarray
    mean: float = 0.0
    std: float = 1.0

    @property
    def num_samples(self) -> int:
        return int(self.mix.shape[1])


@runtime_checkable
class Separator(Protocol):
    name: str  # model name
    sources: list[str]  # e.g. ["drums", "bass", "other", "vocals"]

    def prepare(self, wav: np.ndarray) -> PreparedTrack:
        """wav: float32 [2, N] at 44.1 kHz. Computes normalization once."""
        ...

    def separate_chunk(self, track: PreparedTrack, plan: ChunkPlan, index: int) -> np.ndarray:
        """Float32 [S, 2, n] for chunk ``index``. Stateless, any order."""
        ...


def _check_wav(wav: np.ndarray) -> np.ndarray:
    wav = np.asarray(wav)
    if wav.ndim != 2 or wav.shape[0] != CHANNELS:
        raise ValueError(f"expected float32 [{CHANNELS}, N], got shape {wav.shape}")
    if wav.shape[1] == 0:
        raise ValueError("track is empty")
    return wav.astype(np.float32, copy=False)


def _check_plan(track: PreparedTrack, plan: ChunkPlan) -> None:
    if plan.num_samples != track.num_samples:
        raise ValueError(
            f"plan covers {plan.num_samples} samples but track has {track.num_samples}"
        )


def normalize(wav: np.ndarray) -> tuple[np.ndarray, float, float]:
    """Whole-track normalization, as the CLI has always done it.

    Mean and (unbiased) standard deviation of the mono mix. A silent track
    gets ``std = 1`` instead of dividing by zero.
    """
    ref = wav.mean(axis=0, dtype=np.float64)
    mean = float(ref.mean())
    std = float(ref.std(ddof=1)) if ref.size > 1 else 0.0
    if not np.isfinite(std) or std < 1e-8:
        std = 1.0
    mix = ((wav - mean) / std).astype(np.float32)
    return mix, mean, std


# --------------------------------------------------------------------------
# Fake separator
# --------------------------------------------------------------------------


class FakeSeparator:
    """Instant, deterministic stand-in for the fast test lane and ``--fake``.

    Every stem is ``input / S`` (``input * 0.25`` for the default four), so the
    stems sum back to the input. ``delay`` sleeps that many seconds per chunk.
    """

    def __init__(
        self,
        name: str = "fake",
        sources: list[str] | None = None,
        delay: float = 0.0,
    ) -> None:
        self.name = name
        self.sources = list(sources) if sources is not None else list(DEMUCS_SOURCES)
        if not self.sources:
            raise ValueError("need at least one source")
        self.delay = delay

    def prepare(self, wav: np.ndarray) -> PreparedTrack:
        return PreparedTrack(mix=_check_wav(wav))

    def separate_chunk(self, track: PreparedTrack, plan: ChunkPlan, index: int) -> np.ndarray:
        _check_plan(track, plan)
        start, end = plan.bounds(index)
        if self.delay > 0:
            time.sleep(self.delay)
        part = track.mix[:, start:end] * np.float32(1.0 / len(self.sources))
        return np.repeat(part[np.newaxis], len(self.sources), axis=0)


# --------------------------------------------------------------------------
# Demucs
# --------------------------------------------------------------------------


def _version_tuple(version: str) -> tuple[int, ...]:
    m = re.match(r"(\d+)\.(\d+)", version)
    return (int(m.group(1)), int(m.group(2))) if m else (0, 0)


def get_device() -> str:
    """Device for Demucs: MPS when it works (torch 2.6 or newer), else CUDA, else CPU.

    ``torch.backends.mps.is_available()`` alone is not enough: torch 2.5.1
    reports MPS available and then fails in Demucs' first convolution.
    """
    import torch

    if torch.backends.mps.is_available() and _version_tuple(torch.__version__) >= MIN_MPS_TORCH:
        return "mps"
    if torch.cuda.is_available():
        return "cuda"
    return "cpu"


#: Seam modes for ``DemucsSeparator``. See the class docstring.
SEAM_MODES = ("crossfade", "margin")


@dataclass
class DemucsSeparator:
    """The real model. Loads once, warms up, then separates chunks on demand.

    ``shifts=0`` is the player setting measured in M1 (the library default of
    1 roughly doubles the cost).

    Two ways to keep chunk seams clean, chosen by ``seam``:

    * ``"margin"``: feed ``margin_seconds`` of real audio on each side of the
      chunk as context and trim it off the result. Each chunk is then its own
      estimate, so neighbouring chunks disagree slightly where they meet.
    * ``"crossfade"``: lay Demucs' overlapping model windows on one grid for
      the whole track, run only the windows that touch this chunk and blend
      them with Demucs' own triangular crossfade weights. Neighbouring chunks
      compute the shared windows identically, so the chunked track matches a
      whole-file pass and there is no seam to hear. Still stateless.
    """

    name: str = PLAYER_MODEL
    device: str | None = None
    margin_seconds: float = DEFAULT_MARGIN_SECONDS
    seam: str = "crossfade"
    shifts: int = 0
    overlap: float = 0.25
    warmup: bool = True
    sources: list[str] = field(init=False)
    _model: object = field(init=False, repr=False)

    def __post_init__(self) -> None:
        import torch  # noqa: F401  (fail early with a clear import error)
        from demucs.pretrained import get_model

        if self.seam not in SEAM_MODES:
            raise ValueError(f"seam must be one of {SEAM_MODES}, got {self.seam!r}")
        if self.seam == "crossfade" and self.shifts:
            raise ValueError("crossfade seams need shifts=0 (random shifts are not repeatable)")
        if self.device is None:
            self.device = get_device()
        model = get_model(self.name)
        model.eval()
        model.to(self.device)
        if model.samplerate != SAMPLERATE or model.audio_channels != CHANNELS:
            raise ValueError(
                f"{self.name} expects {model.audio_channels} ch at {model.samplerate} Hz; "
                f"the engine works in {CHANNELS} ch at {SAMPLERATE} Hz"
            )
        self._model = model
        self.sources = list(model.sources)
        self.margin_samples = round(self.margin_seconds * SAMPLERATE)
        if self.warmup:
            self.warm_up()

    def warm_up(self) -> None:
        """One dummy pass the size of a real chunk, so the first real one is warm."""
        n = round(DEFAULT_CHUNK_SECONDS * SAMPLERATE) + 2 * self.margin_samples
        noise = np.random.default_rng(0).standard_normal((CHANNELS, n)).astype(np.float32)
        self._apply(noise * np.float32(0.1))

    def _apply(self, mix: np.ndarray, progress: bool = False, shifts: int | None = None
               ) -> np.ndarray:
        """Run the model on normalized ``[2, n]``; returns normalized ``[S, 2, n]``."""
        import torch
        from demucs.apply import apply_model

        x = torch.from_numpy(np.ascontiguousarray(mix, dtype=np.float32)).unsqueeze(0)
        with torch.inference_mode():
            out = apply_model(
                self._model, x, device=self.device,
                shifts=self.shifts if shifts is None else shifts,
                split=True, overlap=self.overlap, progress=progress,
            )
        return out[0].cpu().numpy()

    def prepare(self, wav: np.ndarray) -> PreparedTrack:
        mix, mean, std = normalize(_check_wav(wav))
        return PreparedTrack(mix=mix, mean=mean, std=std)

    def separate_chunk(self, track: PreparedTrack, plan: ChunkPlan, index: int) -> np.ndarray:
        _check_plan(track, plan)
        start, end = plan.bounds(index)
        if self.seam == "crossfade":
            out = self._grid_chunk(track.mix, start, end)
        else:
            lo = max(0, start - self.margin_samples)
            hi = min(track.num_samples, end + self.margin_samples)
            out = self._apply(track.mix[:, lo:hi])[:, :, start - lo : end - lo]
        return _denormalize(out, track)

    def _grid_chunk(self, mix: np.ndarray, start: int, end: int) -> np.ndarray:
        """Samples ``[start, end)`` of what a whole-file ``apply_model`` would return.

        Mirrors ``demucs.apply.apply_model`` (bag weighting, then split into
        overlapping windows at ``range(0, N, stride)``, triangular weights)
        but only runs the windows that overlap the chunk.
        """
        import torch
        from demucs.apply import BagOfModels

        mix_t = torch.from_numpy(mix).unsqueeze(0)  # zero-copy view, [1, 2, N]
        model = self._model
        if not isinstance(model, BagOfModels):
            return self._grid_one(model, mix_t, start, end)
        est = None
        totals = [0.0] * len(self.sources)
        for sub, weights in zip(model.models, model.weights):
            out = self._grid_one(sub, mix_t, start, end)
            for k, w in enumerate(weights):
                out[k] *= w
                totals[k] += w
            est = out if est is None else est + out
        for k, total in enumerate(totals):
            est[k] /= total
        return est

    def _grid_one(self, model, mix_t, start: int, end: int) -> np.ndarray:
        import torch
        from demucs.apply import TensorChunk, apply_model

        seg = int(model.samplerate * model.segment)
        stride = int((1 - self.overlap) * seg)
        half = seg // 2
        weight = torch.cat([torch.arange(1, half + 1), torch.arange(seg - half, 0, -1)])
        weight = (weight / weight.max()).float()

        n = end - start
        out = torch.zeros(len(self.sources), CHANNELS, n)
        sum_weight = torch.zeros(n)
        # Global grid offsets are k * stride; keep those whose window reaches the chunk.
        first = max(0, (start - seg) // stride + 1)
        with torch.inference_mode():
            for offset in range(first * stride, end, stride):
                chunk = TensorChunk(mix_t, offset, seg)
                win = apply_model(model, chunk, shifts=0, split=False, device=self.device)
                win = win[0].cpu()
                a, b = max(offset, start), min(offset + win.shape[-1], end)
                if a >= b:
                    continue
                w = weight[a - offset : b - offset]
                out[..., a - start : b - start] += w * win[..., a - offset : b - offset]
                sum_weight[a - start : b - start] += w
        return (out / sum_weight).numpy()

    def separate_whole(self, track: PreparedTrack, progress: bool = False,
                       shifts: int | None = None) -> np.ndarray:
        """Whole-track separation in one call (CLI, and the seam reference).

        ``shifts`` overrides the separator's setting for this call; the CLI
        keeps the library default of 1.
        """
        return _denormalize(self._apply(track.mix, progress=progress, shifts=shifts), track)


def _denormalize(out: np.ndarray, track: PreparedTrack) -> np.ndarray:
    return np.ascontiguousarray(out * np.float32(track.std) + np.float32(track.mean),
                                dtype=np.float32)
