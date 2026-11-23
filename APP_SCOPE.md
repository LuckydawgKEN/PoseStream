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
| 3 | ~~Runtime recorder~~ — **DROPPED.** Decision: recording stays an Editor-only authoring feature, stated as a limitation in the report | — | — |
| 4 | ~~PyInstaller bundle~~ — **DONE & PROVEN.** Builds and runs; model paths made frozen-aware via `res()` | done | ~~high~~ resolved |
| 5 | ~~Camera selection without a console prompt~~ — **DONE.** `camera.py` only prompts on a real TTY, else takes the default | done | resolved |
| 6 | ~~Launcher~~ — **DONE.** `VisionLauncher.cs` starts the vision child and kills it on every exit path | done | resolved |
| 7 | Test on a **clean machine** with no Python and no dev tools | half day | **high** — still outstanding |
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
- ~~Recording is editor-only.~~ **Resolved by decision:** recording remains an
  Editor-only authoring feature. `GameObjectRecorder` lives in `UnityEditor`
  and a real `.anim` asset cannot be written at runtime, so the app will play
  back and drive the avatar but takes are captured in the Editor. Stated as a
  limitation in the report.
- **Clean-machine testing is not optional.** PyInstaller apps routinely work on
  the dev box and fail elsewhere on a missing runtime.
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
| ~~Does the app need to record?~~ | **DECIDED: Editor-only recording is acceptable**, documented as a limitation |
| Should the vision preview window be **visible**? | Visible is useful for framing; hidden looks more like a product |
| Installer, or a **zip folder**? | Zip is free; an installer is a day with Inno Setup |
| Keep `com.unity.ai.inference`? | Removing saves ~14 MB and most of the build time |
