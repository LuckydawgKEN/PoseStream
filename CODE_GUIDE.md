# PoseStream code guide (for Jalaj)

This explains **every piece of code in the project**: what it does, how the parts connect, and where to look when you want to change something. It describes the code as of **v0.24.1**.

Read it in order the first time. After that, use it as a map. File links open the file in the editor, and `file:line` links jump to the line.

**Start here, in this order:**
1. Section 1 (the big picture)
2. Section 3.1 (`pose_sender.py`)
3. Section 5.2 (`HumanoidPoseDriver.cs`)

Those three cover about 80% of what matters.

---

## Contents

1. [The big picture](#1-the-big-picture)
2. [Folder map: what matters, what's generated](#2-folder-map)
3. [Python side (the "eyes")](#3-python-side-the-eyes)
4. [The packet: what Python sends to Unity](#4-the-packet)
5. [Unity side (the "puppet")](#5-unity-side-the-puppet)
6. [The game demo and the Blender pipeline](#6-the-game-demo-and-the-blender-pipeline)
7. [Testing, benchmarks and GPU experiments](#7-testing-benchmarks-and-gpu-experiments)
8. [How to run and build everything](#8-how-to-run-and-build-everything)
9. ["How do I…" (common changes)](#9-how-do-i)
10. [Known quirks and stale bits](#10-known-quirks-and-stale-bits)
11. [Concepts cheat sheet (Python, Unity, maths)](#11-concepts-cheat-sheet)

---

## 1. The big picture

PoseStream is **two programs running at the same time** on one PC. They talk over the network, on the same machine (localhost).

```
┌──────────────────────── PYTHON: pose_sender.py ─────────────────────────┐
│ webcam frame (1920x1080)                                                │
│   → MediaPipe body model (33 points)          ┐ run at the same time    │
│   → MediaPipe hand model on wrist crops (21+21)│ in threads             │
│   → [GPU mode] InstantHMR on the graphics card ┘                        │
│   → checks: is it the same person? impossible jumps? depth fix          │
│   → One Euro filter (smoothing)                                         │
│   → JSON packet ──────────── UDP port 5005 ──────────────┐              │
│   → annotated preview frame ─ TCP port 5007 ───────┐     │              │
└────────────────────────────────────────────────────┼─────┼──────────────┘
                                                     │     │
┌──────────────────────── UNITY: PoseStream.exe ─────┼─────┼──────────────┐
│ CameraFeed.cs  ◄── preview JPEGs (and sends "relock") ┘   │              │
│ HumanoidPoseDriver.cs ◄── pose packets ────────────────────┘             │
│    → bone rotations on the avatar, root motion, feet, jumps, collisions │
│ AppShell.cs        → menu, buttons, live view, status                   │
│ VisionLauncher.cs  → starts/stops the Python program                    │
│ MotionRecorder.cs  → records the avatar, saves BVH                      │
└─────────────────────────────────────────────────────────────────────────┘
```

**The three network channels:**

| Port | Protocol | Direction | Carries | Code |
|---|---|---|---|---|
| 5005 | UDP | Python → Unity | pose packets (JSON), about 20–24 per second | `pose_sender.py` sends, `HumanoidPoseDriver.Receive()` listens |
| 5007 | TCP | Python ⇄ Unity | Python → Unity: camera frames as JPEG. Unity → Python: text commands such as `relock` | `preview_server.py` listens, `CameraFeed.cs` connects |
| 5006 | UDP | Python → (nobody) | gesture label from `gesture/infer.py` | Nothing in Unity listens. See [section 10](#10-known-quirks-and-stale-bits) |

**Why two programs?** MediaPipe and the AI models are Python libraries, while the 3D avatar and app are Unity (C#). The packaged app bundles the Python side as `vision/posestream-vision.exe` (built with PyInstaller) and Unity starts it.

**Why UDP for poses?** It never waits. If a packet is lost, the next one arrives about 45 ms later anyway, which is better than TCP stalling to resend an old pose.

---

## 2. Folder map

**Bold** = code you'll actually work on. *Italic* = generated, or not in git.

```
PoseStream-main/
├── python/
│   ├── src/                     ← ALL the Python code
│   │   ├── pose_sender.py       ← main program (the eyes)
│   │   ├── hand_tracker.py      ← pose-guided hand crops (v0.21/v0.23)
│   │   ├── hmr_backend.py       ← GPU mode wrapper (v0.24)
│   │   ├── instanthmr/          ← vendored InstantHMR inference code (Apache-2.0)
│   │   ├── depth_fix.py         ← bone-length depth correction (v0.23)
│   │   ├── one_euro.py          ← smoothing filter
│   │   ├── subject_lock.py      ← "same person?" check
│   │   ├── preview_server.py    ← sends camera frames to Unity (TCP 5007)
│   │   ├── camera.py            ← camera picker + threaded frame grabber
│   │   ├── list_cameras.py      ← tiny tool: list cameras
│   │   └── gesture/             ← gesture classifier (collect/train/infer) – not wired into the app
│   ├── models/                  ← AI model files (.task = MediaPipe, .onnx = InstantHMR)
│   ├── benchmark/               ← test tools + recorded test clip
│   ├── posestream-vision.spec   ← PyInstaller recipe that builds vision/posestream-vision.exe
│   ├── requirements.txt         ← pip packages (CPU / MediaPipe mode)
│   ├── *.venv/*                 ← Python 3.14 environment (not in git)
│   └── *build/ dist/ build312/ dist312/*  ← PyInstaller output (not in git)
├── unity-project/               ← THE APP (Unity 6000.6.12f1)
│   └── Assets/
│       ├── Scripts/             ← app code (C#)
│       ├── Editor/              ← editor-only tools (build, tests, measuring)
│       ├── Scenes/SampleScene.unity   ← the only scene
│       └── Models/              ← avatar FBX files (Mixamo)
├── game-project/                ← separate Unity demo game that plays captured emotes
├── blender/                     ← Blender scripts: BVH → FBX for the game
├── gpu-experiments/             ← GPU model benchmarks (RTMW, InstantHMR) + their venvs
├── *.ps1                        ← PowerShell helper scripts (sync, add emote, demo)
├── PoseStream_v0.2x.x/          ← *built app folders, one per version*
├── CHANGELOG.md, PoseStream_Changes_v0.20.1_to_v0.24.1.md  ← what changed and why
└── TEAM_GUIDE.md, PIPELINE.md, README.md  ← older docs (partly out of date, see §10)
```

---

## 3. Python side (the "eyes")

### 3.1 `pose_sender.py`: the main program

[python/src/pose_sender.py](python/src/pose_sender.py) is about 780 lines and runs **top to bottom once**. The first ~480 lines are setup; then one big `while True` loop handles one camera frame per pass.

#### Setup (top of the file)

| Lines | What happens |
|---|---|
| [~25–45](python/src/pose_sender.py:25) | Makes print output line-buffered, so Unity sees messages instantly. **`--list-cameras` fast path:** prints the camera names as JSON and exits *before* loading heavy libraries, because the app calls this to fill its camera list. |
| ~46–60 | Imports: OpenCV (`cv2`), NumPy, MediaPipe, and our own modules. |
| ~62–130 | **Command-line parsing.** Arguments are recognised by *shape*: a number is the camera, `1920x1080` is the resolution, and words are flags. The full flag list is below this table. Also reads `--video file`, `--out-video file`, `--seconds N` and `--parent PID`. |
| [135](python/src/pose_sender.py:135) | Creates the UDP socket to `127.0.0.1:5005`. |
| ~144–165 | `res()` finds model files both when running from source and inside the packaged exe (`sys._MEIPASS`). Loads the **Holistic** model, the old all-in-one model used only by the `holistic` backend. |
| ~170–185 | Loads the standalone **hand** model. |
| ~190–230 | Chooses the backend. `split` is the default: the body model (`pose_landmarker_full`, or `lite` with the `lite` flag) every frame, plus a separate hand model. |
| ~232–250 | Creates the **HandTracker** (pose-guided crops) and, if `hmr` is set, the **HmrBackend** (GPU). If the GPU fails it prints "GPU mode unavailable" and carries on in MediaPipe mode. Sets `USE_MP_HANDS` / `HMR_FILLS_HANDS` for hybrid hands. |
| [287](python/src/pose_sender.py:287) | `detect_split()` runs the body model. In the old path it also runs the full-frame hand search every 3rd frame. |
| ~300–330 | Lists of which landmark connects to which, used only for drawing. |
| [335](python/src/pose_sender.py:335) | **One Euro filters.** One each for body, left hand and right hand (the data sent to Unity), plus three for the drawn skeleton. In GPU mode the body filter is a little stronger (`min_cutoff` 0.5 instead of 0.8). |
| [350](python/src/pose_sender.py:350) | `lock = SubjectLock()`. |
| [357](python/src/pose_sender.py:357) | `reject_jumps()`: a joint that moves more than 30 cm in one frame is held at its last position for up to 5 frames. |
| ~375–395 | `flat`, `xyz`, `as_objs`: small helpers that convert MediaPipe landmarks to arrays and JSON dicts. |
| ~397 | `PROC_W, PROC_H = 1920, 1080`: the capture resolution. |
| ~410–430 | **Parent watchdog:** if the Unity app that started us dies, we exit too. Otherwise the webcam would stay locked. |
| ~440–455 | Opens the video file (`--video`) or the camera. Live cameras are wrapped in a `FrameGrabber` thread. |
| ~460–470 | Opens the OpenCV preview window (unless `nowindow`) and the `PreviewServer`. |
| [475](python/src/pose_sender.py:475) | Hand hold: when a hand disappears, its last pose is re-sent for 0.5 s (drawn grey). |

Flags read by the command-line parsing (~62–130):

| Flag | Effect |
|---|---|
| `nowindow` | Don't open the OpenCV window. The app uses this. |
| `nopreview` | Don't serve frames to Unity. |
| `fullhands` | Use the old v0.20.1 hand search. |
| `lite` / `full` | Choose the body model. |
| `nodepthfix` | Turn off the depth correction. |
| `depthimg` | Use the image-based depth correction instead. |
| `nojumpfix` | Turn off jump rejection. |
| `hmr` | **GPU mode.** |
| `hmrdml` / `hmrcuda` | Force the GPU backend. |
| `hmrhands` | InstantHMR hands only (no MediaPipe hands). |

#### The main loop, one pass per frame ([line 485](python/src/pose_sender.py:485))

```
1. read frame → mirror it (flip) → convert BGR to RGB
2. START the hand crops in background threads   (hand_tracker.submit)
   START InstantHMR on the GPU                  (hmr_backend.submit)
   RUN the body model here, meanwhile            (detect_split)
3. BODY  (line 517)
   - body_present only if BOTH shoulders have visibility > 0.6
     (MediaPipe invents a body if it only sees a hand)
   - SUBJECT LOCK (line 526): is this the same person as before? If not, drop the body
   - choose 3D source: InstantHMR body (GPU mode) or MediaPipe world landmarks
   - reject_jumps → depth_fixer (MediaPipe mode only) → One Euro filter
   - payload["pose"] = 33 points with visibility,  payload["neck"] = shoulder midpoint
   - ROOT (line 561): hip midpoint position in the image (x, y), shoulder width (s),
     frame aspect (a). Unity uses these to move the whole avatar.
   - draw the skeleton on the frame
4. HANDS (line 599)
   - collect the hand crop results (hand_tracker.collect) → "lhand"/"rhand"
   - GPU mode: any hand MediaPipe did not find is filled from InstantHMR (drawn green)
   - each hand: seen → filter + send + remember | missing → resend last pose for 0.5 s | else → drop
5. SEND (line 694): if there's a body OR a hand → JSON → UDP 5005.
   Every 30 packets it prints FPS, hand rate and visibility.
6. Draw the lock status text, write --out-video, send the preview frame, handle the ESC/L keys
   and the "relock" command from the app
7. finally (line 762): print the SUMMARY line and close everything
```

**Coordinate conventions** (important when debugging):
- **World landmarks** are metres, centred on the hips. x points right, **y points down**, and z points away from the camera. Unity flips y.
- **Image landmarks** run from 0 to 1 across the frame (x left→right, y top→bottom).
- `lhand` means the hand attached to **body landmark 15**, the *person's* left wrist. The frame is mirrored, so it appears on the right of the picture.

### 3.2 `hand_tracker.py`: finding hands at full-body distance

[python/src/hand_tracker.py](python/src/hand_tracker.py). The header comment explains the *why*. In short:
- **The problem:** the hand model shrinks the whole frame to 192×192, so a far-away hand ends up about 7 px tall and invisible.
- **The fix:** cut a zoomed square around each hand, using the body's wrist, index and pinky points, and run the hand model on that.

| Function | Job |
|---|---|
| `HandTracker.__init__` | Creates one hand landmarker per side plus one for full-frame search, and a thread pool of 3 workers. |
| [`_roi_box`](python/src/hand_tracker.py:125) | Computes the crop. **The v0.23 "Holistic recipe":** centre on the estimated middle-finger base `(2·index + pinky)/3`; size = 2 × \|middle − wrist\| × 2.7; shift 0.1 toward the fingers; **rotate so the fingers point up** (the hand model was trained on upright hands). Returns a 2×3 affine matrix (crop → full-frame) and the size. |
| `_crop` | Cuts the rotated square out of the full-resolution frame with `cv2.warpAffine` and resizes it to 256×256 (`CROP_PX`). |
| [`_run_roi`](python/src/hand_tracker.py:184) | Runs the hand model on a crop and maps the 2D points back to full-frame coordinates. It also **un-rotates the 3D points**, which were computed in the rotated crop's axes. |
| `_run_full` | The old whole-frame search, used for an arm the body model can't see. |
| [`submit`](python/src/hand_tracker.py:209) | Starts the crops in background threads. It uses the **previous frame's** body points, because this frame's body isn't ready yet. |
| [`collect`](python/src/hand_tracker.py:235) | Waits for the threads, gathers every candidate hand, and calls `_assign`. |
| [`_assign`](python/src/hand_tracker.py:270) | **Left/right by geometry:** each candidate goes to the nearest body wrist. Duplicates are merged, and anything too far from both wrists is rejected. A hand must be accepted `STABLE_FRAMES` = 2 frames in a row before it's reported. |
| `label_agree` | Diagnostic counter: how often MediaPipe's own "Left/Right" guess agreed with our geometry. |

Tuning constants sit at the top (`CROP_PX`, `ACCEPT_DIST`, `STABLE_FRAMES`, …). Environment variables `PS_*` exist only for benchmarking.

### 3.3 `hmr_backend.py` + `instanthmr/`: GPU mode (v0.24)

[python/src/hmr_backend.py](python/src/hmr_backend.py) wraps InstantHMR so the rest of the code doesn't notice it exists.
- `_cuda_dll_dirs()` is a Windows fix: onnxruntime's CUDA libraries can't find their own DLLs unless their folders are added to the DLL search path.
- `L_HAND`, `R_HAND`, `BP33` are index tables that convert InstantHMR's **70 keypoints (MHR70)** into our layout: 33 BlazePose body points and 21 MediaPipe-order points per hand. Eyes and ears are approximated.
- `HmrBackend.__init__` picks `dml` (DirectML) if available, else `cuda`. It loads the model, turns off the mesh (`with_mesh = False`; we only need the joints) and warms up.
- `update_box()` turns MediaPipe's person landmarks into a padded bounding box for the **next** frame.
- `submit()` / `collect()` run `InstantHMR.predict` in a worker thread, so the GPU works while the CPU runs MediaPipe. `collect()` returns an `HmrResult`: a hip-centred body of 33×3, hands of 21×3, and the 2D hand points.

[python/src/instanthmr/](python/src/instanthmr/) is the InstantHMR project's own inference code, copied in under Apache-2.0 (see its LICENSE).
- `inference.py`, class `InstantHMR`: crops the person, runs the ONNX model, and builds 3D joints with the body model `mhr-body.onnx`. We added a `"dml"` device option and the `with_mesh` switch.
- `smoothing.py`: its own one-euro `PoseFilter`.
- `skeleton.py`, `models.py`: joint definitions and model loading.

**Model files** in `python/models/`:
- `instanthmr-medium-fit1.onnx` and `mhr-body.onnx`. **Their weights are SAM License, non-commercial.**

### 3.4 `depth_fix.py`: depth correction (v0.23, MediaPipe mode only)

[python/src/depth_fix.py](python/src/depth_fix.py). MediaPipe is good left/right and up/down but poor in depth.
- **The rule:** a bone has a fixed length L. Knowing its on-screen offset (dx, dy), the depth offset is `|dz| = √(L² − dx² − dy²)`. Only the sign (in front or behind) is unknown.
- Bone lengths are learned as a running median.
- The sign follows MediaPipe only when it's clear. The current version uses a **soft sign** that blends rather than flips, to avoid pops.
- Child points (hand, foot) move with the corrected joint.
- Measured impact was small, but it's on by default. Turn it off with `nodepthfix`.

### 3.5 `one_euro.py`: the smoothing filter

[python/src/one_euro.py](python/src/one_euro.py), about 70 lines and worth reading in full. It's a low-pass filter whose cutoff rises with speed: `cutoff = min_cutoff + beta·|speed|`.
- Holding still gives heavy smoothing.
- Moving fast gives little smoothing and little lag.
- `reset()` is called when a body part disappears, so it doesn't drag in from a stale position.
- It works on whole NumPy arrays at once (all 99 numbers of the body in one call).

### 3.6 `subject_lock.py`: "is it still the same person?"

[python/src/subject_lock.py](python/src/subject_lock.py). MediaPipe tracks one person, but not necessarily the *same* one.
- It stores a signature: the shoulder midpoint and the shoulder width (a stand-in for distance).
- A real person moves only a little between frames. A big jump in position (> 0.18 of the frame) or size (> 1.6×) means someone else, so the body is rejected and the avatar holds.
- If nobody matches for 1.5 s, it re-locks on whoever is there.
- `force_lock()` is what the **L** key and the app's Re-lock button call.

### 3.7 `preview_server.py`: frames to the app (TCP 5007)

[python/src/preview_server.py](python/src/preview_server.py).
- **Why it exists:** only one process can open a webcam, so Python sends Unity the annotated frames.
- **Wire format:** `[4-byte length][JPEG bytes]`, repeated.
- **Python listens and Unity connects.** Unity never binds a port, because a leaked Unity socket once broke the UDP port.
- The capture loop only drops the frame into a **one-slot buffer**, and a separate thread does the sending. A slow viewer therefore loses frames but never slows tracking.
- It also reads text commands from the app (`relock`), and `poll_commands()` hands them to the main loop.

### 3.8 `camera.py`: picking and reading the camera

[python/src/camera.py](python/src/camera.py).
- `choose()` lists cameras **by name** via DirectShow (`pygrabber`), because OpenCV's numbering is unreliable on Windows. It prefers "Iriun" (phone webcam) by default, and never prompts when there's no console (inside the app).
- `open_camera()` sets the resolution before the first read, with a buffer of 1 frame.
- `FrameGrabber` reads frames **in its own thread** and always returns the freshest one. Waiting for the camera then overlaps with running the AI, which roughly doubled the frame rate.

### 3.9 `gesture/`: gesture classifier (built, not connected)

[python/src/gesture/](python/src/gesture/) is a separate mini-project from earlier in the year.
- `pose_core.py`: shared helpers and the class list `idle, tpose, both_up, left_up, right_up`.
- `collect.py`: record labelled poses with the keyboard into `data/gestures.csv`.
- `train.py`: train a small neural network (scikit-learn `MLPClassifier`, 64-32 hidden units, with mirror and jitter augmentation), saved to `models/gesture_mlp.joblib`.
- `infer.py`: live prediction, sending the label over UDP 5006.

**Status:** there is no trained model or dataset in the repo, and nothing in Unity listens on 5006. It's listed as future work in the report.

### 3.10 Small files

- [list_cameras.py](python/src/list_cameras.py): prints which camera indices work.
- [posestream-vision.spec](python/posestream-vision.spec): the PyInstaller recipe. It bundles `models/`, MediaPipe's own files, onnxruntime (if installed), pygrabber, and our modules as `hiddenimports`. PyInstaller can't see modules that are imported lazily, which is why `hmr_backend` and `instanthmr.*` are listed by hand.
- [requirements.txt](python/requirements.txt): pinned packages for **MediaPipe mode**. It doesn't include onnxruntime (see §8 and §10).

---

## 4. The packet

One UDP datagram per frame, sent as JSON text. It is built in `pose_sender.py` and read by `HumanoidPoseDriver.Packet`:

```json
{
  "t": 1765104000123,                       // send time, ms
  "pose": [ {"x":0.01,"y":-0.42,"z":0.05,"v":0.99}, ... 33 items ],  // metres, hip-centred, y DOWN; v = visibility
  "neck": {"x":0.0,"y":-0.45,"z":0.04},     // midpoint of the shoulders
  "root": {"x":0.51,"y":0.62,"s":0.11,"a":1.778},  // hips in image 0..1, shoulder width, frame aspect
  "lhand": [ {"x":..,"y":..,"z":..}, ... 21 items ],  // hand-centred metres; [] if no hand
  "rhand": [ ... 21 items ]
}
```

**BlazePose body indices** (used everywhere):

| Body part | Indices |
|---|---|
| Nose | 0 |
| Ears | 7, 8 |
| Shoulders | 11 (L), 12 (R) |
| Elbows | 13, 14 |
| Wrists | 15, 16 |
| Pinky knuckles | 17, 18 |
| Index knuckles | 19, 20 |
| Thumbs | 21, 22 |
| Hips | 23, 24 |
| Knees | 25, 26 |
| Ankles | 27, 28 |
| Heels | 29, 30 |
| Toes | 31, 32 |

**Hand indices** (MediaPipe order): 0 = wrist, then 4 points per finger running from base to tip:

| Finger | Indices |
|---|---|
| Thumb | 1–4 |
| Index | 5–8 |
| Middle | 9–12 |
| Ring | 13–16 |
| Pinky | 17–20 |

---

## 5. Unity side (the "puppet")

### 5.1 The scene: what's actually used

There is one scene: `Assets/Scenes/SampleScene.unity`.

| GameObject | Components (our scripts) | Notes |
|---|---|---|
| **Avatar** | `HumanoidPoseDriver`, `MotionRecorder`, `PoseRecorder` | The YBot (Mixamo) character. Its Animator has **no controller**, so nothing fights our bone rotations. |
| Avatar_Idle_DISABLED | same three | An older avatar kept **inactive**. Ignore it. |
| **App** | `AppShell`, `CameraFeed` | All UI and the camera view. |
| **VisionLauncher** | `VisionLauncher` | Starts the Python exe. |
| Main Camera, Directional Light, Global Volume, Ground | (Unity built-ins) | AppShell restyles the look at runtime. |

`AppUI.cs` and `SkeletonViz.cs` are **not in the scene** (old or optional, see 5.7).

**Script lifecycle, in the order Unity calls it:** `Awake` → `OnEnable` → `Start` → then every frame `Update` → `LateUpdate` → `OnGUI`. On exit: `OnDisable` / `OnApplicationQuit`.

### 5.2 `HumanoidPoseDriver.cs`: turning points into bone rotations

[unity-project/Assets/Scripts/HumanoidPoseDriver.cs](unity-project/Assets/Scripts/HumanoidPoseDriver.cs), about 1100 lines. The most important Unity file.

#### Inspector settings (top, `[Header]` groups)

Every public field shows up in the Inspector, with a tooltip explaining it:

| Group | What it controls |
|---|---|
| Network | `port` (5005) |
| Retargeting | `driveArms`, `driveHeadSpine`, `driveFingers`, `driveLegs` |
| Hands (v0.21) | Palm-relative fingers, wrist driving, wrist limits (`maxWristAngle` 75°, `maxWristRoll` 120°), blend-in and blend-out times, hold while raised, wrist speed cap |
| Arms (v0.23) | `alignElbowHinge`, `forearmRollShare` (0.6 = 60% of the wrist twist goes to the forearm) |
| Jump (v0.24.1) | `detectJumps`, `jumpEnter` 0.07 m, `jumpExit` 0.035 m, `jumpScale` |
| Feet (v0.22) | Flat feet when planted, root hold when planted, dead zone |
| Body collision (v0.22) | Torso ellipse sizes (measured from the YBot mesh), hand clearance, head radius |
| Root motion | How much moving in the camera moves the avatar (`moveScaleX/Y/Z`) |
| Safety clamps, Ground lock | Keep him on the stage and on the floor |
| Foot lock (v0.23) | Pin planted feet with IK |

#### Data types and networking

- `LM`, `Vec`, `Root` and `Packet` mirror the JSON exactly, which is how `JsonUtility.FromJson` fills them.
- [`Receive()`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:713) runs on a **background thread**, started in `OnEnable`. It blocks on the UDP socket, parses each packet, and stores the newest one in `latest` (protected by `lock (gate)`).
  - A thread is used because a blocking receive on the main thread would freeze Unity.
  - `ReuseAddress` is set so a leaked socket from a previous Play session doesn't block the port.
- `V(l)` converts MediaPipe to Unity axes by flipping y (MediaPipe's y points down).

#### `Start()`: building the rig ([line ~223](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:223))

- Gets the bones from the Animator by name (`HumanBodyBones.LeftUpperArm` and so on). This works on **any humanoid rig**, not just YBot.
- `AddSeg(list, bone, a, b)` registers "this bone should point from landmark a to landmark b". For example, the left upper arm points from 11 to 13.
- [`BuildPalmRig`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:320) sets up the fingers relative to the palm.
- [`ProbeElbowHinges`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:554) finds which way each elbow bends. It nudges Unity's "Forearm Stretch" muscle with `HumanPoseHandler` and sees which axis the bone rotates around.

#### Calibration ([`Calibrate`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:998))

You stand in a **T-pose** and press C. For every bone it stores:
- the bone's current rotation (`restRot`)
- the direction of your limb right now (`restDir`)

It also records your root position and size (the avatar's origin) and the torso offset.

**The core retargeting idea**, in [`Apply()`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:990), three lines:

```csharp
Quaternion target = Quaternion.FromToRotation(restDir, curDir) * restRot;
bone.rotation = Quaternion.Slerp(bone.rotation, target, Damp(smooth, frameDt));
```

In words: "rotate the bone by the same rotation that takes your T-pose limb direction to your current limb direction", then ease toward that rotation smoothly. Bone *lengths* never matter, which is why it works on characters with different proportions.

#### Each frame: `Update` → [`ApplyPacket`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:755)

`Update()` grabs the latest packet. It does nothing if data stopped more than 0.5 s ago, there's no body, or calibration hasn't happened, and it fires calibration when the countdown ends. `ApplyPacket` is separate so the headless tests can run *exactly* this code.

**The order matters:**

1. **Root motion:** move the whole avatar by how your hips moved in the image (x, y) and how your apparent size changed (closer or further). It's clamped to stay on stage.
   - **Jump detection** lives here. It predicts where your hips *would* be if standing at your current distance (`yStand`, perspective-corrected) and converts the rise into metres. Above 7 cm you're airborne; below 3.5 cm you've landed.
   - **Planted root hold:** when both feet are planted and still, the body follows only past a 5 cm dead zone, which stops drift.
2. **Arms:** [`ApplyArms`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:628) is the basic `Apply`, plus elbow hinge alignment (`AlignTwist`) and the forearm's share of the wrist roll.
3. **Legs:** the basic `Apply`. A planted foot uses [`ApplyFoot`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:438) to stay flat.
4. **Head and spine:** the nose relative to the neck, and the neck relative to the hips.
5. **Arm collision:** [`ResolveArmCollisions`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:478) pushes the elbow, forearm midpoint and hand outside an uneven ellipse around the torso, plus a sphere around the head. `PushOutOfTorso` / `PushOutOfSphere` rotate the upper arm or forearm just enough.
6. **Fingers and wrist:** [`ApplyPalmHand`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:354).
   - Builds a "palm basis" (a rotation describing your palm) from wrist → middle knuckle and index → pinky (`PalmBasis`).
   - Expresses each finger direction in it and swings the avatar's finger bones to match.
   - The wrist follows the palm, split into **swing** (bend, ≤ 75°) and **twist** (roll, ≤ 120°) by `SwingTwist`, with roll "unwrapping" so it never flips 360°.
   - `weight` blends a newly found hand in over 0.45 s and back out when lost. A raised arm holds its last pose instead.
7. **Ground lock** (skipped mid-jump): moves the avatar up or down so the lowest foot sits at standing height.
8. **Foot lock** (skipped mid-jump): [`FootLock`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:919) + [`TwoBoneIK`](unity-project/Assets/Scripts/HumanoidPoseDriver.cs:947) keep a planted, still foot at its floor spot by solving hip → knee → ankle with the law of cosines.

**Smoothing helper:** `Damp(rate, dt) = 1 − e^(−rate·dt)` gives the same smoothness at any frame rate (used in every `Lerp` / `Slerp`).

`OnGUI()` is the driver's own simple overlay. It's off when AppShell is in charge (`showBuiltInGUI`).

### 5.3 `AppShell.cs`: the app's screens and buttons

[unity-project/Assets/Scripts/AppShell.cs](unity-project/Assets/Scripts/AppShell.cs), about 1200 lines, mostly UI layout.

- **The UI is built in code at runtime** (Canvas, Text, Button), so there are no prefabs or scene wiring that can break. `BuildUI` → `BuildMenu` / `BuildStarting` / `BuildLive` / `BuildProblem`.
- It uses the **new Input System**. The project is set to new-input-only, so the old `StandaloneInputModule` would silently ignore clicks.

**Four phases** (`enum Phase`, switched with [`GoTo`](unity-project/Assets/Scripts/AppShell.cs:856)):

| Phase | Screen |
|---|---|
| Menu | Camera picker (filled by `VisionLauncher.BeginListCameras`), **GPU mode toggle** (`OnToggleGpu`, saved in PlayerPrefs `PoseStream.GpuMode`), Start, Preview last take, Quit |
| Starting | Waits for the vision process and the first frames. A timeout or error leads to Problem. |
| Live | Camera view (from `CameraFeed`) on the left and the avatar on the right. Status text, including the "Tracking:" engine line from `EngineText()`. Calibrate (C), Record (R), Preview (P), Re-lock (L), Stop (Esc). |
| Problem | Explains why the camera failed (`WhyNoCamera()`, e.g. camera busy) and offers to retry. |

[`Update`](unity-project/Assets/Scripts/AppShell.cs:917) handles the keys and calls `UpdateLive` / `UpdateStarting` to refresh labels every frame.

Countdowns (`calibrateCountdown`, record countdown) give you time to walk from the keyboard to your spot.

### 5.4 `VisionLauncher.cs`: starting the Python program

[unity-project/Assets/Scripts/VisionLauncher.cs](unity-project/Assets/Scripts/VisionLauncher.cs).
- `TryResolve` looks for `vision/posestream-vision.exe` next to the app. **In the Editor** it falls back to `python/.venv/Scripts/python.exe src/pose_sender.py`.
- `BeginListCameras()` runs the exe with `--list-cameras` on a background thread and parses the JSON.
- `StartVision(cam)` launches it with `<cam> nowindow`, plus `hmr` if `gpuMode` is set, plus `--parent <Unity PID>`. It reads the child's output; lines starting with "GPU mode" become `EngineLine`.
- `StopVision()` kills it, and runs on quit and on destroy.

### 5.5 `CameraFeed.cs`: showing the camera frames

[unity-project/Assets/Scripts/CameraFeed.cs](unity-project/Assets/Scripts/CameraFeed.cs).
- A background thread **connects** to 127.0.0.1:5007, retrying until Python is up.
- It reads `[length][JPEG]` and keeps the newest frame.
- `Update` decodes it into a `Texture2D` on the main thread (Unity API calls must be on the main thread).
- `SendCommand("relock")` writes a line back to Python.

### 5.6 `MotionRecorder.cs`: recording and BVH export (works in the built app)

[unity-project/Assets/Scripts/MotionRecorder.cs](unity-project/Assets/Scripts/MotionRecorder.cs).
- `StartRecording()` walks the bone tree from Hips (`AddJoint`) and stores rest offsets.
- `LateUpdate` stores the root position and every joint's local rotation each frame. It runs in LateUpdate so it captures the pose *after* the driver set it.
- `StopAndSave()` writes a `.bvh` with `BuildBvh` / `WriteJoint` (and a CSV) to the `Recordings` folder.
  - Unity is left-handed and BVH right-handed, so `ToBvh()` mirrors x.
  - The units are centimetres.
- `StartPlayback()` / `ApplyPlayback()` replay the last take on the avatar (the Preview button).
- The output has been checked numerically (max error 0.00077 cm over 65 joints) and **imports into Blender**.

### 5.7 Other scripts

- [PoseRecorder.cs](unity-project/Assets/Scripts/PoseRecorder.cs): records to a Unity `.anim` clip using `GameObjectRecorder`. That's an **Editor-only** class, so this works only in Play mode in the Editor, not in the built app (which uses MotionRecorder).
- [AppUI.cs](unity-project/Assets/Scripts/AppUI.cs): the older IMGUI status panel, replaced by AppShell. AppShell disables it if it's found. Not in the scene.
- [SkeletonViz.cs](unity-project/Assets/Scripts/SkeletonViz.cs): optional "crash-dummy" view that hides the mesh and draws balls and sticks on the bones. Not in the scene; add it to the Avatar to use it.
- `TutorialInfo/`: Unity's template readme. Ignore it.

### 5.8 Editor tools (`Assets/Editor/`, run inside the Unity Editor or headless)

- [BuildApp.cs](unity-project/Assets/Editor/BuildApp.cs): builds the Windows app from the command line (`-out <folder>`).
- [VerifyHands.cs](unity-project/Assets/Editor/VerifyHands.cs): the automated test harness (see §7).
- [MeasureTorso.cs](unity-project/Assets/Editor/MeasureTorso.cs): measures the avatar's torso cross-section from its mesh. That gave the collision sizes.

---

## 6. The game demo and the Blender pipeline

This is a **second, separate Unity project** that shows what captured motion is *for*: a character who walks with stock animations and performs **emotes we captured**. See [PIPELINE.md](PIPELINE.md) for the full walkthrough.

```
PoseStream app → take.bvh → Blender (bvh_to_fbx.py) → emote.fbx → game-project (Humanoid import) → plays on any character
```

- **[game-project/Assets/Scripts/](game-project/Assets/Scripts/)**
  - `EmoteCharacter.cs`: player movement (walk, run, jump) and emotes on number keys. Emotes are swapped into a single "EMOTE_SLOT" state with an `AnimatorOverrideController`.
  - `GameHud.cs`: emote list, controls and caption.
  - `JumpSelfTest.cs`: `-selftest` / `-demo` command-line modes for checks and recordings.
- **[game-project/Assets/Editor/](game-project/Assets/Editor/)**
  - `BuildGameScene.cs`: generates the whole scene and animator from what's in the project.
  - `PoseStreamPipeline.cs`: import settings that make every FBX a Humanoid. That's the trick that makes retargeting automatic.
  - `SkinTextureHook.cs`: fixes Mixamo texture paths.
  - `ClipTools.cs`: creates a reversed jump clip.
  - `Verify*.cs`, `Diag*.cs`, `InspectJump.cs`: headless checks.
  - `BuildPlayer.cs`: builds the game.
- **[blender/](blender/)**
  - `bvh_to_fbx.py`: BVH → FBX with Mixamo bone names (it puts the `:` back that the BVH writer replaced with `_`). Optionally transfers the motion onto a skin for previewing.
  - `retarget_bvh_to_character.py`: older bone-for-bone transfer onto a skinned character.
  - `preview.py`: opens and plays an FBX for recordings.
- **PowerShell helpers** (repo root):
  - `add-emote.ps1`: one step from BVH to game (Blender → copy → Unity re-import).
  - `record-demo.ps1`: the same, hands-free, for a screen recording.
  - `convert-skins.ps1`: converts Mixamo FBX 6.1 skins to 7.7 so Blender can open them.
  - `sync-unity.ps1` / `sync-game.ps1`: copy a *live* Unity project folder into this repo. They never delete unless `-Purge` is given. **Note:** they point at the original author's live project paths; check the paths at the top before running.

---

## 7. Testing, benchmarks and GPU experiments

The evaluation in the report came from these tools.

| Tool | What it does |
|---|---|
| [python/benchmark/record_clip.py](python/benchmark/record_clip.py) | Records the fixed test video (`clips/test1.mp4`: 650 frames, 1080p). |
| `pose_sender.py --video <clip> --seconds N --out-video <file>` | Runs the real pipeline on the clip instead of the webcam, saves the annotated video, and prints a `SUMMARY` line (body %, hand %, hand source). |
| [python/benchmark/dump_udp.py](python/benchmark/dump_udp.py) | Listens on 5005 and saves every packet to a `.jsonl` file. Run it **before** the sender, with Unity closed (only one program can own the port). |
| [VerifyHands.cs](unity-project/Assets/Editor/VerifyHands.cs) | Headless Unity. Default mode checks the palm side and wrist. `-smooth …` tests smoothness. **`-replay <tag> -packets <file> [-set field=value]`** feeds the packet file through `ApplyPacket` and prints metrics: elbow twist, hand-bone roll, arm-in-torso %, foot tilt and slide, airborne frames. `-render <dir> -frames …` saves images. |
| [python/benchmark/benchmark.py](python/benchmark/benchmark.py), `report_benchmark.py` | The older FPS/latency benchmark from v0.20.1 (25 fps / 41 ms). |
| [gpu-experiments/bench_rtm.py](gpu-experiments/bench_rtm.py), `viz_rtm.py` | RTMW on GPU vs CPU (it was evaluated, not shipped). |
| [gpu-experiments/bench_hmr.py](gpu-experiments/bench_hmr.py) | InstantHMR speed on CUDA vs DirectML. It can export PoseStream-format packets so VerifyHands can compare GPU mode with MediaPipe mode. |

**Typical test round:**
1. Start `dump_udp.py out.jsonl`.
2. Run `pose_sender.py --video benchmark/clips/test1.mp4 nowindow nopreview` (add `hmr` for GPU mode).
3. Run Unity headless with `-executeMethod VerifyHands.Run -replay mytest -packets out.jsonl`.
4. Compare the metrics with the previous version.

---

## 8. How to run and build everything

### Run from source (MediaPipe mode)

```powershell
cd python
python -m venv .venv                                   # Python 3.14 works (3.12 also fine)
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe src\pose_sender.py 1        # 1 = first camera; ESC to quit
```

Then open `unity-project/` in **Unity 6000.6.12f1**, open `SampleScene`, and press Play. The app's Start button launches the venv Python for you (VisionLauncher's Editor fallback). Or set `launchInEditor` off and run `pose_sender.py` yourself.

### GPU mode from source

GPU mode needs **onnxruntime-directml** (or onnxruntime-gpu for CUDA), which isn't in `requirements.txt`. The working environment on Devansh's laptop is `gpu-experiments/.venv-dml`: Python 3.12, `onnxruntime-directml` 1.24.4, mediapipe 1.0.1, PyInstaller 6.22. To recreate it on another PC:

```powershell
py -3.12 -m venv .venv-dml
.\.venv-dml\Scripts\python.exe -m pip install -r requirements.txt onnxruntime-directml pyinstaller
.\.venv-dml\Scripts\python.exe src\pose_sender.py 1 hmr
```

The startup log should say `GPU mode: InstantHMR on dml`. If it says "unavailable", it fell back to MediaPipe.

### Build the app

1. **Vision exe**, from `python/`:
   ```powershell
   <venv>\Scripts\pyinstaller posestream-vision.spec
   ```
   Output goes to `dist/posestream-vision/`. v0.24+ was built with the 3.12 DirectML venv into `dist312/`.
2. **Unity app:** File → Build, or headless:
   ```powershell
   Unity.exe -batchmode -quit -projectPath unity-project -executeMethod BuildApp.Build -out <folder>
   ```
3. Copy the vision folder into `<folder>/vision/` so that `vision/posestream-vision.exe` exists. Include the InstantHMR licence file. Compare with `PoseStream_v0.24.1/` as the reference layout.

---

## 9. How do I…

| I want to… | Change this |
|---|---|
| Make the avatar smoother / snappier | Python: `OneEuroFilter(min_cutoff, beta)` at [pose_sender.py:335](python/src/pose_sender.py:335). Lower `min_cutoff` is smoother, higher `beta` is snappier. Unity: `smooth`, `fingerSmooth` and `wristSmooth` in the driver's Inspector. |
| Change the capture resolution | `PROC_W, PROC_H` in pose_sender.py, or pass `1280x720` on the command line |
| Change a port | 5005: `UDP_PORT` in pose_sender.py **and** `port` on HumanoidPoseDriver. 5007: `PreviewServer(port=…)` **and** `CameraFeed.port`. |
| Use a different avatar | Import a Humanoid-rigged FBX, add `HumanoidPoseDriver` + `MotionRecorder`, set the Animator controller to **None**, disable the old Avatar. Collision sizes were measured on YBot; run `MeasureTorso` for a new body. |
| Turn off a correction to compare | Inspector checkboxes: `armBodyCollision`, `footLockIK`, `detectJumps`, `alignElbowHinge`, … Python flags: `nodepthfix`, `nojumpfix`, `fullhands`. |
| Drive another bone | `AddSeg(list, HumanBodyBones.X, landmarkA, landmarkB)` in `Start()`. The bone then points from A to B. |
| Add a field to the packet | Add it to `payload` in pose_sender.py **and** to the `Packet` / `Root` class in the driver (same name). JsonUtility ignores unknown fields, so old builds don't break. |
| Make wrist limits looser or tighter | `maxWristAngle`, `maxWristRoll`, `maxWristSpeed` in the Inspector |
| Wire up the gesture AI | Collect, train, then run `infer.py` (UDP 5006). Add a Unity UDP listener like `Receive()` on port 5006 and react to the label. |
| Add a captured emote to the game | `.\add-emote.ps1 -Bvh <take.bvh> -Name Wave` (Unity closed) |

---

## 10. Known quirks and stale bits

These aren't bugs in the running app. They're traps for someone reading the code for the first time.

1. **Out-of-date header comments.**
   - `pose_sender.py`'s top docstring still says "HolisticLandmarker v2".
   - `subject_lock.py` talks about "Holistic".
   - The default backend has been `split` (separate body and hand models) since before v0.20.1.
2. **The Holistic model loads even in split mode** (`landmarker`, about line 157). It costs some start-up time and memory but is used only by the `holistic` backend.
3. **`README.md` and `TEAM_GUIDE.md` describe v0.20.** For anything after that, trust `CHANGELOG.md`, `PoseStream_Changes_v0.20.1_to_v0.24.1.md` and this file.
4. **requirements.txt has no onnxruntime**, so GPU mode needs the extra install in §8. The `.venv*` folders are not in git, so recreate them on a new PC.
5. **The gesture AI isn't connected:** no trained model in the repo, and no Unity listener on 5006.
6. **`Avatar_Idle_DISABLED`** in the scene is an inactive leftover with the same scripts. Don't enable both avatars.
7. **The sync scripts** copy from a live project path on the original author's PC. Read the paths first.
8. **InstantHMR weights are non-commercial** (SAM License). That's fine for the university project; a commercial version would need another model.
9. **MediaPipe mode in the v0.24.1 build** measured about 20 fps against 24 fps in v0.23. The likely cause is the Python 3.12 build, but it's unconfirmed.

---

## 11. Concepts cheat sheet

**Python**
- **Thread / `ThreadPoolExecutor`:** run work at the same time. `submit()` starts it, and `.result()` waits for it. We use threads to overlap the camera, the hands and the GPU with the body model.
- **NumPy array:** a fast grid of numbers. `pts.reshape(-1, 3)` means "rows of x, y, z".
- **`with lock:`** only one thread at a time inside the block.

**Unity / C#**
- **MonoBehaviour:** a script attached to a GameObject. Its public fields appear in the Inspector.
- **Transform:** a bone's or object's position and rotation. `rotation` is world space; `localRotation` is relative to the parent.
- **Humanoid / Animator / `HumanBodyBones`:** Unity maps any human rig to standard bone names, so the code works on any humanoid character.
- **Main thread rule:** Unity API calls (textures, transforms) only from the main thread. That's why the network threads just store data and `Update` uses it.
- **`[SerializeField]` / `[Header]` / `[Tooltip]`:** Inspector decorations.
- **Editor scripts** (in an `Editor/` folder) never go into the built app.

**Maths**
- **Quaternion:** Unity's way of storing a rotation. `A * B` means "apply B, then A".
- **`Quaternion.FromToRotation(a, b)`:** the smallest rotation that turns direction a into direction b. This is the heart of retargeting.
- **`Slerp` / `Lerp`:** move part of the way from the current value to the target value each frame, giving smoothness.
- **Swing / twist:** split a rotation into "bend" (swing) and "roll around the bone" (twist), so each can be limited separately.
- **Two-bone IK:** given the hip and a target foot position, the law of cosines gives the knee angle; then rotate the thigh to aim.
- **Perspective:** things further away look smaller and closer to the image centre. That's why jump detection scales the hip height by apparent size.

---

*If something here doesn't match the code, the code is right. Please update this file when you change behaviour.*
