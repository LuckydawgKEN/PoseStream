"""
Shared pose helpers for the gesture-AI tools (collector / trainer / inferrer).
Uses the lightweight PoseLandmarker (body only) - fast, and enough to classify
whole-body poses.
"""
import os
import numpy as np
import mediapipe as mp
from mediapipe.tasks import python as mp_python
from mediapipe.tasks.python import vision

HERE  = os.path.dirname(os.path.abspath(__file__))
MODEL = os.path.join(HERE, "..", "..", "models", "pose_landmarker_lite.task")

# The poses we teach the classifier. SINGLE SOURCE OF TRUTH for every AI tool
# (collector, trainer, inferrer all import this). Rename/add freely (keep <=9).
CLASSES = ["idle", "tpose", "both_up", "left_up", "right_up"]


def make_landmarker():
    """Create a body PoseLandmarker in VIDEO mode."""
    if not os.path.exists(MODEL):
        raise SystemExit(f"Model not found: {MODEL}")
    opts = vision.PoseLandmarkerOptions(
        base_options=mp_python.BaseOptions(model_asset_path=MODEL),
        running_mode=vision.RunningMode.VIDEO,
        num_poses=1,
    )
    return vision.PoseLandmarker.create_from_options(opts)


def flat(lms):
    """PoseLandmarker returns a list-of-persons; return person 0's landmark list
    (or None). Also tolerates an already-flat list."""
    if not lms:
        return None
    return lms if hasattr(lms[0], "x") else lms[0]


def features_from_world(world):
    """Turn 33 world landmarks into a POSITION- and SCALE-invariant feature
    vector the classifier can learn from.

    * world landmarks are already centred at the hips -> position invariant
    * we divide by the torso length (shoulder->hip) -> scale invariant
      (so it works whether you're near or far from the camera)
    Returns a flat array of 33*3 = 99 numbers.
    """
    a = np.array([[l.x, l.y, l.z] for l in world], dtype=float)   # (33, 3)
    torso = np.linalg.norm(a[11] - a[23]) + 1e-6                  # L-shoulder..L-hip
    return (a / torso).flatten()


# how confident the body must be before we use a frame (skip half-detections)
def shoulders_visible(world, thresh=0.6):
    return world[11].visibility > thresh and world[12].visibility > thresh


def facing_camera(world, thresh=0.5):
    """Heuristic: are you FACING the camera? The face landmarks (nose=0,
    eyes=2 & 5) are only well-seen from the front; when your back is turned
    their visibility drops. This rejects unreliable back-facing frames.
    Lower `thresh` if it's too strict, raise it if back frames sneak in."""
    return (world[0].visibility > thresh and
            world[2].visibility > thresh and
            world[5].visibility > thresh)
