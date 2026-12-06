"""
PoseStream - InstantHMR GPU mode (v0.24)
=======================================

WHAT
  InstantHMR (Naturalpad-studio, Apache-2.0 code; SAM-License weights) recovers a
  metric 3D body with hands from one image, on the GPU. On PoseStream's test clip
  (RTX 4070 laptop) it gave: arms folded correctly where MediaPipe crossed them
  low, hands on 100% of frames (MediaPipe ~45-58%), half the wrist roll, and
  -- with PoseStream's One Euro filter on top -- the same jitter as MediaPipe.

HOW IT FITS
  MediaPipe still runs (CPU): it finds the person, drives the subject lock, the
  visibility gating and the on-screen position. InstantHMR replaces the 3D body
  and hands. It runs on the frame in a worker thread, placed by the PREVIOUS
  frame's person box, so the GPU and the CPU body model overlap (~33 ms/frame).

  Output is converted to PoseStream's own layout -- BlazePose 33 (hip-centred
  metres, y down) and MediaPipe-order 21-point hands -- so nothing downstream
  (filters, UDP packet, Unity) changes.

DEVICE
  "dml" (DirectML: any DirectX 12 GPU, one small DLL) or "cuda" (needs the CUDA
  libraries, ~2.4 GB). "auto" picks whichever this onnxruntime build has.
"""
import glob
import os
import sys
from concurrent.futures import ThreadPoolExecutor

import numpy as np


def _cuda_dll_dirs():
    """onnxruntime-gpu on Windows: cuDNN loads its sub-libraries through the
    normal DLL search path, which misses pip's nvidia/*/bin folders (and the
    frozen app's copies of them)."""
    roots = [os.path.join(sys.prefix, "Lib", "site-packages", "nvidia")]
    if getattr(sys, "frozen", False):
        roots.append(os.path.join(sys._MEIPASS, "nvidia"))
    for root in roots:
        for d in glob.glob(os.path.join(root, "*", "bin")):
            try:
                os.add_dll_directory(d)
            except (OSError, AttributeError):
                pass
            os.environ["PATH"] = d + os.pathsep + os.environ.get("PATH", "")


# ---- MHR70 -> PoseStream layouts (verified by rendering on the test clip) ------
def _finger(tip):            # MHR lists tip, first, second, third joint; MediaPipe runs base -> tip
    return [tip + 3, tip + 2, tip + 1, tip]


L_HAND = [62] + _finger(42) + _finger(46) + _finger(50) + _finger(54) + _finger(58)
R_HAND = [41] + _finger(21) + _finger(25) + _finger(29) + _finger(33) + _finger(37)
BP33 = [0, 1, 1, 1, 2, 2, 2, 3, 4, 0, 0,            # face (eyes/ears approximated)
        5, 6, 7, 8, 62, 41,                          # shoulders, elbows, wrists
        61, 40, 49, 28, 45, 24,                      # pinky / index / thumb knuckles
        9, 10, 11, 12, 13, 14,                       # hips, knees, ankles
        17, 20, 15, 18]                              # heels, big toes


class HmrResult:
    __slots__ = ("body", "lhand", "rhand", "lhand2d", "rhand2d")

    def __init__(self, body, lhand, rhand, lhand2d, rhand2d):
        self.body = body            # (33,3) hip-centred metres, BlazePose order
        self.lhand = lhand          # (21,3) hand-centred metres, MediaPipe order
        self.rhand = rhand
        self.lhand2d = lhand2d      # (21,2) normalised image coords
        self.rhand2d = rhand2d


class HmrBackend:
    def __init__(self, model_path, device="auto"):
        _cuda_dll_dirs()
        import onnxruntime as ort
        if device == "auto":
            have = ort.get_available_providers()
            device = "dml" if "DmlExecutionProvider" in have else ("cuda" if "CUDAExecutionProvider" in have else None)
            if device is None:
                raise RuntimeError("no GPU execution provider in this onnxruntime build "
                                   f"(have {have}); InstantHMR on the CPU is too slow for live use")
        from instanthmr import InstantHMR
        from instanthmr.smoothing import PoseFilter
        self.hmr = InstantHMR(model_path, device=device, pose_filter=PoseFilter("one-euro"))
        self.hmr.with_mesh = False          # PoseStream needs the joints, not the mesh
        self.hmr.warmup()
        self.device = device
        self.provider = self.hmr.provider
        self.box = None
        self._pool = ThreadPoolExecutor(max_workers=1, thread_name_prefix="hmr")
        self._job = None
        self._wh = (1, 1)

    def update_box(self, pose_img, W, H):
        """Person box for the NEXT frame, from MediaPipe's image landmarks."""
        if pose_img is None:
            self.box = None
            return
        xs = np.array([l.x for l in pose_img]) * W
        ys = np.array([l.y for l in pose_img]) * H
        x1, y1, x2, y2 = xs.min(), ys.min(), xs.max(), ys.max()
        px, py = (x2 - x1) * 0.08, (y2 - y1) * 0.06
        self.box = [max(0.0, x1 - px), max(0.0, y1 - 2 * py), min(W, x2 + px), min(H, y2 + py)]

    def submit(self, rgb, t_seconds):
        self._job = None
        if self.box is None:
            return
        self._wh = (rgb.shape[1], rgb.shape[0])
        self._job = self._pool.submit(self.hmr.predict, rgb, [self.box], None, None, t_seconds)

    def collect(self):
        """This frame's result, or None (no box yet, or nobody found)."""
        if self._job is None:
            return None
        try:
            preds = self._job.result()
        except Exception as e:
            print("InstantHMR frame failed:", e)
            return None
        finally:
            self._job = None
        if not preds:
            return None
        p = preds[0]
        j3 = np.asarray(p.joints_3d_local, dtype=float)      # metres; camera axes x right, y down, z forward
        j2 = np.asarray(p.joints_2d, dtype=float)
        W, H = self._wh
        hip = (j3[9] + j3[10]) / 2.0
        body = j3[BP33] - hip
        lh, rh = j3[L_HAND], j3[R_HAND]
        n2 = np.array([1.0 / W, 1.0 / H])
        return HmrResult(body, lh - lh.mean(axis=0), rh - rh.mean(axis=0), j2[L_HAND] * n2, j2[R_HAND] * n2)

    def close(self):
        self._pool.shutdown(wait=True)
