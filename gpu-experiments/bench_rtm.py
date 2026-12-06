"""
Benchmark rtmlib RTMW (whole-body, 133 keypoints incl. 2x21 hands) on the test
clip, GPU vs CPU, against PoseStream's MediaPipe numbers.

    .venv-rtm/Scripts/python.exe bench_rtm.py <clip.mp4> <mode> <device> [frames]
mode: performance | balanced | lightweight     device: cuda | tensorrt | cpu
"""
import os as _os, sys as _sys, glob as _glob
# cuDNN loads its sub-libraries (engines, nvrtc) through the normal DLL search
# path, which does not include the pip-installed nvidia/*/bin folders on
# Windows -> CUDNN_STATUS_SUBLIBRARY_LOADING_FAILED. Put them on it.
for _d in _glob.glob(_os.path.join(_sys.prefix, "Lib", "site-packages", "nvidia", "*", "bin")):
    _os.add_dll_directory(_d)
    _os.environ["PATH"] = _d + _os.pathsep + _os.environ["PATH"]
import sys
import time
import numpy as np
import cv2
import onnxruntime as ort

try:
    ort.preload_dlls()            # load CUDA/cuDNN from the nvidia-* pip wheels
except Exception as e:
    print("preload_dlls:", e)

from rtmlib import Wholebody

clip, mode, device = sys.argv[1], sys.argv[2], sys.argv[3]
limit = int(sys.argv[4]) if len(sys.argv) > 4 else 650

model = Wholebody(mode=mode, backend="onnxruntime", device=device)
cap = cv2.VideoCapture(clip)
frames = []
while len(frames) < limit:
    ok, f = cap.read()
    if not ok:
        break
    frames.append(cv2.flip(f, 1))     # same mirroring as pose_sender

# warm-up (first CUDA/TensorRT calls build kernels/engines)
for f in frames[:5]:
    model(f)

t_det, t_pose, n = 0.0, 0.0, 0
hand_l = hand_r = 0
wrist_scores = []
box = None
for f in frames:
    t0 = time.perf_counter()
    bboxes = model.det_model(f)
    t1 = time.perf_counter()
    if len(bboxes):
        # keep the largest person (single-subject app)
        areas = [(b[2] - b[0]) * (b[3] - b[1]) for b in bboxes]
        box = [bboxes[int(np.argmax(areas))]]
    if box is None:
        continue
    kpts, scores = model.pose_model(f, bboxes=box)
    t2 = time.perf_counter()
    t_det += t1 - t0; t_pose += t2 - t1; n += 1
    s = scores[0]
    # COCO-WholeBody: 91-111 left hand, 112-132 right hand (person's own sides)
    if s[91:112].mean() > 0.5: hand_l += 1
    if s[112:133].mean() > 0.5: hand_r += 1
    wrist_scores.append((s[9], s[10]))

ws = np.array(wrist_scores)
print(f"RTMW {mode} on {device}: frames={n}  detector={1000*t_det/n:.1f} ms  pose={1000*t_pose/n:.1f} ms  "
      f"total={1000*(t_det+t_pose)/n:.1f} ms (~{n/(t_det+t_pose):.0f} fps)  "
      f"hands found (mean kpt score>0.5): L={100*hand_l/n:.1f}% R={100*hand_r/n:.1f}%  "
      f"wrist score L/R={ws[:,0].mean():.2f}/{ws[:,1].mean():.2f}")
