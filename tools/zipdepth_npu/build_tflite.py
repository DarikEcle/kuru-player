"""Build TFLite artifacts from the onnx2tf SavedModel of ZipDepth-base-NPU.

Two variants are produced:
  * fp16 weights, float32 I/O  (same contract as the existing GPU model)
  * full INT8, int8 I/O        (for the NNAPI/Hexagon pilot)

Run with the project venv:
  tools/zipdepth_npu/.venv/Scripts/python.exe tools/zipdepth_npu/build_tflite.py
"""
import os
import sys
import glob
import numpy as np

os.environ.setdefault("TF_CPP_MIN_LOG_LEVEL", "2")
import tensorflow as tf  # noqa: E402

ROOT = os.path.dirname(os.path.abspath(__file__))
SAVED_MODEL = os.path.join(ROOT, "out", "onnx2tf_npu")
OUT_DIR = os.path.join(ROOT, "out")
H, W = 288, 512


def log(*a):
    print(*a, flush=True)


def load_frames():
    """Representative RGB frames (0..1, float32) for INT8 calibration."""
    frames = []
    # 1) example still + qualitative images from the upstream repository
    try:
        from PIL import Image
        for p in glob.glob(os.path.join(ROOT, "src", "assets", "**", "*.jpg"), recursive=True):
            im = Image.open(p).convert("RGB").resize((W, H), Image.BILINEAR)
            frames.append(np.asarray(im, dtype=np.float32) / 255.0)
        for p in glob.glob(os.path.join(ROOT, "src", "assets", "**", "*.png"), recursive=True):
            im = Image.open(p).convert("RGB").resize((W, H), Image.BILINEAR)
            frames.append(np.asarray(im, dtype=np.float32) / 255.0)
    except Exception as e:
        log("image frames failed:", e)

    # 2) frames from the bundled example clip and any local sample videos
    try:
        import cv2
        clips = glob.glob(os.path.join(ROOT, "src", "assets", "**", "*.mp4"), recursive=True)
        clips += glob.glob(os.path.join(ROOT, "calib", "*.mp4"))
        clips += glob.glob(os.path.join(ROOT, "calib", "*.mkv"))
        for clip in clips[:8]:
            cap = cv2.VideoCapture(clip)
            n = int(cap.get(cv2.CAP_PROP_FRAME_COUNT) or 0)
            if n <= 0:
                n = 60
            picks = np.linspace(0, max(0, n - 1), 60).astype(int)
            for idx in picks:
                cap.set(cv2.CAP_PROP_POS_FRAMES, int(idx))
                ok, fr = cap.read()
                if not ok or fr is None:
                    continue
                fr = cv2.cvtColor(fr, cv2.COLOR_BGR2RGB)
                fr = cv2.resize(fr, (W, H), interpolation=cv2.INTER_LINEAR)
                frames.append(fr.astype(np.float32) / 255.0)
            cap.release()
    except Exception as e:
        log("video frames failed:", e)

    # 3) deterministic synthetic fallbacks so calibration never ends up empty
    rng = np.random.default_rng(7)
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    for i in range(16):
        g = (xx / W * (0.3 + 0.4 * rng.random()) + yy / H * (0.2 + 0.4 * rng.random()))
        img = np.stack([g, g * 0.8 + 0.1, 1.0 - g], axis=-1)
        img += rng.normal(0.0, 0.03, img.shape).astype(np.float32)
        frames.append(np.clip(img, 0.0, 1.0))
    return frames


def representative_dataset(frames):
    def gen():
        for f in frames:
            yield [np.ascontiguousarray(f[None, :, :, :], dtype=np.float32)]
    return gen


def write_tflite(path, data):
    """Write TFLite with min_runtime_version compatible with the app runtime.

    The app bundles TFLite 2.15.0 while this converter is TF 2.18; the graph
    only uses old builtin ops and was verified to load/invoke under TF 2.15.1
    after lowering the metadata version string.
    """
    data = data.replace(b"2.18.1", b"2.15.0")
    with open(path, "wb") as f:
        f.write(data)
    log("wrote", path, len(data))
    inspect_tflite(path)


def inspect_tflite(path):
    try:
        from ai_edge_litert.interpreter import Interpreter
        it = Interpreter(model_path=path)
        it.allocate_tensors()
        i = it.get_input_details()[0]
        o = it.get_output_details()[0]
        log("  tflite", os.path.basename(path),
            "in", i["shape"].tolist(), i["dtype"],
            "out", o["shape"].tolist(), o["dtype"],
            "bytes", os.path.getsize(path))
        return i, o
    except Exception as e:
        log("  inspect failed:", e)
        return None, None


def main():
    if not os.path.isdir(SAVED_MODEL):
        log("missing SavedModel:", SAVED_MODEL)
        sys.exit(1)

    conv = tf.lite.TFLiteConverter.from_saved_model(SAVED_MODEL)
    conv.optimizations = [tf.lite.Optimize.DEFAULT]
    conv.target_spec.supported_types = [tf.float16]
    conv.inference_input_type = tf.float32
    conv.inference_output_type = tf.float32
    fp16 = conv.convert()
    p_fp16 = os.path.join(OUT_DIR, "zipdepth_base_npu_288x512_fp16.tflite")
    write_tflite(p_fp16, fp16)

    frames = load_frames()
    log("calibration frames:", len(frames))
    # INT8 with int8 I/O for the NNAPI/Hexagon pilot.
    try:
        conv = tf.lite.TFLiteConverter.from_saved_model(SAVED_MODEL)
        conv.optimizations = [tf.lite.Optimize.DEFAULT]
        conv.representative_dataset = representative_dataset(frames)
        conv.target_spec.supported_ops = [tf.lite.OpsSet.TFLITE_BUILTINS_INT8]
        conv.inference_input_type = tf.int8
        conv.inference_output_type = tf.int8
        int8 = conv.convert()
        p_int8 = os.path.join(OUT_DIR, "zipdepth_base_npu_288x512_int8.tflite")
        write_tflite(p_int8, int8)
    except Exception as e:
        log("INT8 conversion failed:", repr(e))

    # Float32 reference (useful for host comparison).
    try:
        conv = tf.lite.TFLiteConverter.from_saved_model(SAVED_MODEL)
        fp32 = conv.convert()
        p_fp32 = os.path.join(OUT_DIR, "zipdepth_base_npu_288x512_fp32.tflite")
        write_tflite(p_fp32, fp32)
    except Exception as e:
        log("FP32 conversion failed:", repr(e))


if __name__ == "__main__":
    main()
