"""
PoseStream AI - Step 3: LIVE gesture recognition
=================================================
Loads your trained model and predicts your pose in real time, showing the
label + confidence on screen. It also streams the recognised gesture to Unity
over UDP (port 5006) so the game side can react to it (play an emote, etc.).

Run:  .venv\\Scripts\\python.exe src\\gesture\\infer.py    (ESC to quit)
"""
import os
import sys
import cv2
import socket
import numpy as np
import mediapipe as mp

_HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, _HERE)                          # find pose_core (src/gesture)
sys.path.insert(0, os.path.join(_HERE, ".."))      # find camera (src)
from pose_core import make_landmarker, flat, features_from_world, shoulders_visible
from camera import open_camera

import joblib

HERE  = os.path.dirname(os.path.abspath(__file__))
MODELF = os.path.join(HERE, "..", "..", "models", "gesture_mlp.joblib")
if not os.path.exists(MODELF):
    raise SystemExit(f"No trained model at {MODELF}. Run train.py first.")

bundle  = joblib.load(MODELF)
clf     = bundle["model"]
CLASSES = bundle["classes"]

# gesture label goes to Unity on its OWN port (5005 is the pose stream)
sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
GESTURE_ADDR = ("127.0.0.1", 5006)

CONF_MIN = 0.60          # below this we call it "uncertain" (don't guess)

landmarker = make_landmarker()
preferred = int(sys.argv[1]) if len(sys.argv) > 1 else None   # 1-based cam number; skips prompt
cap, CAM = open_camera(preferred)                             # asks which camera (cam 1 / cam 2)
if not cap.isOpened():
    raise SystemExit(f"Could not open the selected camera (OpenCV index {CAM}). Run list_cameras.py.")

WIN = "PoseStream - Gesture AI (ESC to quit)"
cv2.namedWindow(WIN, cv2.WINDOW_NORMAL)
cv2.setWindowProperty(WIN, cv2.WND_PROP_FULLSCREEN, cv2.WINDOW_FULLSCREEN)

print("Live gesture recognition. ESC to quit.")
frame_ts = 0
last_sent = None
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
        label, conf = "no body", 0.0
        if world is not None and shoulders_visible(world):
            feats = features_from_world(world).reshape(1, -1)
            proba = clf.predict_proba(feats)[0]
            k = int(np.argmax(proba))
            conf = float(proba[k])
            label = CLASSES[k] if conf >= CONF_MIN else "uncertain"

            # tell Unity only when the recognised gesture CHANGES (avoid spam)
            if label not in ("uncertain", "no body") and label != last_sent:
                sock.sendto(label.encode("utf-8"), GESTURE_ADDR)
                last_sent = label

        col = (0, 255, 0) if conf >= CONF_MIN else (0, 165, 255)
        cv2.putText(frame, f"{label}  ({conf*100:.0f}%)", (12, 40),
                    cv2.FONT_HERSHEY_SIMPLEX, 1.0, col, 2)

        cv2.imshow(WIN, frame)
        if cv2.waitKey(1) & 0xFF == 27:
            break
finally:
    cap.release()
    cv2.destroyAllWindows()
    landmarker.close()
    sock.close()
    print("Stopped.")
