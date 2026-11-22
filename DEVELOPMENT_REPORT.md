# PoseStream — Development Report

**Project:** PoseStream — Real-Time Markerless Motion Capture
**Course:** Minor Project, UPES
**Team:** Anuvrat Deswal, Devansh Srivastava, Tanishka Aggrawal, Jalaj Singhal
**Mentor:** Dr. Bhupendra Singh
**Current version:** v0.14.5 "First Steps"
**Repository:** github.com/LuckydawgKEN/PoseStream (private)

> **Note on versioning.** Development was continuous rather than tagged release
> by release. Only `v0.14.5` exists as an actual git tag. The version numbers
> below are assigned **retroactively**, one minor version per shipped
> capability, to document the order in which the system was built.

---

## 1. Abstract

PoseStream converts a single ordinary webcam feed into live 3D character
animation, with no markers, suits or depth sensors. A Python process extracts 3D
human landmarks, smooths them, and streams them over UDP; a Unity process
retargets those landmarks onto a rigged humanoid avatar in real time.

The guiding constraint throughout was **commodity hardware**: everything must run
in real time on a laptop CPU with a built-in webcam.

## 2. System architecture

```
webcam -> MediaPipe Holistic -> One Euro filter -> UDP/JSON :5005 -> Unity -> rigged avatar
         (33 body + 21x2 hand     (jitter           (localhost)      (rotation
          landmarks, 3D metric)    smoothing)                         retargeting)
```

**Key design decision:** the avatar is driven by **bone rotations**, not bone
positions. Rotations are independent of limb length, so the same stream drives
any humanoid rig regardless of body proportions. Positions would have required
per-character rescaling.

---

## 3. Version history

| Version | Capability | Layer |
|---|---|---|
| v0.1.0 | Webcam to MediaPipe to UDP pipeline | Python |
| v0.2.0 | One Euro filter smoothing | Python |
| v0.3.0 | Name-based camera selection | Python |
| v0.4.0 | Occlusion handling + body-present gate | Python |
| v0.5.0 | Hybrid hand fallback | Python |
| v0.6.0 | Gesture recognition scaffolding | Python |
| v0.7.0 | Unity avatar + arm retargeting | Unity |
| v0.8.0 | Calibration UX + UDP socket fix | Unity |
| v0.9.0 | Finger retargeting | Unity |
| v0.10.0 | Spine and head retargeting | Unity |
| v0.11.0 | Subject lock (person locking) | Python |
| v0.12.0 | Leg mapping | Unity |
| v0.13.0 | Root motion | Both |
| v0.14.0 | Ground lock + scene presentation | Unity |
| v0.14.5 | Stabilisation, clamps and cleanup | Both |
| v0.15.0 | Performance: threaded capture + split detection backend | Python |
| v0.16.0 | Take recording to a Unity AnimationClip | Unity |

### v0.1.0 — Perception pipeline

Webcam capture via OpenCV, pose extraction via MediaPipe, JSON payload over UDP
to `127.0.0.1:5005`.

*Technical note:* the installed MediaPipe is **1.0.1**, which **removed** the
legacy `mp.solutions.pose` API. The system therefore uses the newer **Tasks API**
(`HolisticLandmarker`) with a downloaded `.task` model. Most online tutorials
still target the removed API.

### v0.2.0 — One Euro filter

Raw landmarks jitter visibly even when the subject is still. A One Euro filter
was applied in both world space (data sent to Unity) and pixel space (the
on-screen preview). It adapts to speed: heavy smoothing when still, light
smoothing when moving fast, so it removes tremor without adding lag.

### v0.3.0 — Name-based camera selection

Selecting cameras by numeric index proved unreliable: the MSMF and DirectShow
backends in OpenCV enumerate devices in different orders, so "camera 1" opened
different hardware at different times. Replaced with name-based selection via
`pygrabber` and `CAP_DSHOW`, so "Integrated Webcam" and "Iriun Webcam" always
resolve to the correct device.

### v0.4.0 — Occlusion handling and body gate

Two robustness problems were addressed:

- **Hands vanishing** when briefly occluded, causing the avatar to snap. The last
  known hand pose is now held for about 0.5 s and drawn grey to indicate it is
  estimated rather than observed.
- **Phantom bodies**: shown only a hand, MediaPipe would hallucinate an entire
  torso around it. The body is now ignored unless **both shoulders** are
  genuinely visible.

### v0.5.0 — Hybrid hand fallback

Holistic locates hands via the pose wrists, so it loses them when an arm leaves
frame. A separate `HandLandmarker` scans the whole frame independently and fills
the gaps. It runs only on frames where Holistic has already failed, so the normal
frame rate is unaffected.

### v0.6.0 — Gesture recognition scaffolding

A scikit-learn MLP classifier over landmark features, with data collection,
training and inference scripts; includes class balancing and mirror/jitter
augmentation applied to the training split only. **This remains untrained** — see
Section 5.

### v0.7.0 — Unity avatar and arm retargeting

A Mixamo humanoid avatar driven by `HumanoidPoseDriver.cs`. For each limb segment
the system records, at calibration, the rest rotation of the bone and the
corresponding limb direction; each frame it rotates from the rest direction to
the current direction.

### v0.8.0 — Calibration UX and the UDP socket fix

Calibration moved to an on-screen button, because the project uses the new Input
System in Unity, under which the legacy `Input.GetKeyDown` throws.

*Significant defect fixed here:* the avatar received no data at all despite the
sender working correctly. Root cause was a **leaked UDP socket** from a previous
Play session still holding port 5005. Fixed by binding with `SO_REUSEADDR`. This
class of bug recurred later and is documented in Section 6.

### v0.9.0 — Finger retargeting

All five fingers per hand, three segments each (15 per hand), driven from the
21-point hand landmark set.

### v0.10.0 — Spine and head retargeting

Torso driven from the hip-midpoint to shoulder-midpoint vector; head from the
shoulder-midpoint to nose vector.

### v0.11.0 — Subject lock

MediaPipe Holistic tracks exactly one person but does not guarantee it is the
**same** person between frames; a passer-by can silently steal the skeleton.

Since Holistic cannot enumerate people, the detected body is instead
**verified**: the system stores a signature of the locked subject (shoulder
midpoint position and shoulder width, the latter acting as a distance proxy). A
small frame-to-frame change is accepted and the signature follows the subject; a
large jump in position or apparent size is rejected and the previous pose is
held.

**This is explicitly not face recognition** — it uses spatio-temporal continuity,
not identity. See Section 5.

### v0.12.0 — Leg mapping

Hip to knee to ankle to toes for both legs, using the same segment mechanism as
the arms.

### v0.13.0 — Root motion

Until this point the hips of the avatar were pinned in place, so it could
gesture but never move. The cause is intrinsic to the data: the world landmarks
from MediaPipe are **hip-centred**, so they describe limb arrangement but can
never express *where* the subject is.

The sender was therefore extended to also report the hip midpoint in normalised
frame coordinates plus the shoulder width as a depth proxy. Unity converts
changes in these, measured against the calibration pose, into real translation.

### v0.14.0 — Ground lock and scene presentation

Rotating limbs alone left the avatar appearing to float. Rather than physics
gravity, which fights the driver for control of the transform every frame, the
system applies **foot planting**: after all limb rotations have been applied, the
body is pushed vertically until the **lowest foot** returns to standing height
above the floor. A ground plane, framed camera and soft shadows were added; the
contact shadow contributes substantially to the sense of weight.

### v0.14.5 — Stabilisation and cleanup

- Depth ratio clamped and hard offset limits added, after an unclamped depth
  proxy threw the avatar several metres through the camera.
- Root data now ignored unless the hips are genuinely inside the frame;
  previously, off-screen extrapolated hip positions buried the avatar below the
  floor.
- Removed a stale duplicate copy of the driver script that had drifted out of
  sync with the live one, 17 redundant file snapshots, and dead code.

---

### v0.15.0 — Performance

The mentor asked for smoother motion. Rather than guess, each stage of the loop
was timed. Two findings overturned the obvious assumptions:

- **Lowering capture resolution did not help** — 640x360 measured *slower* than
  960x540, because MediaPipe resizes internally to a fixed model input, so
  capture resolution barely affects inference cost.
- **Drawing and display were irrelevant** — the overlay cost 0.3 ms and the
  fullscreen preview 2.6 ms, together about 5% of the frame.

The actual costs were a ~29 ms blocking wait in `cap.read()` and ~31 ms of
inference, running **sequentially**. Moving frame capture to its own thread
overlapped them. Separately, replacing the Holistic model (which computes an
unused 468-point face mesh and expensive hand sub-graphs that cannot be
disabled) with `pose_landmarker_lite` every frame plus the hand model every
third frame roughly halved the per-frame cost again.

Measured, same subject and position, back to back:

| | FPS | End-to-end latency |
|---|---|---|
| Before | 12.3 | 94 ms |
| After | **25.3** | **41 ms** |

### v0.16.0 — Take recording

A performance can be captured to a real Unity `AnimationClip` via
`GameObjectRecorder`, which samples the avatar hierarchy after the driver has
posed it. A recorded take replays with the webcam and the Python process shut
down, and can be placed on a Timeline or retargeted to another character.

**Limitation (deliberate):** `GameObjectRecorder` is a `UnityEditor` class and a
real `.anim` asset cannot be authored at runtime, so **recording works in the
Unity Editor only and is not available in a standalone build**. This was
accepted as a scope decision: the standalone application plays back and drives
the avatar, while takes are captured in the Editor as an authoring step.

---

## 4. Rejected development branch

Three later driver revisions were built and then **deliberately abandoned** in
favour of returning to the v0.8-era driver as the baseline:

| Revision | Introduced | Outcome |
|---|---|---|
| A | Forced T-pose at startup | Retained |
| B | Incomplete intermediate | Never compiled; discarded |
| C | Loopback-specific socket bind, receive timeout, depth damping, hand-axis flip, confidence gating | Rejected |

Revision C measurably improved networking robustness but altered the motion
behaviour in ways the team judged worse. The decision was to accept the known
costs of the older driver (Section 6) rather than its changes. The rejected code
remains in git history.

**Process lesson:** Unity frequently did **not** recompile on a normal asset
refresh, so the editor kept running a previously compiled assembly while the
source on disk was newer. Several comparisons between revisions were therefore
invalid. The reliable method is a forced synchronous import followed by
**verifying the loaded assembly by reflection** before trusting any result.

---

## 5. Current status

### Working

Body and hand tracking; adaptive smoothing; UDP streaming; camera selection;
occlusion handling; hand fallback; subject lock; confidence logging. In Unity:
rotation retargeting of arms, legs, spine, head and fingers; root motion; ground
lock; T-pose calibration.

### Not implemented

| Item | Status |
|---|---|
| Gesture recognition | Code complete, **never trained** — no dataset collected |
| Face recognition | **Not implemented**; subject lock is continuity, not identity |
| Feet and ankles | Unreliable (confidence about 0.48 ankle, 0.30 toe) from a desk webcam |
| Wrist roll | Not driven; palm rotation is unrecoverable from a single view |

### Measured capture quality

Standing at full-body distance: shoulder 1.00, elbow 0.96, wrist 0.87, hip 1.00,
knee 0.94, ankle 0.48, toe 0.30. Tracking quality is therefore bounded by
**camera framing**, not by the retargeting code — a conclusion reached by logging
per-joint confidence rather than by inspection.

---

## 6. Known limitations

**Socket leakage.** The chosen driver revision does not time out its blocking
receive, so each Play/Stop cycle leaks a UDP socket that shadows the next one.
The symptom is "no pose data" while the sender is demonstrably transmitting; the
remedy is restarting the editor. Accepted as a trade-off.

**Animator contention.** Bone rotations are written in `Update()`, while the
Humanoid Animator in Unity re-applies its own pose afterwards, partially reducing
the achieved range of motion.

**Monocular depth.** Depth from a single camera is inherently noisy, which limits
forward and backward accuracy and makes limb twist unrecoverable.

**Recording is Editor-only.** Takes are captured with `GameObjectRecorder`, a
`UnityEditor` class; a real `.anim` asset cannot be written at runtime. Recording
is therefore unavailable in a standalone build. This is a deliberate scope
decision rather than an oversight -- the application drives and plays back the
avatar, and recording is treated as an Editor authoring step.

**Hand detection at distance.** Full-body framing puts the hands far from the
camera, where they are small in frame; hands were detected on roughly 2% of
frames at performing distance. Hands and legs therefore trade off against each
other with a single fixed camera.

---

## 7. Future work

1. Collect a gesture dataset, train the classifier, and integrate live inference.
2. Face-embedding re-identification, upgrading subject lock from continuity to
   true identity.
3. Full-body capture quality via improved framing or a second viewpoint.
4. Depth camera or multi-view capture to resolve twist and occlusion.
5. Learned temporal smoothing in place of the hand-tuned filter.
