"""
Record a test clip for comparing hand-tracking versions on identical footage.

    python benchmark/record_clip.py [camera-number] [out.mp4]

Shows a mirrored preview with big prompts: a 10 s countdown to walk back to
performing distance, then 40 s of scripted moves. Saves the RAW (unmirrored)
1920x1080 frames, exactly what pose_sender receives from the webcam, so
    python src/pose_sender.py nowindow nopreview --video out.mp4
    python src/pose_sender.py nowindow nopreview fullhands --video out.mp4
can be compared like for like.
"""
import os
import sys
import time
import cv2

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "src"))
from camera import open_camera  # noqa: E402

cam = int(sys.argv[1]) if len(sys.argv) > 1 else 1
out_path = sys.argv[2] if len(sys.argv) > 2 else os.path.join(HERE, "clips", time.strftime("clip_%Y%m%d_%H%M%S.mp4"))
os.makedirs(os.path.dirname(out_path), exist_ok=True)

COUNTDOWN = 10
SCRIPT = [  # (seconds, prompt)
    (8, "WAVE 'HI' with your RIGHT hand - fingers spread"),
    (8, "WAVE with your LEFT hand"),
    (8, "CROSS your hands in front of your chest, swap them over"),
    (8, "OPEN and CLOSE both fists, hands at shoulder height"),
    (8, "Hands crossed... then WAVE with both"),
]
TOTAL = sum(s for s, _ in SCRIPT)

cap, _ = open_camera(cam, width=1920, height=1080)
ok, frame = cap.read()
if not ok:
    raise SystemExit("camera did not deliver a frame")
h, w = frame.shape[:2]
writer = cv2.VideoWriter(out_path, cv2.VideoWriter_fourcc(*"mp4v"), 30, (w, h))
WIN = "PoseStream test clip - ESC to abort"
cv2.namedWindow(WIN, cv2.WINDOW_NORMAL)
cv2.setWindowProperty(WIN, cv2.WND_PROP_FULLSCREEN, cv2.WINDOW_FULLSCREEN)


def banner(img, text, sub=None, color=(0, 255, 255)):
    cv2.rectangle(img, (0, 0), (img.shape[1], 150), (0, 0, 0), -1)
    cv2.putText(img, text, (30, 70), cv2.FONT_HERSHEY_SIMPLEX, 1.6, color, 3)
    if sub:
        cv2.putText(img, sub, (30, 125), cv2.FONT_HERSHEY_SIMPLEX, 1.1, (255, 255, 255), 2)


t0 = time.perf_counter()
frames = 0
while True:
    ok, frame = cap.read()
    if not ok:
        break
    t = time.perf_counter() - t0
    view = cv2.flip(frame, 1)
    if t < COUNTDOWN:
        banner(view, f"Walk back - whole body in frame   {COUNTDOWN - int(t)}",
               "Recording starts at 0. Face the camera.", (0, 200, 255))
    else:
        r = t - COUNTDOWN
        if r >= TOTAL:
            break
        writer.write(frame)
        frames += 1
        acc = 0
        for i, (dur, prompt) in enumerate(SCRIPT):
            if r < acc + dur:
                banner(view, f"REC  {i + 1}/{len(SCRIPT)}  {prompt}",
                       f"{int(acc + dur - r)} s", (0, 0, 255))
                break
            acc += dur
    cv2.imshow(WIN, view)
    if (cv2.waitKey(1) & 0xFF) == 27:
        break

writer.release()
cap.release()
cv2.destroyAllWindows()
print(f"saved {frames} frames ({frames / 30:.1f} s) -> {out_path}")
