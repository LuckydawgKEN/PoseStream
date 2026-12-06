"""
Run InstantHMR on the test clip and write PoseStream-format packets, so Unity's
VerifyHands replay can score and render it exactly like the MediaPipe pipeline.

    .venv-hmr/Scripts/python.exe bench_hmr.py <clip.mp4> <out.jsonl> [model] [fit] [device] [filter]

Person boxes come from MediaPipe pose (CPU) on the same frame -- InstantHMR's
own RF-DETR detector needs PyTorch and is the slow stage anyway (~27 ms).
The timing reported is InstantHMR alone.
"""
import os as _os, sys as _sys, glob as _glob
# cuDNN loads its sub-libraries (engines, nvrtc) through the normal DLL search
# path, which does not include the pip-installed nvidia/*/bin folders on
# Windows -> CUDNN_STATUS_SUBLIBRARY_LOADING_FAILED. Put them on it.
for _d in _glob.glob(_os.path.join(_sys.prefix, "Lib", "site-packages", "nvidia", "*", "bin")):
    _os.add_dll_directory(_d)
    _os.environ["PATH"] = _d + _os.pathsep + _os.environ["PATH"]
import json
import os
import sys
import time

import cv2
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "InstantHMR"))
from instanthmr import InstantHMR, resolve_model  # noqa: E402

import mediapipe as mp  # noqa: E402
from mediapipe.tasks import python as mp_python  # noqa: E402
from mediapipe.tasks.python import vision  # noqa: E402

clip, out_path = sys.argv[1], sys.argv[2]
model = sys.argv[3] if len(sys.argv) > 3 else "medium"
fit = int(sys.argv[4]) if len(sys.argv) > 4 else 2
device = sys.argv[5] if len(sys.argv) > 5 else "cuda"
filt = sys.argv[6] if len(sys.argv) > 6 else "one-euro"

# ---- MHR70 -> BlazePose 33 / MediaPipe hand 21 -------------------------------
# MHR fingers are listed tip, first_joint, second_joint, third_joint; third is
# the knuckle nearest the palm. MediaPipe order per finger runs base -> tip.
def finger(base):           # base index of "<side>_<finger>_tip"
    return [base + 3, base + 2, base + 1, base]
L_HAND = [62] + finger(42) + finger(46) + finger(50) + finger(54) + finger(58)
R_HAND = [41] + finger(21) + finger(25) + finger(29) + finger(33) + finger(37)
BP = {0: 0, 1: 1, 2: 1, 3: 1, 4: 2, 5: 2, 6: 2, 7: 3, 8: 4, 9: 0, 10: 0,
      11: 5, 12: 6, 13: 7, 14: 8, 15: 62, 16: 41,
      17: 61, 18: 40, 19: 49, 20: 28, 21: 45, 22: 24,      # pinky / index / thumb knuckles
      23: 9, 24: 10, 25: 11, 26: 12, 27: 13, 28: 14,
      29: 17, 30: 20, 31: 15, 32: 18}

def objs(arr, vis=None):
    o = []
    for i, p in enumerate(arr):
        d = {"x": round(float(p[0]), 4), "y": round(float(p[1]), 4), "z": round(float(p[2]), 4)}
        if vis is not None:
            d["v"] = vis
        o.append(d)
    return o

# ---- models -------------------------------------------------------------------
kw = {}
if filt != "none":
    try:
        from instanthmr import smoothing
        cls = [getattr(smoothing, n) for n in dir(smoothing) if "filter" in n.lower() and isinstance(getattr(smoothing, n), type)]
        print("filters available:", [c.__name__ for c in cls])
    except Exception as e:
        print("no smoothing module:", e)
from instanthmr.smoothing import PoseFilter
hmr = InstantHMR(resolve_model(model, fit=fit), device=device,
                 pose_filter=PoseFilter("one-euro") if filt in ("one-euro", "both") else None)
# optionally the SAME One Euro filter PoseStream applies to MediaPipe (pose_sender.py)
sys.path.insert(0, os.path.join(HERE, "..", "python", "src"))
from one_euro import OneEuroFilter
oe_body = OneEuroFilter(min_cutoff=0.8, beta=0.4) if filt in ("ours", "both") else None
oe_l = OneEuroFilter(min_cutoff=1.2, beta=0.6) if oe_body else None
oe_r = OneEuroFilter(min_cutoff=1.2, beta=0.6) if oe_body else None
print("InstantHMR provider:", hmr.provider)
pose = vision.PoseLandmarker.create_from_options(vision.PoseLandmarkerOptions(
    base_options=mp_python.BaseOptions(model_asset_path=os.path.join(HERE, "..", "python", "models", "pose_landmarker_full.task")),
    running_mode=vision.RunningMode.VIDEO, num_poses=1))

cap = cv2.VideoCapture(clip)
t_hmr, n, i = 0.0, 0, 0
with open(out_path, "w", encoding="utf-8") as f:
    while True:
        ok, frame = cap.read()
        if not ok:
            break
        i += 1
        frame = cv2.flip(frame, 1)
        rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)
        H, W = rgb.shape[:2]
        res = pose.detect_for_video(mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb), i * 33)
        if not res.pose_landmarks:
            continue
        pl = res.pose_landmarks[0]
        xs = np.array([l.x for l in pl]) * W; ys = np.array([l.y for l in pl]) * H
        x1, y1, x2, y2 = xs.min(), ys.min(), xs.max(), ys.max()
        pw, ph = (x2 - x1) * 0.08, (y2 - y1) * 0.06
        box = [max(0, x1 - pw), max(0, y1 - ph * 2), min(W, x2 + pw), min(H, y2 + ph)]
        t0 = time.perf_counter()
        preds = hmr.predict(rgb, [box], timestamp=i / 30.0)
        t_hmr += time.perf_counter() - t0
        n += 1
        if not preds:
            continue
        p = preds[0]
        j3 = np.asarray(p.joints_3d_local, dtype=float)   # metres, camera axes (x right, y down, z forward)
        j2 = np.asarray(p.joints_2d, dtype=float)         # pixels
        hip = (j3[9] + j3[10]) / 2.0
        body = np.array([j3[BP[k]] for k in range(33)]) - hip
        neck = (body[11] + body[12]) / 2.0
        hip2 = (j2[9] + j2[10]) / 2.0
        sh_w = float(np.hypot((j2[5][0] - j2[6][0]) / W, (j2[5][1] - j2[6][1]) / H))
        lh = j3[L_HAND] - j3[L_HAND].mean(axis=0)
        rh = j3[R_HAND] - j3[R_HAND].mean(axis=0)
        if oe_body is not None:
            now = i / 30.0
            body = oe_body(body.reshape(-1), now).reshape(-1, 3)
            neck = (body[11] + body[12]) / 2.0
            lh = oe_l(lh.reshape(-1), now).reshape(-1, 3)
            rh = oe_r(rh.reshape(-1), now).reshape(-1, 3)
        pkt = {"t": int(i * 33), "pose": objs(body, 0.95),
               "neck": {"x": round(float(neck[0]), 4), "y": round(float(neck[1]), 4), "z": round(float(neck[2]), 4)},
               "root": {"x": round(hip2[0] / W, 4), "y": round(hip2[1] / H, 4), "s": round(sh_w, 4)},
               "lhand": objs(lh), "rhand": objs(rh)}
        f.write(json.dumps(pkt) + "\n")
print(f"InstantHMR {model} fit={fit} on {device}: frames={n} model stage={1000 * t_hmr / max(n, 1):.1f} ms/frame (~{n / max(t_hmr, 1e-9):.0f} fps) -> {out_path}")
