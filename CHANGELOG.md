# PoseStream changelog: v0.20.1 → v0.24.1

All numbers below were measured on the same recorded 650-frame test clip
(`python/benchmark/clips/test1.mp4`: waves, crossed arms, fists, two-hand wave)
replayed through the real pipeline, on the RTX 4070 laptop, unless stated otherwise.
Every version is kept as its own app folder (`PoseStream_v0.2x.x/`); the untouched
original is in `../BACKUP_original_v0.20.1/`, and each step is a git commit.

## Platform (all versions from v0.21)
- Unity project upgraded 6000.3.22f1 → **6000.6.12f1**; packages updated, deprecated
  APIs replaced, a package path pointing at Anuvrat's PC removed. Compiles with 0 errors.
- Python runs on **3.14** (MediaPipe mode); GPU mode's vision exe is built on **3.12**.
- Headless build script (`BuildApp.cs`) and a portable PyInstaller spec.
- Test tooling: `--video`, `--seconds`, `--out-video`, hand-rate and summary stats in
  the sender; `record_clip.py`, `dump_udp.py`; Unity `VerifyHands` (palm-side, wrist,
  smoothness, full replay with collision / foot-slide / elbow-twist / jump metrics and
  rendered comparisons).

## v0.21 – hands (vision + Unity)
- Capture at **1920×1080** (the webcam silently gave 800×600 when asked for 960×540).
- **Pose-guided hand crops**: each hand is cut out around the body's wrist and enlarged,
  instead of searching the whole frame. Right hand found **14% → 37%** of frames.
- **Left/right by arm geometry**, not the classifier: crossing hands no longer swaps them.
- Hand inference runs **in parallel** with the body model (69 → 32 ms/frame).
- **Palm-relative fingers** in Unity: no first-sight rest pose, so one bad detection can't
  skew every finger; wrist turns to match the palm; fingers relax when the hand is lost.
- v0.21.1: tracked hands **blend in** (eased, 0.45 s) with a wrist speed cap and roll
  unwrapping — worst wrist step **62° → 12°/frame** (the "palm snap").
- v0.21.2: a raised arm **holds its last hand pose** on dropouts instead of going limp —
  limp-hand frames **28.9% → 3.9%**.

## v0.22 – body
- Body model **lite → full** (knee/ankle jitter roughly halved). MediaPipe has no GPU
  support on Windows (tested).
- **Flat planted feet**: tiptoe gone — planted-foot tilt **8.5° → 0°**.
- **Arm/torso/head collision** with a torso shape measured from the avatar mesh —
  arms inside the torso **22.8% → 0%** of frames.

## v0.23 – research-driven fixes (see `reports/Single webcam mocap improvements.md`)
- **Elbow hinge alignment** (hinge axis measured on the avatar via muscle space) and
  **forearm roll share** (60%) — hand-bone roll **84° → 19°**, elbow twist down by half.
- **Holistic-style rotated hand crops** — right hand **31.8% → 45.7%**, left 52.5% → 57.7%.
- **Foot-lock IK** + planted root hold — foot slide **2.5 → 0.3 mm/frame**.
- Depth re-solve from bone lengths (soft sign; low measured impact), single-frame jump
  rejection, frame-rate-independent smoothing.

## v0.24 – GPU mode (InstantHMR)
- New start-menu toggle **"GPU mode (InstantHMR)"**; the status panel shows the engine.
  Falls back to MediaPipe if no GPU backend is available.
- InstantHMR (metric 3D body + hands) runs on the GPU via **DirectML** (works on any DX12
  GPU; +130 MB instead of +2.4 GB for CUDA), overlapped with MediaPipe, ~22 fps.
- vs MediaPipe: elbow twist **49° → 28°**, wrist roll **19° → 10°**, hands present
  **~70% → 100%**, folded arms correct. Same jitter after a slightly stronger filter.
- Weights are SAM License (**non-commercial**); vendored inference code is Apache-2.0.

## v0.24.1 – fixes after live testing
- **Hybrid hands** in GPU mode: MediaPipe's hand model when it finds the hand (single
  fingers, palm roll — e.g. a lone middle finger), InstantHMR fills the gaps. Hands
  still ~100% present (about half from each source on the test clip).
- **Jump detection** (both engines): hips rising above the standing estimate (corrected
  for walking toward/away from the camera) lift the avatar and pause the floor, foot and
  root locks. A synthetic 25 cm jump lifts the avatar 20 cm and lands; 0 false jumps on
  the test clip. (v0.23's foot/root locks had been holding jumps down.)
- InstantHMR skips building its 18k-vertex mesh (joints only).

## Known limits
- One camera cannot fully resolve depth or wrist twist; hands at full-body distance
  are small. Jump height reads ~80% of the true rise.
- Tuned and verified on recordings of one person; not yet run on another PC.
