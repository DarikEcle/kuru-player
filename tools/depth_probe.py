"""Offline probe for the Depth Anything V2 ONNX model.

Usage:
  python depth_probe.py <model.onnx> <input_image> <depth_out.png>

Prints input/output signature and depth statistics, then writes a
min-max normalized depth preview so the near/far convention can be
checked visually.
"""
import sys

import numpy as np
import onnxruntime as ort
from PIL import Image

model_path, image_path, out_path = sys.argv[1], sys.argv[2], sys.argv[3]

sess = ort.InferenceSession(model_path, providers=["CPUExecutionProvider"])
for item in sess.get_inputs():
    print("IN ", item.name, item.shape, item.type)
for item in sess.get_outputs():
    print("OUT", item.name, item.shape, item.type)

size = 518
img = Image.open(image_path).convert("RGB").resize((size, size), Image.BILINEAR)
x = np.asarray(img).astype(np.float32) / 255.0

mean = np.array([0.485, 0.456, 0.406], dtype=np.float32)
std = np.array([0.229, 0.224, 0.225], dtype=np.float32)
x = (x - mean) / std
x = np.transpose(x, (2, 0, 1))[None]

out = sess.run(None, {sess.get_inputs()[0].name: x})[0]
print("OUT shape", out.shape, "min", float(out.min()), "max", float(out.max()), "mean", float(out.mean()))

d = np.squeeze(out)
h, w = d.shape
print("center", float(d[h // 2 - 30 : h // 2 + 30, w // 2 - 30 : w // 2 + 30].mean()))
print("top   ", float(d[:60].mean()))
print("bottom", float(d[-60:].mean()))

dn = (d - d.min()) / max(1e-6, d.max() - d.min())
Image.fromarray((dn * 255).astype(np.uint8)).save(out_path)
print("saved", out_path)
