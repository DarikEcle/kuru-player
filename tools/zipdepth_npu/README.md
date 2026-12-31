# ZipDepth base-NPU export (experimental 4th 3D mode)

This folder holds the tooling used to export the upstream
`zipdepth_base_npu.pth` checkpoint for the experimental fourth 3D mode
(`Neural NPU`) and the intermediate artifacts. Large local tooling
(`.venv`, `.uvcache`, `src/`, `out/onnx2tf_npu/`, generated `.tflite`/`.onnx`)
is git-ignored; the shipped assets are
`app/Assets/StreamingAssets/zipdepth_base_npu_512x288_int8.tflite` (NNAPI
probe) and `app/Assets/StreamingAssets/zipdepth_base_npu_512x288_fp16_v3.tflite`
(GPU fallback of mode 3 only; modes 0-2 keep the old
`zipdepth_base_gpu_512x288_fp16.tflite`).

## Result

- `zipdepth_base_npu.pth` (official ZipDepth repo, commit
  `91f3fd21e131641f51e8d35736d1958350180e3a`, MIT) exported with the official
  `scripts/export.py --format onnx --height 288 --width 512 --npu`
  (unfold-free NPU upsampling, opset 17).
- ONNX converted by `onnx2tf 1.28.8` on TensorFlow 2.18.1 (CPU) to a SavedModel
  and TFLite; full-INT8 quantization with 88 calibration frames (example clip
  frames + repository images + deterministic synthetic fallbacks) via
  `build_tflite.py`.
- **GPU fallback export** (used by mode 3 when NNAPI is rejected): the raw NPU
  ONNX fails the TFLite 2.15 GPU delegate in two steps: first with
  `Shapes are not equal` because `StripPoolingAttention` adds two dynamic strip
  tensors `[1,C,H,1] + [1,C,1,W]`; then with `No shader implementation for split`
  because 10 grouped `group=4` 1x1 Conv2D layers are lowered into an internal
  SPLIT that the OpenGL backend lacks. `patch_onnx_gpu.py` rewrites the strip
  add as two nearest-neighbour `Resize` broadcasts + same-shape `Add`, rewrites
  the final `1 - alpha` scale-first `Sub` into same-shape `Add`/`Mul`
  (`alpha*a + b + (-1)*(alpha*b)`), and replaces the 10 grouped Conv2D with
  dense block-diagonal zero-padded Conv2D (depthwise convs stay
  `DEPTHWISE_CONV_2D`). The patched ONNX converts with onnx2tf to a 193-op fp16
  TFLite (grouped conv = 0, 12 776 404 bytes, sha256 `424a766b…6c343`) that
  produces bit-identical host outputs (MAE 0.0) to the original npu fp16 export
  and is used as
  `app/Assets/StreamingAssets/zipdepth_base_npu_512x288_fp16_v3.tflite`.
  On Quest 3 the GPU/OpenGL delegate now takes all 189/189 nodes in one
  partition (native ~50-60 ms). The `_v3` filename makes updated installs copy
  the fixed model instead of reusing the broken first/second export cached in
  persistentDataPath.
- `min_runtime_version` metadata lowered from `2.18.1` to `2.15.0` so the
  model loads in the app's TFLite 2.15.0 runtime. Verified on the host with
  TensorFlow 2.15.1 (`Interpreter` loads and invokes both the patched FP16 and
  INT8 models).
- Input: `[1, 288, 512, 3]` int8 (RGB 0..1, ImageNet normalization is inside
  the graph). Output: `[1, 288, 512, 1]` int8.
- Host accuracy vs FP32 TFLite: FP16 corr 1.0; INT8 corr 0.87 (`im0.jpg`) and
  0.92-0.96 (example clip frames), mean abs error ~0.008-0.017 on a depth range
  of ~0.11. On Quest 3 (build 275) fp16 v3 runs on GPU/OpenGL in one partition,
  NNAPI INT8 probe is cached as rejected; build 275 includes the on-device
  measurements in `dist/HANDOFF-build275.md`.

## Commands (run from this folder)

```powershell
$py = ".\.venv\Scripts\python.exe"
# 1) ONNX from the official checkpoint
& $py ".\src\scripts\export.py" --ckpt ".\src\checkpoints\zipdepth_base_npu.pth" --format onnx --height 288 --width 512 --npu --output ".\out\zipdepth_base_npu_288x512_raw.onnx"
# 2) ONNX -> SavedModel + TFLite (requires a local calibration_image_sample_data_20x128x128x3_float32.npy in work/)
& $py -m onnx2tf -i ".\out\zipdepth_base_npu_288x512_raw.onnx" -o ".\out\onnx2tf_npu" -osd -cind image ".\out\image_input.npy"
# 3) FP16 / full-INT8 / FP32 TFLite with min_runtime_version lowered to 2.15.0
& $py ".\build_tflite.py"
# 4) GPU-compatible fp16 fallback (mode 3): patch ONNX, convert, then make fp16 SavedModel TFLite
& $py ".\patch_onnx_gpu.py"
Push-Location ".\work"; & $py -m onnx2tf -i ".\out\zipdepth_base_npu_288x512_gpu.onnx" -o ".\out\onnx2tf_gpu" -osd -cind image ".\out\image_input.npy"; Pop-Location
```

Only the fourth 3D mode (`AppState.DepthMode == 3`) uses these new exports.
The Java bridge tries NNAPI/Hexagon first (two timed warm-ups, accepted only
when the second is <= 50 ms); a rejection is cached in the internal cache
directory keyed by OS build fingerprint + model file length/mtime, so later
launches on the same device/model skip the NNAPI probe. The GPU fallback is the
leaner NPU-architecture FP16 export
(`zipdepth_base_npu_512x288_fp16_v3.tflite`), with the old GPU model kept as a
secondary fallback if the new FP16 export fails to compile/run. In all
ZipDepth modes (Neural, Hybrid keyframes, Neural NPU) the C# layer hands raw
bottom-up RGBA readback to the Java worker (flip + RGB + quantization happen
there) and runs the BuildDepthMap post pass on a dedicated background C# thread
(Hybrid keyframes keep the extra second blur). On Quest 3 NNAPI currently has
no accelerator HAL, so the INT8 probe runs on CPU/XNNPACK (~85-256 ms) and is
rejected in favor of the FP16 GPU model.
