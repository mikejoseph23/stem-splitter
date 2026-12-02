#!/usr/bin/env python
"""Spike: fill the weightless template from the official ``.th`` with nothing but the mapping.

No torch, no coremltools, no pickle: the checkpoint is a zip, and the mapping names each tensor by its storage entry
(``archive/data/N``, float16, little-endian, contiguous), which the checkpoint's SHA-256 pins. This is the algorithm
the C# filler would run.

    python -I native/spikes/model-template/fill_template.py TEMPLATE MAPPING CHECKPOINT OUT

then, with the export venv, ``--compare REAL`` checks the result against a real export (see the spike doc).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import sys
import zipfile
from pathlib import Path

import numpy as np


def gather(src: np.ndarray, g: dict) -> np.ndarray:
    """dest[i0, i1, ...] = src[base + sum(ik * strides[k])], in row-major order of dest."""
    idx = np.full(g["shape"], g["base"], dtype=np.int64)
    for axis, (n, s) in enumerate(zip(g["shape"], g["strides"])):
        if s:
            shape = [1] * len(g["shape"])
            shape[axis] = n
            idx += (np.arange(n, dtype=np.int64) * s).reshape(shape)
    return src[idx.reshape(-1)]


def fill(template: Path, mapping: dict, checkpoint: Path, out: Path) -> None:
    digest = hashlib.sha256(checkpoint.read_bytes()).hexdigest()
    if digest != mapping["checkpoint"]["sha256"]:
        raise SystemExit(f"checkpoint SHA-256 {digest} is not the mapped one")
    if out.exists():
        shutil.rmtree(out)
    shutil.copytree(template, out)
    base = out / "Data" / "com.apple.CoreML"
    files = {"weight.bin": bytearray((base / "weights" / "weight.bin").read_bytes()),
             "model.mlmodel": bytearray((base / "model.mlmodel").read_bytes())}
    cache: dict[str, np.ndarray] = {}
    with zipfile.ZipFile(checkpoint) as z:
        for r in mapping["regions"]:
            if r["storage"] not in cache:
                cache[r["storage"]] = np.frombuffer(z.read(r["storage"]), dtype="<f2").astype(np.float32)
            v = gather(cache[r["storage"]], r["gather"])
            for op, s in r["ops"]:
                assert op == "mul"
                v = v * np.float32(s)  # float32 arithmetic, in the order coremltools folded it
            b = v.astype("<f4").tobytes()
            assert len(b) == 4 * r["count"]
            target = files[r["file"]]
            assert target[r["offset"]: r["offset"] + len(b)] == bytes(len(b)), f"{r['op']}: template region not zero"
            target[r["offset"]: r["offset"] + len(b)] = b
    (base / "weights" / "weight.bin").write_bytes(files["weight.bin"])
    (base / "model.mlmodel").write_bytes(files["model.mlmodel"])


def compare(filled: Path, real: Path) -> dict:
    """weight.bin byte for byte; model.mlmodel as a program (protobuf equality), then byte for byte after both are
    re-serialized deterministically with the one per-export field (conversion date) set to the template's."""
    from coremltools.proto import Model_pb2

    def paths(p):
        b = p / "Data" / "com.apple.CoreML"
        return b / "model.mlmodel", b / "weights" / "weight.bin"

    (fm, fw), (rm, rw) = paths(filled), paths(real)
    out = {"weight.bin identical": fw.read_bytes() == rw.read_bytes(),
           "weight.bin sha256": hashlib.sha256(fw.read_bytes()).hexdigest(),
           "model.mlmodel bytes identical as written": fm.read_bytes() == rm.read_bytes()}
    a, b = Model_pb2.Model(), Model_pb2.Model()
    a.ParseFromString(fm.read_bytes())
    b.ParseFromString(rm.read_bytes())
    key = "com.github.apple.coremltools.conversion_date"
    out["conversion_date"] = [a.description.metadata.userDefined.get(key), b.description.metadata.userDefined.get(key)]
    b.description.metadata.userDefined[key] = a.description.metadata.userDefined[key]
    out["model.mlmodel program equal"] = a == b
    out["model.mlmodel bytes identical, deterministic"] = (a.SerializeToString(deterministic=True)
                                                          == b.SerializeToString(deterministic=True))
    return out


def main() -> int:
    p = argparse.ArgumentParser()
    p.add_argument("template", type=Path)
    p.add_argument("mapping", type=Path)
    p.add_argument("checkpoint", type=Path)
    p.add_argument("out", type=Path)
    p.add_argument("--compare", type=Path, help="a real export to compare with (needs coremltools)")
    a = p.parse_args()
    fill(a.template, json.loads(a.mapping.read_text()), a.checkpoint, a.out)
    print(f"filled {a.out}")
    if a.compare:
        print(json.dumps(compare(a.out, a.compare), indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
