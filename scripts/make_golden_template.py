#!/usr/bin/env python
"""Write the model-template golden files: a tiny synthetic template, mapping and checkpoint, and the filled result.

    .venv/bin/python -I scripts/make_golden_template.py            # rewrite native/golden/model-template/
    .venv/bin/python -I scripts/make_golden_template.py --check    # rebuild in a temp folder and compare

No Meta data: every value is made up here. The case covers the region kinds of the real htdemucs mappings (identity,
slice, the ``freq_emb``-style fold, inline floats in ``model.mlmodel``; and ``transpose``, the ONNX export's ``MatMul``
weights, whole and as a part of a tensor, in a flat ``net.weights`` file like ONNX external data), constants the fill
must leave alone, and float16 edge values (signed zero, subnormals, the largest finite value, infinity). The expected output is
filled by the reference filler (``scripts/fill_template.py``); the C# ``TemplateFiller`` must produce the same bytes.
"""

from __future__ import annotations

import argparse
import filecmp
import json
import struct
import sys
import tempfile
import zipfile
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import fill_template  # noqa: E402

OUT = HERE.parent / "native" / "golden" / "model-template"
PACKAGE = "tiny.package"  # not .mlpackage, which .gitignore hides
WEIGHT_BIN = "Data/com.apple.CoreML/weights/weight.bin"
MODEL_MLMODEL = "Data/com.apple.CoreML/model.mlmodel"
NET_WEIGHTS = "net.weights"  # a flat file of float32 runs, as ONNX external data (no header, no alignment)
ZIP_TIME = (1980, 1, 1, 0, 0, 0)

EDGE = [0.0, -0.0, 1.0, -2.5, 65504.0, -65504.0, 6.103515625e-05, 5.960464477539063e-08, float("inf"),
        0.333251953125, 1000.0, -0.1]


def f16(values) -> bytes:
    return np.asarray(values, dtype=np.float16).astype("<f2").tobytes()


def storages() -> dict[str, bytes]:
    """The checkpoint's tensors (float16), named as torch.save names storage entries."""
    return {
        "archive/data/0": f16(EDGE[:6]),                                   # identity, 6 values
        "archive/data/1": f16(EDGE + [3.0, -7.25, 0.5, 2.0]),              # 16 values: a slice of 10, a slice of 6
        "archive/data/2": f16([0.1, -0.2, 0.3, 1.7, -3.1, 2.9]),           # fold source W [3 freqs, 2 channels]
        "archive/data/3": f16([0.25, -1.5, 9.0]),                          # inline, 3 values
        "archive/data/4": f16([1.0, 2.0]),                                 # unused by the mapping
        "archive/data/5": f16([0.5, -1.0, 2.25, 3.0, -0.0, 7.5, 1e-07, -9.0, 4.0, 0.125, -65504.0, 11.0]),  # [3, 4]
    }


def net_weights() -> tuple[bytes, dict[str, int]]:
    """Constants and zeroed runs back to back: 3 constants, a transpose of 12, 2 constants, a part-transpose of 8."""
    runs = [("c1", np.array([1.5, -2.0, 3.25], dtype=np.float32)), ("t", 12),
            ("c2", np.array([0.75, 8.0], dtype=np.float32)), ("pt", 8)]
    out, offsets = bytearray(), {}
    for name, run in runs:
        offsets[name] = len(out)
        out += run.astype("<f4").tobytes() if isinstance(run, np.ndarray) else bytes(4 * run)
    return bytes(out), offsets


def weight_bin() -> tuple[bytes, dict[str, int]]:
    """A MILBlob-style weight.bin: 64-byte header, then per blob a 64-byte record and its data, 64-aligned.

    Mapped blobs are zero (as in a real template); one constant blob holds values the fill must keep.
    """
    blobs = [("identity", 6, None), ("q", 10, None), ("kv", 6, None),
             ("const", 7, np.arange(1, 8, dtype=np.float32) * 0.5), ("fold", 1 * 2 * 3 * 4, None)]
    out = bytearray(struct.pack("<II", len(blobs), 2) + bytes(56))
    offsets = {}
    for name, count, values in blobs:
        meta = len(out)
        data = meta + 64
        out += struct.pack("<IIQQ", 0xDEADBEEF, 2, 4 * count, data) + bytes(40)
        out += values.astype("<f4").tobytes() if values is not None else bytes(4 * count)
        out += bytes(-len(out) % 64)
        offsets[name] = data
    return bytes(out), offsets


def model_mlmodel() -> tuple[bytes, int]:
    head = b"tiny program: not protobuf, just bytes around an inline region "  # 63 bytes, so the region is unaligned
    tail = b" and the rest of the program"
    return head + bytes(12) + tail, len(head)


def mapping(offsets: dict[str, int], inline_at: int, net: dict[str, int]) -> dict:
    def contiguous(n, base=0):
        return {"shape": [n], "strides": [1], "base": base}

    wb, mm = WEIGHT_BIN, MODEL_MLMODEL
    return {
        "format": 1,
        "model": "tiny",
        "package": PACKAGE,
        "regions": [
            {"kind": "identity", "file": wb, "offset": offsets["identity"], "count": 6, "storage": "archive/data/0",
             "key": "a.weight", "gather": contiguous(6), "ops": []},
            {"kind": "slice", "file": wb, "offset": offsets["q"], "count": 10, "storage": "archive/data/1",
             "key": "attn.in_proj_weight", "gather": contiguous(10), "ops": []},
            {"kind": "slice", "file": wb, "offset": offsets["kv"], "count": 6, "storage": "archive/data/1",
             "key": "attn.in_proj_weight", "gather": contiguous(6, 10), "ops": []},
            # dest[0, ch, fr, t] = W[fr, ch] for 2 channels, 3 freqs, 4 frames; three multiplies so the order shows.
            {"kind": "fold", "file": wb, "offset": offsets["fold"], "count": 24, "storage": "archive/data/2",
             "key": "freq_emb.embedding.weight", "gather": {"shape": [1, 2, 3, 4], "strides": [0, 1, 2, 0], "base": 0},
             "ops": [["mul", 10.0], ["mul", 0.2], ["mul", 0.7]]},
            {"kind": "inline", "file": mm, "offset": inline_at, "count": 3, "storage": "archive/data/3",
             "key": "b.scale", "gather": contiguous(3), "ops": []},
            # dest[i, j] = W[j, i] for W [3, 4]: dest is [4, 3].
            {"kind": "transpose", "file": NET_WEIGHTS, "offset": net["t"], "count": 12, "storage": "archive/data/5",
             "key": "linear.weight", "gather": {"shape": [4, 3], "strides": [1, 4], "base": 0}, "ops": []},
            # Rows 1 and 2 of archive/data/1 read as [4, 4], transposed: dest[i, j] = src[4 + 4 * j + i], dest [4, 2].
            {"kind": "transpose", "file": NET_WEIGHTS, "offset": net["pt"], "count": 8, "storage": "archive/data/1",
             "key": "attn.in_proj_weight", "gather": {"shape": [4, 2], "strides": [1, 4], "base": 4}, "ops": []},
        ],
    }


def write_checkpoint(path: Path) -> None:
    """A torch.save-shaped zip (stored entries); the filler never reads data.pkl."""
    with zipfile.ZipFile(path, "w", compression=zipfile.ZIP_STORED) as z:
        for name, data in [("archive/data.pkl", b"not a pickle: the filler reads storage entries only\n"),
                           ("archive/version", b"3\n"), *storages().items()]:
            z.writestr(zipfile.ZipInfo(name, date_time=ZIP_TIME), data)


def write_template(path: Path, files: dict[str, bytes]) -> None:
    with zipfile.ZipFile(path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for rel in sorted(files):
            info = zipfile.ZipInfo(f"{PACKAGE}/{rel}", date_time=ZIP_TIME)
            info.external_attr = 0o644 << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, files[rel])


def build(out: Path) -> None:
    out.mkdir(parents=True, exist_ok=True)
    wb, offsets = weight_bin()
    mm, inline_at = model_mlmodel()
    nw, net = net_weights()
    write_checkpoint(out / "checkpoint.th")
    write_template(out / "template.zip", {"Manifest.json": b'{"fileFormatVersion": "1.0.0", "tiny": true}\n',
                                          WEIGHT_BIN: wb, MODEL_MLMODEL: mm, NET_WEIGHTS: nw})
    m = mapping(offsets, inline_at, net)
    ck = out / "checkpoint.th"
    m["checkpoint"] = {"name": ck.name, "sha256": fill_template.sha256_file(ck), "size": ck.stat().st_size}
    tp = out / "template.zip"
    m["template"] = {"name": tp.name, "sha256": fill_template.sha256_file(tp), "size": tp.stat().st_size}
    (out / "mapping.json").write_text(json.dumps(m, indent=1) + "\n")

    expected = out / "expected"
    package = fill_template.fill(tp, m, ck, expected)
    files = {p.relative_to(package).as_posix(): fill_template.sha256_file(p)
             for p in sorted(package.rglob("*")) if p.is_file()}
    (out / "expected.json").write_text(json.dumps(
        {"package": PACKAGE, "tree_sha256": fill_template.tree_sha256(package), "files": files,
         "kinds": {k: sum(1 for r in m["regions"] if r["kind"] == k)
                   for k in ("identity", "slice", "fold", "inline", "transpose")}},
        indent=1) + "\n")


def same_tree(a: Path, b: Path) -> list[str]:
    diffs = []
    names = sorted({p.relative_to(a).as_posix() for p in a.rglob("*") if p.is_file()}
                   | {p.relative_to(b).as_posix() for p in b.rglob("*") if p.is_file()})
    for rel in names:
        pa, pb = a / rel, b / rel
        if not (pa.is_file() and pb.is_file() and filecmp.cmp(pa, pb, shallow=False)):
            diffs.append(rel)
    return diffs


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    p.add_argument("--check", action="store_true", help="rebuild in a temp folder and compare; write nothing")
    a = p.parse_args()
    if not a.check:
        build(OUT)
        print(f"wrote {OUT}")
        return 0
    with tempfile.TemporaryDirectory() as tmp:
        build(Path(tmp))
        diffs = same_tree(Path(tmp), OUT)
    if diffs:
        print("golden files differ: " + ", ".join(diffs), file=sys.stderr)
        return 1
    print("golden files match")
    return 0


if __name__ == "__main__":
    sys.exit(main())
