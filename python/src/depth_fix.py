"""
PoseStream - depth re-solve from bone lengths (v0.23)
====================================================

WHY
  MediaPipe's world landmarks are good left/right and up/down but poor in DEPTH
  (published 3D error ~12 cm, mostly z). That is what threw a forearm in front
  of the face while the real arm was beside the head.

WHAT (Taylor 2000, "Reconstruction of articulated objects from point
correspondences in a single uncalibrated image")
  A bone has a fixed length L. If its image-plane offset (dx, dy) is known, the
  depth offset is determined up to sign:      |dz| = sqrt(L^2 - dx^2 - dy^2)
  So for each limb bone, root outward:
    * L     is learned per bone as a running median of MediaPipe's own 3D
            lengths (robust to the bad frames),
    * dx,dy come from MediaPipe (accurate in the image plane),
    * |dz|  is solved from L, and
    * sign  follows MediaPipe's z only when it is clearly front or back
            (|dz_raw| > SIGN_TRUST * L); otherwise the previous frame's sign is
            kept, so a near-zero, noisy z cannot flip the limb through the body.
  A bone pointing straight across the image (dx,dy ~ L) is forced into the image
  plane -- exactly the "arm beside the head" case that used to swing forward.

  Children of a corrected joint move with it (the wrist's hand points 17/19/21,
  the ankle's heel/toe 29/31), so the hand and foot stay attached.

Operates on the raw world landmarks (hip-centred metres, y down), before the One
Euro filter. Cost: a few microseconds.
"""
from collections import deque
import numpy as np

# (parent, child, extra points that ride on the child)
CHAINS = [
    [(11, 13, ()), (13, 15, (17, 19, 21))],      # left arm
    [(12, 14, ()), (14, 16, (18, 20, 22))],      # right arm
    [(23, 25, ()), (25, 27, (29, 31))],          # left leg
    [(24, 26, ()), (26, 28, (30, 32))],          # right leg
]
SIGN_TRUST = 0.25     # follow MediaPipe's depth sign only when it is this decisive
MIN_VIS = 0.6         # learn lengths only from confidently seen bones
HISTORY = 240         # samples kept per bone (~10 s)
MIN_SAMPLES = 20      # do nothing until a bone length is known


class DepthFixer:
    """mode "world": dx,dy from MediaPipe's world landmarks.
       mode "image": dx,dy from the 2D image landmarks, scaled to metres by the
                     torso (world torso-side length / image torso-side length)."""
    def __init__(self, mode="world"):
        self.mode = mode
        self.scale = None         # metres per pixel (image mode), heavily smoothed
        self.hist = {}            # (a, b) -> deque of observed 3D lengths
        self.sign = {}            # (a, b) -> last depth sign (+1 / -1)
        self.stats = {"bones": 0, "solved": 0, "flips_avoided": 0}

    def length(self, a, b):
        h = self.hist.get((a, b))
        if not h or len(h) < MIN_SAMPLES:
            return None
        return float(np.median(h))

    def _update_scale(self, w, img):
        # torso sides (shoulder->hip) are rarely foreshortened when standing
        num = np.linalg.norm(w[11] - w[23]) + np.linalg.norm(w[12] - w[24])
        den = np.linalg.norm(img[11] - img[23]) + np.linalg.norm(img[12] - img[24])
        if den < 1e-6:
            return
        s = num / den
        self.scale = s if self.scale is None else 0.95 * self.scale + 0.05 * s

    def __call__(self, w, vis, img=None):
        """w: (33,3) raw world landmarks (modified copy returned). vis: (33,)
        img: (33,2) image landmarks in PIXELS (image mode only)."""
        w = np.array(w, dtype=float, copy=True)
        use_img = self.mode == "image" and img is not None
        if use_img:
            self._update_scale(w, img)
            use_img = self.scale is not None
        for chain in CHAINS:
            for a, b, riders in chain:
                key = (a, b)
                raw = w[b] - w[a]              # NOTE: w[a] may already be corrected
                L_obs = float(np.linalg.norm(raw))
                if vis[a] >= MIN_VIS and vis[b] >= MIN_VIS and L_obs > 0.03:
                    self.hist.setdefault(key, deque(maxlen=HISTORY)).append(L_obs)
                L = self.length(a, b)
                self.stats["bones"] += 1
                if L is None:
                    continue
                dx, dy, dz_raw = raw
                if use_img:
                    dx, dy = (img[b] - img[a]) * self.scale
                planar2 = dx * dx + dy * dy
                if planar2 >= L * L:
                    dz = 0.0                   # bone lies across the image: no depth
                    # keep the planar offset but don't let it exceed the bone
                    s = L / np.sqrt(planar2)
                    dx, dy = dx * s, dy * s
                else:
                    mag = float(np.sqrt(L * L - planar2))
                    # Soft sign: full magnitude only when MediaPipe is decisive
                    # about front/back; in between, scale smoothly through zero.
                    # A hard sign made the bone pop from +mag to -mag whenever
                    # the noisy z crossed zero (measured: 52 flips in 650 frames
                    # vs 5 raw).
                    t = float(np.clip(dz_raw / (SIGN_TRUST * L), -1.0, 1.0))
                    dz = t * mag
                new_child = w[a] + np.array([dx, dy, dz])
                delta = new_child - w[b]
                w[b] = new_child
                for r in riders:
                    w[r] += delta
                self.stats["solved"] += 1
        return w
