#!/usr/bin/env python
"""D12 option 3 check: can the ONNX network be shipped as a weightless template plus a mapping and filled from Meta's
checkpoint, the way the Core ML template is (docs/model-template-spike.md, TemplateFiller.cs)?

    PY=native/spikes/engine/.venv-export/bin/python
    $PY -I native/spikes/onnx/option3/onnx_template.py --onnx native/spikes/engine/models/htdemucs.net.onnx --out DIR

1. Classifies every float initializer of the exported network against the checkpoint's state dict (as demucs loads
   it): a whole tensor (identity), a whole tensor read with strides (transpose), a contiguous part of one (slice), a
   tensor times a constant (fold), or not from the weights at all (kept in the template).
2. Re-saves the network with every initializer in one external data file, writes the template (that file with every
   mapped region zeroed) and a mapping in TemplateMapping's shape (file, byte offset, count, key, gather, multipliers),
   fills the template from the checkpoint with a small reference filler, and checks the filled data file is
   byte-identical to the export's and that ONNX Runtime gives bit-identical outputs.

Reads Meta's weights (through demucs, from the torch hub cache) on the developer's machine only; everything it writes
goes to --out, which must be outside the repo or gitignored. Nothing it writes is ever committed.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import time
import zipfile
from pathlib import Path

import numpy as np
import onnx
from onnx import numpy_helper


def state_dict():
    from demucs.pretrained import get_model
    m = get_model("htdemucs")
    m = m.models[0] if hasattr(m, "models") else m
    return {k: v.detach().cpu().numpy().astype(np.float32) for k, v in m.state_dict().items()}


def _scaled(view: np.ndarray, a: np.ndarray):
    """[] when view equals a, [c] when float32(view * c) equals a for one constant c, else None."""
    if view.shape != a.shape:
        return None
    if np.array_equal(view, a):
        return []
    v = view.reshape(-1); f = a.reshape(-1)
    nz = np.flatnonzero(v)
    if nz.size == 0:
        return None
    c = np.float32(f[nz[0]] / v[nz[0]])
    for chain in ([float(c)], [10.0, 0.2]):  # [10, 0.2]: freq_emb's emb_scale and freq_emb factor, in that order
        w = view.astype(np.float32)
        for m in chain:
            w = (w * np.float32(m)).astype(np.float32)
        if np.array_equal(w, a):
            return chain
    return None


def classify(arr: np.ndarray, state, by_bytes, by_numel):
    """Returns (kind, key, gather shape, strides, base, multipliers) or None.

    A gather reads dest[i0, i1, ...] = src[base + sum(ik * strides[k])] from the flattened source (TemplateGather)."""
    # Size-1 axes do not change row-major order, so the gather is found on the squeezed array.
    a = np.ascontiguousarray(arr, dtype=np.float32).squeeze()
    hit = by_bytes.get(a.tobytes())
    if hit:
        return ("identity", hit, [a.size], [1], 0, [])
    for key, t in state.items():
        if t.size < a.size:
            continue
        tf = t.reshape(-1)
        # Contiguous part (or all) of the source, maybe scaled: the q / kv halves of in_proj_bias.
        if a.ndim == 1 or t.ndim == 1:
            for start in range(0, t.size - a.size + 1, 64 if t.size > a.size else 1):
                m = _scaled(tf[start:start + a.size].reshape(a.shape), a)
                if m is not None:
                    return ("fold" if m else ("slice" if t.size > a.size else "identity"), key, [a.size], [1], start, m)
        # Transposed rows [s, s + c) of a 2-D source, maybe scaled: MatMul weights (q / kv of in_proj_weight, Linear
        # layers), freq_emb's folded 0.2 * (10 * W).t().
        if a.ndim == 2 and t.ndim == 2 and t.shape[1] == a.shape[0] and t.shape[0] >= a.shape[1]:
            R, C = t.shape
            for s0 in range(0, R - a.shape[1] + 1, 64):
                m = _scaled(t[s0:s0 + a.shape[1], :].T, a)
                if m is not None:
                    kind = "fold" if m else ("transpose" if R == a.shape[1] else "slice-transpose")
                    return (kind, key, list(a.shape), [1, C], s0 * C, m)
    return None


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--onnx", type=Path, required=True)
    ap.add_argument("--out", type=Path, required=True)
    a = ap.parse_args()
    a.out.mkdir(parents=True, exist_ok=True)

    state = state_dict()
    by_bytes = {np.ascontiguousarray(v).tobytes(): k for k, v in state.items()}
    by_numel: dict[int, list[str]] = {}
    for k, v in state.items():
        by_numel.setdefault(v.size, []).append(k)

    model = onnx.load(str(a.onnx))
    kinds: dict[str, int] = {}
    used: set[str] = set()
    found: dict[str, tuple] = {}
    kept = []
    for init in model.graph.initializer:
        arr = numpy_helper.to_array(init)
        if arr.dtype != np.float32:
            kept.append((init.name, str(arr.dtype), arr.size))
            continue
        c = classify(arr, state, by_bytes, by_numel)
        if c is None:
            kept.append((init.name, "float32", arr.size))
            continue
        found[init.name] = c
        kinds[c[0]] = kinds.get(c[0], 0) + 1
        used.add(c[1])
    missing = sorted(set(state) - used)
    print(f"initializers {len(model.graph.initializer)}: mapped {len(found)} {kinds}; kept {len(kept)} "
          f"({sum(n for _, _, n in kept)} values); checkpoint tensors used {len(used)} of {len(state)}")
    for name, dt, n in sorted(kept, key=lambda x: -x[2])[:8]:
        print(f"  kept {name} {dt} {n}")
    for k in missing:
        print(f"  checkpoint tensor not in the network: {k} {state[k].shape}")

    # Re-save with every initializer in one external file, so a region is (file, offset, count) as in weight.bin.
    ext = a.out / "export"
    ext.mkdir(exist_ok=True)
    onnx.save_model(model, str(ext / "htdemucs.net.onnx"), save_as_external_data=True, all_tensors_to_one_file=True,
                    location="htdemucs.net.weights", size_threshold=0)
    m2 = onnx.load(str(ext / "htdemucs.net.onnx"), load_external_data=False)
    regions = []
    for init in m2.graph.initializer:
        if init.name not in found:
            continue
        info = {e.key: e.value for e in init.external_data}
        kind, key, shape, strides, base, mult = found[init.name]
        regions.append({"kind": kind, "file": "htdemucs.net.weights", "offset": int(info["offset"]),
                        "count": int(np.prod(shape)), "key": key, "gather": {"shape": shape, "strides": strides,
                        "base": base}, "multipliers": mult})
    weights = (ext / "htdemucs.net.weights").read_bytes()
    tmpl = bytearray(weights)
    for r in regions:
        tmpl[r["offset"]:r["offset"] + 4 * r["count"]] = bytes(4 * r["count"])
    tdir = a.out / "template"
    tdir.mkdir(exist_ok=True)
    (tdir / "htdemucs.net.weights").write_bytes(tmpl)
    (tdir / "htdemucs.net.onnx").write_bytes((ext / "htdemucs.net.onnx").read_bytes())
    (a.out / "htdemucs.net.mapping.json").write_text(json.dumps({"format": 1, "regions": regions}, indent=1))
    zp = a.out / "htdemucs.net.template.zip"
    with zipfile.ZipFile(zp, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for f in sorted(tdir.iterdir()):
            z.write(f, f"htdemucs.net/{f.name}")

    # Reference fill: the same arithmetic TemplateFiller does (gather, widen, multiply in float32).
    t0 = time.perf_counter()
    filled = bytearray(tmpl)
    for r in regions:
        src = state[r["key"]].reshape(-1)  # the checkpoint's float16 values, widened
        g = r["gather"]
        idx = np.full(g["shape"], g["base"], dtype=np.int64)
        for ax, (n, s) in enumerate(zip(g["shape"], g["strides"])):
            sh = [1] * len(g["shape"]); sh[ax] = n
            idx = idx + (np.arange(n, dtype=np.int64) * s).reshape(sh)
        v = src[idx.reshape(-1)].astype(np.float32)
        for c in r["multipliers"]:
            v = (v * np.float32(c)).astype(np.float32)
        filled[r["offset"]:r["offset"] + v.nbytes] = v.tobytes()
    fill_s = time.perf_counter() - t0
    fdir = a.out / "filled"
    fdir.mkdir(exist_ok=True)
    (fdir / "htdemucs.net.weights").write_bytes(filled)
    (fdir / "htdemucs.net.onnx").write_bytes((ext / "htdemucs.net.onnx").read_bytes())
    same = bytes(filled) == weights
    print(f"template zip {zp.stat().st_size / 1e6:.1f} MB (weights file {len(weights) / 1e6:.1f} MB, "
          f"graph {(ext / 'htdemucs.net.onnx').stat().st_size / 1e6:.2f} MB); mapping {len(regions)} regions")
    print(f"filled weights byte-identical to the export: {same} (sha256 {hashlib.sha256(filled).hexdigest()[:16]}); "
          f"fill {fill_s:.2f} s (numpy)")

    import onnxruntime as ort
    rng = np.random.default_rng(0)
    feeds = {"mix": rng.standard_normal((1, 2, 343980), dtype=np.float32),
             "spec": rng.standard_normal((1, 4, 2048, 336), dtype=np.float32)}
    so = ort.SessionOptions()
    o1 = ort.InferenceSession(str(a.onnx), so, providers=["CPUExecutionProvider"]).run(None, feeds)
    o2 = ort.InferenceSession(str(fdir / "htdemucs.net.onnx"), so, providers=["CPUExecutionProvider"]).run(None, feeds)
    print("ONNX Runtime CPU outputs bit-identical (original single file vs filled template): "
          + str(all(np.array_equal(x, y) for x, y in zip(o1, o2))))


if __name__ == "__main__":
    main()
