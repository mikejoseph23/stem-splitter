#!/usr/bin/env python
"""Spike: build a weightless Core ML template of htdemucs and its weight mapping.

The template is exported from the same network with **random weights** (seeded), so no Meta weight ever goes into it.
The mapping says, for every region of ``weight.bin`` and ``model.mlmodel`` that holds a weight, which checkpoint
tensor fills it (by its storage entry in the ``.th`` zip) and how. Every mapped region is zeroed in the template.

    PY=native/spikes/engine/.venv-export/bin/python
    $PY native/spikes/model-template/make_template.py --out $TMP/t15 [--macos 14] [--real $TMP/real15/htdemucs.net.mlpackage]

``--real`` (a package made by ``scripts/export_native_model.py``) adds the structural check: the real export's
weight.bin with its mapped regions zeroed must equal the template's byte for byte. Spike code only; outputs go to a temp folder and are never committed.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import sys
from pathlib import Path

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "scripts"))
sys.path.insert(0, str(Path(__file__).resolve().parent))

import export_native_model as ex  # noqa: E402
import mlblobs  # noqa: E402

CKPT = Path.home() / ".cache/torch/hub/checkpoints/955717e8-8726e21a.th"


def sha(b: bytes) -> str:
    return hashlib.sha256(b).hexdigest()


def storage_names(ckpt: Path) -> dict[str, str]:
    """state_dict key -> storage entry in the zip (``archive/data/N``), read with torch here (spike side only)."""
    import pickle
    import zipfile

    names: dict[str, str] = {}

    class Opaque:
        """Any other global (the model class, numpy scalars, Fraction): kept opaque, never imported or run."""

        def __init__(self, *a, **k):
            pass

        def __setstate__(self, state):
            pass

    class U(pickle.Unpickler):
        def persistent_load(self, pid):
            return ("storage", pid[2])

        def find_class(self, module, name):
            if (module, name) == ("torch._utils", "_rebuild_tensor_v2"):
                return lambda storage, offset, size, stride, *rest: ("tensor", storage[1], offset, tuple(size))
            if module == "collections" and name == "OrderedDict":
                import collections
                return collections.OrderedDict
            return Opaque

    with zipfile.ZipFile(ckpt) as z:
        prefix = z.namelist()[0].split("/")[0]
        pkg = U(z.open(f"{prefix}/data.pkl")).load()
    for k, t in pkg["state"].items():
        assert t[2] == 0, k
        names[k] = f"{prefix}/data/{t[1]}"
    return names


def randomize(model, seed: int = 1234) -> dict[str, np.ndarray]:
    """Replace every weight with seeded float32 noise (not fp16-exact, so folded ops show their exact order)."""
    g = torch.Generator().manual_seed(seed)
    with torch.no_grad():
        for k, v in model.state_dict().items():
            v.copy_(torch.randn(v.shape, generator=g) * 0.05 + 0.01)
    return {k: v.detach().float().numpy().copy() for k, v in model.state_dict().items()}


def strided(shape, strides, base) -> dict:
    return {"shape": list(shape), "strides": [int(s) for s in strides], "base": int(base)}


def find_mapping(pkg: Path, state: dict[str, np.ndarray]) -> tuple[list[dict], list[dict]]:
    """Match every weight.bin blob and every inline float constant of ``pkg`` to the random state it came from."""
    blobs = mlblobs.blobs(pkg)
    mlmodel, weight_bin = mlblobs.package_paths(pkg)
    wb, mm = weight_bin.read_bytes(), mlmodel.read_bytes()
    flat = {k: v.reshape(-1) for k, v in state.items()}
    raw = {k: v.tobytes() for k, v in flat.items()}

    def locate(values: np.ndarray):
        """(key, element offset) of a contiguous run of state values equal to ``values``, else None."""
        b = values.astype(np.float32).tobytes()
        hits = [(k, r.find(b)) for k, r in raw.items() if len(b) <= len(r) and r.find(b) >= 0]
        hits = [(k, off // 4) for k, off in hits if off % 4 == 0]
        assert len(hits) <= 1, hits
        return hits[0] if hits else None

    regions, constants = [], []
    for bl in blobs:
        a = bl.array(wb)
        entry = {"file": "weight.bin", "op": bl.op, "offset": bl.data_offset, "count": int(a.size),
                 "dtype": "float32", "shape": list(a.shape)}
        hit = locate(a.reshape(-1))
        if hit:
            k, off = hit
            entry.update(key=k, gather=strided((a.size,), (1,), off), ops=[])
            regions.append(entry)
            continue
        folded = match_folded(a, flat)
        if folded:
            entry.update(folded)
            regions.append(entry)
            continue
        constants.append({"file": "weight.bin", "op": bl.op, "offset": bl.data_offset, "count": int(a.size),
                          "sha256": sha(a.tobytes())})

    # Inline float constants (coremltools keeps tensors under 10 elements in model.mlmodel, as packed float32).
    from coremltools.proto import Model_pb2

    m = Model_pb2.Model()
    m.ParseFromString(mm)
    for name, vals in inline_floats(m):
        hit = locate(np.asarray(vals, dtype=np.float32)) if len(vals) >= 2 else None
        if not hit:
            continue
        b = np.asarray(vals, dtype=np.float32).tobytes()
        pos = mm.find(b)
        assert pos >= 0 and mm.find(b, pos + 1) < 0, f"{name}: packed floats not found once in model.mlmodel"
        k, off = hit
        regions.append({"file": "model.mlmodel", "op": name, "offset": pos, "count": len(vals), "dtype": "float32",
                        "shape": [len(vals)], "key": k, "gather": strided((len(vals),), (1,), off), "ops": []})
    return regions, constants


def match_folded(a: np.ndarray, flat: dict[str, np.ndarray]):
    """The one folded pattern htdemucs shows: freq_emb, ``0.2 * (10 * W).t()`` expanded over time.

    Tries the op orders coremltools could have used and keeps the one that reproduces the blob bit for bit.
    """
    if a.ndim != 4 or not np.all(a == a[..., :1]):
        return None
    c, f = a.shape[1], a.shape[2]
    for k, w in flat.items():
        if w.size != c * f:
            continue
        w2 = w.reshape(f, c)
        for ops in ([10.0, 0.2], [2.0], [0.2, 10.0]):
            v = w2.astype(np.float32)
            for s in ops:
                v = v * np.float32(s)
            if np.array_equal(v.T[None, :, :, None].repeat(a.shape[3], 3), a):
                # dest[0, ch, fr, t] = src[fr, ch]: element strides into the source per dest axis.
                return {"key": k, "gather": strided(a.shape, (0, 1, c, 0), 0), "ops": [["mul", s] for s in ops]}
    return None


def inline_floats(m):
    out = []

    def walk(block):
        for op in block.operations:
            if op.type == "const":
                v = op.attributes["val"]
                if v.WhichOneof("value") == "immediateValue" and v.immediateValue.tensor.WhichOneof("value") == "floats":
                    out.append((op.outputs[0].name, list(v.immediateValue.tensor.floats.values)))
            for b in op.blocks:
                walk(b)

    for fn in m.mlProgram.functions.values():
        for blk in fn.block_specializations.values():
            walk(blk)
    return out


def zero_regions(pkg: Path, regions: list[dict]) -> dict[str, bytes]:
    """The package's model.mlmodel and weight.bin with every mapped region zeroed."""
    mlmodel, weight_bin = mlblobs.package_paths(pkg)
    files = {"model.mlmodel": bytearray(mlmodel.read_bytes()), "weight.bin": bytearray(weight_bin.read_bytes())}
    for r in regions:
        files[r["file"]][r["offset"]: r["offset"] + 4 * r["count"]] = bytes(4 * r["count"])
    return {k: bytes(v) for k, v in files.items()}


def main() -> int:
    p = argparse.ArgumentParser()
    p.add_argument("--out", type=Path, required=True)
    p.add_argument("--macos", type=int, choices=(15, 14), default=15)
    p.add_argument("--real", type=Path, help="a real export of the same target, for the structural check")
    p.add_argument("--checkpoint", type=Path, default=CKPT)
    a = p.parse_args()
    a.out.mkdir(parents=True, exist_ok=True)

    # Architecture from demucs (MIT code); every weight then replaced by noise before export.
    model = ex.patch_for_export(ex.load_htdemucs("htdemucs"))
    state = randomize(model)
    rng = np.random.default_rng(0)
    x = torch.from_numpy((rng.standard_normal((1, 2, ex.SEG)) * 0.5).astype(np.float32))
    with torch.inference_mode():
        spec = ex.spec_of(model, x)
    name = ex.package_name("htdemucs", a.macos)
    rand_pkg = a.out / f"random.{name}"
    ex.export_coreml(ex.NetOnly(model), x, spec, rand_pkg, a.macos)

    regions, constants = find_mapping(rand_pkg, state)
    storages = storage_names(a.checkpoint)
    for r in regions:
        r["storage"] = storages[r["key"]]
        r["source_dtype"] = "float16"

    template = a.out / f"template.{name}"
    if template.exists():
        shutil.rmtree(template)
    shutil.copytree(rand_pkg, template)
    zeroed = zero_regions(rand_pkg, regions)
    mlmodel, weight_bin = mlblobs.package_paths(template)
    mlmodel.write_bytes(zeroed["model.mlmodel"])
    weight_bin.write_bytes(zeroed["weight.bin"])

    covered = sorted({r["key"] for r in regions})
    report = {"macos": a.macos, "regions": len(regions), "template_constants": constants,
              "keys_covered": len(covered), "keys_total": len(state),
              "keys_missing": sorted(set(state) - set(covered)),
              "by_kind": {"weight.bin identity/slice": sum(1 for r in regions if r["file"] == "weight.bin" and not r["ops"]),
                          "weight.bin folded": sum(1 for r in regions if r["ops"]),
                          "model.mlmodel inline": sum(1 for r in regions if r["file"] == "model.mlmodel")},
              "template_sha256": {"model.mlmodel": sha(zeroed["model.mlmodel"]), "weight.bin": sha(zeroed["weight.bin"])}}
    if a.real:
        # weight.bin only: model.mlmodel's byte layout moves between exports (a metadata map's order), so
        # fill_template.py --compare checks it as a program instead.
        report["real_weight_bin_zeroed_equals_template"] = zero_regions(a.real, regions)["weight.bin"] == zeroed["weight.bin"]
    (a.out / f"mapping.{a.macos}.json").write_text(json.dumps(
        {"format": 1, "checkpoint": {"name": a.checkpoint.name,
                                      "sha256": hashlib.sha256(a.checkpoint.read_bytes()).hexdigest()},
         "package": name, "regions": regions}, indent=1))
    shutil.rmtree(rand_pkg)
    print(json.dumps(report, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
