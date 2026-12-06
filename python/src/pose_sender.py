"""
PoseStream - POSE SENDER v2  (Holistic: body + hands + neck, smoothed)
======================================================================
Upgrades over v1:
  * HolisticLandmarker  -> body (33) + LEFT hand (21) + RIGHT hand (21)
  * derived NECK point  (midpoint of the two shoulders) so the avatar's
    head/neck can turn & tilt
  * only a single nose dot drawn instead of the dense face mesh
  * One Euro Filter smoothing -> the jitter is gone
  * richer packet: {t, pose[33], neck, lhand[21], rhand[21]}

Needs model:  python/models/holistic_landmarker.task
Run (from the `python` folder):
    .venv\\Scripts\\python.exe src\\pose_sender.py       (ESC to quit)
"""

import os
import re
import sys
import time
import socket
import json

# When the app launches us, stdout is a pipe, and Python block-buffers a pipe:
# our own messages -- "re-locked", and above all WHY the camera failed -- sat in
# a buffer and never reached the app, while MediaPipe's unbuffered C++ warnings
# did. Line-buffer so each message arrives as it is printed.
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(line_buffering=True)
    except Exception:
        pass

# ---- FAST PATH: list the cameras and exit ---------------------------------
# The app calls this to fill its camera dropdown, so it has to answer in
# milliseconds. It is handled HERE, before cv2 and mediapipe are imported,
# because those cost seconds and none of it is needed just to read device
# names. Output is one line of JSON on stdout, nothing else.
if "--list-cameras" in sys.argv:
    try:
        from pygrabber.dshow_graph import FilterGraph
        _names = FilterGraph().get_input_devices()
    except Exception as _exc:          # pygrabber missing, or a COM failure
        print(json.dumps({"error": str(_exc), "cameras": []}))
        raise SystemExit(0)
    print(json.dumps({"cameras": [{"n": i + 1, "name": nm}
                                  for i, nm in enumerate(_names)]}))
    raise SystemExit(0)

import cv2
import numpy as np
import mediapipe as mp
from mediapipe.tasks import python as mp_python
from mediapipe.tasks.python import vision

from one_euro import OneEuroFilter          # our jitter filter (same folder)
from camera import open_camera, FrameGrabber  # camera picker + threaded grab
from subject_lock import SubjectLock        # keeps the skeleton on ONE person
from preview_server import PreviewServer    # hands the view to the Unity app
from hand_tracker import HandTracker        # pose-guided hand crops (see hand_tracker.py)
from depth_fix import DepthFixer            # bone-length depth re-solve (see depth_fix.py)

# ---- add src/ to import path so `from one_euro import ...` works anywhere ----
# (kept simple: we run from the project, and src is the working import root)

# --------------------------------------------------------------------------
# COMMAND LINE
# Parsed by SHAPE rather than by position, so every documented form works and
# none is silently ignored:
#     pose_sender.py 1 960x540 holistic
#     pose_sender.py holistic 1 960x540     (same thing)
#     pose_sender.py holistic               (no longer a ValueError crash)
# "--parent <pid>" is consumed here too, so the PID can never be mistaken for
# a camera number.
# --------------------------------------------------------------------------
_tokens, _skip_next = [], False
for _a in sys.argv[1:]:
    if _skip_next:
        _skip_next = False
        continue
    if _a in ("--parent", "--video", "--seconds", "--out-video"):
        _skip_next = True
        continue
    _tokens.append(_a)

_FLAGS  = ("nowindow", "nopreview", "fullhands", "lite", "full", "nodepthfix", "depthimg", "nojumpfix",
           "hmr", "hmrdml", "hmrcuda", "mphands", "hmrhands")
_is_res = lambda t: re.fullmatch(r"\d+x\d+", t.lower()) is not None
_known  = lambda t: (t.lower() in ("split", "holistic") or t.lower() in _FLAGS
                     or _is_res(t) or t.isdigit())
ARG_BACKEND = next((t.lower() for t in _tokens if t.lower() in ("split", "holistic")), None)
ARG_RES     = next((t.lower() for t in _tokens if _is_res(t)), None)
ARG_CAM     = next((int(t) for t in _tokens if t.isdigit()), None)
ARG_FLAGS   = set(t.lower() for t in _tokens if t.lower() in _FLAGS)
_unknown    = [t for t in _tokens if not _known(t)]
if _unknown:
    print("ignoring unrecognised argument(s): " + " ".join(_unknown))
    print("usage: pose_sender.py [camera-number] [WIDTHxHEIGHT] [split|holistic]"
          " [nowindow] [nopreview] [fullhands]")

# nowindow : do not open the OpenCV window. The app shows these frames in half
#            its own window, so a second fullscreen window is just confusing.
#            NOTE: the ESC and L keys live on that window, so with nowindow the
#            app owns the lifecycle (it kills us, and the --parent watchdog is
#            the backstop).
# nopreview: do not serve frames at all -- plain headless sender.
# --video <file>: read a recorded clip instead of the webcam, as fast as it
# can be processed (no frame dropping), then print a summary. Used to compare
# hand tracking versions on the SAME footage.
VIDEO_PATH = None
for _i, _a in enumerate(sys.argv):
    if _a == "--video" and _i + 1 < len(sys.argv):
        VIDEO_PATH = sys.argv[_i + 1]
# --out-video <file>: also save the annotated frames (for reviewing tracking).
OUT_VIDEO = None
for _i, _a in enumerate(sys.argv):
    if _a == "--out-video" and _i + 1 < len(sys.argv):
        OUT_VIDEO = sys.argv[_i + 1]
_out_writer = None
# --seconds N: stop cleanly after N seconds (timed benchmark runs).
MAX_SECONDS = None
for _i, _a in enumerate(sys.argv):
    if _a == "--seconds" and _i + 1 < len(sys.argv):
        MAX_SECONDS = float(sys.argv[_i + 1])

SHOW_WINDOW   = "nowindow" not in ARG_FLAGS
SERVE_PREVIEW = "nopreview" not in ARG_FLAGS
# fullhands: the pre-v0.21 hand search (whole frame, classifier decides L/R).
#            Kept so the improvement can be measured side by side.
FULL_HANDS    = "fullhands" in ARG_FLAGS

# --------------------------------------------------------------------------
# UDP pipe to Unity
# --------------------------------------------------------------------------
UDP_IP, UDP_PORT = "127.0.0.1", 5005
sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)

# --------------------------------------------------------------------------
# Holistic model
# --------------------------------------------------------------------------
HERE  = os.path.dirname(os.path.abspath(__file__))


def res(*parts):
    """Locate a bundled data file.

    Running from source, data lives at  python/<parts>.
    Frozen by PyInstaller, it is unpacked next to the exe under sys._MEIPASS.
    Using this everywhere means the same code works both ways.
    """
    if getattr(sys, "frozen", False):
        return os.path.join(sys._MEIPASS, *parts)
    return os.path.join(HERE, "..", *parts)

MODEL = res("models", "holistic_landmarker.task")
if not os.path.exists(MODEL):
    raise SystemExit(f"Model not found: {MODEL}\nDownload holistic_landmarker.task into python/models/.")

options = vision.HolisticLandmarkerOptions(
    base_options=mp_python.BaseOptions(model_asset_path=MODEL),
    running_mode=vision.RunningMode.VIDEO,
    min_pose_detection_confidence=0.5,
    min_pose_landmarks_confidence=0.5,
    min_hand_landmarks_confidence=0.5,
)
landmarker = vision.HolisticLandmarker.create_from_options(options)

# --------------------------------------------------------------------------
# Optional standalone HAND model = the HYBRID fallback. Holistic only finds
# hands via the pose wrist, so if your arm is out of frame it misses them.
# This model scans the WHOLE frame independently and fills those gaps. It only
# runs on frames where Holistic is missing a hand, so normal FPS is unaffected.
# --------------------------------------------------------------------------
HAND_MODEL = res("models", "hand_landmarker.task")
SWAP_HANDEDNESS = False    # set True if fallback hands appear on the wrong side
hand_lm = None
if os.path.exists(HAND_MODEL):
    hand_lm = vision.HandLandmarker.create_from_options(
        vision.HandLandmarkerOptions(
            base_options=mp_python.BaseOptions(model_asset_path=HAND_MODEL),
            running_mode=vision.RunningMode.VIDEO,
            num_hands=2,
            min_hand_detection_confidence=0.5,
        ))
    print("Hand fallback: ON")
else:
    print("Hand fallback: OFF (models/hand_landmarker.task not found yet)")

# --------------------------------------------------------------------------
# DETECTION BACKEND:  "split" (default, fast)  or  "holistic" (original)
#
# Holistic runs body + hands + a 468-point FACE mesh we never use, and its hand
# sub-graphs are expensive: measured ~30 fps with no hands in frame but only
# ~12 fps once both hands appear. Face detection cannot be disabled.
#
# "split" runs the cheap pose_landmarker_lite EVERY frame (body stays smooth,
# which is what you actually see) and the standalone hand model only every
# HAND_EVERY frames. Measured per-frame cost: PoseLite 13.7 ms, Hands 13.4 ms,
# Holistic 17.5 ms (more with hands) -- so body-only runs much faster.
#
# Choose with a 3rd CLI arg:   pose_sender.py 1 960x540 holistic
# --------------------------------------------------------------------------
# Default "split": verified hand path, and measured ~2x faster at performing
# distance (25.3 fps / 41 ms vs holistic 13.1 fps / 89 ms, same spot, same run).
# Trade-off: holistic finds hands via the pose wrist, so it detects them
# slightly better at distance. Switch back with:  pose_sender.py 1 holistic
BACKEND = ARG_BACKEND or "split"

HAND_EVERY = 3        # split mode: refresh hands every N frames; reuse in between

pose_lm = None
if BACKEND == "split":
    # Body model: "full" by default (v0.22). Measured 26.8 ms vs lite 20.4 ms on
    # this laptop, and it runs in parallel with the hand crops, so the frame
    # rate holds; it is noticeably better on depth and feet. "lite" forces the
    # old model.  (MediaPipe has no GPU delegate on Windows -- tested.)
    _pm = "lite" if "lite" in ARG_FLAGS else "full"
    POSE_MODEL = res("models", f"pose_landmarker_{_pm}.task")
    if not os.path.exists(POSE_MODEL):
        POSE_MODEL = res("models", "pose_landmarker_lite.task"); _pm = "lite"
    print(f"body model: pose_landmarker_{_pm}")
    if not os.path.exists(POSE_MODEL):
        print("pose_landmarker_lite.task missing -> falling back to holistic")
        BACKEND = "holistic"
    else:
        pose_lm = vision.PoseLandmarker.create_from_options(
            vision.PoseLandmarkerOptions(
                base_options=mp_python.BaseOptions(model_asset_path=POSE_MODEL),
                running_mode=vision.RunningMode.VIDEO,
                num_poses=1,
                min_pose_detection_confidence=0.5))
print(f"backend: {BACKEND}")

# Pose-guided hands (split backend only): crops each hand out of the full-res
# frame around the body's wrist. See hand_tracker.py for why.
hand_tracker = None
if BACKEND == "split" and not FULL_HANDS and os.path.exists(HAND_MODEL):
    hand_tracker = HandTracker(HAND_MODEL)
# v0.24 GPU mode: InstantHMR replaces the 3D body and hands (see hmr_backend.py).
# MediaPipe keeps finding the person. Falls back to plain MediaPipe if no GPU.
hmr_backend = None
if "hmr" in ARG_FLAGS and BACKEND == "split":
    try:
        from hmr_backend import HmrBackend
        _dev = "cuda" if "hmrcuda" in ARG_FLAGS else ("dml" if "hmrdml" in ARG_FLAGS else "auto")
        _hmr_file = os.environ.get("PS_HMR_MODEL", "instanthmr-medium-fit1.onnx")
        hmr_backend = HmrBackend(res("models", _hmr_file), _dev)
        print(f"GPU mode: InstantHMR on {hmr_backend.device} ({hmr_backend.provider})")
    except Exception as _e:
        print(f"GPU mode unavailable ({_e}) - using MediaPipe")
        hmr_backend = None
# Hands in GPU mode are HYBRID (v0.24.1): MediaPipe's hand model whenever it
# finds the hand -- it captures single fingers and the palm's roll, which
# InstantHMR's whole-body hands cannot (a lone middle finger, a wrist turn) --
# and InstantHMR's hand only where MediaPipe misses, so coverage stays ~100%.
# "hmrhands" = InstantHMR hands only (v0.24.0 behaviour).
USE_MP_HANDS = hand_tracker is not None and (hmr_backend is None or "hmrhands" not in ARG_FLAGS)
HMR_FILLS_HANDS = hmr_backend is not None
print("hands: " + ("hybrid: MediaPipe crops, InstantHMR fills gaps" if (USE_MP_HANDS and HMR_FILLS_HANDS) else
                   "InstantHMR (GPU)" if HMR_FILLS_HANDS else
                   "pose-guided crops" if hand_tracker else "full-frame search"))
hand_src = {"mp": 0, "hmr": 0}


class _Pt:
    """(x, y, z) shaped like a MediaPipe landmark."""
    __slots__ = ("x", "y", "z")

    def __init__(self, x, y, z):
        self.x, self.y, self.z = x, y, z


class _Result:
    """Mimics the HolisticLandmarker result so the rest of the loop is unchanged."""
    __slots__ = ("pose_world_landmarks", "pose_landmarks",
                 "left_hand_world_landmarks", "right_hand_world_landmarks",
                 "left_hand_landmarks", "right_hand_landmarks")

    def __init__(self):
        for f in self.__slots__:
            setattr(self, f, None)


_hand_cache = {"lw": None, "li": None, "rw": None, "ri": None}


def detect_split(mp_img, ts, loop_index):
    """Body every frame (cheap model), hands every HAND_EVERY frames."""
    r = _Result()
    pres = pose_lm.detect_for_video(mp_img, ts)
    r.pose_world_landmarks = pres.pose_world_landmarks
    r.pose_landmarks = pres.pose_landmarks

    if hand_tracker is None and hand_lm is not None and loop_index % HAND_EVERY == 0:
        hres = hand_lm.detect_for_video(mp_img, ts)
        _hand_cache.update(lw=None, li=None, rw=None, ri=None)
        for hw, hi, handed in zip(hres.hand_world_landmarks,
                                  hres.hand_landmarks, hres.handedness):
            is_left = (handed[0].category_name == "Left") != SWAP_HANDEDNESS
            if is_left:
                _hand_cache["lw"], _hand_cache["li"] = hw, hi
            else:
                _hand_cache["rw"], _hand_cache["ri"] = hw, hi

    r.left_hand_world_landmarks = _hand_cache["lw"]
    r.left_hand_landmarks = _hand_cache["li"]
    r.right_hand_world_landmarks = _hand_cache["rw"]
    r.right_hand_landmarks = _hand_cache["ri"]
    return r


# --------------------------------------------------------------------------
# Drawing wiring (indices). Face 0..10 is skipped on purpose -> less clutter.
# --------------------------------------------------------------------------
BODY_CONNECTIONS = [
    (11,12),(11,13),(13,15),(12,14),(14,16),           # arms + shoulders
    (11,23),(12,24),(23,24),                            # torso
    (23,25),(25,27),(27,29),(27,31),(29,31),           # left leg
    (24,26),(26,28),(28,30),(28,32),(30,32),           # right leg
]
HAND_CONNECTIONS = [
    (0,1),(1,2),(2,3),(3,4),          # thumb
    (0,5),(5,6),(6,7),(7,8),          # index
    (5,9),(9,10),(10,11),(11,12),     # middle
    (9,13),(13,14),(14,15),(15,16),   # ring
    (13,17),(17,18),(18,19),(19,20),(0,17),  # pinky + palm
]
NOSE, L_EAR, R_EAR, L_SH, R_SH, L_WRIST, R_WRIST = 0, 7, 8, 11, 12, 15, 16

# --------------------------------------------------------------------------
# One Euro Filters (one per stream). min_cutoff low = smooth when still;
# beta higher = stays snappy when you move fast.
# --------------------------------------------------------------------------
# world-space filters -> smooth the DATA sent to Unity
f_pose  = OneEuroFilter(min_cutoff=0.8, beta=0.4)
if hmr_backend is not None:
    # InstantHMR (fit1) is ~2x jumpier frame to frame than MediaPipe after
    # filtering (wrist 3.9 vs 2.2 mm): filter its body a little harder.
    f_pose = OneEuroFilter(min_cutoff=float(os.environ.get("PS_HMR_MINCUT", "0.5")), beta=0.4)
f_lhand = OneEuroFilter(min_cutoff=1.2, beta=0.6)
f_rhand = OneEuroFilter(min_cutoff=1.2, beta=0.6)
# pixel-space filters -> smooth the on-screen DRAWING (this is what kills the
# visible wrist jitter; previously the preview used raw unfiltered points)
f_pose_px  = OneEuroFilter(min_cutoff=0.6, beta=0.4)
f_lhand_px = OneEuroFilter(min_cutoff=0.8, beta=0.5)
f_rhand_px = OneEuroFilter(min_cutoff=0.8, beta=0.5)

# Keeps the skeleton glued to ONE person (see subject_lock.py). Press 'L' in the
# preview window to re-lock onto whoever is in front of the camera right now.
lock = SubjectLock()

# v0.23: re-solve limb depth from bone lengths, and drop single-frame jumps.
depth_fixer = None if "nodepthfix" in ARG_FLAGS else DepthFixer("image" if "depthimg" in ARG_FLAGS else "world")
JUMP_M, JUMP_HOLD = 0.30, 5          # a joint leaping > 30 cm in one frame is held (<= 5 frames)
_jump_prev, _jump_age = None, np.zeros(33, dtype=int)

def reject_jumps(raw):
    """Hold any joint that moved more than JUMP_M since the last accepted frame."""
    global _jump_prev, _jump_age
    if "nojumpfix" in ARG_FLAGS:
        return raw
    if _jump_prev is None:
        _jump_prev = raw.copy(); return raw
    d = np.linalg.norm(raw - _jump_prev, axis=1)
    bad = (d > JUMP_M) & (_jump_age < JUMP_HOLD)
    out = raw.copy()
    out[bad] = _jump_prev[bad]
    _jump_age = np.where(bad, _jump_age + 1, 0)
    _jump_prev = out.copy()
    return out

def flat(lms):
    # Holistic returns a flat list of landmarks (single person). Guard in case
    # a MediaPipe version nests them per-person (like PoseLandmarker does).
    if lms and isinstance(lms[0], (list, tuple)):
        return lms[0]
    return lms

def xyz(landmarks):
    return np.array([[l.x, l.y, l.z] for l in landmarks], dtype=float)

def as_objs(arr, vis=None):
    out = []
    for i in range(len(arr)):
        d = {"x": round(float(arr[i,0]),4), "y": round(float(arr[i,1]),4), "z": round(float(arr[i,2]),4)}
        if vis is not None:
            d["v"] = round(float(vis[i]), 3)
        out.append(d)
    return out

# --------------------------------------------------------------------------
# ---- PERFORMANCE KNOBS (raise for quality, lower for speed) ----
PROC_W, PROC_H = 1920, 1080    # capture resolution. The body model resizes internally,
                               # so this mostly feeds the HAND crops: at 960x540 a hand
                               # at full-body distance is a few dozen pixels. (A webcam
                               # asked for 960x540 may silently give 800x600.)
                               # Old note: capture/inference resolution. Higher = sharper but
                               # more CPU. Wi-Fi (Iriun) is the lag bottleneck, NOT
                               # a local USB/laptop cam -- so on the laptop cam you
                               # can go 1280,720 comfortably. Watch the FPS readout.
HAND_FALLBACK_EVERY = 3        # run the standalone hand model only every N frames
                               # (hold-last-pose covers the gaps). 1 = every frame.

preferred = ARG_CAM     # 1-based cam number; skips the prompt when supplied

# ---- parent watchdog -------------------------------------------------------
# When launched by the Unity app we are given its PID. If that process dies
# (crash, Task Manager, force-kill) its OnApplicationQuit never runs, so nothing
# stops us -- and an orphaned vision process keeps the webcam locked, which then
# makes the NEXT launch fail. So we watch the parent and exit with it.
PARENT_PID = None
for _i, _a in enumerate(sys.argv):
    if _a == "--parent" and _i + 1 < len(sys.argv):
        try: PARENT_PID = int(sys.argv[_i + 1])
        except ValueError: pass


def _parent_alive():
    if PARENT_PID is None:
        return True
    try:
        import ctypes
        h = ctypes.windll.kernel32.OpenProcess(0x1000, False, PARENT_PID)  # QUERY_LIMITED_INFORMATION
        if not h:
            return False
        code = ctypes.c_ulong()
        ctypes.windll.kernel32.GetExitCodeProcess(h, ctypes.byref(code))
        ctypes.windll.kernel32.CloseHandle(h)
        return code.value == 259          # STILL_ACTIVE
    except Exception:
        return True                       # never kill ourselves on a check failure


# Optional 2nd arg overrides the capture resolution, e.g.  pose_sender.py 1 640x360
# Lower = higher FPS (smoother) but weaker landmarks at distance. Measure the
# trade-off with benchmark/benchmark.py rather than guessing.
if ARG_RES:
    _w, _h = ARG_RES.split("x")
    PROC_W, PROC_H = int(_w), int(_h)
print(f"capture {PROC_W}x{PROC_H}  hand-fallback every {HAND_FALLBACK_EVERY} frames")
if VIDEO_PATH:
    cap = cv2.VideoCapture(VIDEO_PATH)
    if not cap.isOpened():
        raise SystemExit(f"Could not open video {VIDEO_PATH}")
    print(f"video input: {VIDEO_PATH}")
else:
    cap, CAM = open_camera(preferred, width=PROC_W, height=PROC_H)  # asks which camera
    # Grab frames on their own thread so camera wait and inference overlap.
    # Profiling: sequential = ~64 ms/frame (15 fps); overlapped = ~31 ms (30 fps).
    _raw_cap = cap
    if not cap.isOpened():
        raise SystemExit(f"Could not open the selected camera (OpenCV index {CAM}). Run list_cameras.py.")
    cap = FrameGrabber(_raw_cap)      # from here on, cap.read() returns the FRESHEST frame
print(f"Streaming holistic pose -> {UDP_IP}:{UDP_PORT}.  ESC to quit.")

WIN = "PoseStream - press ESC to quit"
if SHOW_WINDOW:
    cv2.namedWindow(WIN, cv2.WINDOW_NORMAL)
    cv2.setWindowProperty(WIN, cv2.WND_PROP_FULLSCREEN, cv2.WINDOW_FULLSCREEN)
else:
    print("nowindow: the app is showing the camera view instead")

# The app connects to this and draws the frames beside the avatar. Serving is
# a no-op until something connects, so this costs nothing when running alone.
preview = PreviewServer() if SERVE_PREVIEW else None
if preview is not None:
    print(f"preview: serving frames on 127.0.0.1:{preview.port}")

frame_ts = 0
frame_count = 0
loop_i = 0
last_print = time.perf_counter()
# ---- occlusion handling: hold a hand's last pose briefly when it disappears,
# instead of the hand vanishing/snapping. Gray = a held (estimated) pose. ----
HOLD_S = 0.5                          # how long to keep the last pose (seconds)
HELD_COLOR = (120, 120, 120)          # gray = HELD / estimated (occluded)
hand_hold = {"lhand": {"objs": None, "px": None, "t": -1e9},
             "rhand": {"objs": None, "px": None, "t": -1e9}}
# Hand detection rate over each 30-packet log window (fresh detections only,
# held poses do not count) -- the number to quote when comparing versions.
hand_seen = {"lhand": 0, "rhand": 0}
hmr_res = None
_prev_pose_img, _prev_vis = None, None   # last frame's body, for placing hand crops
totals = {"frames": 0, "body": 0, "lhand": 0, "rhand": 0, "t0": time.perf_counter()}
try:
    while True:
        ok, frame = cap.read()
        if not ok:
            break
        loop_i += 1
        totals["frames"] += 1
        if MAX_SECONDS and time.perf_counter() - totals["t0"] > MAX_SECONDS:
            break
        if PARENT_PID is not None and loop_i % 30 == 0 and not _parent_alive():
            print("parent app exited - shutting down")
            break
        frame = cv2.flip(frame, 1)
        rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)
        mp_image = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)
        frame_ts += 33
        if BACKEND == "split":
            if USE_MP_HANDS:
                # hands run in background threads WHILE the body model runs here
                hand_tracker.submit(rgb, frame_ts, loop_i, _prev_pose_img, _prev_vis)
            if hmr_backend is not None:
                hmr_backend.submit(rgb, frame_ts / 1000.0)     # GPU, overlaps the body model below
            result = detect_split(mp_image, frame_ts, loop_i)
        else:
            result = landmarker.detect_for_video(mp_image, frame_ts)

        now = time.perf_counter()                     # seconds, for the filter
        h, w = frame.shape[:2]
        payload = {"t": int(time.time()*1000), "pose": [], "neck": None,
                   "root": None, "lhand": [], "rhand": []}
        pts = None                                     # pose pixel points (if any)

        # ---------------- BODY ----------------
        # Only trust the body when the SHOULDERS are actually visible. If you
        # show just a hand (no torso/head), MediaPipe hallucinates a whole body
        # onto it -- so we gate on shoulder visibility and otherwise treat the
        # body as "not in frame". Hands still track independently.
        world = flat(result.pose_world_landmarks) if result.pose_world_landmarks else None
        vis = np.array([l.visibility for l in world]) if world else None
        body_present = bool(world) and vis[L_SH] > 0.6 and vis[R_SH] > 0.6

        # ---------------- SUBJECT LOCK ----------------
        # Holistic gives us ONE person but not necessarily the SAME person. Verify
        # the body it returned is still our locked subject (continuity of torso
        # position + apparent size). If a different body shows up, we drop this
        # frame's body instead of letting the avatar puppet the wrong person.
        subject_ok = True
        if body_present:
            _pl = flat(result.pose_landmarks)
            subject_ok = lock.check((_pl[L_SH].x, _pl[L_SH].y),
                                    (_pl[R_SH].x, _pl[R_SH].y), now)
            if not subject_ok:
                body_present = False      # -> body simply isn't sent this frame

        if body_present:
            totals["body"] += 1
            hmr_res = hmr_backend.collect() if hmr_backend is not None else None
            raw_w = reject_jumps(hmr_res.body if hmr_res is not None else xyz(world))
            if depth_fixer is not None and hmr_res is None:     # InstantHMR's 3D is already consistent
                _pl_img = flat(result.pose_landmarks)
                _img_px = np.array([[l.x * w, l.y * h] for l in _pl_img], dtype=float)
                raw_w = depth_fixer(raw_w, vis, _img_px)
            pw = f_pose(raw_w.reshape(-1), now).reshape(-1, 3)   # smoothed
            payload["pose"] = as_objs(pw, vis)
            # NECK = midpoint of the shoulders (smoothed, since pw is smoothed)
            neck = (pw[L_SH] + pw[R_SH]) / 2.0
            payload["neck"] = {"x": round(float(neck[0]),4),
                               "y": round(float(neck[1]),4),
                               "z": round(float(neck[2]),4)}

            # draw body from SMOOTHED image points (this removes the visible jitter)
            px = flat(result.pose_landmarks)
            pn = np.array([[l.x, l.y] for l in px], dtype=float)
            pnf = f_pose_px(pn.reshape(-1), now).reshape(-1, 2)
            pts = [(int(x*w), int(y*h)) for x, y in pnf]

            # ---------------- ROOT / WHOLE-BODY TRANSLATION ----------------
            # The WORLD landmarks are hip-centred, so they can never tell Unity
            # WHERE you are -- only how your limbs are arranged. That is why the
            # avatar's hips stay pinned in space.
            # So we also send where you are IN THE FRAME, plus how large you look:
            #    x, y : hip midpoint in normalised 0..1 frame coords  -> left/right, up/down
            #    s    : shoulder width in the same units              -> depth proxy
            #           (bigger = you are closer to the camera)
            # Unity turns the CHANGE in these (vs the calibration pose) into real
            # root movement, so the hips travel with you and the body can balance.
            hip_mid = (pnf[23] + pnf[24]) * 0.5
            sh_w = float(np.linalg.norm(pnf[L_SH] - pnf[R_SH]))
            payload["root"] = {"x": round(float(hip_mid[0]), 4),
                               "y": round(float(hip_mid[1]), 4),
                               "s": round(sh_w, 4),
                               "a": round(w / h, 4)}     # frame aspect, to turn image heights into metres
            for a, b in BODY_CONNECTIONS:
                cv2.line(frame, pts[a], pts[b], (0,200,255), 2)
            # neck line: shoulders-midpoint -> nose
            neck_px = ((pts[L_SH][0]+pts[R_SH][0])//2, (pts[L_SH][1]+pts[R_SH][1])//2)
            cv2.line(frame, neck_px, pts[NOSE], (0,200,255), 2)
            # HEAD MOVEMENT indicator: ear-ear line (tilt/roll) + facing arrow (turn/yaw)
            earL, earR, nose = pts[L_EAR], pts[R_EAR], pts[NOSE]
            cv2.line(frame, earL, earR, (0,255,0), 2)
            ear_mid = ((earL[0]+earR[0])//2, (earL[1]+earR[1])//2)
            tip = (nose[0] + (nose[0]-ear_mid[0]), nose[1] + (nose[1]-ear_mid[1]))
            cv2.arrowedLine(frame, ear_mid, tip, (0,255,0), 2, tipLength=0.35)
            cv2.circle(frame, neck_px, 5, (255,255,0), -1)     # neck = cyan
            cv2.circle(frame, pts[NOSE], 5, (0,255,0), -1)     # nose = green
            cv2.circle(frame, pts[R_WRIST], 8, (0,0,255), -1)  # right wrist = red
        else:
            _jump_prev = None
            f_pose.reset()
            f_pose_px.reset()   # reset BOTH, or the drawn skeleton smears in
                                # from wherever you left the frame
            cv2.putText(frame, "body not in frame - step back so head & shoulders show",
                        (12, h - 16), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (0, 0, 255), 2)

        # ---------------- HANDS (Holistic first, standalone fallback) ----------
        hands = {
            "lhand": {"world": flat(getattr(result, "left_hand_world_landmarks", None)),
                      "img":   flat(getattr(result, "left_hand_landmarks", None)),
                      "filt": f_lhand, "filt_px": f_lhand_px,
                      "color": (255, 150, 0), "wrist": L_WRIST, "anchored": True},
            "rhand": {"world": flat(getattr(result, "right_hand_world_landmarks", None)),
                      "img":   flat(getattr(result, "right_hand_landmarks", None)),
                      "filt": f_rhand, "filt_px": f_rhand_px,
                      "color": (150, 0, 255), "wrist": R_WRIST, "anchored": True},
        }
        if hmr_backend is not None:
            # box for the NEXT frame's InstantHMR run; drop a pending job if no body
            hmr_backend.update_box(flat(result.pose_landmarks) if body_present else None, w, h)
            if not body_present:
                hmr_backend.collect()
                hmr_res = None
        if USE_MP_HANDS:
            _pimg = flat(result.pose_landmarks) if (body_present and result.pose_landmarks) else None
            obs = hand_tracker.collect(_pimg, vis if body_present else None)
            _prev_pose_img, _prev_vis = _pimg, (vis if body_present else None)
            for key in ("lhand", "rhand"):
                o = obs[key]
                hands[key]["world"] = o.world if o else None
                hands[key]["img"] = o.img if o else None
                if o is not None and o.source == "full":
                    hands[key]["anchored"] = False
                    hands[key]["color"] = (0, 220, 220)   # cyan = found by full-frame search
            # thin boxes = where each hand crop was taken from
            for key, col in (("lhand", (255, 150, 0)), ("rhand", (150, 0, 255))):
                b = hand_tracker.last_boxes[key]
                if b is not None:
                    _bpts = hand_tracker._box_corners(b).astype(np.int32)
                    cv2.polylines(frame, [_bpts], True, col, 1)

        # GPU mode: InstantHMR fills any hand MediaPipe did not find this frame
        if HMR_FILLS_HANDS and body_present and hmr_res is not None:
            for key, j3, j2 in (("lhand", hmr_res.lhand, hmr_res.lhand2d), ("rhand", hmr_res.rhand, hmr_res.rhand2d)):
                if hands[key]["world"]:
                    hand_src["mp"] += 1
                    continue
                hands[key]["world"] = [_Pt(*p) for p in j3]
                hands[key]["img"] = [(float(q[0]), float(q[1])) for q in j2]
                hands[key]["color"] = (80, 220, 80)          # green = filled by InstantHMR
                hand_src["hmr"] += 1

        # If Holistic missed a hand (wrist/arm out of frame), scan the whole
        # frame with the standalone hand model and fill the gap.
        if (BACKEND == "holistic" and hand_lm is not None and loop_i % HAND_FALLBACK_EVERY == 0
                and (not hands["lhand"]["world"] or not hands["rhand"]["world"])):
            hres = hand_lm.detect_for_video(mp_image, frame_ts)
            for hw, hi, handed in zip(hres.hand_world_landmarks, hres.hand_landmarks, hres.handedness):
                is_left = (handed[0].category_name == "Left") != SWAP_HANDEDNESS
                key = "lhand" if is_left else "rhand"
                if not hands[key]["world"]:            # only fill what Holistic missed
                    hands[key]["world"] = hw
                    hands[key]["img"] = hi
                    hands[key]["anchored"] = False     # no arm to bridge to
                    hands[key]["color"] = (0, 220, 220)  # cyan = came from fallback

        def draw_hand(hp, color, anchored, wrist_idx):
            if hp is None:
                return
            if pts is not None and anchored:                   # bridge arm -> hand
                cv2.line(frame, pts[wrist_idx], hp[0], color, 2)
            for a, b in HAND_CONNECTIONS:
                cv2.line(frame, hp[a], hp[b], color, 2)
            for (x, y) in hp:
                cv2.circle(frame, (x, y), 3, color, -1)

        for key, hd in hands.items():
            wl, il = hd["world"], hd["img"]
            hold = hand_hold[key]
            if wl:                                             # --- hand SEEN this frame ---
                hw = hd["filt"](xyz(wl).reshape(-1), now).reshape(-1, 3)
                objs = as_objs(hw)
                payload[key] = objs
                hp = None
                hand_seen[key] += 1
                totals[key] += 1
                if il:
                    hn = np.array([(l[0], l[1]) if isinstance(l, tuple) else (l.x, l.y)
                                   for l in il], dtype=float)
                    hp = [(int(x*w), int(y*h))
                          for x, y in hd["filt_px"](hn.reshape(-1), now).reshape(-1, 2)]
                    draw_hand(hp, hd["color"], hd["anchored"], hd["wrist"])
                hold["objs"], hold["px"], hold["t"] = objs, hp, now   # remember last-good
            elif hold["objs"] is not None and (now - hold["t"]) <= HOLD_S:
                # --- hand OCCLUDED but within grace -> HOLD its last pose ---
                payload[key] = hold["objs"]                    # resend the frozen pose
                draw_hand(hold["px"], HELD_COLOR, False, hd["wrist"])  # gray = held
            else:                                              # --- gone too long -> release ---
                hold["objs"] = hold["px"] = None
                hd["filt"].reset(); hd["filt_px"].reset()

        # ---------------- SEND (body OR any hand present) ----------------
        if payload["pose"] or payload["lhand"] or payload["rhand"]:
            sock.sendto(json.dumps(payload).encode("utf-8"), (UDP_IP, UDP_PORT))
            frame_count += 1
            if frame_count % 30 == 0:
                fps = 30.0 / max(time.perf_counter() - last_print, 1e-6)
                last_print = time.perf_counter()
                nh = (1 if payload["lhand"] else 0) + (1 if payload["rhand"] else 0)
                body = "yes" if payload["pose"] else "no"
                # Log landmark CONFIDENCE too. This lets us diagnose framing after
                # the fact -- you can pose, walk back to the keyboard, and we read
                # what the camera actually saw while you were standing there.
                v_txt = ""
                if body_present and vis is not None:
                    v_txt = (f" | arm sh/el/wr {vis[11]:.2f}/{vis[13]:.2f}/{vis[15]:.2f}"
                             f" | leg hip/knee/ank/toe {vis[23]:.2f}/{vis[25]:.2f}/{vis[27]:.2f}/{vis[31]:.2f}")
                rate = (f" | hand rate L/R {100*hand_seen['lhand']//30:3d}%/"
                        f"{100*hand_seen['rhand']//30:3d}%")
                hand_seen["lhand"] = hand_seen["rhand"] = 0
                print(f"frame {frame_count:5d} | {fps:4.1f} fps | body: {body} | hands: {nh}{rate}{v_txt}")

        # ---------------- SUBJECT LOCK status (top-left) ----------------
        if not lock.locked:
            lock_txt, lock_col = "LOCK: waiting for a person", (0, 200, 255)
        elif subject_ok:
            lock_txt, lock_col = "LOCK: ON (tracking you)", (0, 255, 0)
        else:
            lock_txt, lock_col = "LOCK: HOLDING - other person? (" + lock.last_reason + ")", (0, 0, 255)
        cv2.putText(frame, lock_txt, (12, 28), cv2.FONT_HERSHEY_SIMPLEX, 0.7, lock_col, 2)
        cv2.putText(frame, "L = re-lock onto me    ESC = quit", (12, 52),
                    cv2.FONT_HERSHEY_SIMPLEX, 0.5, (200, 200, 200), 1)

        if OUT_VIDEO:
            if _out_writer is None:
                _out_writer = cv2.VideoWriter(OUT_VIDEO, cv2.VideoWriter_fourcc(*"mp4v"), 30,
                                              (frame.shape[1] // 2, frame.shape[0] // 2))
            _out_writer.write(cv2.resize(frame, (frame.shape[1] // 2, frame.shape[0] // 2)))

        # Hand the annotated frame to the app (skeleton overlay included).
        if preview is not None:
            preview.send(frame)

        if SHOW_WINDOW:
            cv2.imshow(WIN, frame)
            key = cv2.waitKey(1) & 0xFF
            if key == 27:                     # ESC
                break
            if key in (ord('l'), ord('L')):   # re-lock onto whoever is in frame
                if body_present or subject_ok is False:
                    _pl2 = flat(result.pose_landmarks) if result.pose_landmarks else None
                    if _pl2:
                        lock.force_lock((_pl2[L_SH].x, _pl2[L_SH].y),
                                        (_pl2[R_SH].x, _pl2[R_SH].y), now)
                        print("subject lock: re-locked onto current person")

        # Re-lock requested by the app. Same rule as the L key: only lock onto a
        # body that is really there (accepted, or rejected by the lock as someone
        # else) -- never onto a pose MediaPipe hallucinated from low visibility.
        if preview is not None:
            for _cmd in preview.poll_commands():
                if _cmd == "relock":
                    _pl3 = flat(result.pose_landmarks) if result.pose_landmarks else None
                    if (body_present or subject_ok is False) and _pl3:
                        lock.force_lock((_pl3[L_SH].x, _pl3[L_SH].y),
                                        (_pl3[R_SH].x, _pl3[R_SH].y), now)
                        print("subject lock: re-locked onto current person (from the app)")
                    else:
                        print("subject lock: re-lock requested, but nobody is in frame")
finally:
    _n = max(totals["frames"], 1)
    _dt = time.perf_counter() - totals["t0"]
    print(f"SUMMARY frames={totals['frames']} proc_fps={totals['frames']/max(_dt,1e-6):.1f} "
          f"body={100*totals['body']/_n:.1f}% lhand={100*totals['lhand']/_n:.1f}% "
          f"rhand={100*totals['rhand']/_n:.1f}%"
          + (f" label_agree={hand_tracker.label_agree}" if hand_tracker else "")
          + (f" hand_source mp/hmr={hand_src['mp']}/{hand_src['hmr']}" if HMR_FILLS_HANDS else ""))
    if _out_writer is not None:
        _out_writer.release()
    if preview is not None:
        preview.close()
    cap.release()
    cv2.destroyAllWindows()
    landmarker.close()
    if hand_lm is not None:
        hand_lm.close()
    if hand_tracker is not None:
        hand_tracker.close()
    if hmr_backend is not None:
        hmr_backend.close()
    sock.close()
    print("Stopped cleanly.")
