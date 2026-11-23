# PoseStream — Team Guide

Everything you need to run, understand and work on PoseStream.

**Version:** v0.17.0 "Standalone"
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

1. Unzip `PoseStream_App_v0.17.0.zip` anywhere and double-click **`PoseStream.exe`**.
2. If Windows says *"Windows protected your PC"* → **More info → Run anyway**.
   That is SmartScreen complaining the app is not code-signed, not a virus warning.
3. Stand back, click **Calibrate (T-pose)**, hold still, then move.

No Python, no Unity, no install. The app starts the vision process itself and
shuts it down when you close it. See `README_FIRST.txt` inside the zip.

> Recording is **not** available in the app — it is an Editor-only feature
> (see 6a).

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
| **`HumanoidPoseDriver.cs`** | Everything. Receives UDP on a background thread, calibrates, rotates bones, moves the root, plants the feet. |
| `SkeletonViz.cs` | Optional ball-and-stick "crash dummy" view. Not attached by default. |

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

In the **Unity Editor** (not the app), `PoseRecorder` on the Avatar captures a
performance into a real Unity `AnimationClip`.

1. Press Play, calibrate as usual.
2. Click **● Record take** (under the Calibrate button).
3. Perform, then click **■ Stop & Save**.

The clip is written to `Assets/Recordings/PoseStream_Take_<timestamp>.anim` and
selected in the Project window. You can replay it with the webcam and the Python
process shut down, drop it on a Timeline, or retarget it to another character.

**Why Editor-only:** it uses `GameObjectRecorder`, a `UnityEditor` class, and a
real `.anim` asset cannot be authored at runtime. Deliberate scope decision.

## 6b. Building the app yourself

Two halves. **Vision process** (from `python/`):

```bash
.\.venv\Scripts\python.exe -m PyInstaller --noconfirm --clean --onedir ^
  --name posestream-vision --paths src ^
  --add-data "models;models" ^
  --add-data "<mediapipe>/modules;mediapipe/modules" ^
  --collect-all mediapipe ^
  --hidden-import camera --hidden-import one_euro --hidden-import subject_lock ^
  src\pose_sender.py
```

Find `<mediapipe>` with:
`python -c "import mediapipe,os;print(os.path.dirname(mediapipe.__file__))"`

**Unity app:** File → Build Settings → Windows → Build.

Then copy the PyInstaller output into a `vision` folder beside the app:

```
PoseStream.exe
vision/posestream-vision.exe
```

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

In Unity: arms, legs, spine, head and fingers; root motion; ground lock; T-pose
calibration; ground plane and framed camera; take recording to an `.anim` clip.

Performance: ~**25 fps / 41 ms** end-to-end (was 12.3 / 94) after moving frame
capture to its own thread and switching to a lighter split detection backend.

Packaged as a **standalone Windows app** — one executable, no Python or Unity
needed.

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
