#!/usr/bin/env python
"""Fill a weightless model template from a checkpoint, with nothing but its mapping (the reference filler).

No torch, no coremltools, no pickle: the checkpoint is a zip, and the mapping names each tensor by its storage entry
(``archive/data/N``, float16, little-endian, contiguous), which the checkpoint's SHA-256 pins. This is the algorithm
the app's ``TemplateFiller`` (``native/src/StemSplitter.Core/Models/``) runs; the golden files under
``native/golden/model-template/`` are made with it, and ``make_template.py --compare`` uses it to check a template
against a real export.

    .venv/bin/python -I scripts/fill_template.py TEMPLATE.zip MAPPING.json CHECKPOINT.th OUT_DIR

writes ``OUT_DIR/<package>`` and prints its tree hash (the model store's ``tree_sha256``).

The mapping (format 1) is JSON::

    {"format": 1, "package": "htdemucs.net.mlpackage",
     "checkpoint": {"name": ..., "sha256": ..., "size": ...},
     "template": {"name": ..., "sha256": ..., "size": ...},          # optional; checked when present
     "regions": [{"kind": "identity",                                 # identity, slice, transpose, fold or inline
                  "file": "Data/com.apple.CoreML/weights/weight.bin",  # path inside the package, "/" separators
                  "offset": 1234, "count": 512,                        # byte offset, float32 values written
                  "storage": "archive/data/17", "source_dtype": "float16", "dtype": "float32",
                  "gather": {"shape": [512], "strides": [1], "base": 0},
                  "ops": [["mul", 10.0], ["mul", 0.2]]}, ...]}         # optional extra keys: key, op, shape

``dest[i0, i1, ...] = src[base + sum(ik * strides[k])]`` in row-major order of ``shape``, widened from float16 to
float32 exactly, then multiplied by each ``mul`` factor in order, in float32. The template bytes of every region must
be zero before the fill. The kinds: ``identity`` (a whole tensor, contiguous), ``slice`` (a contiguous part of one),
``inline`` (a contiguous tensor written inside ``model.mlmodel``) take a one-axis gather with stride 1 and no ops;
``transpose`` (a tensor or part of one stored transposed: the ``MatMul`` weights of the ONNX export) is any other
gather with no ops; ``fold`` (``freq_emb``) is any gather with at least one op. The template may be any package: a
Core ML ``.mlpackage``, or the ONNX folder (``htdemucs.net.onnx`` plus ``htdemucs.net.weights``, whose regions are
byte ranges of the weights file).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import sys
import zipfile
from pathlib import Path, PurePosixPath

import numpy as np


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def tree_sha256(path: Path) -> str:
    """The model store's tree hash: every file in sorted path order, its relative posix path then its bytes."""
    h = hashlib.sha256()
    for p in sorted(path.rglob("*")):
        if p.is_file():
            h.update(p.relative_to(path).as_posix().encode())
            h.update(p.read_bytes())
    return h.hexdigest()


def gather(src: np.ndarray, g: dict) -> np.ndarray:
    """dest[i0, i1, ...] = src[base + sum(ik * strides[k])], in row-major order of dest."""
    idx = np.full(g["shape"], g["base"], dtype=np.int64)
    for axis, (n, s) in enumerate(zip(g["shape"], g["strides"])):
        if s:
            shape = [1] * len(g["shape"])
            shape[axis] = n
            idx += (np.arange(n, dtype=np.int64) * s).reshape(shape)
    return src[idx.reshape(-1)]


def check_kind(r: dict, source_count: int) -> None:
    g = r["gather"]
    contiguous = len(g["shape"]) == 1 and g["strides"] == [1]
    ok = {"identity": contiguous and not r["ops"] and g["base"] == 0 and r["count"] == source_count,
          "slice": contiguous and not r["ops"],
          "inline": contiguous and not r["ops"],
          "transpose": not contiguous and not r["ops"],
          "fold": bool(r["ops"])}.get(r["kind"], False)
    if not ok:
        raise ValueError(f"region at {r['offset']} of {r['file']} does not have the shape of a {r['kind']!r} region")


def region_values(src: np.ndarray, r: dict) -> bytes:
    v = gather(src, r["gather"])
    for op, s in r["ops"]:
        if op != "mul":
            raise ValueError(f"unknown op {op!r}")
        v = v * np.float32(s)  # float32 arithmetic, in the order coremltools folded it
    b = v.astype("<f4").tobytes()
    if len(b) != 4 * r["count"]:
        raise ValueError(f"region at {r['offset']} of {r['file']}: gather gives {len(b) // 4} values, count is {r['count']}")
    return b


def extract(template: Path, out: Path, package: str) -> Path:
    """Unpack the template zip (one top-level folder named like the package) into ``out``; returns the package."""
    target = out / package
    if target.exists():
        shutil.rmtree(target)
    out.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(template) as z:
        for info in z.infolist():
            name = PurePosixPath(info.filename)
            if name.is_absolute() or ".." in name.parts or name.parts[0] != package:
                raise ValueError(f"template entry {info.filename!r} is not inside {package}/")
            dest = out.joinpath(*name.parts)
            if info.is_dir():
                dest.mkdir(parents=True, exist_ok=True)
                continue
            dest.parent.mkdir(parents=True, exist_ok=True)
            with z.open(info) as src, dest.open("wb") as dst:
                shutil.copyfileobj(src, dst, 1 << 20)
    return target


def fill(template: Path, mapping: dict, checkpoint: Path, out: Path) -> Path:
    """Fill ``template`` (a zip) into ``out/<package>`` and return the package path."""
    ck = mapping["checkpoint"]
    if checkpoint.stat().st_size != ck["size"] or sha256_file(checkpoint) != ck["sha256"]:
        raise SystemExit(f"{checkpoint} is not the checkpoint the mapping was made for ({ck['name']}, {ck['sha256'][:12]}...)")
    if "template" in mapping and sha256_file(template) != mapping["template"]["sha256"]:
        raise SystemExit(f"{template} is not the template the mapping was made for ({mapping['template']['sha256'][:12]}...)")
    package = extract(template, out, mapping["package"])

    by_file: dict[str, list[dict]] = {}
    for r in mapping["regions"]:
        by_file.setdefault(r["file"], []).append(r)
    cache: dict[str, np.ndarray] = {}
    with zipfile.ZipFile(checkpoint) as z:
        for rel, regions in by_file.items():
            path = package.joinpath(*PurePosixPath(rel).parts)
            data = bytearray(path.read_bytes())
            for r in regions:
                if r.get("source_dtype", "float16") != "float16" or r.get("dtype", "float32") != "float32":
                    raise ValueError(f"region at {r['offset']} of {rel}: only float16 to float32 is supported")
                if r["storage"] not in cache:
                    cache[r["storage"]] = np.frombuffer(z.read(r["storage"]), dtype="<f2").astype(np.float32)
                check_kind(r, cache[r["storage"]].size)
                b = region_values(cache[r["storage"]], r)
                lo, hi = r["offset"], r["offset"] + len(b)
                if hi > len(data) or data[lo:hi] != bytes(len(b)):
                    raise ValueError(f"region at {lo} of {rel} is outside the file or not zero in the template")
                data[lo:hi] = b
            path.write_bytes(data)
    return package


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    p.add_argument("template", type=Path, help="the template zip")
    p.add_argument("mapping", type=Path)
    p.add_argument("checkpoint", type=Path)
    p.add_argument("out", type=Path, help="folder to write the filled package into")
    a = p.parse_args()
    package = fill(a.template, json.loads(a.mapping.read_text()), a.checkpoint, a.out)
    print(json.dumps({"package": str(package), "tree_sha256": tree_sha256(package)}, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
