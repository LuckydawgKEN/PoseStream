# PoseStream — Team Guide

Everything you need to run, understand and work on PoseStream.

**Version:** v0.20.0 "Polished"
**Repo:** github.com/LuckydawgKEN/PoseStream (private — ask Anuvrat for access)
**Team:** Anuvrat Deswal, Devansh Srivastava, Tanishka Aggrawal, Jalaj Singhal
**Mentor:** Dr. Bhupendra Singh

---

## 1. What it does

A single ordinary webcam drives a 3D character in Unity, live. No markers, no
suit, no depth camera. You move, the avatar moves.

```
webcam -> MediaPipe Holistic -> One Euro filter -> UDP/JSON :5005 -> Unity -> rigged avatar
         (33 body + 21x2 hand     (removes          (localhost)      (rotation
          landmarks, 3D metres)    jitter)                            retargeting)
```

Two programs run at the same time:

| Process | Language | Job |
|---|---|---|
| `pose_sender.py` | Python | Watches the webcam, finds your body, sends landmarks |
| Unity (Play mode) | C# | Receives landmarks, rotates the avatar's bones |

They talk over **UDP on localhost port 5005**. They are completely independent:
you can restart either one without touching the other.

**Core idea:** the avatar is driven by **bone rotations**, never bone positions.
Rotations do not care how long your arms are, so the same data drives any
humanoid character regardless of body proportions.

---

## 2. Setting up from scratch

### 2.1 You need

- **Windows** (the camera picker uses DirectShow)
- **Python 3.11 or 3.12**
- **Unity 6** (project was built on 6000.3.22f1)
- A webcam

### 2.2 Get the code

```bash
git clone https://github.com/LuckydawgKEN/PoseStream.git
cd PoseStream
```

### 2.3 Python side

```bash
cd python
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
```

Key packages (all in `requirements.txt`): `mediapipe 1.0.1`, `opencv-contrib-python`,
`numpy`, `scikit-learn`, `pygrabber`, `joblib`.

Check it worked:

```bash
.\.venv\Scripts\python.exe -c "import mediapipe, cv2; print(mediapipe.__version__, cv2.__version__)"
```

### 2.4 Models

`python/models/` must contain three MediaPipe `.task` files:

- `holistic_landmarker.task` — body + hands + face
- `pose_landmarker_lite.task` — used by the gesture scripts
- `hand_landmarker.task` — the hand fallback

They are committed to the repo, so a clone already has them.

### 2.5 Unity side

Open `unity-project/` in Unity 6 and open the sample scene. The scene already
contains the avatar, the ground, the camera and the driver — nothing to wire up.

> **Important:** the project Anuvrat develops in lives **outside** the repo at
> `C:\Users\Anuvrat\pose stream\`. `unity-project/` in the repo is a **copy**.
> See Section 11 before committing Unity changes.

---

## 3a. Running the APP (easiest)

If you just want to use PoseStream rather than develop it, use the packaged app:

1. Double-click **`PoseStream.exe`** in `Builds/PoseStream_v0.20.0/`.
2. If Windows says *"Windows protected your PC"* → **More info → Run anyway**.
   That is SmartScreen complaining the app is not code-signed, not a virus warning.
3. You get a **start menu**. Pick your camera from the list — it shows real
   device names, so "Iriun Webcam" is unambiguously your phone.
4. Press **Start**. The camera is not touched until this point; the webcam light
   stays off while the menu is up.
5. Press **Calibrate** (or **C**). You get a **5 second countdown** in large
   numbers with a beep each second -- time to walk back until your whole body is
   in frame. Stand **like the avatar** (relaxed, arms down) and hold still until
   it shows **GO**, then move.

You now see the **camera view and skeleton on the left** and the **avatar on the
right**, in one window. Those frames come from the vision process rather than
from Unity, because a webcam can only be opened by one program at a time — which
is also why you get the skeleton overlay for free.

**Record a take:** press **Record** (or **R**). Recording starts after a 5 second
countdown, so the take begins with you already in position, and a red **REC**
badge shows while it runs. Press **R** again to save. The file lands in
`Recordings/` next to the exe as a `.bvh`, which Blender, Maya and MotionBuilder
open directly. The HUD tells you the filename. Press **R** during the countdown
to cancel.

**Preview it:** press **Preview** (or **P**) to replay the last take on the
avatar -- from the live view or back at the menu with the camera off.

**Stop** (or **Esc**) releases the webcam and returns you to the menu. Leaving
mid-recording saves the take rather than dropping it.

| Key | Does |
|---|---|
| **C** | Calibrate (5 s countdown) |
| **R** | Record / cancel countdown / save |
| **P** | Preview the last take |
| **L** | Re-lock the tracker onto whoever is in frame (if it latched onto someone else) |
| **Esc** | Stop the camera; quit from the menu |

### If the app says the camera is unavailable

A Windows desktop app gets **no camera permission popup** — unlike a phone app,
there is one global switch for all desktop apps. If it is off, opening the camera
just fails. The app detects this and shows a screen with a button that takes you
straight to the setting. The three real causes, in order of likelihood:

1. **Settings → Privacy & security → Camera → "Let desktop apps access your
   camera"** is off.
2. Another app already has the camera — Teams, Zoom, Meet, the Camera app.
3. Using your phone: Iriun must be running and connected *before* you press Start.

## 3b. Running from source (development)

**Step 1 — start the sender.** From the `python` folder:

```bash
.\.venv\Scripts\python.exe src\pose_sender.py 1
```

The trailing number picks the camera: `1` = laptop webcam, `2` = Iriun phone
camera. A preview window opens showing your skeleton.

**Step 2 — press Play in Unity.** The red "NO POSE DATA" message should turn
into "Data OK" within a second of you stepping into frame.

**Step 3 — calibrate.**

1. Stand **where you will actually perform** — far enough back that your whole
   body is in frame. This matters more than anything else.
2. Stand in the pose the avatar is resting in.
3. Click **Calibrate (T-pose)** and hold still through the 3-2-1 countdown.

**Step 4 — move.** The avatar now mirrors you.

### Why calibration position matters so much

Calibration records your pose **and** your position and apparent size as the
reference for everything afterwards. If you calibrate while leaning at the
keyboard and then stand back, the system correctly concludes you sprinted
several metres backwards. Calibrate from your performing spot.

---

## 4. The UDP contract

This is the interface between the two halves. If you change one side, change the
other. Sent as JSON to `127.0.0.1:5005`, one packet per frame.

```json
{
  "t": 1733412345678,
  "pose":  [ {"x":0.1,"y":-0.3,"z":0.05,"v":0.98}, ... 33 entries ],
  "neck":  {"x":0.0,"y":0.5,"z":0.0},
  "root":  {"x":0.51,"y":0.62,"s":0.112},
  "lhand": [ {"x":..,"y":..,"z":..}, ... 21 entries ],
  "rhand": [ ... 21 entries ]
}
```

| Field | Meaning |
|---|---|
| `t` | Timestamp, milliseconds |
| `pose` | 33 body landmarks. **World space, metres, hip-centred.** `v` = visibility 0..1 |
| `neck` | Shoulder midpoint, same space as `pose` |
| `root` | **Where you are in the frame.** `x`,`y` = hip midpoint in normalised 0..1 screen coords; `s` = shoulder width (depth proxy — bigger means closer) |
| `lhand` / `rhand` | 21 hand landmarks each, or empty when that hand is not seen |

**Why `root` exists and matters.** `pose` is hip-centred, so the hips are always
at the origin — it can describe how your limbs are arranged but can **never**
say where you are standing. Without `root` the avatar is pinned to one spot
forever. `root` is what lets the whole body travel.

A packet is only sent when a body **or** a hand is detected. If nobody is in
frame, nothing is sent and Unity shows "NO POSE DATA" — that is correct
behaviour, not a bug.

### MediaPipe landmark indices worth knowing

```
0  nose          11 L shoulder   12 R shoulder
13 L elbow       14 R elbow      15 L wrist     16 R wrist
23 L hip         24 R hip        25 L knee      26 R knee
27 L ankle       28 R ankle      31 L foot      32 R foot
```

---

## 5. Code map

### Python — `python/src/`

| File | What it does |
|---|---|
| **`pose_sender.py`** | The main program. Captures frames, runs MediaPipe, filters, draws the preview, sends UDP. Start here. |
| **`subject_lock.py`** | Keeps the skeleton on **one** person so a passer-by cannot steal it. See 5.1. |
| **`one_euro.py`** | The One Euro filter. Smooths hard when you are still, lightly when you move fast, so it removes tremor without adding lag. |
| **`camera.py`** | Picks the camera **by name** via DirectShow. Index-based selection was unreliable because different OpenCV backends number devices differently. |
| **`list_cameras.py`** | Prints available cameras. |
| **`gesture/`** | Gesture classifier: `collect.py` (record samples), `train.py` (train an MLP), `infer.py` (live prediction). **Not trained yet** — see Section 9. |

#### 5.1 How subject lock works

MediaPipe Holistic tracks exactly one person, but does not promise it is the
**same** person each frame. If someone walks behind you it can silently switch.

Holistic cannot give us a list of people to choose from, so instead we *verify*
the body it returned. We store a signature of the locked subject: shoulder
midpoint position plus shoulder width (which doubles as a distance proxy). Each
frame:

- **Small change** -> same person -> accept, and let the signature drift with you
- **Big jump in position or size** -> different person -> reject, hold the last pose

Press **L** in the preview window to re-lock onto whoever is in front of the
camera. It re-locks automatically after 1.5 s with no match, so stepping out and
back works.

**This is not face recognition.** It uses position and size continuity, not
identity. Someone standing in your spot at your distance can fool it.

### Unity — `unity-project/Assets/Scripts/`

| File | What it does |
|---|---|
| **`HumanoidPoseDriver.cs`** | The core. Receives UDP on a background thread, calibrates, rotates bones, moves the root, plants the feet. |
| **`AppShell.cs`** | The application: start menu, camera picker, live side-by-side view, camera-unavailable screen. Builds its Canvas UI in code, so there is nothing in the scene to come unwired. |
| **`CameraFeed.cs`** | Receives the annotated camera frames over TCP :5007 and exposes them as a texture. Connects out; never binds a port. |
| **`VisionLauncher.cs`** | Starts and stops the vision process on request, captures its output so failures can be explained, and asks it for the camera list. |
| **`MotionRecorder.cs`** | Runtime recording, exports BVH. Works in a build. |
| `PoseRecorder.cs` | Editor-only recording, exports a Unity `.anim`. |
| `SkeletonViz.cs` | Optional ball-and-stick "crash dummy" view. Not attached by default. |

**Two things in here will bite you if you do not know them:**

- `AppShell` uses `InputSystemUIInputModule`, **not** `StandaloneInputModule`.
  This project is set to the new Input System only, where the latter compiles
  fine and then silently never registers a click. If you add UI and the buttons
  do nothing, this is why.
- The driver and `CameraFeed` start their threads in `OnEnable`, not `Start`.
  Unity does not re-run `Start` when a component is re-enabled, so a `Start`-based
  thread dies on the first disable and never comes back.

#### How retargeting works

For each limb segment (say shoulder -> elbow):

1. **At calibration**, record the bone's current rotation (`restRot`) and the
   direction your real limb is pointing (`restDir`).
2. **Each frame**, compute your limb's current direction, work out the rotation
   that turns `restDir` into it, and apply that to `restRot`.

Because it only ever deals in directions, limb *lengths* never matter.

---

## 6. Driver settings (Unity Inspector)

All on the `HumanoidPoseDriver` component on the **Avatar** object.

| Setting | Default | What it does |
|---|---|---|
| `port` | 5005 | UDP port. Must match `pose_sender.py`. |
| `driveArms` | on | Upper + lower arms |
| `driveLegs` | on | Hip -> knee -> ankle -> toes |
| `driveHeadSpine` | on | Torso and head |
| `driveFingers` | on | All 15 finger segments per hand |
| `driveRoot` | on | Whole body travels with you |
| `moveScaleX` | 2.5 | Metres of sideways travel across a full frame width |
| `moveScaleY` | 0 | Vertical travel. **Deliberately 0** — image Y also changes when you merely lean, so it lies |
| `moveScaleZ` | 1.5 | Metres of depth travel as your apparent size changes |
| `moveSmooth` | 8 | How fast the body follows. Lower = smoother but laggier |
| `invertMoveX` | off | Flip if the avatar slides the wrong way |
| `maxOffsetX/Y/Z` | 1.5/0.4/1.5 | Hard limits so he can never leave the stage |
| `groundLock` | on | Keeps the lowest foot on the floor. This is what stops him floating |
| `groundY` | 0 | Floor height in the scene |
| `smooth` | 18 | How fast bones follow. Lower = smoother, laggier |
| `forceTPoseOnStart` | — | Snaps the avatar to a clean T-pose at start |

### Ground lock, briefly

Rotating limbs alone makes the avatar look like it is floating. Rather than
physics gravity (which fights the driver for the transform every frame), after
all rotations are applied the body is pushed up or down until the **lowest foot**
returns to standing height above the floor. He plants instead of floating.

---

## 6a. Recording a take

There are **two recorders**, and which one you want depends on where the take is
going.

### In the app — BVH (`MotionRecorder`)

Press **Record take**, perform, press **Stop and save**. The file lands in
`Recordings/` next to the exe as `PoseStream_Take_<timestamp>.bvh`.

BVH is the standard motion-capture interchange format: drag it into Blender
(*File → Import → Motion Capture (.bvh)*), Maya or MotionBuilder. It is plain
text, so you can open it and read it.

### In the Editor — Unity clip (`PoseRecorder`)

Press Play, calibrate, then use `PoseRecorder` on the Avatar. The clip is written
to `Assets/Recordings/PoseStream_Take_<timestamp>.anim` and selected in the
Project window — replayable with the webcam off, droppable on a Timeline,
retargetable to another character.

**Why two?** `GameObjectRecorder` belongs to `UnityEditor` and cannot exist in a
built player, so the app needs its own implementation. `.anim` is the better
format inside Unity; BVH is the portable one. They are separate code paths, so if
you change *what* gets captured, change both.

**If you touch the BVH writer, read this.** A BVH reader composes rotation
channels in the order they are **declared**. Unity's docs describe its Euler
angles as "z, then x, then y", which reads as Z-X-Y — but Unity's angles actually
compose as `Ry·Rx·Rz`, so the channels are declared `Yrotation Xrotation
Zrotation`. Getting this wrong produces a file that is internally perfect and
reconstructs only under the wrong order, so Blender mangles every pose while
nothing looks broken from Unity's side. It was caught by running forward
kinematics over the export in Python and comparing against Unity's own joint
world positions — agreement is now 0.00077 cm across 65 joints. Re-run that check
if you change the writer.

## 6b. Building the app yourself

Two halves. **Vision process** (from `python/`):

```bash
.\.venv\Scripts\python.exe -m PyInstaller --noconfirm posestream-vision.spec
```

`posestream-vision.spec` is committed and **is** the recipe — use it rather than
retyping flags. For reference, it was generated from:

```bash
.\.venv\Scripts\python.exe -m PyInstaller --noconfirm --clean --onedir ^
  --name posestream-vision --paths src ^
  --add-data "models;models" ^
  --add-data "<mediapipe>/modules;mediapipe/modules" ^
  --collect-all mediapipe ^
  --collect-all pygrabber --collect-all comtypes ^
  --hidden-import camera --hidden-import one_euro ^
  --hidden-import subject_lock --hidden-import preview_server ^
  src\pose_sender.py
```

Find `<mediapipe>` with:
`python -c "import mediapipe,os;print(os.path.dirname(mediapipe.__file__))"`

**Two of those flags are not optional, and the failure is build-only:**

- `--hidden-import preview_server` — the module that streams frames to the app.
  Without it the app shows a black camera panel.
- `--collect-all pygrabber --collect-all comtypes` — the camera list imports
  these lazily inside a function, so PyInstaller's static analysis misses them.
  Without them the camera picker is **empty in the build only**, while working
  perfectly from source.

The output is ~383 MB in `python/dist/posestream-vision/`. Both `python/build/`
and `python/dist/` are gitignored.

**Unity app:** File → Build Settings → Windows → Build.

Then copy the PyInstaller output into a `vision` folder beside the app:

```
PoseStream.exe
vision/posestream-vision.exe
```

Delete Unity's `PoseStream_BurstDebugInformation_DoNotShip` folder from the
bundle — it is named that for a reason. Final size: ~484 MB.

**Sanity-check the frozen exe before shipping it**, from the app folder:

```bash
.\vision\posestream-vision.exe --list-cameras
```

It should print one line of JSON naming your real devices. If it prints an empty
list, the `pygrabber` flags above are missing.

### Syncing the Unity project into the repo

```bash
powershell -ExecutionPolicy Bypass -File .\sync-unity.ps1
```

This copies the live Unity project into `unity-project/`. It **never deletes**:
anything present only in the mirror is listed as ORPHANED and left alone. If the
list is genuinely stale, re-run with `-Purge`.

> **Never put a new asset in `unity-project/`.** It is a generated mirror. Put it
> in the live project (`C:\Users\Anuvrat\pose stream\Assets\...`) and sync.
> The script used to run `robocopy /MIR`, which silently destroyed a model that
> had been dropped into the mirror by hand — that is why deletion is opt-in now.

`VisionLauncher` on the `VisionLauncher` object finds it there.

**Gotcha:** `pose_sender.res()` resolves model paths through `sys._MEIPASS` when
frozen. If you add new data files, load them through `res()` or they will be
missing in the build.

## 7. Troubleshooting

### The app won't start on another PC

Most likely SmartScreen (**More info → Run anyway**). If it genuinely fails,
open PowerShell in the app folder and run `.ision\posestream-vision.exe 1` —
that prints the real error instead of dying silently.

### "NO POSE DATA" but the sender window shows my skeleton

**This is the one that wastes the most time.** Almost always a **leaked UDP
socket**: each Unity Play/Stop cycle leaks a socket that swallows the packets
meant for the next one.

**Fix: restart Unity.** Then press Play **once** and stay in Play for your whole
test session — the leak only accrues per Play/Stop.

> This affects the **Editor only**. In the packaged app the vision process is
> given the app's process id and exits with it, so it cannot orphan and hold
> the webcam.

To confirm it is the leak, in PowerShell:

```powershell
Get-NetUDPEndpoint -LocalPort 5005
```

If Unity holds port 5005 while **not** in Play mode, that is a leaked socket.

### "NO POSE DATA" and the sender window is gone

The sender exited. Restart it. Note it only transmits when it can see a body —
if you step away to type, it goes quiet and Unity correctly says no data.

### The sender starts and immediately exits

Another copy is still holding the camera. Kill all of them and restart:

```powershell
Get-CimInstance Win32_Process -Filter "Name LIKE '%python%'" |
  Where-Object { $_.CommandLine -like '*pose_sender.py*' } |
  ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
```

### The avatar barely moves / the range feels clamped

Two usual causes:

1. **Bad calibration.** Re-calibrate from your performing position.
2. **Framing.** MediaPipe cannot track what it cannot see. The sender prints
   confidence every 30 frames:

```
frame 120 | 14 fps | body: yes | arm sh/el/wr 1.00/0.96/0.87 | leg hip/knee/ank/toe 1.00/0.94/0.48/0.30
```

Anything below ~0.5 is MediaPipe guessing. Stand back until the joints you care
about read above 0.8.

### Legs do not move

Your legs are almost certainly out of frame. From a desk webcam the hips are
usually the lowest visible point. Stand back, or tilt the laptop screen down.

### The avatar shot off the screen / sank into the floor

A calibration/movement mismatch. Re-calibrate from your performing spot. The
clamps (`maxOffset*`) limit how far this can go.

### Unity does not pick up my script changes

Unity sometimes keeps running the previously compiled assembly. A plain refresh
is not always enough — force a reimport, and verify the change is actually live
before concluding anything about it.

---

## 8. What works

Body and hand tracking, adaptive smoothing, UDP streaming, camera selection by
name, occlusion handling, hand fallback, subject lock, confidence logging.

In Unity: arms, legs, spine, head and fingers; root motion; ground lock;
calibration; ground plane and framed camera.

Performance: ~**25 fps / 41 ms** end-to-end (was 12.3 / 94) after moving frame
capture to its own thread and switching to a lighter split detection backend.

Packaged as a **standalone Windows app** — one executable, no Python or Unity
needed — with a start menu, a camera picker showing real device names, and a
side-by-side view of the camera feed and the avatar. The camera opens only when
you press Start.

Recording works **both** ways: BVH from the app (opens in Blender), and a Unity
`.anim` clip from the Editor.

---

## 9. What does NOT work yet

Be accurate about these — especially in the viva.

| Item | Reality |
|---|---|
| **Gesture recognition** | Code is written but **never trained**. No dataset collected, no model file. |
| **Face recognition** | **Not implemented.** Subject lock is continuity, not identity. |
| **Feet / ankles** | Unreliable from a desk webcam (ankle ~0.48, toe ~0.30 confidence). |
| **Wrist roll** | Not driven. Palm rotation cannot be recovered from a single camera. |

### Accepted trade-offs

- **Socket leak** per Play/Stop (Section 7). Cure is restarting Unity.
- **Animator contention**: bones are driven in `Update()` while Unity's Humanoid
  Animator re-applies its pose afterwards, slightly reducing range.

---

## 10. Picking up work

Good next tasks, roughly in order of value:

1. **Train the gesture classifier.** Highest value — it is the "AI" deliverable
   and is currently just scaffolding.
   - `python src/gesture/collect.py` to record samples (keys 1-5 pick the class,
     SPACE records, ESC saves)
   - `python src/gesture/train.py` to train
   - `python src/gesture/infer.py` for live prediction on UDP 5006
   - Collect from **more than one person** so it generalises.
2. **Improve capture quality.** Better framing and lighting raises every number
   in the system. A phone camera across the room beats a laptop webcam.
3. **Face-embedding re-identification** — upgrade subject lock to true identity.
4. **Movement refinement** — tune filters and scales.

---

## 11. Team conventions

**Before committing anything from Unity**, sync the live project into the repo:

```bash
powershell -ExecutionPolicy Bypass -File .\sync-unity.ps1
```

`unity-project/` is a **copy** of the project Anuvrat works in. Skip this and
your Unity changes silently never reach the repo.

**Do not reintroduce the rejected driver revision.** A later version added
loopback-specific socket binding, receive timeouts, depth damping, a hand-axis
flip and confidence gating. It was tested and **deliberately rejected** — its
networking was better but its motion was worse. See `DEVELOPMENT_REPORT.md` §4.

**One canonical copy of each script.** There used to be three copies of the
driver that drifted apart and caused hours of "which one is actually running?".
The canonical copies live in `unity-project/Assets/Scripts/`.

---

## 12. Other documents

| File | Purpose |
|---|---|
| `README.md` | Quick start |
| `STATUS.md` | Current state at a glance |
| `DEVELOPMENT_REPORT.md` | Full version history and engineering rationale — use for the report |
| `TEAM_GUIDE.md` | This document |
