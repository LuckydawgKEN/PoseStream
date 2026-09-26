# PoseStream

Real-time markerless motion capture: **webcam → AI pose estimation → 3D avatar animation.**
A single RGB webcam drives a rigged 3D avatar in Unity, live, with no markers or special hardware.

> UPES Minor Project. Team: Anuvrat Deswal, Devansh Srivastava, Tanishka Aggrawal, Jalaj Singhal · Mentor: Dr. Bhupendra Singh

## How it works

```
Webcam ──▶ MediaPipe Holistic ──▶ One Euro Filter ──▶ UDP/JSON ──▶ Unity ──▶ Rigged avatar
          (body + hands, 3D)      (jitter smoothing)   :5005       (rotation retargeting)
```

- **Perception (Python):** MediaPipe Tasks API extracts 33 body + 21×2 hand world landmarks per frame, smooths them with a One Euro filter, and streams them as JSON over UDP.
- **Gesture AI (Python):** a scikit-learn MLP classifies poses (idle / t-pose / both-up / left-up / right-up) from the landmark stream and streams the label on UDP `:5006`.
- **Avatar (Unity):** `HumanoidPoseDriver` retargets the landmark directions onto a Humanoid rig by bone rotation (calibrated from a T-pose), so bone-length differences don't matter.

## Repo layout

```
python/
  src/
    pose_sender.py      # webcam → MediaPipe → UDP :5005  (the "eyes")
    camera.py           # name-based camera picker (laptop vs Iriun phone cam)
    one_euro.py         # One Euro smoothing filter
    list_cameras.py     # enumerate cameras
    gesture/            # gesture recognition (collect / train / infer)
  models/               # MediaPipe .task models (Apache-2.0)
  data/                 # collected gesture samples (gestures.csv)
unity-project/          # Unity 6 project (Assets / Packages / ProjectSettings)
  Assets/Scripts/
    HumanoidPoseDriver.cs   # UDP → Humanoid rig retargeting (canonical copy)
    SkeletonViz.cs          # optional ball-and-stick "crash-dummy" view
unity/                  # standalone copies of the driver scripts (reference)
PoseStream_Synopsis.pptx      # project synopsis
PoseStream_Team_Update.docx   # team handover doc
```

## Running it

**1. Perception (Python 3.11+):**
```bash
cd python
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt   # see note below
.\.venv\Scripts\python.exe src\pose_sender.py 1                 # 1 = laptop cam, 2 = Iriun
```

**2. Unity:** open `unity-project/` in Unity 6, open the sample scene, press **Play**,
stand in a T-pose facing the camera, click **Calibrate (T-pose)** — the avatar then follows you.

## Not in this repo (regenerate locally)

- `python/.venv/` — recreate with the steps above.
- `Datasets/` — Human3.6M / H3WB (~1 GB), downloaded separately; future-work stretch goal.
- `Research Papers/` — third-party copyrighted PDFs, not redistributed.

## Stack

MediaPipe · scikit-learn · OpenCV · NumPy · UDP/JSON · Unity 6 (Humanoid rig) · Mixamo avatars
