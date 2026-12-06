"""
PoseStream - pose-guided hand tracking
=====================================

WHY THIS EXISTS
  The standalone HandLandmarker looks for palms in the WHOLE frame, which it
  first shrinks to 192x192. At full-body distance a hand is ~30-40 px tall in a
  ~900 px frame, i.e. ~7 px after shrinking -- too small to find, and too few
  pixels for good fingers when it is found. Hands were detected on ~2% of
  frames at performing distance.

  It also decided LEFT vs RIGHT purely from its own handedness classifier,
  which flips when the hands cross or overlap, so the avatar's hands swapped.

WHAT THIS DOES INSTEAD (the same idea MediaPipe Holistic uses internally)
  1. The body model already knows where each wrist, elbow and knuckle is.
     For each arm we cut a square around the hand out of the FULL-resolution
     camera frame and scale it up to CROP_PX. The hand now fills the image.
  2. The hand model runs on each crop. A crop can contain both hands when they
     cross, so every detection becomes a candidate.
  3. Candidates are assigned to the left/right arm by distance from the hand's
     wrist to the BODY's wrist -- geometry, not appearance -- so crossing the
     hands cannot swap them. Anything too far from either wrist is rejected.
  4. A hand must be accepted for STABLE_FRAMES frames in a row before it is
     reported, so one bad detection cannot become the avatar's finger pose.

  When an arm is not visible (no body, or wrist visibility low) the old
  full-frame search is used for that side, so nothing that worked before is
  lost.

Output per side ("lhand" = body landmark 15, "rhand" = body landmark 16, the
same convention Holistic used and the Unity driver was built against):
    HandObs(world=[21 landmarks], img=[(x,y) normalised full-frame], ...)
"""

import math
import os
from concurrent.futures import ThreadPoolExecutor
import numpy as np
import cv2
import mediapipe as mp
from mediapipe.tasks import python as mp_python
from mediapipe.tasks.python import vision

# Body landmark indices (BlazePose)
_ELBOW = {"lhand": 13, "rhand": 14}
_WRIST = {"lhand": 15, "rhand": 16}
_PINKY = {"lhand": 17, "rhand": 18}
_INDEX = {"lhand": 19, "rhand": 20}
SIDES = ("lhand", "rhand")

# ---- tuning -------------------------------------------------------------------
CROP_PX = 256            # crops are resampled to this square before inference
MIN_CROP_FULL_PX = 96    # never crop smaller than this many full-res pixels
WRIST_VIS_MIN = 0.35     # below this the body's wrist is a guess -> full-frame search
ACCEPT_DIST = 0.45       # max hand-wrist to body-wrist distance, in crop sizes
STABLE_FRAMES = 2        # consecutive accepted frames before a hand is reported
DEDUPE_DIST = 0.12       # two candidates closer than this (crop sizes) are one hand
# Speed knobs (env overrides are for benchmarking only)
ROI_NUM_HANDS = int(os.environ.get("PS_ROI_HANDS", "1"))  # 1 lets MediaPipe TRACK inside the crop
ALTERNATE = os.environ.get("PS_HAND_ALT", "0") == "1"      # refresh one arm per frame
# v0.23: MediaPipe Holistic's own hand ROI recipe (from its pose->hand graph):
# centre on the middle-finger base estimated as (2*index + pinky)/3, side
# 2 x |middle - wrist| x 2.7, shifted 0.1 toward the fingers, ROTATED so the
# wrist->middle direction points up. Our first crop was wrist-centred, smaller
# and never rotated.
ROTATED_CROP = os.environ.get("PS_ROTCROP", "1") == "1"
ROI_PRESENCE = float(os.environ.get("PS_ROI_PRESENCE", "0.4"))


class HandObs:
    __slots__ = ("world", "img", "score", "label", "source", "dist")

    def __init__(self, world, img, score, label, source, dist=0.0):
        self.world = world      # 21 MediaPipe world landmarks (metres, hand-centred)
        self.img = img          # 21 (x, y) normalised to the FULL frame
        self.score = score      # handedness confidence (a proxy for detection quality)
        self.label = label      # classifier's "Left"/"Right" (kept for diagnostics)
        self.source = source    # "roi" or "full"
        self.dist = dist        # wrist distance used for assignment (crop sizes)


def _make(model_path, mode, num_hands, det, presence=0.5):
    return vision.HandLandmarker.create_from_options(
        vision.HandLandmarkerOptions(
            base_options=mp_python.BaseOptions(model_asset_path=model_path),
            running_mode=mode,
            num_hands=num_hands,
            min_hand_detection_confidence=det,
            min_hand_presence_confidence=presence,
            min_tracking_confidence=0.5))


class _P3:
    """(x, y, z) point shaped like a MediaPipe landmark."""
    __slots__ = ("x", "y", "z")

    def __init__(self, x, y, z):
        self.x, self.y, self.z = x, y, z


class HandTracker:
    def __init__(self, model_path, full_frame_every=3):
        # One VIDEO-mode landmarker per arm. Because each crop follows its
        # wrist, the hand stays put inside the crop from frame to frame, which
        # is exactly what MediaPipe's tracker wants: it can skip palm detection
        # on most frames. num_hands=2 so a crop holding BOTH hands (arms
        # crossed) reports both and the geometry below picks the right one.
        self._roi = {s: _make(model_path, vision.RunningMode.VIDEO, ROI_NUM_HANDS, 0.3, ROI_PRESENCE) for s in SIDES}
        self._roi_cache = {s: [] for s in SIDES}
        # MediaPipe inference is native code and runs truly in parallel: the two
        # crops (and the caller's body model) overlap instead of queueing.
        # Measured: pose + 2 crops serial 69 ms/frame -> parallel 32 ms.
        self._pool = ThreadPoolExecutor(max_workers=3, thread_name_prefix="hands")
        self._pending = None
        # Full-frame search for arms the body model cannot see.
        self._full = _make(model_path, vision.RunningMode.VIDEO, 2, 0.5)
        self.full_frame_every = max(1, int(full_frame_every))
        self._full_cache = []                       # candidates from the last full scan
        self._streak = {s: 0 for s in SIDES}
        self.last_boxes = {s: None for s in SIDES}  # (x0, y0, size) in full-res px, for drawing
        self.label_agree = {"Left": [0, 0], "Right": [0, 0]}  # diagnostics: label vs arm

    # ------------------------------------------------------------------ ROI
    def _roi_box(self, side, pl, vis, W, H):
        """Square crop around one hand. Returns (A, size) or None, where A is the
        2x3 affine taking CROP pixels to FULL-frame pixels, and size is the crop
        side in full-frame pixels."""
        if pl is None or vis is None or vis[_WRIST[side]] < WRIST_VIS_MIN:
            return None
        P = lambda i: np.array([pl[i].x * W, pl[i].y * H])
        wrist, elbow = P(_WRIST[side]), P(_ELBOW[side])
        index, pinky = P(_INDEX[side]), P(_PINKY[side])
        forearm = float(np.linalg.norm(wrist - elbow))
        if ROTATED_CROP:
            middle = (2.0 * index + pinky) / 3.0
            hand = float(np.linalg.norm(middle - wrist))
            up = middle - wrist                       # wrist -> fingers
            if hand < 0.15 * forearm or hand < 2.0:   # knuckles collapsed onto the wrist
                up = wrist - elbow
                middle = wrist + up / (np.linalg.norm(up) + 1e-9) * 0.35 * forearm
                hand = 0.35 * forearm
            size = max(2.0 * hand * 2.7, 1.1 * forearm, MIN_CROP_FULL_PX)
            size = min(size, 0.8 * H)
            n = np.linalg.norm(up)
            u = up / n if n > 1e-6 else np.array([0.0, -1.0])
            ey = -u                                   # crop "down" = towards the wrist
            ex = np.array([ey[1], -ey[0]])            # keeps the image's handedness
            centre = middle + u * 0.1 * size          # shift_y -0.1: toward the fingers
        else:
            knuckles = (index + pinky) * 0.5
            palm = float(np.linalg.norm(knuckles - wrist))
            size = max(1.25 * forearm, 3.2 * palm, MIN_CROP_FULL_PX)
            size = min(size, 0.8 * H)
            u = knuckles - wrist
            if np.linalg.norm(u) < 2.0:
                u = wrist - elbow
            n = np.linalg.norm(u)
            u = u / n if n > 1e-6 else np.array([0.0, -1.0])
            centre = wrist + 0.22 * size * u
            ex, ey = np.array([1.0, 0.0]), np.array([0.0, 1.0])
        k = size / CROP_PX
        A = np.array([[ex[0] * k, ey[0] * k, 0.0],
                      [ex[1] * k, ey[1] * k, 0.0]], dtype=np.float64)
        A[:, 2] = centre - (A[:, 0] + A[:, 1]) * (CROP_PX / 2.0)
        return A, float(size)

    @staticmethod
    def _crop(rgb, box):
        A, _ = box
        out = cv2.warpAffine(rgb, A, (CROP_PX, CROP_PX),
                             flags=cv2.INTER_LINEAR | cv2.WARP_INVERSE_MAP,
                             borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0))
        return np.ascontiguousarray(out)

    @staticmethod
    def _box_corners(box):
        """Four corners in full-frame pixels (for drawing)."""
        A, _ = box
        c = np.array([[0, 0, 1], [CROP_PX, 0, 1], [CROP_PX, CROP_PX, 1], [0, CROP_PX, 1]], dtype=np.float64)
        return (A @ c.T).T

    # ------------------------------------------------------------------ main
    def _run_roi(self, side, rgb, box, ts_ms):
        crop = self._crop(rgb, box)
        res = self._roi[side].detect_for_video(
            mp.Image(image_format=mp.ImageFormat.SRGB, data=crop), ts_ms)
        A, _ = box
        H, W = rgb.shape[:2]
        # crop axes in the image (unit vectors): world landmarks come out in the
        # CROP's orientation, so rotate them back into camera axes
        ex = A[:, 0] / np.linalg.norm(A[:, 0]); ey = A[:, 1] / np.linalg.norm(A[:, 1])
        out = []
        for hw, hi, hd in zip(res.hand_world_landmarks, res.hand_landmarks, res.handedness):
            img = []
            for l in hi:
                px = A @ np.array([l.x * CROP_PX, l.y * CROP_PX, 1.0])
                img.append((px[0] / W, px[1] / H))
            world = [_P3(ex[0] * l.x + ey[0] * l.y, ex[1] * l.x + ey[1] * l.y, l.z) for l in hw]
            out.append(HandObs(world, img, hd[0].score, hd[0].category_name, "roi"))
        return out

    def _run_full(self, rgb, ts_ms):
        res = self._full.detect_for_video(
            mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb), ts_ms)
        return [HandObs(hw, [(l.x, l.y) for l in hi], hd[0].score, hd[0].category_name, "full")
                for hw, hi, hd in zip(res.hand_world_landmarks, res.hand_landmarks, res.handedness)]

    def submit(self, rgb, ts_ms, loop_i, pose_img, pose_vis):
        """Start hand inference for this frame in the background.

        pose_img/pose_vis come from the PREVIOUS frame, so the caller can run
        this frame's body model at the same time. The crops have ample margin
        for 33 ms of hand movement. Call collect() with THIS frame's body."""
        H, W = rgb.shape[:2]
        boxes, jobs = {}, {}
        for side in SIDES:
            box = self._roi_box(side, pose_img, pose_vis, W, H)
            boxes[side] = box
            self.last_boxes[side] = box
            if box is None:
                self._roi_cache[side] = []
            elif ALTERNATE and (loop_i + (side == "rhand")) % 2:
                pass                                 # reuse last result for this arm
            else:
                jobs[side] = self._pool.submit(self._run_roi, side, rgb, box, ts_ms)
        full_job = None
        if any(boxes[s] is None for s in SIDES):
            if loop_i % self.full_frame_every == 0:
                full_job = self._pool.submit(self._run_full, rgb, ts_ms)
        else:
            self._full_cache = []
        self._pending = (boxes, jobs, full_job, W, H)

    def collect(self, pose_img, pose_vis):
        """Finish this frame: wait for the hand jobs, assign hands to arms using
        the CURRENT body wrists. Returns {"lhand": HandObs|None, "rhand": ...}."""
        if self._pending is None:
            return {s: None for s in SIDES}
        boxes, jobs, full_job, W, H = self._pending
        self._pending = None
        cands = []
        for side in SIDES:
            if side in jobs:
                self._roi_cache[side] = jobs[side].result()
            if boxes[side] is not None:
                cands.extend(self._roi_cache[side])
        if full_job is not None:
            self._full_cache = full_job.result()
        if any(boxes[s] is None for s in SIDES):
            cands.extend(self._full_cache)

        # a box exists only if the previous frame had the arm; assignment also
        # needs this frame's wrist, so drop boxes whose arm vanished just now
        if pose_img is None:
            geo_boxes = {s: None for s in SIDES}
        else:
            geo_boxes = {s: (boxes[s] if pose_vis is not None and pose_vis[_WRIST[s]] >= WRIST_VIS_MIN else None)
                         for s in SIDES}
        out = self._assign(cands, geo_boxes, pose_img, W, H)

        # Debounce: report a side only after STABLE_FRAMES accepted frames.
        final = {}
        for side in SIDES:
            self._streak[side] = self._streak[side] + 1 if out[side] is not None else 0
            final[side] = out[side] if self._streak[side] >= STABLE_FRAMES else None
        return final

    # ------------------------------------------------------------ assignment
    def _assign(self, cands, boxes, pose_img, W, H):
        out = {s: None for s in SIDES}
        if not cands:
            return out

        # Merge duplicates: with arms crossed both crops see both hands.
        uniq = []
        ref = max([b[1] for b in boxes.values() if b] or [0.25 * H])
        for c in sorted(cands, key=lambda c: -c.score):
            wx, wy = c.img[0][0] * W, c.img[0][1] * H
            if all(math.hypot(wx - u.img[0][0] * W, wy - u.img[0][1] * H) > DEDUPE_DIST * ref
                   for u in uniq):
                uniq.append(c)

        # Geometry first: distance from each hand's wrist to each body wrist,
        # in units of that arm's crop size.
        def cost(side, c):
            b = boxes.get(side)
            if b is None or pose_img is None:
                return None
            bw = pose_img[_WRIST[side]]
            d = math.hypot(c.img[0][0] * W - bw.x * W, c.img[0][1] * H - bw.y * H)
            return d / b[1]

        have_geom = any(boxes[s] is not None for s in SIDES)
        if have_geom:
            best, best_total = None, float("inf")
            # Try every way of giving at most one candidate to each side.
            options = [None] + list(range(len(uniq)))
            for li in options:
                for ri in options:
                    if li is not None and li == ri:
                        continue
                    total, ok = 0.0, True
                    for side, ci in (("lhand", li), ("rhand", ri)):
                        if ci is None:
                            total += ACCEPT_DIST          # leaving a side empty costs the max
                            continue
                        c = cost(side, uniq[ci])
                        if c is None:
                            # no body wrist for this side: only full-frame hands, by label
                            c = ACCEPT_DIST * 0.9 if self._label_side(uniq[ci]) == side else None
                        if c is None or c > ACCEPT_DIST:
                            ok = False
                            break
                        total += c
                    if ok and total < best_total:
                        best_total, best = total, (li, ri)
            if best:
                for side, ci in zip(SIDES, best):
                    if ci is not None:
                        c = uniq[ci]
                        c.dist = cost(side, c) or 0.0
                        out[side] = c
                        if c.label in self.label_agree:
                            self.label_agree[c.label][0 if side == "lhand" else 1] += 1
            return out

        # No body at all: fall back to the classifier's labels (old behaviour).
        for c in uniq:
            side = self._label_side(c)
            if out[side] is None:
                out[side] = c
        return out

    @staticmethod
    def _label_side(c):
        # Matches the original split backend: on the mirrored frame the
        # classifier's "Left" was routed to lhand.
        return "lhand" if c.label == "Left" else "rhand"

    def close(self):
        self._pool.shutdown(wait=True)
        for lm in self._roi.values():
            lm.close()
        self._full.close()
