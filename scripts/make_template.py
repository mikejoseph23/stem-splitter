#!/usr/bin/env python
"""Release step: build the weightless templates of htdemucs and their weight mappings ("option 3").

The app ships a template per target plus a mapping, downloads Meta's official checkpoint on the user's computer after
the user agrees, and fills the template there (``TemplateFiller`` in ``native/src/StemSplitter.Core/Models/``). This
script makes the template and the mapping. It never reads Meta's weights: the network is built from its architecture
arguments, stored in this repo (``scripts/htdemucs_architecture.json``), every weight is replaced by seeded noise, and
every region of the export that holds a weight is zeroed. See ``docs/model-template-spike.md`` for the design.

    PY=native/spikes/engine/.venv-export/bin/python      # torch 2.6.0, demucs 4.0.1, coremltools 9.0, onnx 1.23.2
    $PY scripts/make_template.py --out native/artifacts/model-templates           # every target, about a minute each

Targets (``--target``, repeatable; all three by default; ``--macos 15 14`` alone picks only those Mac targets):

* ``macos15``, ``macos14``: the Core ML ``.mlpackage`` for macOS 15 and later, and for macOS 14 (the Mac app);
* ``onnx``: ``htdemucs.net.onnxpackage``, the folder the ONNX engine loads (the Windows app): ``htdemucs.net.onnx``
  (the graph) beside ``htdemucs.net.weights`` (every initializer as ONNX external data in one file), from
  ``export_native_model.export_onnx_package``. Its regions are byte ranges of the weights file; the ``MatMul``
  weights of the linear layers are stored transposed, so their regions are ``transpose`` gathers.

and writes, for each target:

* ``<package>.zip``: the template, the package as one top-level folder, deflated, fixed times (about 3 MB for Core ML,
  0.4 MB for ONNX);
* ``<package>.mapping.json``: which checkpoint tensor fills which region, and how (format in ``fill_template.py``);

plus ``templates.json`` (toolchain, size and SHA-256 of every file, and ``tree_sha256`` of the filled model when
``--compare`` ran) and ``SHA256SUMS`` (what ``native/build/package.sh`` checks the bundle against). The same toolchain
gives the same bytes on every run: the per-export fields (the package's item ids, coremltools' conversion date, the
protobuf map order) are fixed before the mapping is made. A new coremltools can change the template and the mapping,
so they are made, hashed and pinned together (``DefaultManifest.cs``).

The gate, before a template is pinned (needs real exports from ``scripts/export_native_model.py --data-dir D
--macos N`` and ``scripts/export_native_model.py --target onnx-package --out DO``, which do read Meta's weights, on the
developer's machine only)::

    $PY scripts/make_template.py --out DIR --real D15/models/htdemucs --real D14/models/htdemucs --real DO --compare

* ``--real FOLDER`` (a folder holding the real ``<package>``): the real export's weight file (``weight.bin``, or
  ``htdemucs.net.weights``) with every mapped region zeroed must equal the template's byte for byte, so no conversion
  pass depended on the weight values; for ONNX the graph file must be identical too.
* ``--compare`` (with ``--real``): fills the template from the checkpoint (``--checkpoint``) with the reference filler
  and checks the result against the real export: the weight file identical, the program (or graph) equal, and Core ML
  on the GPU (or ONNX Runtime on the CPU) giving bit-identical outputs. Prints the filled model's tree hash, the
  manifest's ``tree_sha256``.

``--record-architecture CHECKPOINT`` (once per model) rewrites ``htdemucs_architecture.json`` from the checkpoint's
pickle, read with an unpickler that builds no tensors and imports nothing.

Outputs go to a gitignored folder (``native/artifacts/model-templates/`` is where ``make-app.sh`` looks); they are
never committed.
"""

from __future__ import annotations

import argparse
import collections
import fractions
import hashlib
import json
import os
import pickle
import re
import shutil
import sys
import tempfile
import uuid
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ARCHITECTURE = HERE / "htdemucs_architecture.json"
TOOLCHAIN = {"torch": "2.6.0", "demucs": "4.0.1", "coremltools": "9.0"}
# The ONNX template also depends on onnx's serializer (external data layout). Kept apart so the Core ML mappings, which
# record TOOLCHAIN, keep their pinned bytes.
ONNX_TOOLCHAIN = {"torch": "2.6.0", "demucs": "4.0.1", "onnx": "1.23.2"}
TARGETS = ("macos15", "macos14", "onnx")
CHECKPOINT_URL = "https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th"
CHECKPOINT_CANDIDATES = (
    HERE.parent / "native" / "artifacts" / "model-checkpoints" / "955717e8-8726e21a.th",
    Path.home() / ".cache" / "torch" / "hub" / "checkpoints" / "955717e8-8726e21a.th",
)
SEED = 1234
CONVERSION_DATE = "2000-01-01 00:00:00"  # fixed so the same toolchain gives the same template bytes
ZIP_TIME = (1980, 1, 1, 0, 0, 0)


def sha(b: bytes) -> str:
    return hashlib.sha256(b).hexdigest()


def sha_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


# --------------------------------------------------------------------------
# Architecture (recorded once from the checkpoint's pickle, never its tensors)
# --------------------------------------------------------------------------


def read_checkpoint_index(checkpoint: Path) -> dict:
    """The checkpoint's top-level dict with tensors as (storage, offset, shape) and every other class kept opaque."""

    class Opaque:
        def __init__(self, *a, **k):
            pass

        def __setstate__(self, state):
            pass

    class Index(pickle.Unpickler):
        def persistent_load(self, pid):
            return ("storage", pid[2], pid[1])

        def find_class(self, module, name):
            if (module, name) == ("torch._utils", "_rebuild_tensor_v2"):
                return lambda storage, offset, size, stride, *rest: {
                    "storage": storage[1], "offset": offset, "shape": list(size), "stride": list(stride)}
            if (module, name) == ("collections", "OrderedDict"):
                return collections.OrderedDict
            if (module, name) == ("fractions", "Fraction"):
                return fractions.Fraction
            return lambda *a, **k: Opaque()

    with zipfile.ZipFile(checkpoint) as z:
        prefix = z.namelist()[0].split("/")[0]
        package = Index(z.open(f"{prefix}/data.pkl")).load()
    package["prefix"] = prefix
    return package


def record_architecture(checkpoint: Path) -> None:
    index = read_checkpoint_index(checkpoint)
    kwargs = {}
    for k, v in index["kwargs"].items():
        kwargs[k] = {"fraction": [v.numerator, v.denominator]} if isinstance(v, fractions.Fraction) else v
    state = []
    for key, t in index["state"].items():
        if t["offset"] != 0:
            raise SystemExit(f"{key} does not start its storage; the mapping assumes every tensor does")
        state.append({"key": key, "storage": f"{index['prefix']}/data/{t['storage']}", "shape": t["shape"],
                      "dtype": "float16"})
    arch = {
        "about": "htdemucs architecture arguments and checkpoint layout, read from the checkpoint's pickle without "
                 "building a tensor (scripts/make_template.py --record-architecture). No weights.",
        "model": "htdemucs",
        "class": "demucs.htdemucs.HTDemucs",
        "checkpoint": {"url": CHECKPOINT_URL, "name": checkpoint.name, "sha256": sha_file(checkpoint),
                       "size": checkpoint.stat().st_size},
        "kwargs": kwargs,
        "state": state,
    }
    # One line per tensor keeps the file short and its diffs readable.
    head = json.dumps({k: v for k, v in arch.items() if k != "state"}, indent=1)[:-2]
    rows = ",\n".join("  " + json.dumps(s) for s in state)
    ARCHITECTURE.write_text(f'{head},\n "state": [\n{rows}\n ]\n}}\n')
    print(f"wrote {ARCHITECTURE} ({len(state)} tensors)")


def load_architecture() -> dict:
    return json.loads(ARCHITECTURE.read_text())


# --------------------------------------------------------------------------
# Toolchain and the random network
# --------------------------------------------------------------------------


def check_toolchain(coreml: bool = True, onnx: bool = False) -> None:
    import demucs
    import torch

    pins = {"torch": "2.6.0", "demucs": "4.0.1"}
    found = {"torch": torch.__version__.split("+")[0], "demucs": demucs.__version__}
    if coreml:
        import coremltools

        pins["coremltools"] = TOOLCHAIN["coremltools"]
        found["coremltools"] = coremltools.__version__
    if onnx:
        import onnx as onnx_module

        pins["onnx"] = ONNX_TOOLCHAIN["onnx"]
        found["onnx"] = onnx_module.__version__
    if found != pins:
        raise SystemExit(f"make_template.py is pinned to {pins}, found {found}. A different toolchain can change "
                         "the template and the mapping; update the pins only together with a new template.")


def build_random_model(arch: dict):
    """HTDemucs from its architecture arguments with seeded noise in every weight; returns (model, state)."""
    import numpy as np
    import torch
    from demucs.htdemucs import HTDemucs

    kwargs = {k: fractions.Fraction(*v["fraction"]) if isinstance(v, dict) and "fraction" in v else v
              for k, v in arch["kwargs"].items()}
    model = HTDemucs(**kwargs)
    model.eval()
    sd = model.state_dict()
    keys = [s["key"] for s in arch["state"]]
    if list(sd) != keys:
        raise SystemExit("HTDemucs built from the stored arguments does not have the checkpoint's state keys")
    for s in arch["state"]:
        if list(sd[s["key"]].shape) != s["shape"]:
            raise SystemExit(f"{s['key']}: shape {list(sd[s['key']].shape)}, the checkpoint has {s['shape']}")

    # float32 noise (not float16-exact), so a folded op shows its exact order when the mapping is matched.
    g = torch.Generator().manual_seed(SEED)
    with torch.no_grad():
        for v in sd.values():
            v.copy_(torch.randn(v.shape, generator=g) * 0.05 + 0.01)
    state = {k: v.detach().float().numpy().copy() for k, v in model.state_dict().items()}
    return model, state


# --------------------------------------------------------------------------
# Making an export reproducible
# --------------------------------------------------------------------------


def normalize_package(pkg: Path) -> None:
    """Fix the fields that change on every export: item ids in Manifest.json, the conversion date, map order."""
    from coremltools.proto import Model_pb2

    manifest = pkg / "Manifest.json"
    info = json.loads(manifest.read_text())
    ids = {item_id: str(uuid.uuid5(uuid.NAMESPACE_URL, "stem-splitter-template:" + item["path"])).upper()
           for item_id, item in info["itemInfoEntries"].items()}
    info["itemInfoEntries"] = {ids[k]: v for k, v in sorted(info["itemInfoEntries"].items(), key=lambda kv: kv[1]["path"])}
    info["rootModelIdentifier"] = ids[info["rootModelIdentifier"]]
    manifest.write_text(json.dumps(info, indent=4) + "\n")

    mlmodel = pkg / "Data" / "com.apple.CoreML" / "model.mlmodel"
    m = Model_pb2.Model()
    m.ParseFromString(mlmodel.read_bytes())
    key = "com.github.apple.coremltools.conversion_date"
    if key in m.description.metadata.userDefined:
        m.description.metadata.userDefined[key] = CONVERSION_DATE
    mlmodel.write_bytes(m.SerializeToString(deterministic=True))


def write_zip(directory: Path, archive: Path) -> None:
    """The package as one top-level folder of the same name: sorted entries, fixed times, deflated (weights are zero)."""
    tmp = archive.with_name(f"{archive.name}.{uuid.uuid4().hex}.tmp")
    try:
        with zipfile.ZipFile(tmp, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for p in sorted(directory.rglob("*")):
                if not p.is_file():
                    continue
                info = zipfile.ZipInfo(f"{directory.name}/{p.relative_to(directory).as_posix()}", date_time=ZIP_TIME)
                info.external_attr = 0o644 << 16
                info.compress_type = zipfile.ZIP_DEFLATED
                with p.open("rb") as src, z.open(info, "w", force_zip64=True) as dst:
                    shutil.copyfileobj(src, dst, 1 << 20)
        os.replace(tmp, archive)
    finally:
        if tmp.exists():
            tmp.unlink()


# --------------------------------------------------------------------------
# The mapping (from docs/model-template-spike.md, section 2)
# --------------------------------------------------------------------------

WEIGHT_BIN = "Data/com.apple.CoreML/weights/weight.bin"
MODEL_MLMODEL = "Data/com.apple.CoreML/model.mlmodel"


def strided(shape, strides, base) -> dict:
    return {"shape": [int(s) for s in shape], "strides": [int(s) for s in strides], "base": int(base)}


def find_mapping(pkg: Path, state: dict) -> tuple[list[dict], list[dict]]:
    """Match every weight.bin blob and every inline float constant of ``pkg`` to the random state it came from."""
    import numpy as np
    from coremltools.proto import Model_pb2

    import mlblobs

    blobs = mlblobs.blobs(pkg)
    mlmodel, weight_bin = mlblobs.package_paths(pkg)
    wb, mm = weight_bin.read_bytes(), mlmodel.read_bytes()
    flat = {k: v.reshape(-1) for k, v in state.items()}
    raw = {k: v.tobytes() for k, v in flat.items()}

    def locate(values):
        """(key, element offset) of a contiguous run of state values equal to ``values``, else None."""
        b = values.astype(np.float32).tobytes()
        hits = [(k, r.find(b)) for k, r in raw.items() if len(b) <= len(r) and r.find(b) >= 0]
        hits = [(k, off // 4) for k, off in hits if off % 4 == 0]
        if len(hits) > 1:
            raise SystemExit(f"a blob matches more than one tensor: {hits}")
        return hits[0] if hits else None

    regions, constants = [], []
    for bl in blobs:
        a = bl.array(wb)
        entry = {"file": WEIGHT_BIN, "op": bl.op, "offset": bl.data_offset, "count": int(a.size), "shape": list(a.shape)}
        if bl.dtype != 2:
            constants.append({**entry, "dtype_id": bl.dtype, "sha256": sha(a.tobytes())})
            continue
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
        constants.append({**entry, "sha256": sha(a.tobytes())})

    # Inline float constants: coremltools keeps a tensor under 10 elements in model.mlmodel, as packed float32.
    m = Model_pb2.Model()
    m.ParseFromString(mm)
    for name, vals in inline_floats(m):
        hit = locate(np.asarray(vals, dtype=np.float32)) if len(vals) >= 2 else None
        if not hit:
            continue
        b = np.asarray(vals, dtype=np.float32).tobytes()
        pos = mm.find(b)
        if pos < 0 or mm.find(b, pos + 1) >= 0:
            raise SystemExit(f"{name}: its packed floats are not in model.mlmodel exactly once")
        k, off = hit
        regions.append({"file": MODEL_MLMODEL, "op": name, "offset": pos, "count": len(vals), "shape": [len(vals)],
                        "key": k, "gather": strided((len(vals),), (1,), off), "ops": []})
    return regions, constants


def match_folded(a, flat):
    """The one folded pattern htdemucs shows: freq_emb, ``0.2 * (10 * W).t()`` expanded over time.

    Tries the op orders coremltools could have used and keeps the one that reproduces the blob bit for bit.
    """
    import numpy as np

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


def zeroed_files(pkg: Path, regions: list[dict]) -> dict[str, bytes]:
    """The package's model.mlmodel and weight.bin with every mapped region zeroed."""
    files = {rel: bytearray(pkg.joinpath(*rel.split("/")).read_bytes()) for rel in (MODEL_MLMODEL, WEIGHT_BIN)}
    for r in regions:
        files[r["file"]][r["offset"]: r["offset"] + 4 * r["count"]] = bytes(4 * r["count"])
    return {k: bytes(v) for k, v in files.items()}


# --------------------------------------------------------------------------
# One target
# --------------------------------------------------------------------------


def make_target(arch: dict, model, state: dict, macos: int, out: Path) -> dict:
    import numpy as np
    import torch

    import export_native_model as ex
    import fill_template

    name = ex.package_name(arch["model"], macos)
    rng = np.random.default_rng(0)
    x = torch.from_numpy((rng.standard_normal((1, 2, ex.SEG)) * 0.5).astype(np.float32))
    with torch.inference_mode():
        spec = ex.spec_of(model, x)

    work = Path(tempfile.mkdtemp(prefix=f"template-{macos}-", dir=out))
    try:
        rand_pkg = work / name
        ex.export_coreml(ex.NetOnly(model), x, spec, rand_pkg, macos)
        normalize_package(rand_pkg)

        regions, constants = find_mapping(rand_pkg, state)
        storage_of = {s["key"]: s["storage"] for s in arch["state"]}
        for r in regions:
            r["storage"] = storage_of[r["key"]]
            r["source_dtype"] = "float16"
            r["dtype"] = "float32"
            r["kind"] = region_kind(r, prod(storage_shape(arch, r["key"])))
        covered = {r["key"] for r in regions}
        missing = sorted(set(state) - covered)
        if missing:
            raise SystemExit(f"macOS {macos}: {len(missing)} tensors have no region (a new conversion pattern?): {missing[:8]}")

        for rel, data in zeroed_files(rand_pkg, regions).items():
            rand_pkg.joinpath(*rel.split("/")).write_bytes(data)
        archive = out / f"{name}.zip"
        write_zip(rand_pkg, archive)
        template_tree = fill_template.tree_sha256(rand_pkg)
    finally:
        shutil.rmtree(work, ignore_errors=True)

    mapping = {
        "format": 1,
        "model": arch["model"],
        "package": name,
        "macos": macos,
        "toolchain": TOOLCHAIN,
        "checkpoint": {k: arch["checkpoint"][k] for k in ("name", "sha256", "size")},
        "template": {"name": archive.name, "sha256": sha_file(archive), "size": archive.stat().st_size},
        "regions": regions,
    }
    mapping_path = out / f"{name}.mapping.json"
    mapping_path.write_text(json.dumps(mapping, indent=1) + "\n")
    return {
        "macos": macos, "package": name, "template": archive.name, "mapping": mapping_path.name,
        "template_tree_sha256": template_tree,
        "regions": len(regions), "template_constants": len(constants),
        "keys_covered": len(covered), "keys_total": len(state),
        "by_kind": {kind: sum(1 for r in regions if r["kind"] == kind) for kind in ("identity", "slice", "fold", "inline")},
    }


def region_kind(r: dict, source_count: int) -> str:
    """The four kinds the filler knows (docs/model-template-spike.md, section 2); the filler checks each kind's shape."""
    if r["ops"]:
        return "fold"  # freq_emb: a strided gather, then float32 multiplies
    if r["file"] == MODEL_MLMODEL:
        return "inline"  # under 10 values, packed float32 inside model.mlmodel
    if r["gather"]["base"] == 0 and r["count"] == source_count:
        return "identity"
    return "slice"  # a contiguous part of one tensor (cross-attention q and kv)


def prod(xs) -> int:
    n = 1
    for x in xs:
        n *= x
    return n


def storage_shape(arch: dict, key: str) -> list[int]:
    return next(s["shape"] for s in arch["state"] if s["key"] == key)


# --------------------------------------------------------------------------
# The ONNX target (W2; docs/onnx-engine-spike.md, "Option 3")
# --------------------------------------------------------------------------

# The fold orders torch.onnx's constant folding could have used; the one that reproduces the initializer bit for bit is
# kept. freq_emb is ``0.2 * (10 * W).t()``: ScaledEmbedding's scale, then HTDemucs' freq_emb_scale.
FOLD_CHAINS = ([10.0, 0.2], [0.2, 10.0], [2.0], [10.0], [0.2])


def onnx_initializers(pkg: Path, graph: str, weights: str):
    """(name, data type, dims, byte offset, byte length) of every initializer; all must live in the one weights file."""
    import onnx

    proto = onnx.load(str(pkg / graph), load_external_data=False)
    out = []
    for init in proto.graph.initializer:
        info = {e.key: e.value for e in init.external_data}
        if init.data_location != onnx.TensorProto.EXTERNAL or info.get("location") != weights:
            raise SystemExit(f"initializer {init.name} is not in {weights}; the export must put every initializer there")
        out.append((init.name, init.data_type, list(init.dims), int(info["offset"]), int(info["length"])))
    return out


def find_onnx_mapping(pkg: Path, graph: str, weights: str, state: dict) -> tuple[list[dict], list[dict]]:
    """Match every float initializer of the ONNX package to the random state it came from.

    A whole tensor or a contiguous part of one (``locate``), a tensor stored transposed (the ``MatMul`` weights of linear
    layers, and the matching parts of ``in_proj_weight``), or a tensor times constants (``freq_emb``). Anything else is
    a constant of the template and keeps its bytes.
    """
    import numpy as np
    import onnx

    data = (pkg / weights).read_bytes()
    flat = {k: v.reshape(-1) for k, v in state.items()}
    raw = {k: v.tobytes() for k, v in flat.items()}
    whole = {b: k for k, b in raw.items()}

    def locate(values):
        """(key, element offset) of a contiguous run of state values equal to ``values``, else None."""
        b = np.ascontiguousarray(values, dtype=np.float32).tobytes()
        if b in whole:
            return whole[b], 0
        hits = [(k, r.find(b)) for k, r in raw.items() if len(b) <= len(r) and r.find(b) >= 0]
        hits = [(k, off // 4) for k, off in hits if off % 4 == 0]
        if len(hits) > 1:
            raise SystemExit(f"an initializer matches more than one tensor: {hits}")
        return hits[0] if hits else None

    def transposed(sq):
        # dest[i, j] = src[base + i + j * rows]: the source holds the transpose, row after row.
        return {"shape": [int(s) for s in sq.shape], "strides": [1, int(sq.shape[0])]}

    regions, constants = [], []
    for name, dtype, dims, offset, length in onnx_initializers(pkg, graph, weights):
        entry = {"file": weights, "op": name, "offset": offset, "count": length // 4, "shape": dims}
        if dtype != onnx.TensorProto.FLOAT:
            constants.append({**entry, "count": None, "dtype_id": dtype, "length": length,
                              "sha256": sha(data[offset:offset + length])})
            continue
        a = np.frombuffer(data, dtype="<f4", count=length // 4, offset=offset)
        # Size-1 axes do not change row-major order, so the gather is found on the squeezed array.
        sq = a.reshape(dims).squeeze() if a.size > 1 else a
        hit = locate(a) if a.size >= 2 else None
        if hit:
            k, off = hit
            entry.update(key=k, gather=strided((a.size,), (1,), off), ops=[])
            regions.append(entry)
            continue
        if sq.ndim == 2:
            hit = locate(sq.T)
            if hit:
                k, off = hit
                g = transposed(sq)
                entry.update(key=k, gather=strided(g["shape"], g["strides"], off), ops=[])
                regions.append(entry)
                continue
        folded = match_folded_onnx(sq, flat)
        if folded:
            entry.update(folded)
            regions.append(entry)
            continue
        constants.append({**entry, "sha256": sha(a.tobytes())})
    return regions, constants


def match_folded_onnx(sq, flat):
    """A whole tensor, straight or transposed, times the constants of one ``FOLD_CHAINS`` order; None when none fits."""
    import numpy as np

    if sq.ndim not in (1, 2) or sq.size < 2:
        return None
    found = []
    for k, w in flat.items():
        if w.size != sq.size:
            continue
        views = [("straight", w.reshape(sq.shape))]
        if sq.ndim == 2:
            views.append(("transposed", w.reshape(sq.shape[1], sq.shape[0]).T))
        for how, view in views:
            for chain in FOLD_CHAINS:
                v = view.astype(np.float32)
                for c in chain:
                    v = (v * np.float32(c)).astype(np.float32)
                if np.array_equal(v, sq):
                    if how == "straight":
                        g = strided((sq.size,), (1,), 0)
                    else:
                        g = strided(sq.shape, (1, sq.shape[0]), 0)
                    found.append({"key": k, "gather": g, "ops": [["mul", c] for c in chain]})
    if len(found) > 1:
        raise SystemExit(f"an initializer matches more than one folded tensor: {[(f['key'], f['ops']) for f in found]}")
    return found[0] if found else None


def onnx_region_kind(r: dict, source_count: int) -> str:
    """The filler's kinds for a region of the ONNX weights file; ``transpose`` is a strided gather with no multiplies."""
    g = r["gather"]
    if r["ops"]:
        return "fold"
    if len(g["shape"]) == 1 and g["strides"] == [1]:
        return "identity" if g["base"] == 0 and r["count"] == source_count else "slice"
    return "transpose"


def zeroed_onnx_weights(pkg: Path, weights: str, regions: list[dict]) -> bytes:
    """The package's weights file with every mapped region zeroed."""
    data = bytearray((pkg / weights).read_bytes())
    end = -1
    for r in sorted(regions, key=lambda r: r["offset"]):
        if r["offset"] < end:
            raise SystemExit(f"region {r['op']} overlaps the one before it")
        end = r["offset"] + 4 * r["count"]
        data[r["offset"]: end] = bytes(4 * r["count"])
    return bytes(data)


def make_onnx_target(arch: dict, model, state: dict, out: Path) -> dict:
    import numpy as np
    import torch

    import export_native_model as ex
    import fill_template

    name = ex.onnx_package_name(arch["model"])
    graph, weights = ex.onnx_package_files(arch["model"])
    rng = np.random.default_rng(0)
    x = torch.from_numpy((rng.standard_normal((1, 2, ex.SEG)) * 0.5).astype(np.float32))
    with torch.inference_mode():
        spec = ex.spec_of(model, x)

    work = Path(tempfile.mkdtemp(prefix="template-onnx-", dir=out))
    try:
        pkg = work / name
        ex.export_onnx_package(ex.NetOnly(model), x, spec, pkg, arch["model"])
        regions, constants = find_onnx_mapping(pkg, graph, weights, state)
        storage_of = {s["key"]: s["storage"] for s in arch["state"]}
        for r in regions:
            r["storage"] = storage_of[r["key"]]
            r["source_dtype"] = "float16"
            r["dtype"] = "float32"
            r["kind"] = onnx_region_kind(r, prod(storage_shape(arch, r["key"])))
        covered = {r["key"] for r in regions}
        missing = sorted(set(state) - covered)
        if missing:
            raise SystemExit(f"onnx: {len(missing)} tensors have no region (a new export pattern?): {missing[:8]}")
        float_constants = [c for c in constants if c.get("dtype_id") is None]
        if float_constants:
            # Not an error (a constant the graph needs keeps its bytes), but every one is reported for review.
            print(f"onnx: {len(float_constants)} float initializers not from the weights: "
                  + ", ".join(f"{c['op']} {c['shape']}" for c in float_constants[:8]))

        (pkg / weights).write_bytes(zeroed_onnx_weights(pkg, weights, regions))
        archive = out / f"{name}.zip"
        write_zip(pkg, archive)
        template_tree = fill_template.tree_sha256(pkg)
    finally:
        shutil.rmtree(work, ignore_errors=True)

    mapping = {
        "format": 1,
        "model": arch["model"],
        "package": name,
        "engine": "onnx",
        "toolchain": ONNX_TOOLCHAIN,
        "checkpoint": {k: arch["checkpoint"][k] for k in ("name", "sha256", "size")},
        "template": {"name": archive.name, "sha256": sha_file(archive), "size": archive.stat().st_size},
        "regions": regions,
    }
    mapping_path = out / f"{name}.mapping.json"
    mapping_path.write_text(json.dumps(mapping, indent=1) + "\n")
    return {
        "target": "onnx", "package": name, "template": archive.name, "mapping": mapping_path.name,
        "files": [graph, weights], "template_tree_sha256": template_tree,
        "regions": len(regions), "template_constants": len(constants),
        "keys_covered": len(covered), "keys_total": len(state),
        "by_kind": {kind: sum(1 for r in regions if r["kind"] == kind) for kind in ("identity", "slice", "transpose", "fold")},
    }


def check_real_onnx(real_pkg: Path, out: Path, report: dict) -> bool:
    """The real export's graph equals the template's, and its weights with the mapped regions zeroed do too."""
    import fill_template

    graph, weights = report["files"]
    mapping = json.loads((out / report["mapping"]).read_text())
    with tempfile.TemporaryDirectory(dir=out) as tmp:
        template_pkg = fill_template.extract(out / report["template"], Path(tmp), report["package"])
        same_graph = (template_pkg / graph).read_bytes() == (real_pkg / graph).read_bytes()
        same_weights = zeroed_onnx_weights(real_pkg, weights, mapping["regions"]) == (template_pkg / weights).read_bytes()
    if not same_graph:
        print(f"onnx: the real export's {graph} differs from the template's", file=sys.stderr)
    return same_graph and same_weights


def compare_onnx(real_pkg: Path, checkpoint: Path, out: Path, report: dict) -> dict:
    """Fill the template with the reference filler and compare it with the real export (bytes, ONNX Runtime output)."""
    import numpy as np
    import onnxruntime as ort

    import fill_template

    graph, weights = report["files"]
    mapping = json.loads((out / report["mapping"]).read_text())
    with tempfile.TemporaryDirectory(dir=out) as tmp:
        filled = fill_template.fill(out / report["template"], mapping, checkpoint, Path(tmp))
        fw = (filled / weights).read_bytes()
        rng = np.random.default_rng(7)
        inputs = {"mix": (rng.standard_normal((1, 2, 343980)) * 0.3).astype(np.float32),
                  "spec": (rng.standard_normal((1, 4, 2048, 336)) * 0.3).astype(np.float32)}
        so = ort.SessionOptions()
        yf = ort.InferenceSession(str(filled / graph), so, providers=["CPUExecutionProvider"]).run(None, inputs)
        yr = ort.InferenceSession(str(real_pkg / graph), so, providers=["CPUExecutionProvider"]).run(None, inputs)
        return {
            "weights_identical": fw == (real_pkg / weights).read_bytes(),
            "weights_sha256": sha(fw),
            "graph_identical": (filled / graph).read_bytes() == (real_pkg / graph).read_bytes(),
            "cpu_outputs_bit_identical": all(np.array_equal(a, b) for a, b in zip(yf, yr)),
            "tree_sha256": fill_template.tree_sha256(filled),
        }


# --------------------------------------------------------------------------
# The gate
# --------------------------------------------------------------------------


def check_real(real_pkg: Path, out: Path, report: dict) -> bool:
    """The real export's weight.bin with the mapped regions zeroed equals the template's."""
    import fill_template

    mapping = json.loads((out / report["mapping"]).read_text())
    with tempfile.TemporaryDirectory(dir=out) as tmp:
        template_pkg = fill_template.extract(out / report["template"], Path(tmp), report["package"])
        template_wb = template_pkg.joinpath(*WEIGHT_BIN.split("/")).read_bytes()
    return zeroed_files(real_pkg, mapping["regions"])[WEIGHT_BIN] == template_wb


def compare(real_pkg: Path, checkpoint: Path, out: Path, report: dict) -> dict:
    """Fill the template with the reference filler and compare it with the real export (bytes, program, GPU output)."""
    import coremltools as ct
    import numpy as np
    from coremltools.proto import Model_pb2

    import fill_template

    mapping = json.loads((out / report["mapping"]).read_text())
    with tempfile.TemporaryDirectory(dir=out) as tmp:
        filled = fill_template.fill(out / report["template"], mapping, checkpoint, Path(tmp))
        fw = filled.joinpath(*WEIGHT_BIN.split("/")).read_bytes()
        rw = real_pkg.joinpath(*WEIGHT_BIN.split("/")).read_bytes()
        a, b = Model_pb2.Model(), Model_pb2.Model()
        a.ParseFromString(filled.joinpath(*MODEL_MLMODEL.split("/")).read_bytes())
        b.ParseFromString(real_pkg.joinpath(*MODEL_MLMODEL.split("/")).read_bytes())
        key = "com.github.apple.coremltools.conversion_date"
        b.description.metadata.userDefined[key] = a.description.metadata.userDefined[key]

        rng = np.random.default_rng(7)
        inputs = {"mix": (rng.standard_normal((1, 2, 343980)) * 0.3).astype(np.float32),
                  "spec": (rng.standard_normal((1, 4, 2048, 336)) * 0.3).astype(np.float32)}
        yf = ct.models.MLModel(str(filled), compute_units=ct.ComputeUnit.CPU_AND_GPU).predict(inputs)
        yr = ct.models.MLModel(str(real_pkg), compute_units=ct.ComputeUnit.CPU_AND_GPU).predict(inputs)
        return {
            "weight_bin_identical": fw == rw,
            "weight_bin_sha256": sha(fw),
            "program_equal": a == b,
            "gpu_outputs_bit_identical": all(np.array_equal(yf[k], yr[k]) for k in ("spec_out", "wave_out")),
            "tree_sha256": fill_template.tree_sha256(filled),
        }


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    p.add_argument("--out", type=Path, help="folder for the templates, mappings, templates.json and SHA256SUMS")
    p.add_argument("--target", action="append", choices=TARGETS,
                   help="a target to build (repeatable); default: all of " + ", ".join(TARGETS))
    p.add_argument("--macos", type=int, nargs="+", choices=(15, 14),
                   help="shorthand for --target macos<N>: only these Core ML targets")
    p.add_argument("--real", type=Path, action="append", default=[],
                   help="a folder holding a real export of a target (repeat per target), for the structural check")
    p.add_argument("--compare", action="store_true", help="with --real: fill from the checkpoint and compare")
    p.add_argument("--checkpoint", type=Path, help="Meta's htdemucs checkpoint (for --compare and --record-architecture)")
    p.add_argument("--record-architecture", type=Path, metavar="CHECKPOINT",
                   help="rewrite htdemucs_architecture.json from this checkpoint's pickle and stop")
    a = p.parse_args()
    sys.path.insert(0, str(HERE))

    if a.record_architecture:
        record_architecture(a.record_architecture)
        return 0
    if a.out is None:
        p.error("--out is required")
    if a.compare and not a.real:
        p.error("--compare needs --real")
    targets = list(dict.fromkeys(a.target or ([f"macos{m}" for m in a.macos] if a.macos else TARGETS)))
    # Core ML first, so the ONNX export runs after them on the same random network (it leaves the weights alone).
    targets.sort(key=TARGETS.index)
    coreml = any(t.startswith("macos") for t in targets)
    check_toolchain(coreml=coreml, onnx="onnx" in targets)
    arch = load_architecture()
    checkpoint = a.checkpoint or next((c for c in CHECKPOINT_CANDIDATES if c.exists()), None)
    if a.compare:
        if checkpoint is None or not checkpoint.exists():
            p.error("--compare needs the checkpoint (--checkpoint)")
        if sha_file(checkpoint) != arch["checkpoint"]["sha256"]:
            raise SystemExit(f"{checkpoint} is not the pinned checkpoint {arch['checkpoint']['sha256']}")

    import export_native_model as ex

    a.out.mkdir(parents=True, exist_ok=True)
    model, state = build_random_model(arch)
    model = ex.patch_for_export(model)
    reports, ok = [], True
    for target in targets:
        if target == "onnx":
            report = make_onnx_target(arch, model, state, a.out)
        else:
            report = make_target(arch, model, state, int(target[len("macos"):]), a.out)
            report["target"] = target
        real = next((r / report["package"] for r in a.real if (r / report["package"]).is_dir()), None)
        if a.real:
            if real is None:
                raise SystemExit(f"none of the --real folders holds {report['package']}")
            if target == "onnx":
                report["real_zeroed_equals_template"] = check_real_onnx(real, a.out, report)
                ok &= report["real_zeroed_equals_template"]
                if a.compare:
                    report["compare"] = compare_onnx(real, checkpoint, a.out, report)
                    ok &= all(report["compare"][k] for k in ("weights_identical", "graph_identical", "cpu_outputs_bit_identical"))
            else:
                report["real_weight_bin_zeroed_equals_template"] = check_real(real, a.out, report)
                ok &= report["real_weight_bin_zeroed_equals_template"]
                if a.compare:
                    report["compare"] = compare(real, checkpoint, a.out, report)
                    ok &= all(report["compare"][k] for k in ("weight_bin_identical", "program_equal", "gpu_outputs_bit_identical"))
        reports.append(report)
        print(json.dumps(report, indent=2))

    files = {}
    for report in reports:
        for name in (report["template"], report["mapping"]):
            files[name] = {"sha256": sha_file(a.out / name), "size": (a.out / name).stat().st_size}
    toolchain = {**(TOOLCHAIN if coreml else {}), **(ONNX_TOOLCHAIN if "onnx" in targets else {})}
    summary = {
        "toolchain": toolchain,
        "checkpoint": arch["checkpoint"],
        "files": files,
        "packages": {r["package"]: {"target": r["target"], **({"macos": r["macos"]} if "macos" in r else {}),
                                    "template": r["template"], "mapping": r["mapping"],
                                    "tree_sha256": r.get("compare", {}).get("tree_sha256")} for r in reports},
    }
    (a.out / "templates.json").write_text(json.dumps(summary, indent=2) + "\n")
    (a.out / "SHA256SUMS").write_text("".join(f"{v['sha256']}  {k}\n" for k, v in sorted(files.items())))
    if not ok:
        print("GATE FAILED: see the report above; do not pin these templates.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
