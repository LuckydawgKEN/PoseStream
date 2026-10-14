# PoseStream — Team Roles & Presentation Split

**Project:** PoseStream — Real-Time Markerless Motion Capture
**Team:** Anuvrat Deswal, Devansh Srivastava, Tanishka Aggrawal, Jalaj Singhal
**Mentor:** Dr. Bhupendra Singh

> This is a **proposal** — adjust names freely. The split is designed so each
> member owns a module end to end and can answer questions on it without
> deferring, which is what examiners actually test.

---

## 1. Presentation speaking split

Synopsis deck is 14 slides. Everyone speaks; roughly equal time.

| Slides | Section | Presenter |
|---|---|---|
| 1–2 | Title, Contents | **Devansh** (opens, introduces team) |
| 3 | Abstract | **Devansh** |
| 4 | Introduction | **Devansh** |
| 5 | Literature Review | **Tanishka** |
| 6 | Problem Statement | **Tanishka** |
| 7 | Objectives | **Tanishka** |
| 8 | Methodology | **Anuvrat** |
| 9 | PERT Chart / Timeline | **Jalaj** |
| 10 | Work Completed + **live demo** | **Anuvrat** |
| 11 | Applications | **Jalaj** |
| 12 | Conclusion | **Jalaj** |
| 13 | References | **Jalaj** |
| 14 | Thank You / Q&A | All |

**Demo note:** the live demo sits on slide 10. Whoever drives the demo should
have rehearsed the full start sequence (sender → Play → calibrate) at least
twice on the actual presentation machine.

---

## 2. Module ownership

Each person owns one module: they maintain it, and they field questions on it.

| Module | Owner | Scope |
|---|---|---|
| **Perception pipeline** | Anuvrat | `pose_sender.py`, MediaPipe integration, One Euro filter, UDP protocol, camera handling, subject lock |
| **Unity / avatar** | Anuvrat | `HumanoidPoseDriver.cs`, retargeting, calibration, root motion, ground lock, scene |
| **Gesture AI** | Devansh | Dataset collection, training, evaluation, live inference |
| **Testing & evaluation** | Tanishka | Benchmarks (FPS, latency, confidence), multi-subject testing, bug log |
| **Documentation & report** | Jalaj | Final report, literature review, references, demo video |

Anuvrat holds two modules because they are tightly coupled (both halves of one
data path) — balanced by the others owning the remaining deliverables.

---

## 3. Remaining work, by owner

This is the real work left before submission. It divides naturally.

### Devansh — Gesture AI *(highest value; currently untrained)*
1. Collect the dataset: `python src/gesture/collect.py`
   (keys 1–5 pick class, SPACE records, ESC saves)
2. **Record from at least 3 different people** — this genuinely needs the team,
   since a single-subject model will not generalise
3. Train: `python src/gesture/train.py`
4. Report accuracy + confusion matrix
5. Demo live inference: `python src/gesture/infer.py`

> The classifier is currently **scaffolding only** — the code is written but has
> never been trained. This is the single biggest gap in the project.

### Tanishka — Testing & evaluation
1. Measure and tabulate **FPS** and **end-to-end latency**
2. Record landmark **confidence** at different distances and lighting — the
   project's accuracy is bounded by framing, and this proves it with numbers
3. Test with multiple subjects (different heights/builds) to show the
   rotation-based retargeting is body-proportion independent
4. Maintain the bug/limitation log for the report

### Jalaj — Documentation & report
1. Final report (use `DEVELOPMENT_REPORT.md` as the technical base)
2. Expand the literature review — 10 papers are in `Research Papers/`
3. Add papers 07–10 to the references slide (1€ Filter, BlazePose, MediaPipe
   Hands, MediaPipe) — these are the ones the implementation actually builds on
4. Record and edit the **demo video** as a backup in case the live demo fails

### Anuvrat — Pipeline & integration
1. Improve capture quality / framing for full-body tracking
2. Movement refinement
3. Integrate the gesture output into Unity once Devansh has a trained model
4. Maintain the repo and keep the team unblocked

---

## 4. Q&A preparation

Examiners ask follow-ups. Each owner should be able to answer these cold.

**Anuvrat — pipeline & Unity**
- Why MediaPipe and not YOLO? *(3D metric landmarks + hands, real time on CPU; YOLO-pose is 2D keypoints only, no fingers. Trade-off: MediaPipe is single-person.)*
- Why rotations and not positions? *(Rotations are independent of limb length, so one stream drives any rig.)*
- How does calibration work? *(Records the bone's rest rotation and your limb direction, then each frame rotates from rest direction to current.)*
- Why does the avatar need `root` data? *(World landmarks are hip-centred, so they can never express where you are.)*

**Devansh — gesture AI**
- What model and why? *(MLP on landmark features — small dataset, fast, runs live.)*
- How did you avoid overfitting? *(Class balancing, mirror + jitter augmentation applied to the training split only.)*
- What's the accuracy, and where does it fail?

**Tanishka — evaluation**
- What FPS and latency do you achieve?
- What limits accuracy? *(Camera framing — quote the confidence numbers.)*
- How did you validate across body types?

**Jalaj — context**
- How does this compare to VNect / VideoPose3D / HMR?
- What are the applications and limitations?

---

## 5. Be straight about these

If asked, these are the honest answers. Do not overclaim — a confident wrong
claim is worse than a known limitation.

| Question | Honest answer |
|---|---|
| Is gesture recognition working? | Code is complete; **not yet trained** |
| Do you have face recognition? | **No.** Subject lock uses position/size continuity, not identity |
| Does it track legs and feet? | Legs yes with full-body framing; **feet/ankles unreliable** from a desk webcam |
| Does it capture wrist rotation? | **No** — palm roll is unrecoverable from a single camera |
| Is it multi-person? | **No** — MediaPipe Holistic is single-person by design |

Every one of these has a credible "future work" answer, which is a stronger
position than pretending the limitation does not exist.
