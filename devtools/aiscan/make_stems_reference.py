"""Writes devtools/ScdAudioTests/Fixtures/stems/reference.json: PyTorch HTDemucs reference values for a synthetic
signal the C# tests rebuild exactly (StemsSynth), so the C# STFT, chunking and ONNX parity are checked without music.

Run with the export venv (torch 2.3, numpy<2, demucs 4.1.0): python -I make_stems_reference.py <out.json>
"""
import json
import math
import sys

import numpy as np
import torch
from demucs.apply import apply_model
from demucs.states import load_model

WEIGHTS_URL = "https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th"
SR = 44100
N = 20 * SR


def synthetic(n):
    # Same formula as the C# StemsSynth: computed in double, stored as float32. 120 BPM: kick (55 Hz body) on
    # beats, a 3 kHz tick off the beat, 110 Hz bass, a pad chord and a 700 Hz vibrato "voice"; R differs from L.
    t = np.arange(n, dtype=np.float64) / SR
    tb = np.mod(t, 0.5)
    to = np.mod(t + 0.25, 0.5)
    kick = 0.5 * np.exp(-30.0 * tb) * np.sin(2 * math.pi * 55.0 * tb)
    tick = 0.15 * np.exp(-200.0 * to) * np.sin(2 * math.pi * 3000.0 * to)
    bass = 0.2 * np.sin(2 * math.pi * 110.0 * t)
    pad = 0.08 * (np.sin(2 * math.pi * 261.63 * t) + np.sin(2 * math.pi * 329.63 * t) + np.sin(2 * math.pi * 392.0 * t))
    voice = 0.15 * np.sin(2 * math.pi * 700.0 * t + 4.0 * np.sin(2 * math.pi * 5.0 * t)) * (0.5 + 0.5 * np.sin(2 * math.pi * 0.25 * t))
    left = kick + tick + bass + pad + voice
    right = kick + tick + bass + 1.2 * pad + 0.6 * voice
    return np.stack([left, right]).astype(np.float32)


def chunk_table(length, segment, overlap=0.25):
    # apply_model(split=True): offsets, then TensorChunk.padded's centred window per chunk.
    stride = int((1 - overlap) * segment)
    rows = []
    for offset in range(0, length, stride):
        clen = min(length - offset, segment)
        delta = segment - clen
        start = offset - delta // 2
        rows.append({"offset": offset, "length": clen, "start": start})
    return stride, rows


pkg = torch.hub.load_state_dict_from_url(WEIGHTS_URL, map_location="cpu", check_hash=True, weights_only=False)
model = load_model(pkg).eval()
segment = int(model.segment * model.samplerate)
x = synthetic(N)

# (a) demucs _spec of the first 1.5 s at fixed points.
short = torch.from_numpy(x[:, : int(1.5 * SR)])[None]
z = model._spec(short)[0]  # [2, 2048, frames], complex
rng = np.random.default_rng(1)
spec_points = []
for _ in range(64):
    c, b, f = int(rng.integers(0, 2)), int(rng.integers(0, 2048)), int(rng.integers(0, z.shape[-1]))
    v = z[c, b, f]
    spec_points.append([c, b, f, float(v.real), float(v.imag)])
for c, b, f in [(0, 0, 0), (1, 2047, z.shape[-1] - 1), (0, 5, 10)]:
    v = z[c, b, f]
    spec_points.append([c, b, f, float(v.real), float(v.imag)])

# (b) the chunk table and (c) a full apply_model separation with demucs.api's track normalisation.
stride, rows = chunk_table(N, segment)
wav = torch.from_numpy(x)
ref = wav.mean(0)
mean, std = ref.mean(), ref.std() + 1e-8
with torch.no_grad():
    out = apply_model(model, ((wav - mean) / std)[None], shifts=0, split=True, overlap=0.25, progress=False)[0]
out = (out * std).numpy()  # [4, 2, N]; no +mean on stems: the DC stays in the residual
idx = sorted(set(int(i) for i in rng.integers(0, N, 256)))
out_json = {
    "weights": WEIGHTS_URL,
    "sampleRate": SR,
    "frames": N,
    "specFrames": int(z.shape[-1]),
    "spec": spec_points,
    "segment": segment,
    "stride": stride,
    "chunks": rows,
    "sources": model.sources,
    "indices": idx,
    "stems": [[[float(out[s, c, i]) for i in idx] for c in range(2)] for s in range(4)],
    "rms": [float(np.sqrt(np.mean(out[s].astype(np.float64) ** 2))) for s in range(4)],
}
with open(sys.argv[1], "w") as fh:
    json.dump(out_json, fh)
print("wrote", sys.argv[1], "chunks", len(rows), "rms", [round(r, 4) for r in out_json["rms"]])
