"""Read the const blobs of a Core ML ML Program package (release-step helper for make_template.py, no app code).

weights/weight.bin layout (coremltools MILBlob storage, version 2), all little-endian:

* file header, 64 bytes: uint32 count, uint32 version (2), 56 zero bytes;
* per blob, a 64-byte metadata record at a 64-aligned offset: uint32 sentinel 0xDEADBEEF, uint32 dtype,
  uint64 size in bytes, uint64 data offset, 40 zero bytes;
* the data at ``data offset`` (64-aligned, directly after its metadata), zero padding to the next 64 boundary.

model.mlmodel references a blob by the offset of its metadata record (``blobFileValue.offset``).
"""

from __future__ import annotations

import struct
from dataclasses import dataclass
from pathlib import Path

import numpy as np

SENTINEL = 0xDEADBEEF
# MILBlob BlobDataType ids seen here (coremltools mil/backend blob storage).
DTYPES = {1: np.float16, 2: np.float32, 3: np.uint8, 4: np.int8, 7: np.int16,
          8: np.uint16, 14: np.int32, 15: np.uint32}


@dataclass
class Blob:
    op: str          # const op name in the MIL program
    meta_offset: int  # blobFileValue.offset
    data_offset: int
    size: int
    dtype: int
    shape: tuple

    def array(self, wb: bytes) -> np.ndarray:
        return np.frombuffer(wb, dtype=DTYPES[self.dtype], count=self.size // np.dtype(DTYPES[self.dtype]).itemsize,
                             offset=self.data_offset).reshape(self.shape)


def package_paths(pkg: Path) -> tuple[Path, Path]:
    base = pkg / "Data" / "com.apple.CoreML"
    return base / "model.mlmodel", base / "weights" / "weight.bin"


def header(wb: bytes) -> tuple[int, int]:
    return struct.unpack_from("<II", wb, 0)


def read_meta(wb: bytes, off: int) -> tuple[int, int, int]:
    sentinel, dtype, size, data_off = struct.unpack_from("<IIQQ", wb, off)
    assert sentinel == SENTINEL, f"no blob metadata at {off}"
    return dtype, size, data_off


def blobs(pkg: Path) -> list[Blob]:
    """Every const in the program that lives in weight.bin, in file order."""
    from coremltools.proto import Model_pb2

    mlmodel, weight_bin = package_paths(pkg)
    m = Model_pb2.Model()
    m.ParseFromString(mlmodel.read_bytes())
    wb = weight_bin.read_bytes()
    out: dict[int, Blob] = {}

    def walk(block):
        for op in block.operations:
            for name, val in op.attributes.items():
                if val.WhichOneof("value") == "blobFileValue":
                    off = val.blobFileValue.offset
                    dims = tuple(d.constant.size for d in val.type.tensorType.dimensions)
                    dtype, size, data_off = read_meta(wb, off)
                    out.setdefault(off, Blob(op.outputs[0].name if op.outputs else op.type, off, data_off, size,
                                             dtype, dims))
            for b in op.blocks:
                walk(b)

    for fn in m.mlProgram.functions.values():
        for blk in fn.block_specializations.values():
            walk(blk)
    return sorted(out.values(), key=lambda b: b.meta_offset)
