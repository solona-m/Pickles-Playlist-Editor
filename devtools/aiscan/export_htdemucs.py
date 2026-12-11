"""Provenance of the aiscan-v2 asset: exports HTDemucs (Demucs v4, 4 stems) to ONNX with the STFT outside the graph.

Inputs  `mix`  [1, 2, 343980] float32, 44.1 kHz stereo (one training segment, already track-normalised),
        `spec` [1, 4, 2048, 336] float32, demucs `_spec(mix)` as channels L.re, L.im, R.re, R.im.
Outputs `time` [1, 4, 2, 343980] and `spec_out` [1, 4, 4, 2048, 336], both denormalised, sources drums, bass,
        other, vocals. The caller turns `spec_out` back into audio with `_ispec` and adds `time`.
Weights: demucs 4.1.0 htdemucs = 955717e8-8726e21a.th from dl.fbaipublicfiles.com (MIT, Meta), hash-checked.
Needs torch 2.3, numpy<2, onnx, onnxruntime. Run: python -I export_htdemucs.py <out_dir>
The torch export is not byte-reproducible, so a re-export goes under a new tag with new pins.
"""
import hashlib
import math
import os
import sys

import numpy as np
import torch
import demucs
from demucs.states import load_model

WEIGHTS_URL = "https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th"
DEMUCS_VERSION = "4.1.0"

if demucs.__version__ != DEMUCS_VERSION:
    sys.exit(f"demucs {DEMUCS_VERSION} required, found {demucs.__version__}")
out_dir = sys.argv[1] if len(sys.argv) > 1 else os.getcwd()
os.makedirs(out_dir, exist_ok=True)

pkg = torch.hub.load_state_dict_from_url(WEIGHTS_URL, map_location="cpu", check_hash=True, weights_only=False)
weights_path = os.path.join(torch.hub.get_dir(), "checkpoints", os.path.basename(WEIGHTS_URL))
weights_sha = hashlib.sha256(open(weights_path, "rb").read()).hexdigest()
m = load_model(pkg).eval()
L = int(m.segment * m.samplerate)
assert m.sources == ["drums", "bass", "other", "vocals"] and m.samplerate == 44100 and m.cac and L == 343980


class Core(torch.nn.Module):
    """HTDemucs.forward without _spec, _mask and _ispec (demucs 4.1.0 htdemucs.py)."""

    def __init__(self, model):
        super().__init__()
        self.m = model

    def forward(self, mix, spec):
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
                frs = torch.arange(x.shape[-2])
                emb = m.freq_emb(frs).t()[None, :, :, None].expand_as(x)
                x = x + m.freq_emb_scale * emb
            saved.append(x)
        if m.bottom_channels:
            b, c, f, t = x.shape
            x = x.reshape(b, c, f * t)
            x = m.channel_upsampler(x).reshape(b, -1, f, t)
            xt = m.channel_upsampler_t(xt)
        x, xt = m.crosstransformer(x, xt)
        if m.bottom_channels:
            b, c, f, t = x.shape
            x = x.reshape(b, c, f * t)
            x = m.channel_downsampler(x).reshape(b, -1, f, t)
            xt = m.channel_downsampler_t(xt)
        for idx, decode in enumerate(m.decoder):
            skip = saved.pop(-1)
            x, pre = decode(x, skip, lengths.pop(-1))
            offset = m.depth - len(m.tdecoder)
            if idx >= offset:
                tdec = m.tdecoder[idx - offset]
                length_t = lengths_t.pop(-1)
                if tdec.empty:
                    xt, _ = tdec(pre[:, :, 0], None, length_t)
                else:
                    xt, _ = tdec(xt, saved_t.pop(-1), length_t)
        S = len(m.sources)
        x = x.view(B, S, -1, Fq, T) * std[:, None] + mean[:, None]
        xt = xt.view(B, S, -1, mix.shape[-1]) * stdt[:, None] + meant[:, None]
        return xt, x


torch.backends.mha.set_fastpath_enabled(False)  # the fused attention op has no ONNX export
core = Core(m).eval()
gen = torch.Generator().manual_seed(0)
t = torch.arange(L) / 44100.0
mix = (0.3 * torch.sin(2 * math.pi * 220 * t) + 0.05 * torch.randn(L, generator=gen)).repeat(2, 1)[None]
mix[:, 1] *= 0.8
spec = m._magnitude(m._spec(mix))
with torch.no_grad():
    ref = m(mix)
    time_out, spec_out = core(mix, spec)
    full = m._ispec(m._mask(m._spec(mix), spec_out), L) + time_out
    assert (full - ref).abs().max().item() < 1e-5, "wrapper differs from HTDemucs.forward"
    out = os.path.join(out_dir, "htdemucs.onnx")
    torch.onnx.export(core, (mix, spec), out, input_names=["mix", "spec"], output_names=["time", "spec_out"],
                      opset_version=17)

import onnx
import onnxruntime as ort

onnx.checker.check_model(out)
sess = ort.InferenceSession(out, providers=["CPUExecutionProvider"])
o_time, o_spec = sess.run(None, {"mix": mix.numpy(), "spec": spec.numpy()})
d_spec = float(np.abs(o_spec - spec_out.numpy()).max())
d_time = float(np.abs(o_time - time_out.numpy()).max())
print(f"onnxruntime vs torch: spec_out {d_spec:.3g}, time {d_time:.3g}")
if d_spec > 5e-4 or d_time > 1e-4:
    sys.exit("onnxruntime output differs from torch")
data = open(out, "rb").read()
print(f"weights {os.path.basename(WEIGHTS_URL)} sha256 {weights_sha}")
print(f'new("htdemucs.onnx", "aiscan-v2", {len(data)}L, "{hashlib.sha256(data).hexdigest()}"),')
