"""Small GGUF v3 reader and writer for this game's offline training tools."""
from __future__ import annotations

import ctypes
import math
import os
import struct

import numpy as np


def layout(path):
    """Read tensor dimensions in GGML order (fastest dimension first)."""
    with open(path, "rb") as f:
        def unpack(fmt):
            return struct.unpack("<" + fmt, f.read(struct.calcsize("<" + fmt)))[0]

        def string():
            return f.read(unpack("Q")).decode("utf8")

        def field(t):
            if t == 8:
                return string()
            if t == 9:
                inner, count = unpack("I"), unpack("Q")
                if inner == 8:
                    for _ in range(count):
                        f.seek(unpack("Q"), 1)
                else:
                    f.seek(count * struct.calcsize("<" + types[inner]), 1)
                return None
            return unpack(types[t])
        types = ["B", "b", "H", "h", "I", "i", "f", "?", "", "", "Q", "q", "d"]
        if f.read(4) != b"GGUF" or unpack("I") != 3:
            raise ValueError("GGUF v3 required")
        n, count = unpack("Q"), unpack("Q")
        metadata = {}
        for _ in range(count):
            name = string()
            metadata[name] = field(unpack("I"))
        tensors = {}
        for _ in range(n):
            name = string()
            dims = tuple(unpack("Q") for _ in range(unpack("I")))
            tensors[name] = (dims, unpack("I"), unpack("Q"))
        alignment = metadata.get("general.alignment", 32)
        start = (f.tell() + alignment - 1) // alignment * alignment
        return metadata, {key: (shape, dtype, pos + start) for key, (shape, dtype, pos) in tensors.items()}


def projection(model, library, indices):
    """Read only the legal output rows. Qwen2.5 1.5B ties embeddings and output."""
    meta, tensors = layout(model)
    if (meta["general.architecture"], meta["qwen2.block_count"], tensors["blk.27.ffn_down.weight"][0]) != (
            "qwen2", 28, (8960, 1536)):
        raise ValueError("unexpected model")
    (width, vocab), qtype, start = tensors.get("output.weight", tensors["token_embd.weight"])
    if not all(0 <= x < vocab for x in indices):
        raise ValueError("token index")
    convert = ctypes.CFUNCTYPE(None, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_int64)

    class Trait(ctypes.Structure):
        _fields_ = [("name", ctypes.c_char_p), ("block", ctypes.c_int64), ("interleave", ctypes.c_int64),
                    ("size", ctypes.c_size_t), ("quantized", ctypes.c_bool), ("to_float", convert)]

    with os.add_dll_directory(str(library)):
        ggml = ctypes.CDLL(str(library / "ggml-base.dll"))
    ggml.ggml_get_type_traits.restype = ctypes.POINTER(Trait)
    ggml.ggml_get_type_traits.argtypes = [ctypes.c_int]
    fmt = ggml.ggml_get_type_traits(qtype).contents
    if (fmt.name, fmt.size, fmt.block, width) != (b"q6_K", 210, 256, 1536):
        raise ValueError("incompatible embedding layout")
    length = width // fmt.block * fmt.size
    result = np.empty((len(indices), width), dtype="<f4")
    with open(model, "rb") as file:
        for j, token in enumerate(indices):
            file.seek(start + length * int(token))
            row = file.read(length)
            if len(row) != length:
                raise ValueError("truncated tensor")
            fmt.to_float(row, result[j].ctypes.data, width)
        shape, dt, pos = tensors["output_norm.weight"]
        if dt != 0 or shape != (1536,):
            raise ValueError("RMSNorm layout")
        file.seek(pos)
        result *= np.fromfile(file, "<f4", width)
    return result, meta["qwen2.attention.layer_norm_rms_epsilon"]


def read_params(model):
    meta, tensors = layout(model)
    if meta.get("general.type")!="adapter":
        raise ValueError("expected a low-rank adapter")
    def matrix(suffix):
        shape, typ, pos = tensors["blk.27.ffn_down.weight.lora_"+suffix]
        if typ!=0:
            raise ValueError("expected fp32")
        return np.fromfile(model,offset=pos,count=int(np.prod(shape)),dtype="<f4").reshape(shape[::-1])
    a,b=matrix("a"),matrix("b")
    if a.shape[0] != b.shape[1] or a.shape[0]!=meta["adapter.lora.alpha"]:
        raise ValueError("unequal LoRA scaling")
    return a,b


def export_lora(path, a, b):
    """Export an actual rank-r delta for the last transformer block, scale alpha/r = 1."""
    rank = a.shape[0]
    if a.shape != (rank, 8960) or b.shape != (1536, rank) or not 1 <= rank <= 64:
        raise ValueError("LoRA dimensions")
    fields = {"general.type": "adapter", "general.architecture": "qwen2",
              "adapter.type": "lora", "adapter.lora.alpha": float(rank),
              "general.name": "Demons Within - final FFN"}
    tensors = {"blk.27.ffn_down.weight.lora_a": a, "blk.27.ffn_down.weight.lora_b": b}

    def string(s):
        data = s.encode("utf8")
        return struct.pack("<Q", len(data)) + data

    header = bytearray(struct.pack("<4sIQQ", b"GGUF", 3, len(tensors), len(fields)))
    for k, v in fields.items():
        header += string(k)
        header += struct.pack("<If", 6, v) if isinstance(v, float) else struct.pack("<I", 8) + string(v)
    content = bytearray()
    for k, array in tensors.items():
        values = np.ascontiguousarray(array, dtype="<f4")
        if not np.isfinite(values).all():
            raise ValueError("non-finite weights")
        header += string(k) + struct.pack("<IQQIQ", 2, *values.shape[::-1], 0, len(content))
        content += values.tobytes()
        content += bytes(-len(content) % 32)
    path.write_bytes(header + bytes(-len(header) % 32) + content)

