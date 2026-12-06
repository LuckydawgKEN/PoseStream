# PoseStream — changes from v0.20.1 to v0.24.1 (input for updating the project report)

> **How to use this file.** The existing project report describes PoseStream **v0.20.1**.
> This document lists everything that changed up to **v0.24.1**, why it changed, how it
> works, and what was measured. Use it to update the report: add the new methods and
> results, and correct the statements listed in section 9 ("Statements in the v0.20.1
> report that are now out of date"). All numbers here are real measurements; do not
> invent additional figures. Where something was only tested on a recording (not live),
> this document says so.

---

## 1. Context: what v0.20.1 was

PoseStream is a real-time markerless motion-capture system using a single ordinary
webcam. A Python "vision" process ran Google MediaPipe (body + hand landmarks), smoothed
them with a One Euro filter and streamed them as JSON over UDP to a Unity application,
which retargeted them onto a rigged humanoid avatar (Mixamo Y Bot) by bone rotations. It
was packaged as a Windows app (start menu, camera picker, side-by-side camera/avatar view,
BVH recording and preview), built in Unity 6000.3.22f1 with MediaPipe's
`pose_landmarker_lite` body model, at ~25 fps.

Known weaknesses at v0.20.1 (from live testing):
- Fingers barely tracked at full-body distance (hands detected on ~2% of frames).
- Crossing the hands confused left and right.
- When a hand was found the palm "snapped" into place; when lost, fingers froze or went limp.
- Feet pointed down (tiptoe look); feet slid while standing.
- Forearms passed through the avatar's torso with crossed arms; arm depth errors
  (e.g. forearm swinging in front of the face).
- No forearm twist: all wrist roll on the hand bone ("candy-wrapper" wrist).

---

## 2. How the changes were evaluated (methodology — new in this work)

A repeatable evaluation pipeline was built so every change is measured, not judged by eye:

1. **Fixed test recording.** A 650-frame, 1080p clip of one person at full-body distance
   (~2.5–3 m) performing scripted moves: right-hand wave, left-hand wave, crossing and
   swapping hands, opening/closing fists, two-hand wave. Every version is run on this
   *same* clip, so comparisons are like-for-like.
2. **Offline replay of the vision process** (`--video` mode) producing the exact UDP
   packets the live app would receive.
3. **Headless Unity replay** of those packets through the avatar driver's real per-frame
   code, reporting metrics and rendering the avatar at chosen frames next to the camera
   image.
4. **Metrics used** (no ground-truth mocap needed):
   - hand detection rate (% of frames a hand is found, per hand);
   - frame-to-frame joint jitter (second difference of position, mm);
   - bone-length variation (coefficient of variation, %);
   - palm-side correctness (do fingers curl toward the palm, not backwards);
   - wrist step per frame (deg/frame) — detects "snaps";
   - elbow twist (angle between upper-arm and forearm hinge axes, deg);
   - hand-bone roll (deg) — detects candy-wrapper wrists;
   - arm-inside-torso frames (%);
   - planted-foot tilt (deg) and planted-foot slide (mm/frame);
   - airborne (jump) frames and lift height;
   - processing speed (fps).
5. **Live tests** by the team after each build (screen recordings and BVH takes were
   analysed the same way).

Hardware for all measurements: Windows 11 laptop, 22-core Intel CPU, NVIDIA RTX 4070
Laptop GPU (8 GB), USB 1080p webcam.

---

## 3. Platform and engineering changes

| Item | v0.20.1 | v0.24.1 |
|---|---|---|
| Unity version | 6000.3.22f1 | **6000.6.12f1** (packages upgraded, deprecated APIs replaced, 0 compile errors) |
| Python | 3.12 (frozen) | **3.14** for MediaPipe mode; **3.12** for the GPU-capable build |
| Camera capture | requested 960×540 (camera silently delivered **800×600**) | **1920×1080** at 30 fps |
| Body model | `pose_landmarker_lite` | **`pose_landmarker_full`** (MediaPipe mode) or **InstantHMR on GPU** |
| Build | manual | headless Unity build script + portable PyInstaller recipe |
| Testing | manual | recorded-clip replay, headless Unity checks, rendered comparisons |

Version control: each step is a separate commit; every version is kept as a separate app
build so any version can be demonstrated or rolled back.

---

## 4. Changes by version

### v0.21 — Hand and finger tracking

**Problem:** at full-body distance a hand is only ~30–40 pixels tall. The standalone hand
model searches the *whole* frame after shrinking it to 192×192, so the hand became ~7 px
and was rarely found. Left/right was decided by the hand model's appearance classifier,
which flips when hands cross.

**Changes:**
1. **Pose-guided hand crops.** The body model already knows each wrist; a square region
   around each hand is cut from the full-resolution frame, enlarged, and the hand model
   runs on that crop (the approach MediaPipe Holistic uses internally).
2. **Left/right from arm geometry.** Each detected hand is assigned to the arm whose wrist
   is nearest; detections far from both wrists are rejected. Crossing hands no longer
   swaps them. (The classifier still agreed with the geometric assignment ~97% of the
   time, confirming the approach.)
3. **Debounce:** a hand must be found on 2 consecutive frames before it is used.
4. **Parallel inference:** the two hand crops and the body model run in parallel threads
   (MediaPipe's native code runs concurrently): 69 → 32 ms per frame.
5. **Palm-relative finger retargeting (Unity).** Finger directions are expressed relative
   to the palm and mapped onto the avatar's palm, instead of relative to whatever pose
   the hand had when first seen. A single bad first detection can no longer skew every
   finger. The wrist is also turned to match the palm orientation.

**Results (same clip):**

| Move | v0.20.1 hand rate (L / R) | v0.21 (L / R) |
|---|---|---|
| Wave, one hand | 73% / **0%** | **96% / 65%** |
| Crossed then wave both | 49% / 25% | **87% / 75%** |
| Fists | 55% / 34% | 75% / 32% |
| Arms folded | ~29% | ~29% (hands hidden; none invented or swapped) |

Overall: right hand 14% → 37% of frames. Speed unchanged (~24–27 fps).

**v0.21.1 — palm "snap" removed.** Analysis of a recorded BVH take showed the wrist
standing still, then turning ~80° in 3–4 frames when the hand was first detected (already
raised). Fix: newly detected hands **blend in** over 0.45 s on an eased curve, the wrist's
turning speed is capped (360°/s), and wrist roll is unwrapped to avoid ±180° flips.
Worst single-frame wrist step **62° → 12°**; frames over 15° **51 → 0**.

**v0.21.2 — no limp hands.** When detection drops out mid-wave, the hand previously faded
toward the idle pose (which looks limp on a raised arm) and back. Now a raised arm
**holds the last tracked hand pose**; it relaxes only when the arm hangs down. Limp-hand
frames on a raised arm **28.9% → 3.9%**.

### v0.22 — Body: model, feet, collisions

1. **Body model lite → full.** On the clip, knee jitter 0.7 → 0.4 mm and ankle jitter
   1.5 → 0.8 mm per frame; elbow/wrist visibility 0.96/0.92 → 0.99/0.96. Cost: 20.4 →
   26.8 ms per frame, hidden by running in parallel with the hand models.
   *Finding:* MediaPipe's GPU delegate does **not** work on Windows (tested; it fails to
   initialise for every model), so the "heavy" model (83 ms on CPU) was not viable.
2. **Flat planted feet.** Toe landmarks are MediaPipe's least reliable points (confidence
   ~0.3–0.5). A planted foot now keeps its standing angle; toe data is used only when a
   foot is lifted and clearly visible. Planted-foot tilt **8.5° → 0°** (no tiptoe).
3. **Arm–body collision.** The avatar's torso was measured from its mesh (it extends
   0.14–0.18 m in front of the spine) and modelled as an asymmetric elliptical column
   plus a head sphere. Elbows, wrists and points along the forearm are pushed out by the
   smallest arm rotation. Arms inside the torso **22.8% → 0%** of frames.

### v0.23 — Research-driven improvements

A literature and tooling review (five areas: GPU pose models, monocular depth and jitter,
hands at distance, Unity retargeting, existing mocap tools) produced a ranked list of
improvements. Implemented:

1. **Elbow hinge alignment + forearm twist (Unity).** The direction-only bone rotation
   (`FromToRotation`) left each arm bone's roll arbitrary, twisting the elbow. Each
   elbow's real hinge axis is measured on the avatar at start-up (by bending it through
   Unity's humanoid muscle system), and every frame the upper arm and forearm are rolled
   so the elbow bends in the user's elbow plane. 60% of the palm's roll is moved from the
   hand bone to the forearm, as in real anatomy. Hand-bone roll **84° → 19°**; elbow twist
   57° → 23° from the hinge alignment alone.
2. **MediaPipe Holistic's hand-crop recipe.** Crop centred on the middle-finger knuckle
   (estimated from the body model's index/pinky points), sized 5.4× the wrist-to-knuckle
   distance, and **rotated so the fingers point up**. Right hand **31.8% → 45.7%**, left
   52.5% → 57.7% of frames; palm-side check passes.
3. **Foot locking with two-bone IK.** A planted, still foot is pinned to its floor
   position and the leg is solved analytically to reach it; the body's horizontal
   position is also held within a 5 cm dead zone while both feet are planted. Planted-foot
   slide **2.5 → 0.3 mm/frame** (163 cm → 19 cm of drift over the clip).
4. **Depth re-solve from bone lengths** (Taylor 2000): each limb bone's length is learned
   and its depth recomputed from its image-plane offset, with a smooth sign to avoid
   pops. Bone-length variation −37%, but low measured effect on the arm-depth error
   (wrist-in-front-of-face 14.7 → 13.9 cm) — reported honestly as a low-impact change.
5. Single-frame jump rejection (joints moving > 30 cm in one frame are held) and
   frame-rate-independent smoothing.

**GPU model evaluation (done in v0.23, on this laptop):**
- **RTMW** (whole-body, 133 keypoints, via rtmlib/ONNX Runtime): **24× faster on GPU than
  CPU** (46 ms vs 1,108 ms per frame); good 2D hand keypoints even on resting hands, but
  2D only, so it cannot drive the avatar alone.
- **InstantHMR** (Nov 2026; metric 3D body and hands, MHR body model): ~32 ms per frame
  (~30 fps) on the laptop GPU. Unfiltered it jitters ~10× more than MediaPipe; with
  PoseStream's One Euro filter it matches MediaPipe. It gave the best arm results
  (correct folded arms, lower elbow twist and wrist roll) and hands on every frame.
- **Conclusion on "does the GPU help":** the GPU's value is not frame rate but the
  stronger models it makes possible; running MediaPipe itself on the GPU is not possible
  on Windows.

### v0.24 — GPU mode (InstantHMR)

- New start-menu option **"GPU mode (InstantHMR)"**, remembered between runs; the live
  status panel shows the active engine ("InstantHMR on GPU (DirectML)" or "MediaPipe").
  If no GPU backend is available the system falls back to MediaPipe automatically.
- **Architecture:** MediaPipe (CPU) still finds the person, drives the subject lock,
  visibility gating and on-screen position; InstantHMR (GPU) replaces the 3D body and
  hands. InstantHMR runs on each frame using the previous frame's person box, in
  parallel with MediaPipe. Its 70 keypoints are converted to PoseStream's existing 33-joint
  body and 21-point hand layout, so the network protocol and Unity side are unchanged.
- **Runtime choice: DirectML instead of CUDA.** Measured the same speed (22.6 fps
  DirectML vs 21.1 fps CUDA with InstantHMR's "fit1" graph) while adding ~130 MB to the
  app instead of ~2.4 GB of CUDA libraries, and DirectML works on any DirectX 12 GPU.
- A slightly stronger body filter in GPU mode brings jitter to MediaPipe's level
  (wrist 3.9 → 2.2 mm/frame) without dulling fast moves (peak wrist speed retained).

**GPU mode vs MediaPipe mode (same clip):**

| Metric | MediaPipe (v0.23) | GPU mode (v0.24) |
|---|---|---|
| Hands present (L / R) | 74% / 67% | **100% / 100%** |
| Elbow twist | 49° | **28°** |
| Hand-bone roll | 19° | **10°** |
| Bone-length variation | 3.0% | **2.2%** |
| Wrist jitter | 2.2 mm | 2.2 mm |
| Speed | ~24 fps | ~22 fps |

Live testing by the team: crossed arms "literally perfect", normal "hi" gesture good.

### v0.24.1 — Fixes after live testing

Live testing of v0.24 found two limitations: jumps were not captured, and fine hand
gestures (a wrist turn, an isolated middle finger) were lost in GPU mode.

1. **Hybrid hands (GPU mode).** InstantHMR's hands come from a whole-body model and cannot
   isolate one finger. Now MediaPipe's dedicated hand model is used whenever it finds the
   hand (single-finger detail and palm roll), and InstantHMR fills only the frames it
   misses. Hands stay ~100% present; on the test clip about half the hand frames came
   from each source. Palm-side check passes.
2. **Jump detection (both engines).** Cause: the avatar's vertical position was never
   driven, the ground lock pinned the lowest foot to the floor, and v0.23's foot lock
   treated a two-footed jump as "planted and still". Now the system predicts where the
   hips would sit in the image if standing at the current distance (perspective scales
   the hip's offset from the image centre with apparent size, so walking toward or away
   from the camera is not mistaken for a jump). A rise of more than 7 cm marks the user as
   airborne: the avatar is lifted by the measured height and the floor, foot and root
   locks pause until landing (below 3.5 cm). Verified: **0 false jumps** on the test clip;
   a simulated 25 cm jump lifts the avatar ~20 cm and lands cleanly (~80% of true height,
   due to smoothing lag and the take-off threshold).
3. InstantHMR now computes joints only (skips its 18,439-vertex mesh), keeping GPU mode
   at ~20–21 fps with both hand models running.

---

## 5. Current system summary (v0.24.1)

```
webcam (1080p)
  -> MediaPipe pose_landmarker_full (CPU): person, subject lock, visibility, position
  -> hands: MediaPipe hand model on rotated, pose-guided crops (CPU, parallel)
  -> [GPU mode] InstantHMR (GPU, DirectML): metric 3D body + hands, fills missing hands
  -> jump rejection, depth re-solve (MediaPipe mode), One Euro filtering
  -> UDP JSON (unchanged format, plus frame aspect)
  -> Unity 6000.6 avatar driver:
       palm-relative fingers, wrist from palm with roll/bend limits, eased hand blending,
       elbow hinge alignment + forearm twist, arm-torso-head collision,
       flat planted feet + foot-lock IK, planted root hold, jump detection,
       frame-rate-independent smoothing
```

Engines: **MediaPipe mode** (CPU only, default, ~20–24 fps) and **GPU mode** (InstantHMR +
hybrid hands, ~20–22 fps). App size: ~625 MB.

---

## 6. Overall before/after (v0.20.1 → v0.24.1)

| Aspect | v0.20.1 | v0.24.1 |
|---|---|---|
| Hand detection at full-body distance | right hand 14% of frames (≈2% in earlier tests) | ~46–58% (MediaPipe mode); ~100% (GPU mode) |
| Crossed hands | left/right swapped | assigned by arm; never swapped on the test clip |
| Palm snap when hand appears | ~80° in 3–4 frames (62°/frame worst) | ≤12°/frame, eased |
| Limp hand on dropouts | 28.9% of raised-arm frames | 3.9% |
| Wrist roll (candy-wrapper) | 84° on the hand bone | 19° (MediaPipe) / 10° (GPU) |
| Feet | tiptoe (8.5° tilt), sliding (2.5 mm/frame) | flat (0°), 0.3–0.4 mm/frame |
| Arms through torso | 22.8% of frames | 0% |
| Folded arms | crossed low, hands sticking out | correct in GPU mode |
| Jumps | not captured | detected and animated (both modes) |
| Speed | ~25 fps | ~20–24 fps |

---

## 7. Limitations (state honestly)

- **Single camera:** depth and wrist twist cannot be fully resolved; occasional arm-angle
  errors remain in MediaPipe mode (the depth re-solve had low measured impact).
- **Hands at distance** are small; in MediaPipe mode hands are found on roughly half the
  frames (held/blended when missing). GPU mode fills gaps with coarser whole-body hands.
- **Jump height** reads ~80% of the true rise; tested on a simulated jump, not yet
  measured against a real jump with ground truth.
- **Tuning and verification** used recordings of one person; not yet run on another PC.
- **Licences:** InstantHMR's model weights are under the SAM License (medium model:
  non-commercial) — fine for academic use; the vendored InstantHMR inference code is
  Apache-2.0. RTMW weights carry COCO-WholeBody non-commercial dataset terms (RTMW was
  evaluated only, not shipped).
- MediaPipe mode in the v0.24.1 build measured ~20 fps vs ~24 fps in v0.23; the likely
  cause (Python 3.12 build) is unconfirmed.

**Still not implemented (unchanged from v0.20.1):** gesture recognition training, face
recognition / identity-based subject lock, multi-person tracking.

---

## 8. Future work (updated)

1. TensorRT for InstantHMR (authors report ~1.7× over plain CUDA).
2. Run InstantHMR or RTMW inside Unity via Unity's Inference Engine (Sentis), removing the
   Python process.
3. Skip MediaPipe's palm detector and run the hand landmark model directly on the aligned
   crop; or use RTMW's 2D hands as a hand-finder.
4. Offline high-quality path for recorded takes (heavier models, bidirectional filtering,
   world-grounded methods such as GVHMR/WHAM).
5. VMC protocol output to drive other avatar apps (e.g. VSeeFace).
6. A second camera or depth camera for true depth and wrist twist.
7. Train the gesture classifier (still outstanding).

---

## 9. Statements in the v0.20.1 report that are now out of date

| Old statement | Correct for v0.24.1 |
|---|---|
| Built on Unity 6000.3.22f1 | Unity **6000.6.12f1** |
| Uses MediaPipe `pose_landmarker_lite` | `pose_landmarker_full` (MediaPipe mode), optional **InstantHMR GPU mode** |
| Hands detected on ~2% of frames at performing distance | ~46–58% (MediaPipe mode, rotated pose-guided crops); ~100% in GPU mode |
| Hand fallback scans the whole frame | Hands are found on crops placed from the body's wrists; whole-frame search only when an arm is not visible |
| Left/right hand from the classifier | From arm geometry (nearest wrist) |
| Wrist roll not driven / unrecoverable | Driven from the palm orientation when the hand is seen; split 60/40 between forearm and hand |
| Feet/ankles unreliable | Still noisy as data, but planted feet are now kept flat and pinned with IK; tiptoe and sliding fixed |
| Capture resolution 960×540 | 1920×1080 (960×540 actually delivered 800×600 on this webcam) |
| ~25 fps / 41 ms end-to-end | ~20–24 fps depending on mode; latency not re-measured |
| No GPU use | Optional GPU mode (InstantHMR via DirectML); MediaPipe's own GPU delegate is unavailable on Windows |
| Single tracking model | Two engines selectable in the start menu |
| Jumps not discussed | Jump detection added (v0.24.1) |

---

## 10. References for the new work

- Taylor, C. J. (2000). *Reconstruction of articulated objects from point correspondences
  in a single uncalibrated image.* (bone-length depth re-solve)
- Casiez, G., Roussel, N., Vogel, D. (2012). *1€ Filter: a simple speed-based low-pass
  filter for noisy input in interactive systems.* CHI. (One Euro filter)
- Bazarevsky, V. et al. (2020). *BlazePose: On-device Real-time Body Pose Tracking.*
  (MediaPipe body model)
- MediaPipe Holistic — pose-to-hand region-of-interest design (hand crop recipe).
- InstantHMR (2026). arXiv:2611.09195; code github.com/Naturalpad-studio/InstantHMR.
  (GPU mode)
- Jiang, T. et al. (2024). *RTMW: Real-Time Multi-Person 2D and 3D Whole-body Pose
  Estimation.* (evaluated GPU model)
- Shin, S. et al. (2024). *WHAM: Reconstructing World-grounded Humans with Accurate 3D
  Motion.* CVPR. (evaluation metrics: jitter, foot sliding)

*(Citation details above were gathered during research; verify exact author lists and
venues before final submission.)*
