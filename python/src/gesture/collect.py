"""
PoseStream AI - Step 1: DATA COLLECTOR
======================================
Record labelled pose examples so we can train your own gesture classifier.
This is the "gather a dataset" stage of machine learning -- you are literally
building the training data with your own body.

CONTROLS (click the video window first so it gets your key presses):
  1..5     pick the ACTIVE class (listed below)
  SPACE    start / stop RECORDING (while recording, every good frame is saved
           under the active class)
  b        delete the last saved sample (oops button)
  c        delete ALL samples of the active class (redo one pose cleanly)
  f        toggle facing requirement: front-only <-> ANY-ANGLE (back/side too)
  ESC      save everything to data/gestures.csv and quit

GOAL: ~200-400 frames per class. Move around a little (closer/farther, slight
angles) while recording so the model generalises instead of memorising.
Keep your head + shoulders in frame -- if the body isn't detected, nothing is
recorded (you'll see "no body").
"""
import os
import sys
import csv
import cv2
import numpy as np
import mediapipe as mp

_HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, _HERE)                          # find pose_core (src/gesture)
sys.path.insert(0, os.path.join(_HERE, ".."))      # find camera (src)
from pose_core import make_landmarker, flat, features_from_world, shoulders_visible, facing_camera, CLASSES
from camera import open_camera

HERE = os.path.dirname(os.path.abspath(__file__))
DATA = os.path.join(HERE, "..", "..", "data", "gestures.csv")
os.makedirs(os.path.dirname(DATA), exist_ok=True)

# load any samples collected in a previous session so we can add to them
rows = []                      # each row = [label_index, f0..f98]
if os.path.exists(DATA):
    with open(DATA, newline="") as f:
        r = csv.reader(f)
        next(r, None)          # skip header
        for line in r:
            rows.append([int(line[0])] + [float(v) for v in line[1:]])
    print(f"Loaded {len(rows)} existing samples from {DATA}")

landmarker = make_landmarker()
preferred = int(sys.argv[1]) if len(sys.argv) > 1 else None   # 1-based cam number; skips prompt
cap, CAM = open_camera(preferred)                             # asks which camera (cam 1 / cam 2)
if not cap.isOpened():
    raise SystemExit(f"Could not open the selected camera (OpenCV index {CAM}). Run list_cameras.py.")

active = 0
recording = False
require_facing = True      # front-only by default; press 'f' for any-angle
frame_ts = 0

def counts():
    c = [0] * len(CLASSES)
    for r in rows:
        c[r[0]] += 1
    return c

WIN = "Gesture Collector - ESC to save & quit"
cv2.namedWindow(WIN, cv2.WINDOW_NORMAL)
cv2.setWindowProperty(WIN, cv2.WND_PROP_FULLSCREEN, cv2.WINDOW_FULLSCREEN)

print("Collector running. Focus the video window and use the keys.")
try:
    while True:
        ok, frame = cap.read()
        if not ok:
            break
        frame = cv2.flip(frame, 1)
        rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)
        mp_image = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)
        frame_ts += 33
        result = landmarker.detect_for_video(mp_image, frame_ts)

        world = flat(result.pose_world_landmarks)
        body_ok = world is not None and shoulders_visible(world)
        facing  = body_ok and facing_camera(world)
        ok_to_save = body_ok and (facing or not require_facing)

        if ok_to_save and recording:
            rows.append([active] + features_from_world(world).tolist())

        # ---- on-screen HUD ----
        h = frame.shape[0]
        saving = recording and ok_to_save
        rec_txt = "REC" if saving else ("WAITING" if recording else "paused")
        rec_col = (0, 0, 255) if saving else (180, 180, 180)
        mode = "facing-only" if require_facing else "ANY-ANGLE"
        cv2.putText(frame, f"class[{active+1}]: {CLASSES[active]}  {rec_txt}  [{mode}] f=toggle",
                    (12, 28), cv2.FONT_HERSHEY_SIMPLEX, 0.7, rec_col, 2)
        if not body_ok:
            cv2.putText(frame, "no body - step back", (12, 58),
                        cv2.FONT_HERSHEY_SIMPLEX, 0.7, (0, 0, 255), 2)
        elif require_facing and not facing:
            cv2.putText(frame, "not facing camera (not saving) - press f for any-angle",
                        (12, 58), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (0, 0, 255), 2)
        c = counts()
        cv2.putText(frame, "  ".join(f"{CLASSES[i]}:{c[i]}" for i in range(len(CLASSES))),
                    (12, h - 16), cv2.FONT_HERSHEY_SIMPLEX, 0.55, (0, 255, 0), 1)

        cv2.imshow(WIN, frame)
        k = cv2.waitKey(1) & 0xFF
        if k == 27:                       # ESC
            break
        elif k == ord(' '):              # toggle recording
            recording = not recording
        elif ord('1') <= k <= ord('9'):  # pick class
            idx = k - ord('1')
            if idx < len(CLASSES):
                active = idx
        elif k == ord('b') and rows:     # undo last
            rows.pop()
        elif k == ord('c'):              # clear ALL samples of the active class
            rows = [r for r in rows if r[0] != active]
            recording = False
        elif k == ord('f'):              # toggle facing requirement (front-only <-> any-angle)
            require_facing = not require_facing
finally:
    cap.release()
    cv2.destroyAllWindows()
    landmarker.close()
    # ---- save dataset ----
    with open(DATA, "w", newline="") as f:
        wr = csv.writer(f)
        wr.writerow(["label"] + [f"f{i}" for i in range(99)])
        wr.writerows(rows)
    c = counts()
    print(f"\nSaved {len(rows)} samples -> {DATA}")
    for i, name in enumerate(CLASSES):
        print(f"  {name:10s}: {c[i]}")
    print("Next: train the model with  src/gesture/train.py")
