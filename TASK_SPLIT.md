# PoseStream — Team Roles & Presentation Split

**Project:** PoseStream — Real-Time Markerless Motion Capture
**Team:** Anuvrat Deswal, Devansh Srivastava, Tanishka Aggrawal, Jalaj Singhal
**Mentor:** Dr. Bhupendra Singh

---

## 1. Module ownership

| Module | Owner |
|---|---|
| **Python** — perception pipeline + gesture AI | **Anuvrat** |
| **Unity** — avatar, retargeting, scene | **Jalaj** |
| **Testing & evaluation** — benchmarks, multi-subject validation | **Devansh** |
| **Documentation & report** | **Tanishka** |

Each person owns their module end to end and answers questions on it, so nobody
has to defer mid-viva.

---

## 2. Presentation speaking split

14 slides, everyone speaks.

| Slides | Section | Presenter |
|---|---|---|
| 1–2 | Title, Contents | **Tanishka** (opens, introduces team) |
| 3 | Abstract | **Tanishka** |
| 4 | Introduction | **Tanishka** |
| 5 | Literature Review | **Tanishka** |
| 6 | Problem Statement | **Devansh** |
| 7 | Objectives | **Devansh** |
| 8 | Methodology | **Anuvrat** |
| 9 | PERT Chart / Timeline | **Jalaj** |
| 10 | Work Completed + **live demo** | **Anuvrat** (Python side) → **Jalaj** (Unity side) |
| 11 | Applications | **Devansh** |
| 12 | Conclusion | **Jalaj** |
| 13 | References | **Tanishka** |
| 14 | Thank You / Q&A | All |

**Demo:** Anuvrat starts the sender and narrates the tracking window; Jalaj takes
over at Unity (Play, calibrate, move). Rehearse the full sequence twice on the
actual presentation machine.

---

## 3. Remaining work, by owner

### Anuvrat — Python
1. **Train the gesture classifier** (biggest gap — the code exists but has never
   been trained)
   - `python src/gesture/collect.py` (keys 1–5 class, SPACE record, ESC save)
   - **Record from at least 3 people** — a single-subject model will not generalise
   - `python src/gesture/train.py`, then `infer.py` for live prediction
2. Improve capture quality / framing for full-body tracking
3. Stream the gesture label through to Unity once trained

### Jalaj — Unity
1. Learn the driver: `unity-project/Assets/Scripts/HumanoidPoseDriver.cs`
   (see `TEAM_GUIDE.md` §5–6 for how retargeting and every setting works)
2. Movement refinement — tune `smooth`, `moveScale*`, calibration feel
3. Receive the gesture label (UDP 5006) and trigger something visible on the
   avatar when a gesture fires
4. Presentation polish: lighting, camera framing, maybe the `SkeletonViz`
   skeleton view as a second visual

### Devansh — Testing & evaluation
1. **Run the benchmark tool** (`python src/benchmark.py`) across conditions:
   ```
   python src\benchmark.py 30 near_bright
   python src\benchmark.py 30 far_bright
   python src\benchmark.py 30 far_dim
   ```
   It appends to `data/benchmark.csv` and reports FPS, latency and per-joint
   confidence. Then build the report assets:
   ```
   python srceport_benchmark.py
   ```
   which writes `data/benchmark_table.md` (paste into the report) and
   `data/benchmark_chart.png` (put on the results slide).
2. **Multi-subject testing** — different heights/builds. This validates the core
   claim that rotation-based retargeting is body-proportion independent.
3. **Subject-lock robustness** — have someone walk through frame; count how often
   the lock is wrongly stolen vs correctly held.
4. **Gesture accuracy** once trained — confusion matrix, per-class accuracy.
5. Maintain the bug/limitation log.

> On latency: quote the **estimated end-to-end** figure the tool prints, not the
> transport number. Transport is sub-millisecond because both ends are on one
> machine; the real delay is MediaPipe inference (~1/FPS).

### Tanishka — Documentation & report
1. Final report — use `DEVELOPMENT_REPORT.md` as the technical base
2. Literature review — 10 papers are in `Research Papers/`
3. Add papers 07–10 to the references slide (1€ Filter, BlazePose, MediaPipe
   Hands, MediaPipe) — these are what the implementation actually builds on
4. **Record the demo video** as a backup in case the live demo fails
5. Keep `STATUS.md` current

---

## 4. Q&A preparation

Each owner should answer these without help.

**Anuvrat — Python / pipeline**
- Why MediaPipe and not YOLO? *(3D metric landmarks + hands, real time on CPU; YOLO-pose gives 2D keypoints only and no fingers. Trade-off: MediaPipe is single-person.)*
- How does the One Euro filter work? *(Speed-adaptive low-pass: smooths hard when still, lightly when moving, so it removes tremor without adding lag.)*
- How does subject lock work? *(Continuity of torso position + apparent size — not identity.)*
- Why is the classifier an MLP, and how did you avoid overfitting? *(Small landmark feature set; class balancing plus mirror/jitter augmentation on the training split only.)*

**Jalaj — Unity**
- Why rotations and not positions? *(Rotations are independent of limb length, so one stream drives any rig.)*
- How does calibration work? *(Records the bone's rest rotation and your limb direction; each frame rotates from rest direction to current.)*
- Why does the avatar need `root` data? *(MediaPipe world landmarks are hip-centred, so they can never express where you are standing.)*
- How do you stop it floating? *(Ground lock — after all rotations, push the body so the lowest foot sits at standing height.)*

**Devansh — Testing**
- What FPS and latency do you achieve? *(Quote measured numbers from `benchmark.csv`.)*
- What limits accuracy? *(Camera framing — quote the confidence figures: shoulder ~1.00, knee ~0.94 standing back, ankle ~0.48.)*
- How did you validate across body types?

**Tanishka — Context**
- How does this compare to VNect / VideoPose3D / HMR?
- What are the applications and the limitations?

---

## 5. Be straight about these

A confident wrong claim is worse than a known limitation — every item here has a
credible "future work" answer.

| Question | Honest answer |
|---|---|
| Is gesture recognition working? | Code is complete; **not yet trained** |
| Do you have face recognition? | **No.** Subject lock is position/size continuity, not identity |
| Does it track legs and feet? | Legs yes with full-body framing; **feet/ankles unreliable** from a desk webcam |
| Does it capture wrist rotation? | **No** — palm roll is unrecoverable from a single camera |
| Is it multi-person? | **No** — MediaPipe Holistic is single-person by design |
| What is your latency? | Quote **end-to-end** (~1/FPS + transport), not transport alone |
