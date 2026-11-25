# PoseStream — Scoping the Standalone App

Mentor asked for the system to be turned into an app. This is what that
actually takes, with the unknowns measured rather than guessed.

---

## 1. What is already proven

| Question | Answer |
|---|---|
| Does the Unity side build standalone? | **Yes** — `Build Finished, Result: Success` |
| Build size | **125 MB** |
| Build time | **550 s** (first build) |
| Does the driver use editor-only code? | **No** — `HumanoidPoseDriver.cs` has zero `UnityEditor` references |
| Target platform | StandaloneWindows64, already set |
| **Can MediaPipe be frozen with PyInstaller?** | **Yes — proven.** A frozen exe loads MediaPipe 1.0.1, resolves bundled `.task` models via `sys._MEIPASS`, opens the camera and streams UDP |
| Frozen vision bundle size | **382 MB** (onedir) |
| **Does the assembled app actually work?** | **Yes — proven.** One double-click starts the Unity app, which launches the vision child, binds UDP 5005, and on exit kills the child cleanly (no orphan, port released) |
| Total app size | **508 MB** |

So the avatar half is app-ready today. The work is everything around it.

---

## 2. The architecture problem

PoseStream is **two programs**: a Python process doing the vision, and Unity
doing the avatar, talking over UDP. An "app" has to hide that from the user.

### Option A — Ship both, hide the seam *(recommended)*

```
PoseStream.exe (launcher)
   ├── starts  posestream-vision.exe   (PyInstaller bundle of pose_sender)
   └── starts  pose stream.exe         (the Unity build)
```

- **Keeps everything already built and measured.**
- Cost: two processes, large download, PyInstaller packaging work.

### Option B — One Unity app, no Python

Port the pose estimation into Unity using **Sentis** (`com.unity.ai.inference`,
already installed) running a BlazePose ONNX model.

- Clean single executable, smaller, no Python.
- But: re-implements the entire perception pipeline — pre/post-processing,
  landmark decoding, the filters, subject lock. **Weeks, not days**, and risks
  losing accuracy we have already measured and tuned.

**Recommendation: Option A.** Option B is a genuine "future work" entry — worth
naming in the report precisely *because* Sentis makes it credible.

---

## 3. Work breakdown (Option A)

| # | Task | Effort | Risk |
|---|---|---|---|
| 1 | Unity build settings polish: window mode, resolution, product name, icon | 1–2 h | low |
| 2 | Remove `com.unity.ai.inference` (unused; costs 14 MB DirectML + most of the 9-min build) | 30 min | low |
| 3 | ~~Runtime recorder~~ — **DONE in v0.18.0.** Initially dropped; revisited because recordable + exportable motion was an explicit requirement. `MotionRecorder` records at runtime and exports BVH | done | resolved |
| 4 | ~~PyInstaller bundle~~ — **DONE & PROVEN.** Builds and runs; model paths made frozen-aware via `res()` | done | ~~high~~ resolved |
| 5 | ~~Camera selection without a console prompt~~ — **DONE.** `camera.py` only prompts on a real TTY, else takes the default | done | resolved |
| 6 | ~~Launcher~~ — **DONE.** `VisionLauncher.cs` starts the vision child and kills it on every exit path | done | resolved |
| 7 | Clean-machine test | **mostly done** | see below |
| 8 | Polish: product/company name (currently "DefaultCompany / pose stream"), window mode, icon | 1–2 h | low |
| 9 | Zip for distribution | 15 min | low |

**Status: a working app exists.** Remaining work is polish only (below).

Proven layout:

```
Builds/StandaloneWindows64/
  pose stream.exe          <- double-click this
  vision/
    posestream-vision.exe  <- auto-launched by the app
```

### Where it will actually hurt

- ~~PyInstaller + MediaPipe is notoriously fiddly.~~ **Resolved.** The working
  recipe: `--collect-all mediapipe`, plus `--add-data` for both the project's
  `models/` folder and mediapipe's own `modules/` folder, plus `--paths src`
  and `--hidden-import` for the local modules. `pose_sender.res()` resolves
  data via `sys._MEIPASS` when frozen and relative paths otherwise, so the same
  source runs both ways.
- ~~Recording is editor-only.~~ **Resolved in v0.18.0 by implementing it.**
  `GameObjectRecorder` does live in `UnityEditor`, so the Editor `.anim` path
  cannot work in a player -- but that only rules out *that* implementation, not
  recording itself. `MotionRecorder` samples the rig at runtime and exports BVH,
  the standard mocap interchange format. Both paths are kept: `.anim` for use
  inside Unity, BVH for everything else.
- **Clean-machine testing** — largely answered by a dependency audit rather
  than a second laptop. Running both executables with Python and Unity scrubbed
  from PATH, and enumerating every DLL actually loaded:
    * vision process: 145 DLLs, and the **only** one from outside the app folder
      or `C:\Windows` was Windows Defender's `MpOav.dll`, which is injected into
      every process on every machine.
    * Unity app: **no** external dependencies at all.
    * `VCRUNTIME140.dll`, `VCRUNTIME140_1.dll` and `msvcp140` are **bundled**,
      so the usual "missing Visual C++ Redistributable" failure does not apply.
    * Stability: app + vision ran 100 s with the vision process consuming ~1 s
      CPU per second, i.e. genuinely processing frames throughout.
  Residual risk is now low and confined to things a dependency audit cannot
  see: GPU/driver differences, and SmartScreen blocking an unsigned exe.
- **Size (measured):** Unity 125 MB + frozen vision 382 MB ≈ **507 MB**. Trimming
  `com.unity.ai.inference` and unused Python deps would reduce this.

---

## 4. Suggested cut for the deadline

If time is short, these three give an app that demos convincingly:

1. **Unity build** (done) + window/icon polish
2. **PyInstaller vision bundle** + launcher
3. **Camera choice without a console prompt**

Defer: installer, cross-platform. Runtime recording is **out of scope by
decision**, not deferred.

That yields a double-clickable Windows app, which is what was asked for.

---

## 5. Open decisions

| Decision | Options |
|---|---|
| ~~Does the app need to record?~~ | **DECIDED, then reversed.** Editor-only was accepted, then implemented properly in v0.18.0 as runtime BVH export |
| ~~Should the vision preview window be **visible**?~~ | **DECIDED in v0.18.0: neither.** The OpenCV window is hidden (`nowindow`) and its frames are streamed into the app instead, shown beside the avatar — framing stays visible without a second window |
| Installer, or a **zip folder**? | Zip is free; an installer is a day with Inno Setup |
| Keep `com.unity.ai.inference`? | Removing saves ~14 MB and most of the build time |
