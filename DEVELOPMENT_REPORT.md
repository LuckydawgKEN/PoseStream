# PoseStream — Development Report

**Project:** PoseStream — Real-Time Markerless Motion Capture
**Course:** Minor Project, UPES
**Team:** Anuvrat Deswal, Devansh Srivastava, Tanishka Aggrawal, Jalaj Singhal
**Mentor:** Dr. Bhupendra Singh
**Current version:** v0.20.0 "Polished"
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
| v0.17.0 | Standalone Windows application | Both |
| v0.17.1 | Code review: eleven defects fixed | Both |
| v0.18.0 | Application shell, side-by-side view, runtime BVH recording | Both |
| v0.19.0 | Take preview, readable UI, countdowns and shortcuts, YBot avatar | Both |
| v0.20.0 | Re-lock from the app, visual polish, studio scene | Both |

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

**Limitation at the time:** `GameObjectRecorder` is a `UnityEditor` class and a
real `.anim` asset cannot be authored at runtime, so recording worked in the
Unity Editor only and was not available in a standalone build. This was accepted
as a scope decision.

*Superseded in v0.18.0*, which adds a second, runtime recorder exporting BVH, so
the application can record and export without the Editor. The `.anim` path is
retained for use inside Unity.

---

### v0.17.0 — Standalone application

The system was two cooperating programs: a Python process doing the vision and
a Unity process driving the avatar, communicating over UDP. Turning that into
something a user can simply run meant hiding that seam.

**Approach.** Two options were considered. The second was rejected:

| Option | Assessment |
|---|---|
| Ship both processes behind a launcher | **Chosen.** Reuses the pipeline already built, tuned and measured |
| Re-implement perception inside Unity using Sentis and an ONNX model | Rejected: a clean single executable, but it rewrites the whole perception stack and risks the accuracy already measured. Recorded as future work |

**Packaging the vision process.** The Python side is frozen into a standalone
executable with PyInstaller. The pitfall is that MediaPipe loads model files at
runtime, and a frozen application unpacks its data to a temporary directory, so
ordinary relative paths break. A `res()` helper resolves data through
`sys._MEIPASS` when frozen and relative paths when run from source, so a single
codebase works both ways. The working recipe was `--collect-all mediapipe`
together with explicit `--add-data` entries for both the project's own `models/`
folder and MediaPipe's internal `modules/` folder.

**Process lifecycle.** A `VisionLauncher` component starts the vision executable
when the application launches and stops it on exit, so the user runs one
program. An important failure was found during testing: force-terminating the
application (a crash, or Task Manager) bypasses Unity's shutdown callbacks, which
left the vision process running and **holding the webcam** -- after which the
next launch failed because the camera was already in use. This was the same
class of fault that had cost significant debugging time earlier in the project.
The fix is a watchdog: the launcher passes its own process id to the child, and
the child exits when that process disappears. Verified by force-terminating the
application and confirming the child exits with it.

**Console assumptions.** The camera selector previously prompted on standard
input. A packaged application has no console, so that prompt would have blocked
forever with no way to answer it. It now prompts only when standard input is an
interactive terminal, and otherwise selects the default camera silently.

**Build hygiene.** Two unused packages (`com.unity.ai.inference` and
`com.unity.ai.assistant`) were removed. They contributed a 14 MB native library
and the majority of the build time; the Unity build fell from 125 MB to 101 MB
and incremental builds from 550 s to 16 s.

**Verification without a second machine.** The usual risk with a frozen Python
application is that it depends on something only the development machine has.
With no second laptop available, this was tested by dependency audit instead:
both executables were run with Python and Unity removed from the environment
`PATH`, and every dynamic library actually loaded was enumerated.

| Check | Result |
|---|---|
| Vision process | 145 libraries loaded; the only one outside the application folder or the Windows system directory was Windows Defender's scanning hook, which is injected into every process |
| Unity application | No external dependencies |
| Visual C++ runtime | Bundled, so the common "missing redistributable" failure does not apply |
| Stability | Application and vision process ran for 100 s continuously, the vision process consuming approximately one second of CPU per second elapsed, confirming sustained frame processing |

Final package: **483 MB installed, 200 MB compressed.**

### v0.17.1 — Code review and defect fixes

With the application working, the driver and vision code were reviewed
systematically rather than only when something visibly broke. Eleven defects
were found and fixed. Five would have affected a demonstration:

**Invalid finger rotations.** Hand segments skipped at calibration kept a
zero-initialised `Quaternion(0,0,0,0)` as their rest rotation -- which is not the
identity quaternion but an invalid one -- and the per-frame code drove every
finger segment regardless of whether a rest pose had ever been captured. Since
hands are detected on only about 2% of frames at performing distance, calibrating
there left all thirty finger segments invalid, and the finger bones went to `NaN`
as soon as a hand was seen. Segments now record whether their rest pose was
captured, and capture it the first time that hand actually appears.

**Calibration silently cancelled.** The sender transmits a packet when *either*
the body or a hand is visible, so it emits an empty pose array when the body is
gated off. The driver treated any such packet as a reason to reset the
calibration countdown, so a single frame of shoulder gating during the three
second countdown aborted calibration with no message -- the user presses the
button repeatedly and nothing happens. Only an actual loss of data cancels now.

**Undetectable camera loss.** The threaded frame grabber retried failed reads
with no delay, so a disconnected camera spun a CPU core at full speed; worse, its
`read()` kept returning the last good frame forever, so the main loop could never
observe that the camera had gone. The application would sit with a frozen avatar
reporting itself healthy. Failures are now paced, latched after about two
seconds, and reported.

**Disabling the driver killed it permanently.** The receive thread was created in
`Start()`, which Unity does not re-run when a component is re-enabled, so one
disable ended reception for the remainder of the session -- while the on-screen
message blamed the Python sender. Moved to `OnEnable`/`OnDisable`.

**Overlapping controls.** The recorder's button was positioned for the older
debug overlay and now drew inside the newer interface panel, where a click could
land on the wrong control.

The remaining six were a root-motion and ground-lock conflict (both wrote the
body's vertical position each frame toward different targets, so a planted foot
settled on a blend of the two and never quite reached the floor), a command-line
parser that crashed on a documented argument form, a filter that was not reset
when the body left frame, a configuration flag that was declared but never read
while its tooltip promised behaviour that did not exist, and two dead fields.

**A tooling fault was fixed in the same pass.** The script that mirrors the Unity
project into the repository used `robocopy /MIR`, which deletes anything in the
mirror that is absent from the source. The mirror looks like an ordinary source
folder, so placing a new model in it was a natural thing to do -- and the next
mirror run destroyed it without warning, with no recycle-bin entry. One asset was
lost this way. Deletion is now opt-in: the script reports anything present only
in the mirror and leaves it alone unless explicitly asked to purge.

### v0.18.0 — Application shell, side-by-side view and runtime recording

v0.17.0 made the system launchable; it did not make it an application. It opened
the webcam the instant it started, presented a debug overlay, and raised a second
full-screen OpenCV window that was never designed to be seen.

**The camera now opens only on request.** The launcher no longer starts the
vision process from `Start()`. The webcam indicator stays off while the menu is
displayed, and the camera is opened when the user presses Start and released when
they press Stop.

**Side-by-side presentation.** The camera view is shown inside the application,
beside the avatar, so an observer can see the tracking and the result together.
This required a decision: a webcam can be opened by only one process, so Unity
cannot take its own capture while the vision process holds the device. The frames
are therefore transferred from the vision process, which turns out to be an
advantage rather than a cost -- that process has already drawn the skeleton, the
subject-lock state and the hand overlays onto them, so the application receives
the entire tracking visualisation without duplicating any of it.

Frames are served over TCP as a four-byte length followed by JPEG data. Frames
are dropped rather than queued, so a slow consumer loses frame rate instead of
adding latency to the avatar. The vision process listens and the application
connects, deliberately in that direction: a leaked socket in Unity had already
cost this project a long debugging session, so the application binds no ports.
Measured cost of serving a frame: **0.31 ms** on a representative frame and
0.53 ms on pure noise, against a 41 ms budget.

**Interface.** A Canvas-based interface provides a start menu, a camera picker
listing real device names, a starting screen, the live side-by-side view with
status and controls, and a camera-unavailable screen. One detail is worth
recording: this project is configured for the new Input System only, under which
Unity's `StandaloneInputModule` compiles correctly and then silently never
registers a click. The interface uses `InputSystemUIInputModule`; the obvious
choice would have produced a convincing menu in which no button worked.

**Camera permission.** A Windows desktop application receives no camera
permission prompt -- unlike a phone or Store application, there is a single
global setting for all desktop applications. When it is off, opening the camera
simply fails with no explanation, which presents as a crash. The application now
detects the failure and explains the three real causes, with a button that links
directly to the relevant Windows settings page.

**Runtime recording and export.** Recording was previously unavailable in a
built application, for a structural reason: `GameObjectRecorder` belongs to
`UnityEditor` and cannot exist in a player. Since recordable, exportable motion
was an explicit requirement, a second recorder was added that works at runtime
and exports **BVH**, the standard motion-capture interchange format, which
Blender, Maya and MotionBuilder import directly. The Editor's `.anim` export is
retained, as it remains the better format for use inside Unity.

One defect here is worth documenting because it would have been invisible without
deliberate verification. A BVH reader composes rotation channels in the order
they are *declared*. Unity's documentation describes its Euler angles as "z, then
x, then y", which reads as a Z-X-Y declaration, but Unity's angles in fact
compose as `Ry·Rx·Rz`. The first export was therefore internally perfect and
reconstructed correctly only under Y-X-Z, meaning any standard importer would
have applied the channels as declared and mangled every pose. It was caught by
writing a parser that performs forward kinematics over the exported file and
compares the result against a reference dump of Unity's own joint world
positions: the incorrect ordering showed as errors around one metre, while the
corrected file agrees to **0.00077 cm** across 65 joints with bone lengths
constant to six decimal places.

### v0.19.0 — Preview, legibility, countdowns and presentation

**Take preview.** A recorded take can be replayed on the avatar from the menu or
the live view, so a performance is checked before it is exported, and can be
shown with the webcam off. Frames are seeked by timestamp because they are
sampled at a variable rate. Playback writes in `LateUpdate`, after the driver,
so it needs no special interaction with the tracking code. One defect was
designed out rather than discovered: playback positions the Hips bone in world
space, but root motion moves the avatar's parent transform, so without
restoring the pre-preview pose a single preview would have left the avatar
permanently misaligned. The pose is snapshotted and restored exactly (verified
to 0.000 mm and 0.000 degrees).

**The avatar is visible before the camera is on.** The menu previously covered
the window, so the model could not be seen until tracking started. The menu now
uses the same split as the live view: controls on the left, avatar on the right.

**Legibility.** The interface was reported as unreadable. There were three
independent causes. The Editor's Game view had "Low Resolution Aspect Ratios"
enabled, so on a 125% display it rendered at a lower resolution and upscaled --
an editor setting, not a code fault, and absent from built applications. The
canvas was designed at 1920x1080 while the application opens at 1600x900, so the
interface was drawn at 83% and small labels fell to about 13 pixels; it is now
designed at the application's own window size. And the live controls panel sat
directly over the avatar, while the caption under the avatar was grey text on a
grey floor. The controls now sit beneath the camera feed in the left column, and
the empty camera panel no longer flashes white before the first frame.

**Operating it from a distance.** The performer stands two to three metres from
the camera, but calibration gave three seconds, announced in small text, and
every recording began with the performer walking back from the keyboard. Both
Calibrate and Record now count down five seconds in very large numbers over the
avatar, with a beep each second, and recording shows a large REC indicator.
Keyboard shortcuts (C, R, P) remove the need for the mouse. Testing this exposed
one more ordering defect: calibration reads the current bone rotations as the
rest pose, so calibrating during a preview would have captured a frame of the
replay. Calibration now stops any preview first.

**Avatar.** The demonstration avatar is now Mixamo's Y Bot in a standing idle
pose, chosen as the most upright frame of the clip (spine lean 1.5 degrees),
replacing the earlier model whose idle pose leaned by about 13 degrees.

**Robustness.** A second review of the shipped code found two hangs. The preview
server wrote frames from the capture loop on a blocking socket, so a viewer that
stopped reading would have frozen the tracking; frames now go through a one-slot
buffer and a separate sender thread, and under a consumer that never reads, no
capture-loop call exceeded 10 ms. The camera-list query redirected the child's
error stream without reading it, which could deadlock the menu; it is now drained.

### v0.20.0 — Re-lock from the app, visual polish

**Re-lock.** Subject lock re-acquisition was bound to the `L` key on the OpenCV
preview window, which the application hides, so it had become unreachable. The
application now sends one-line commands to the vision process over the existing
preview connection -- TCP is full duplex -- so no new port is opened. A Re-lock
button and the `L` key in the application use it. The vision process applies the
same rule as before: it only locks onto a body that is genuinely present, never
onto a pose inferred from low visibility.

**A diagnostic defect found on the way.** When the application launches the
vision process, its standard output is a pipe, and Python block-buffers a pipe.
The process's own messages therefore never reached the application, while
MediaPipe's unbuffered native warnings did. This affected more than re-lock: the
camera-unavailable screen is designed to quote the vision process's last lines,
and could never have shown the real reason. Output is now line-buffered.

**Visual polish.** Rounded panels and buttons, soft shadows and gradient
backdrops are generated at runtime from a signed-distance function, so there are
no image assets to ship. The 3D side had used Unity's default sky and a flat
grey plane, which read as an empty project beside a dark interface; it now uses
a solid background matching the interface and a two-metre grid floor fading into
fog. Restyling the floor first had no visible effect: the ground carried two
materials on a single-submesh plane, so it was drawn twice and the untouched
second material covered the first. All material slots are now restyled. The look
is applied at runtime and can be switched off.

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
lock; calibration; take recording.

The system is also packaged as a **standalone Windows application** with a start
menu, a camera picker listing real device names, and a side-by-side view showing
the camera and the tracked skeleton beside the driven avatar. It requires no
Python or Unity installation, opens the camera only when asked, releases it on
request, and shuts the vision process down on exit. Performances can be recorded
and exported as BVH from the application itself, and as a Unity animation clip
from the Editor, and a recorded take can be previewed on the avatar first.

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

**Two recorders, by necessity.** `GameObjectRecorder` belongs to `UnityEditor`,
so the Editor's `.anim` export cannot exist in a built application. Runtime
recording therefore uses a separate implementation exporting BVH. The two
formats are complementary rather than redundant -- `.anim` is directly usable
inside Unity, BVH is portable to other tools -- but they are separate code paths,
and a change to what is captured has to be made in both.

**Exported takes have not been opened in an animation package.** The BVH export
is verified numerically, by forward kinematics against Unity's own joint
positions, to 0.00077 cm. It has not yet been imported into Blender, so
convention mismatches that a numeric check cannot detect remain possible.

**Unsigned application.** The executable is not code-signed, so Windows
SmartScreen warns on first run on an unfamiliar machine. This is a trust prompt
rather than a fault, but it is the most likely first-run obstacle for a new user.

**Untested on separate hardware.** Dependency auditing shows no external
dependencies, but the application has not yet been run on a physically different
computer. Remaining risk is confined to graphics driver differences.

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
6. Port perception into Unity using Sentis and an ONNX pose model, removing the
   Python process entirely and reducing the application to a single executable.
7. Code-sign the executable to remove the SmartScreen warning on first run.
