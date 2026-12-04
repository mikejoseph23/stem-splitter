#!/usr/bin/env python
"""Export Demucs ``htdemucs`` for the native engine and install it.

Conversion-time Python only: the exported files run without Python. Reads the
official weights Demucs already downloaded (``~/.cache/torch/hub/checkpoints``;
Demucs downloads them first if they are missing). Re-runnable; every run
replaces its outputs.

**Install mode (the default; M6).** One command exports the Core ML network and
installs it for the native app::

    native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py

It writes, under the data root (``--data-dir``, else ``STEM_DATA_DIR``, else
the per-OS default, ``~/Library/Application Support/stem-splitter/`` on macOS):

* ``models/htdemucs/htdemucs.net.mlpackage/`` the installed package, and
  ``htdemucs.net.mlpackage.tree.sha256`` beside it (SHA-256 over the sorted
  relative paths and contents of its files; the model store's tree hash);
* ``model-archives/htdemucs.net.mlpackage.zip`` the package as a zip, the form
  the model manifest delivers a directory model in;
* ``models/manifest.json`` with the ``htdemucs`` entry replaced by a ``coreml``
  one: one file entry ``{"name": "htdemucs.net.mlpackage", "url": "file://…zip",
  "sha256": <archive>, "size": <archive bytes>, "unpack": "zip"}``. Entries for
  other model ids are kept. (A manifest holds one entry per id; the app falls
  back to the Python engine by itself when the native one cannot run.)

The package is checked on the GPU against the original PyTorch model before
anything is replaced (``--min-snr``, default 90 dB; the spike measured 128.8),
and the compile cache ``models/htdemucs/cache/`` is cleared. Model files never
go into the repository.

**macOS 14 (M23, ``--macos 14``).** Exports the same network for the iOS 17 opset
(macOS 14 Sonoma) as ``htdemucs.macos14.net.mlpackage`` and adds a second
``htdemucs`` entry for ``macos_min`` 14.0 up to ``macos_below`` 15.0; the macOS 15
entry (``macos_min`` 15.0) is kept, and each Mac's app sees only its own.

**Spike mode (M1, ``--out DIR``).** Writes the chosen targets and a summary
``manifest.json`` to ``DIR`` and installs nothing.

One model window, fixed shape: input ``mix`` float32 [1, 2, 343980] (already
normalized by the caller, as in ``engine.py``), output float32 [1, 4, 2, 343980].

Targets (``--target``, repeatable):

* ``onnx-full``   whole window in one ONNX graph; STFT and iSTFT rebuilt from
                  convolutions so no complex tensor is left (route 1).
* ``onnx-net``    network only, STFT outside the graph (route 2). Inputs
                  ``mix`` [1, 2, 343980] and ``spec`` [1, 4, 2048, 336] (the
                  complex-as-channels spectrogram, channel = 2 * audio_ch +
                  {0 real, 1 imag}); outputs ``spec_out`` [1, 4, 4, 2048, 336]
                  (same layout per source) and ``wave_out`` [1, 4, 2, 343980].
                  The caller runs iSTFT on ``spec_out`` and adds ``wave_out``.
* ``onnx-package`` the ``onnx-net`` network as the Windows model folder
                  ``htdemucs.net.onnxpackage/``: ``htdemucs.net.onnx`` (the graph)
                  and ``htdemucs.net.weights`` (every initializer as ONNX
                  external data, one file); the real export that
                  ``scripts/make_template.py --target onnx --real`` checks against.
* ``coreml-net``  the same network as a float32 Core ML ML Program
                  (``.mlpackage``, macOS 15+), same input and output names and
                  shapes (route 3, the one M1 chose; see ``docs/native-engine-spike.md``).

Needs torch 2.6.0, demucs 4.0.1, coremltools and einops (plus onnx and
onnxruntime for the ONNX targets). Use the export venv, never the repo
``.venv``::

    uv venv --python 3.12 native/spikes/engine/.venv-export
    uv pip install --python native/spikes/engine/.venv-export/bin/python -e ".[export]"
    native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py
    native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py \\
        --target coreml-net --target onnx-net --out native/spikes/engine/models
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import shutil
import sys
import time
import types
import uuid
import zipfile
from pathlib import Path

import numpy as np
import torch
import torch.nn.functional as F

SEG = 343980
NFFT = 4096
HOP = 1024
FRAMES = math.ceil(SEG / HOP)  # 336
BINS = NFFT // 2  # 2048, Nyquist dropped as in HTDemucs._spec


# --------------------------------------------------------------------------
# Real-valued STFT and iSTFT, matching demucs.spec.spectro / ispectro
# (torch.stft / istft with a periodic Hann window, normalized=True,
# center=True, reflect padding), built from conv1d so ONNX and Core ML see
# only real tensors.
# --------------------------------------------------------------------------


def _dft_kernels(n_fft: int) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor]:
    n = torch.arange(n_fft, dtype=torch.float64)
    win = torch.hann_window(n_fft, periodic=True, dtype=torch.float64)
    norm = 1.0 / math.sqrt(n_fft)
    k = torch.arange(n_fft // 2 + 1, dtype=torch.float64)[:, None]
    ang = 2 * math.pi * k * n[None] / n_fft
    fcos = win * torch.cos(ang) * norm
    fsin = -win * torch.sin(ang) * norm
    # Inverse: onesided synthesis, DC and Nyquist counted once.
    icos = 2.0 * win * torch.cos(ang) * norm
    isin = -2.0 * win * torch.sin(ang) * norm
    icos[0] *= 0.5
    icos[-1] *= 0.5
    isin[0] = 0
    isin[-1] = 0
    return fcos, fsin, icos, isin


class RealSTFT(torch.nn.Module):
    def __init__(self, n_fft: int, hop: int) -> None:
        super().__init__()
        self.n_fft, self.hop = n_fft, hop
        fcos, fsin, _, _ = _dft_kernels(n_fft)
        self.register_buffer("kernel", torch.cat([fcos, fsin]).float()[:, None], persistent=False)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        *other, length = x.shape
        x = x.reshape(-1, 1, length)
        x = F.pad(x, (self.n_fft // 2, self.n_fft // 2), mode="reflect")
        z = F.conv1d(x, self.kernel, stride=self.hop)  # [BN, 2F, T]
        bins = self.n_fft // 2 + 1
        z = z.view(-1, 2, bins, z.shape[-1])
        return z.view(*other, 2, bins, z.shape[-1])


class RealISTFT(torch.nn.Module):
    def __init__(self, n_fft: int, hop: int) -> None:
        super().__init__()
        self.n_fft, self.hop = n_fft, hop
        _, _, icos, isin = _dft_kernels(n_fft)
        self.register_buffer("kernel", torch.cat([icos, isin]).float()[:, None], persistent=False)

    def _envelope(self, frames: int, length: int) -> torch.Tensor:
        wsq = torch.hann_window(self.n_fft, periodic=True, dtype=torch.float64) ** 2
        env = torch.zeros(self.hop * (frames - 1) + self.n_fft, dtype=torch.float64)
        for i in range(frames):
            env[i * self.hop: i * self.hop + self.n_fft] += wsq
        pad = self.n_fft // 2
        return env[pad: pad + length].clamp(min=1e-11).float()

    def forward(self, z: torch.Tensor, length: int) -> torch.Tensor:
        *other, two, bins, frames = z.shape
        z = z.reshape(-1, two * bins, frames)
        x = F.conv_transpose1d(z, self.kernel, stride=self.hop)  # [BN, 1, L]
        pad = self.n_fft // 2
        x = x[:, 0, pad: pad + length]
        x = x / self._envelope(frames, length).to(x)
        return x.view(*other, length)


# --------------------------------------------------------------------------
# Model patching
# --------------------------------------------------------------------------


def load_htdemucs(name: str = "htdemucs"):
    from demucs.apply import BagOfModels
    from demucs.pretrained import get_model

    model = get_model(name)
    if isinstance(model, BagOfModels):
        if len(model.models) != 1:
            raise SystemExit(f"{name} is a bag of {len(model.models)} models; export one at a time")
        model = model.models[0]
    model.eval()
    return model


def _deterministic_pos_embedding(model) -> None:
    """``random.randrange(sin_random_shift + 1)`` is always 0 at inference; make it literal."""
    import demucs.transformer as tr

    def get_pos(self_, T, B, C, device):
        if self_.emb == "sin":
            return tr.create_sin_embedding(T, C, shift=0, device=device,
                                           max_period=self_.max_period)
        if self_.emb == "cape":
            return tr.create_sin_embedding_cape(
                T, C, B, device=device, max_period=self_.max_period,
                mean_normalize=self_.cape_mean_normalize, augment=False,
                max_global_shift=0.0, max_local_shift=0.0, max_scale=1.0)
        pos = torch.arange(T, device=device)
        return self_.position_embeddings(pos)[:, None]

    for m in model.modules():
        if isinstance(m, tr.CrossTransformerEncoder):
            m._get_pos_embedding = types.MethodType(get_pos, m)


def _real_spec_methods(model) -> None:
    """Thread a real [B, C, 2, F, T] tensor where HTDemucs uses complex ones."""
    model.real_stft = RealSTFT(model.nfft, model.hop_length)
    model.real_istft = RealISTFT(model.nfft, model.hop_length)

    def _spec(self_, x):
        hl = self_.hop_length
        le = int(math.ceil(x.shape[-1] / hl))
        pad = hl // 2 * 3
        x = F.pad(x, (pad, pad + le * hl - x.shape[-1]), mode="reflect")
        z = self_.real_stft(x)[..., :-1, :]
        return z[..., 2: 2 + le]

    def _ispec(self_, z, length=None, scale=0):
        hl = self_.hop_length // (4 ** scale)
        z = F.pad(z, (0, 0, 0, 1))
        z = F.pad(z, (2, 2))
        pad = hl // 2 * 3
        le = hl * int(math.ceil(length / hl)) + 2 * pad
        x = self_.real_istft(z, length=le)
        return x[..., pad: pad + length]

    def _magnitude(self_, z):
        B, C, two, Fr, T = z.shape
        return z.reshape(B, C * two, Fr, T)

    def _mask(self_, z, m):
        B, S, C, Fr, T = m.shape
        return m.view(B, S, C // 2, 2, Fr, T)

    for name, fn in [("_spec", _spec), ("_ispec", _ispec),
                     ("_magnitude", _magnitude), ("_mask", _mask)]:
        setattr(model, name, types.MethodType(fn, model))


def patch_for_export(model):
    torch.backends.mha.set_fastpath_enabled(False)
    _deterministic_pos_embedding(model)
    _real_spec_methods(model)
    return model


class FullWindow(torch.nn.Module):
    """mix [1, 2, SEG] -> stems [1, S, 2, SEG], STFT in the graph."""

    def __init__(self, model) -> None:
        super().__init__()
        self.model = model

    def forward(self, mix):
        return self.model(mix)


class NetOnly(torch.nn.Module):
    """HTDemucs.forward minus _spec, _mask and _ispec (route 2).

    Mirrors demucs/htdemucs.py ``HTDemucs.forward`` line by line for the
    inference path with ``use_train_segment`` and an exact-length window.
    """

    def __init__(self, model) -> None:
        super().__init__()
        self.m = model

    def forward(self, mix, spec):
        from einops import rearrange

        m = self.m
        x = spec
        B, C, Fq, T = x.shape
        mean = x.mean(dim=(1, 2, 3), keepdim=True)
        std = x.std(dim=(1, 2, 3), keepdim=True)
        x = (x - mean) / (1e-5 + std)
        xt = mix
        meant = xt.mean(dim=(1, 2), keepdim=True)
        stdt = xt.std(dim=(1, 2), keepdim=True)
        xt = (xt - meant) / (1e-5 + stdt)
        saved, saved_t, lengths, lengths_t = [], [], [], []
        for idx, encode in enumerate(m.encoder):
            lengths.append(x.shape[-1])
            inject = None
            if idx < len(m.tencoder):
                lengths_t.append(xt.shape[-1])
                tenc = m.tencoder[idx]
                xt = tenc(xt)
                if not tenc.empty:
                    saved_t.append(xt)
                else:
                    inject = xt
            x = encode(x, inject)
            if idx == 0 and m.freq_emb is not None:
                frs = torch.arange(x.shape[-2], device=x.device)
                emb = m.freq_emb(frs).t()[None, :, :, None].expand_as(x)
                x = x + m.freq_emb_scale * emb
            saved.append(x)
        if m.crosstransformer:
            if m.bottom_channels:
                b, c, f, t = x.shape
                x = rearrange(x, "b c f t-> b c (f t)")
                x = m.channel_upsampler(x)
                x = rearrange(x, "b c (f t)-> b c f t", f=f)
                xt = m.channel_upsampler_t(xt)
            x, xt = m.crosstransformer(x, xt)
            if m.bottom_channels:
                x = rearrange(x, "b c f t-> b c (f t)")
                x = m.channel_downsampler(x)
                x = rearrange(x, "b c (f t)-> b c f t", f=f)
                xt = m.channel_downsampler_t(xt)
        for idx, decode in enumerate(m.decoder):
            skip = saved.pop(-1)
            x, pre = decode(x, skip, lengths.pop(-1))
            offset = m.depth - len(m.tdecoder)
            if idx >= offset:
                tdec = m.tdecoder[idx - offset]
                length_t = lengths_t.pop(-1)
                if tdec.empty:
                    pre = pre[:, :, 0]
                    xt, _ = tdec(pre, None, length_t)
                else:
                    skip = saved_t.pop(-1)
                    xt, _ = tdec(xt, skip, length_t)
        S = len(m.sources)
        x = x.view(B, S, -1, Fq, T)
        x = x * std[:, None] + mean[:, None]
        xt = xt.view(B, S, -1, mix.shape[-1])
        xt = xt * stdt[:, None] + meant[:, None]
        return x, xt


# --------------------------------------------------------------------------
# Export and checks
# --------------------------------------------------------------------------


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    if path.is_dir():
        for p in sorted(path.rglob("*")):
            if p.is_file():
                h.update(p.relative_to(path).as_posix().encode())
                h.update(p.read_bytes())
    else:
        with path.open("rb") as f:
            for block in iter(lambda: f.read(1 << 20), b""):
                h.update(block)
    return h.hexdigest()


def size_mb(path: Path) -> float:
    if path.is_dir():
        return sum(p.stat().st_size for p in path.rglob("*") if p.is_file()) / 1e6
    total = path.stat().st_size
    data = path.with_name(path.name + ".data")
    return (total + (data.stat().st_size if data.exists() else 0)) / 1e6


def spec_of(model, mix: torch.Tensor) -> torch.Tensor:
    """Complex-as-channels spectrogram exactly as the original HTDemucs computes it."""
    from demucs.htdemucs import HTDemucs

    z = HTDemucs._spec(model, mix)
    return HTDemucs._magnitude(model, z)


def snr(ref: np.ndarray, est: np.ndarray) -> float:
    err = float(np.sum((ref.astype(np.float64) - est) ** 2))
    return float("inf") if err == 0 else 10 * math.log10(float(np.sum(ref.astype(np.float64) ** 2)) / err)


def export_onnx(module, args, names_in, names_out, path: Path, opset: int) -> None:
    import onnx

    torch.onnx.export(module, args, str(path), input_names=names_in, output_names=names_out,
                      opset_version=opset, dynamo=False, do_constant_folding=True)
    # ONNX Runtime's Core ML provider keys its compiled-model cache on this metadata
    # (otherwise on the file path, and it never notices a changed file at the same path).
    key = sha256(path)[:32]
    proto = onnx.load(str(path))
    del proto.metadata_props[:]
    onnx.helper.set_model_props(proto, {"CACHE_KEY": key, "source": "demucs htdemucs (official weights)"})
    onnx.save(proto, str(path))


# The Windows model (W2): the same network as ``onnx-net``, saved as a folder holding the graph and one file with every
# initializer as ONNX external data, side by side. A weight is then a byte range of one flat file, as in Core ML's
# weight.bin, so the folder can ship as a weightless template (scripts/make_template.py) and be filled on the user's
# computer. The ONNX engine loads ``<model>.net.onnx`` from the folder the model store resolves.
def onnx_package_name(model_id: str) -> str:
    return f"{model_id}.net.onnxpackage"


def onnx_package_files(model_id: str) -> tuple[str, str]:
    """(graph, weights) file names inside the package."""
    return f"{model_id}.net.onnx", f"{model_id}.net.weights"


def export_onnx_package(module, x: torch.Tensor, spec: torch.Tensor, package: Path, model_id: str = "htdemucs",
                        opset: int = 17) -> None:
    """Export the route 2 network into ``package``: the graph plus every initializer in one external data file.

    Nothing in it depends on the weight values except the initializers' bytes (no cache key, no date), so a template
    exported from random weights has the same graph file and the same layout as one exported from Meta's weights.
    """
    import tempfile

    import onnx

    graph, weights = onnx_package_files(model_id)
    with tempfile.TemporaryDirectory() as tmp:
        single = Path(tmp) / graph
        torch.onnx.export(module, (x, spec), str(single), input_names=["mix", "spec"],
                          output_names=["spec_out", "wave_out"], opset_version=opset, dynamo=False,
                          do_constant_folding=True)
        proto = onnx.load(str(single))
    del proto.metadata_props[:]
    onnx.helper.set_model_props(proto, {"source": f"demucs {model_id} network, STFT outside the graph (stem-splitter)"})
    if package.exists():
        shutil.rmtree(package)
    package.mkdir(parents=True)
    onnx.save_model(proto, str(package / graph), save_as_external_data=True, all_tensors_to_one_file=True,
                    location=weights, size_threshold=0, convert_attribute=False)


# The app's own entries (DefaultManifest.cs) say the app downloads Meta's checkpoint; this developer route converts the
# weights Demucs downloaded. Either way: not MIT, scientific purposes only, never redistributed.
LICENSE_NOTE = ("Demucs weights: not MIT; their author provides them for scientific purposes only, with no clear license "
                "grant. Converted on this computer from the weights Demucs downloaded; this project never bundles, hosts "
                "or redistributes them.")
ENGINE_KIND = "coreml"
MANIFEST_FORMAT = 1  # what this script writes into a new manifest
MANIFEST_FORMAT_READ = 2  # the newest it updates: format 2 added the app's "build" entries (D7), which it keeps as they are


def default_data_root() -> Path:
    """The native app's data root: STEM_DATA_DIR, else the per-OS default (the plan's Toolchain contract)."""
    env = os.environ.get("STEM_DATA_DIR")
    if env:
        return Path(env)
    home = Path.home()
    if sys.platform == "darwin":
        return home / "Library" / "Application Support" / "stem-splitter"
    if os.name == "nt":
        return Path(os.environ.get("LOCALAPPDATA") or home / "AppData" / "Local") / "stem-splitter" / "data"
    return Path(os.environ.get("XDG_DATA_HOME") or home / ".local" / "share") / "stem-splitter"


def write_zip(directory: Path, archive: Path) -> None:
    """Zip ``directory`` as a single top-level folder of the same name: sorted entries, fixed times, stored.

    The same files give the same archive bytes. Weights barely compress, so storing keeps it fast.
    """
    tmp = archive.with_name(f"{archive.name}.{uuid.uuid4().hex}.tmp")
    try:
        with zipfile.ZipFile(tmp, "w", compression=zipfile.ZIP_STORED) as z:
            for p in sorted(directory.rglob("*")):
                if not p.is_file():
                    continue
                info = zipfile.ZipInfo(f"{directory.name}/{p.relative_to(directory).as_posix()}",
                                       date_time=(1980, 1, 1, 0, 0, 0))
                info.external_attr = 0o644 << 16
                with p.open("rb") as src, z.open(info, "w", force_zip64=True) as dst:
                    shutil.copyfileobj(src, dst, 1 << 20)
        os.replace(tmp, archive)
    finally:
        if tmp.exists():
            tmp.unlink()


def write_json_atomic(path: Path, value) -> None:
    tmp = path.with_name(f"{path.name}.{uuid.uuid4().hex}.tmp")
    tmp.write_text(json.dumps(value, indent=2) + "\n")
    os.replace(tmp, path)


def default_python_entry(model_id: str, sources: list[str]) -> dict:
    return {"id": model_id, "engine": "python", "sources": sources, "samplerate": 44100, "channels": 2,
            "segment_samples": SEG, "files": [], "license_note": LICENSE_NOTE}


def _macos(v: str | None) -> tuple[int, ...] | None:
    return None if v is None else tuple(int(p) for p in str(v).split("."))


def _overlaps(a: dict, b: dict) -> bool:
    """Whether two entries' macOS ranges (``macos_min``, ``macos_below``; missing = open) share a version."""
    a_min, a_below, b_min, b_below = (_macos(a.get("macos_min")), _macos(a.get("macos_below")),
                                      _macos(b.get("macos_min")), _macos(b.get("macos_below")))
    return (a_min is None or b_below is None or a_min < b_below) and (b_min is None or a_below is None or b_min < a_below)


def update_manifest(manifest_path: Path, entry: dict) -> None:
    """Add or replace ``entry`` in the local manifest, keeping every other model's entry.

    One model id may have one entry per macOS range (``macos_min``/``macos_below``, M23): the new entry replaces the
    entries of its id whose range overlaps its own and keeps the rest, so installing the macOS 14 export leaves the
    macOS 15 one in place and the other way round. An older native entry without a range, beside a new entry for older
    macOS, keeps the newer versions (it gets ``macos_min``) instead of being dropped.
    """
    if manifest_path.exists():
        manifest = json.loads(manifest_path.read_text())
        if manifest.get("format", 1) > MANIFEST_FORMAT_READ:
            raise SystemExit(f"{manifest_path} uses manifest format {manifest['format']}, newer than this script writes")
    else:
        manifest = {"format": MANIFEST_FORMAT, "models": []}
    models: list[dict] = []
    position = None
    for m in manifest.get("models", []):
        if m.get("id") != entry["id"]:
            models.append(m)
            continue
        if position is None:
            position = len(models)
        if not _overlaps(m, entry):
            models.append(m)
        elif "macos_min" not in m and "macos_below" not in m and m.get("engine") != "python" and entry.get("macos_below"):
            models.append({**m, "macos_min": entry["macos_below"]})
    models.insert(len(models) if position is None else position, entry)
    manifest["format"] = manifest.get("format", MANIFEST_FORMAT)
    manifest["models"] = models
    write_json_atomic(manifest_path, manifest)


def package_name(model_id: str, macos: int) -> str:
    """``htdemucs.net.mlpackage`` for macOS 15 (unchanged since M6), ``htdemucs.macos14.net.mlpackage`` for 14."""
    return f"{model_id}.net.mlpackage" if macos == 15 else f"{model_id}.macos{macos}.net.mlpackage"


def macos_range(macos: int) -> dict:
    """The manifest range of an export: 15 and later, or 14 up to 15."""
    return {"macos_min": "15.0"} if macos == 15 else {"macos_min": f"{macos}.0", "macos_below": f"{macos + 1}.0"}


def install_coreml(model_id: str, model, x: torch.Tensor, spec: torch.Tensor, x_np, y_ref, data_root: Path,
                   min_snr: float, macos: int = 15) -> dict:
    """Export the Core ML network, check it, and install it under ``data_root`` (see the module docstring)."""
    models_root = data_root / "models"
    model_dir = models_root / model_id
    archives = data_root / "model-archives"
    name = package_name(model_id, macos)
    model_dir.mkdir(parents=True, exist_ok=True)
    archives.mkdir(parents=True, exist_ok=True)

    staging = model_dir / f".export-{uuid.uuid4().hex}"
    staging.mkdir()
    try:
        t0 = time.perf_counter()
        package = staging / name
        export_coreml(NetOnly(model), x, spec, package, macos)
        export_seconds = time.perf_counter() - t0
        check = check_coreml(package, x_np, spec.numpy(), y_ref)
        gpu_snr = check["gpu_snr_db_vs_torch"]
        print(f"Core ML on the GPU vs PyTorch: {gpu_snr:.1f} dB")
        if not gpu_snr >= min_snr:
            raise SystemExit(f"the exported package scores {gpu_snr:.1f} dB against PyTorch, below --min-snr {min_snr}; nothing was installed")

        tree = sha256(package)
        archive = archives / f"{name}.zip"
        write_zip(package, archive)
        archive_sha = sha256(archive)
        archive_size = archive.stat().st_size

        # Replace the installed copy; the tree hash file is written after the package is in place, so a package
        # with its hash file is always a finished install (the model store's rule).
        installed = model_dir / name
        hash_file = model_dir / f"{name}.tree.sha256"
        if hash_file.exists():
            hash_file.unlink()
        if installed.exists():
            shutil.rmtree(installed)
        os.replace(package, installed)
        hash_file.write_text(tree + "\n")
        shutil.rmtree(model_dir / "cache", ignore_errors=True)  # compiles of the old package
    finally:
        shutil.rmtree(staging, ignore_errors=True)

    entry = {
        "id": model_id,
        "engine": ENGINE_KIND,
        "sources": list(model.sources),
        "samplerate": 44100,
        "channels": 2,
        "segment_samples": SEG,
        "files": [{"name": name, "url": archive.resolve().as_uri(), "sha256": archive_sha,
                   "size": archive_size, "unpack": "zip"}],
        "license_note": LICENSE_NOTE,
        **macos_range(macos),
    }
    manifest_path = models_root / "manifest.json"
    if not manifest_path.exists():
        # Keep the shape of the app's first-run manifest, then replace its entry.
        write_json_atomic(manifest_path, {"format": MANIFEST_FORMAT,
                                          "models": [default_python_entry(model_id, list(model.sources))]})
    update_manifest(manifest_path, entry)
    return {"installed": str(installed), "tree_sha256": tree, "archive": str(archive), "archive_sha256": archive_sha,
            "archive_size": archive_size, "manifest": str(manifest_path), "export_seconds": round(export_seconds, 1),
            **check}


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    p.add_argument("--model", default="htdemucs")
    p.add_argument("--target", action="append",
                   choices=["onnx-full", "onnx-net", "onnx-package", "coreml-net"],
                   help="spike mode only (with --out); install mode always exports coreml-net")
    p.add_argument("--data-dir", type=Path, default=None,
                   help="install under this data root (default: STEM_DATA_DIR, else the per-OS default)")
    p.add_argument("--out", type=Path, default=None,
                   help="spike mode: write the targets and a summary manifest.json here; installs nothing")
    p.add_argument("--min-snr", type=float, default=90.0,
                   help="install mode: refuse a package scoring below this against PyTorch on the GPU (dB)")
    p.add_argument("--opset", type=int, default=17)
    p.add_argument("--macos", type=int, choices=MACOS_TARGETS, default=15,
                   help="Core ML deployment target: 15 (default, the shipped model) or 14 (Sonoma, iOS 17 opset)")
    p.add_argument("--check", type=Path, default=None,
                   help="optional folder with window.in.f32 to score the export on (default: seeded noise)")
    a = p.parse_args()
    if a.out is None and a.target and set(a.target) != {"coreml-net"}:
        p.error("install mode exports coreml-net only; use --out DIR for the ONNX targets")

    original = load_htdemucs(a.model)
    model = patch_for_export(load_htdemucs(a.model))
    sources = list(model.sources)
    rng = np.random.default_rng(0)
    if a.check and (a.check / "window.in.f32").exists():
        x_np = np.fromfile(a.check / "window.in.f32", dtype=np.float32).reshape(1, 2, SEG)
    else:
        x_np = (rng.standard_normal((1, 2, SEG)) * 0.5).astype(np.float32)
    x = torch.from_numpy(x_np)
    with torch.inference_mode():
        y_ref = original(x).numpy()
        y_patched = FullWindow(model)(x).numpy()
        spec = spec_of(original, x)
    print(f"patched torch vs original: {snr(y_ref, y_patched):.1f} dB")

    if a.out is None:
        data_root = (a.data_dir or default_data_root()).expanduser().resolve()
        t0 = time.perf_counter()
        result = install_coreml(a.model, model, x, spec, x_np, y_ref, data_root, a.min_snr, a.macos)
        result["total_seconds"] = round(time.perf_counter() - t0, 1)
        print(json.dumps(result, indent=2))
        print(f"installed {a.model} for the coreml engine under {data_root}")
        return 0

    targets = a.target or ["coreml-net"]
    a.out.mkdir(parents=True, exist_ok=True)
    manifest_path = a.out / "manifest.json"
    manifest = json.loads(manifest_path.read_text()) if manifest_path.exists() else {}
    for target in targets:
        t0 = time.perf_counter()
        if target == "onnx-full":
            path = a.out / f"{a.model}.full.onnx"
            export_onnx(FullWindow(model), (x,), ["mix"], ["stems"], path, a.opset)
            io = {"inputs": {"mix": [1, 2, SEG]}, "outputs": {"stems": [1, len(sources), 2, SEG]}}
        elif target == "onnx-package":
            path = a.out / onnx_package_name(a.model)
            export_onnx_package(NetOnly(model), x, spec, path, a.model, a.opset)
            io = {"inputs": {"mix": [1, 2, SEG], "spec": [1, 4, BINS, FRAMES]},
                  "outputs": {"spec_out": [1, len(sources), 4, BINS, FRAMES],
                              "wave_out": [1, len(sources), 2, SEG]}}
        elif target == "coreml-net":
            path = a.out / f"{a.model}.net.mlpackage"
            export_coreml(NetOnly(model), x, spec, path, a.macos)
            io = {"inputs": {"mix": [1, 2, SEG], "spec": [1, 4, BINS, FRAMES]},
                  "outputs": {"spec_out": [1, len(sources), 4, BINS, FRAMES],
                              "wave_out": [1, len(sources), 2, SEG]}}
        else:
            path = a.out / f"{a.model}.net.onnx"
            export_onnx(NetOnly(model), (x, spec), ["mix", "spec"], ["spec_out", "wave_out"],
                        path, a.opset)
            io = {"inputs": {"mix": [1, 2, SEG], "spec": [1, 4, BINS, FRAMES]},
                  "outputs": {"spec_out": [1, len(sources), 4, BINS, FRAMES],
                              "wave_out": [1, len(sources), 2, SEG]}}
        secs = time.perf_counter() - t0
        entry = {"file": path.name, "sha256": sha256(path), "size_mb": round(size_mb(path), 1),
                 "export_seconds": round(secs, 1), "sources": sources, **io,
                 "torch": torch.__version__}
        if target == "coreml-net":
            entry.update(check_coreml(path, x_np, spec.numpy(), y_ref))
        elif target == "onnx-package":
            entry["opset"] = a.opset
            entry.update(check_onnx(path / onnx_package_files(a.model)[0], "onnx-net", x_np, spec.numpy(), y_ref))
        else:
            entry["opset"] = a.opset
            entry.update(check_onnx(path, target, x_np, spec.numpy(), y_ref))
        manifest[target] = entry
        print(json.dumps({target: entry}, indent=2))
    manifest_path.write_text(json.dumps(manifest, indent=2))
    return 0


# Core ML deployment targets ``--macos`` accepts: 15 (iOS 18 opset, the shipped model) and 14 (iOS 17 opset, for
# macOS 14 Sonoma). Both are float32 ML Programs with the same inputs and outputs.
MACOS_TARGETS = (15, 14)


def export_coreml(module, x: torch.Tensor, spec: torch.Tensor, path: Path, macos: int = 15) -> None:
    import shutil

    import coremltools as ct
    from coremltools.converters.mil import Builder as mb
    from coremltools.converters.mil.frontend.torch import ops as ctops

    # coremltools 9 with numpy 2: ``int()`` of a folded 1-element array raises in the
    # ``aten::Int`` converter. Take ``.item()`` first; everything else is unchanged.
    orig_cast = ctops._cast

    def _cast(context, node, dtype, dtype_name):
        v = ctops._get_inputs(context, node, expected=1)[0]
        if v.can_be_folded_to_const() and not isinstance(v.val, dtype):
            context.add(mb.const(val=dtype(np.asarray(v.val).item()), name=node.name), node.name)
            return
        return orig_cast(context, node, dtype, dtype_name)

    ctops._cast = _cast
    try:
        with torch.inference_mode():
            traced = torch.jit.trace(module, (x, spec), check_trace=False)
        ml = ct.convert(traced,
                        inputs=[ct.TensorType(name="mix", shape=tuple(x.shape), dtype=np.float32),
                                ct.TensorType(name="spec", shape=tuple(spec.shape), dtype=np.float32)],
                        convert_to="mlprogram", compute_precision=ct.precision.FLOAT32,
                        minimum_deployment_target={15: ct.target.macOS15, 14: ct.target.macOS14}[macos])
    finally:
        ctops._cast = orig_cast
    # The traced tuple comes out as two generated names: rank 5 is spec_out, rank 4 wave_out.
    spec_pb = ml.get_spec()
    for out in spec_pb.description.output:
        rank = len(out.type.multiArrayType.shape)
        ct.utils.rename_feature(spec_pb, out.name, "spec_out" if rank == 5 else "wave_out")
    ml = ct.models.MLModel(spec_pb, weights_dir=ml.weights_dir)
    ml.short_description = "htdemucs network (STFT outside), float32; see docs/native-engine-spike.md"
    if path.exists():
        shutil.rmtree(path)
    ml.save(str(path))


def check_coreml(path: Path, x_np, spec_np, y_ref) -> dict:
    """Score the Core ML package on the GPU against the original model (iSTFT in torch)."""
    import coremltools as ct

    ml = ct.models.MLModel(str(path), compute_units=ct.ComputeUnit.CPU_AND_GPU)
    y = ml.predict({"mix": x_np, "spec": spec_np})
    return {"gpu_snr_db_vs_torch": round(snr(y_ref, _assemble(y["spec_out"], y["wave_out"])), 1)}


def _assemble(spec_out: np.ndarray, wave_out: np.ndarray) -> np.ndarray:
    """iSTFT the way HTDemucs does, in torch, plus the time branch: checks the network alone."""
    from demucs.htdemucs import HTDemucs

    model = load_htdemucs()
    B, S, C, Fr, T = spec_out.shape
    zc = torch.view_as_complex(torch.from_numpy(np.ascontiguousarray(spec_out))
                               .view(B, S, C // 2, 2, Fr, T).permute(0, 1, 2, 4, 5, 3).contiguous())
    return HTDemucs._ispec(model, zc, SEG).numpy() + wave_out


def check_onnx(path: Path, target: str, x_np, spec_np, y_ref) -> dict:
    """Score the export on ONNX Runtime's CPU provider against the original model."""
    import onnxruntime as ort

    sess = ort.InferenceSession(str(path), providers=["CPUExecutionProvider"])
    if target == "onnx-full":
        y = sess.run(None, {"mix": x_np})[0]
        return {"cpu_snr_db_vs_torch": round(snr(y_ref, y), 1)}
    spec_out, wave_out = sess.run(None, {"mix": x_np, "spec": spec_np})
    return {"cpu_snr_db_vs_torch": round(snr(y_ref, _assemble(spec_out, wave_out)), 1)}


if __name__ == "__main__":
    sys.exit(main())
