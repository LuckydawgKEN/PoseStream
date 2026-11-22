# PoseStream — Status

**Version: v0.14.5 "First Steps"** — the release where the avatar finally moves
*through* space (legs + root motion + ground lock), not just waves its arms.

UPES Minor Project · Anuvrat Deswal, Devansh Srivastava, Tanishka Aggrawal,
Jalaj Singhal · Mentor: Dr. Bhupendra Singh

---

## Working end to end

```
webcam -> MediaPipe Holistic -> One Euro filter -> UDP/JSON :5005 -> Unity -> rigged avatar
```

### Perception (Python)
| Feature | Notes |
|---|---|
| Body + hands tracking | MediaPipe Holistic Tasks API — 33 body + 21×2 hand landmarks, 3D world coords in metres |
| Jitter smoothing | One Euro filter on both the streamed data and the on-screen drawing |
| UDP streaming | JSON to `127.0.0.1:5005` — pose, neck, root, lhand, rhand |
| Camera picker | Selects by **name** (laptop vs Iriun) via pygrabber + DirectShow |
| Occlusion handling | Holds a hand's last pose ~0.5 s when it disappears (drawn grey) |
| Body-present gate | Ignores the body unless both shoulders are visible (stops MediaPipe hallucinating a torso onto a lone hand) |
| Hand fallback | Separate HandLandmarker fills hands Holistic misses, throttled so FPS is unaffected |
| **Subject lock** | Keeps the skeleton on ONE person via torso continuity (position + apparent size). `L` re-locks. **Not** face recognition |
| Confidence logging | Logs per-joint visibility each frame so framing problems are diagnosable after the fact |

### Avatar (Unity 6)
`HumanoidPoseDriver.cs` — **v14 baseline** (deliberately; v16/v17 were rejected)

| Feature | Notes |
|---|---|
| Rotation retargeting | Drives bones by rotation, not position — body-proportion independent |
| Arms | Upper + lower, both sides |
| Legs | Hip→knee→ankle→toes, both sides |
| Spine + head | From shoulder/hip midpoints |
| Fingers | All 15 segments per hand |
| **Root motion** | Whole body travels with you (sideways + depth), clamped so it can't leave the stage |
| **Ground lock** | Lowest foot is pinned to the floor each frame — stops floating/sinking |
| Calibration | On-screen T-pose button (new Input System safe) |
| **Recording** | Captures a live take to a real Unity `.anim` clip (`PoseRecorder`). **Editor-only** — see limitations |
| Socket | `SO_REUSEADDR` bind |
| Scene | Idle.fbx avatar, ground plane, framed camera, soft shadows |

### Deliverables
- `PoseStream_Synopsis.pptx` (13 slides)
- `PoseStream_Team_Update.docx` / `.pdf`
- 6 reference papers (local only, not redistributed)
- Private GitHub repo

---

## NOT done — state these honestly

| Item | Reality |
|---|---|
| **Gesture recognition** | Code written (`collect/train/infer`) but **never trained** — no data collected, no `gesture_mlp.joblib` |
| **Face recognition** | **Not implemented.** Subject lock is spatio-temporal continuity, not identity. A second person in your spot at your distance can fool it |
| **Feet / ankles** | Unreliable from a desk webcam (ankle confidence ~0.48, toes ~0.30). Thighs are solid (hip 1.00 / knee 0.94) |
| **Wrist roll** | Not driven — palm rotation is unrecoverable from one camera |
| **Recording in a standalone build** | Not supported. `GameObjectRecorder` is a `UnityEditor` class and a real `.anim` asset cannot be written at runtime, so takes are captured in the Editor. Deliberate scope decision |
| **Full-body framing** | Needs distance; a head-and-shoulders shot gives no leg data at all |
| **H3WB dataset** | Download parked; not needed for the build |

## Known v14 costs (accepted trade-offs)
- **Socket leak**: each Play/Stop leaks a UDP socket; symptom is "NO POSE DATA" while the sender is clearly running. Cure: restart Unity. Use one long Play session per test.
- **Animator fight**: bones are driven in `Update()`, so the Humanoid Animator partially claws back arm range.

Both are inherent to v14 and were accepted rather than adopting v17.

## Next
1. Collect gesture data → train → live inference
2. Improve leg/foot capture (full-body framing)
3. Movement refinement
