"""
List the camera devices OpenCV can see, with their resolution.
Run this AFTER starting Iriun/DroidCam so the phone shows up. Use the printed
index with the other scripts, e.g.:  python src\\pose_sender.py 1
"""
import cv2

print("Probing camera indices 0-4 ...")
for i in range(5):
    cap = cv2.VideoCapture(i)
    if cap.isOpened():
        ok, f = cap.read()
        dims = f"{f.shape[1]}x{f.shape[0]}" if ok else "opened, no frame"
        print(f"  index {i}: AVAILABLE  ({dims})")
    else:
        print(f"  index {i}: -")
    cap.release()
print("\nThe laptop's built-in cam is usually 0; your phone (Iriun) is often 1 or 2.")
print("Pass that number to any script, e.g.:  python src\\gesture\\collect.py 1")
