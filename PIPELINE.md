# PoseStream — capture to game

How a performance recorded with the PoseStream app becomes an animation a game
plays.

```
  you, in front of a webcam
        |
        |  PoseStream app  (press Record, perform, Save)
        v
  take.bvh                      30 fps, 65 bones, no mesh
        |
        |  Blender              blender/bvh_to_fbx.py
        v
  emote.fbx                     Mixamo bone names, optional character mesh
        |
        |  Unity                imported as a HUMANOID rig
        v
  the game                      PoseStreamGame — the clip plays on the character
```

One command does the middle two steps:

```powershell
.\add-emote.ps1 -Bvh "C:\...\Recordings\PoseStream_Take_20261201_141208.bvh" -Name "Wave"
```

---

## Why mocap at all, when animations are free online

Walking, running, idling and jumping are solved. Mixamo gives them away, they
are better than anything we would capture in a bedroom, and spending a capture
session on them would be a waste.

What you cannot download is **your own content**: a specific emote, a
character's signature gesture, a scripted cutscene, a celebration that belongs
to your game. That is what a capture system is for, and it is what the demo
game shows — **the locomotion is stock, every emote is ours.**

The game says so on screen while an emote plays, because otherwise the
distinction is invisible.

---

## Step 1 — capture

In the PoseStream app: pick a camera, **Start**, **Calibrate** (C), then
**Record** (R). Both Calibrate and Record count down five seconds so you can
get back into frame. Press **R** again to save.

Takes land next to the app:

```
Builds\PoseStream_v0.20.1\Recordings\PoseStream_Take_<timestamp>.bvh
```

They are written at a fixed 30 fps. Earlier versions saved a frame per rendered
frame — 97 to 267 fps depending on the machine — which Blender played about
eleven times too slow.

**Recording an emote well**

- Stand far enough back that your whole body is in frame; the tracker loses
  legs before anything else.
- Hold a neutral standing pose for a second at the start and the end. It makes
  the clip blend cleanly in and out of idle in the game.
- Keep it short. Two to five seconds is an emote; fifteen is a cutscene.
- Perform facing the camera. A profile view gives the tracker almost no depth.

---

## Step 2 — Blender

```powershell
blender --background --factory-startup --python blender\bvh_to_fbx.py -- `
    --bvh take.bvh --out Wave.fbx --name Wave `
    --character "C:\Users\Anuvrat\pose stream\Assets\Models\YBot_StandingIdle.fbx"
```

It imports the BVH at 0.01 scale (the writer emits centimetres, Blender works in
metres), renames every bone from `mixamorig_Hips` to `mixamorig:Hips`, optionally
attaches the character's skinned mesh, and exports FBX.

`--no-mesh` exports the animation only. That is what `add-emote.ps1` uses: the
game already has the character, and a copy of the mesh per emote is dead weight
(2.4 MB with the mesh, 0.8 MB without).

`--trim START END` cuts frames — useful for removing the walk to and from the
keyboard.

### The rename is the whole trick

Unity builds a humanoid Avatar by recognising standard bone names. With
`mixamorig:` names it maps all 65 bones by itself; with `mixamorig_` it does not.

### Why Blender does not retarget

The obvious approach is to constrain a skinned character to the capture inside
Blender and bake. That was built first, and it drifts: the hips land exactly,
then the error grows along every chain to about **20 cm by the head**. The cause
is that Blender's BVH importer builds bones with their Y axis along the bone,
while the character FBX keeps Mixamo's own bone axes — so copying world
orientations rotates each bone into the wrong frame.

It is also unnecessary. **Unity retargets humanoid animation natively**, which
is the same thing a studio relies on for bought mocap. So Blender's job is
reduced to converting the format and naming the bones.

---

## Step 3 — Unity

`PoseStreamPipeline` sets every FBX under `Assets/Characters`, `Assets/Emotes`
and `Assets/Locomotion` to **Animation Type: Humanoid**. That one setting is
what makes a clip recorded on one body play on another.

`BuildGameScene` then regenerates the scene and the animator controller:

- a controller with exactly two states, **Locomotion** and **Emote**
- Emote's clip is a placeholder, swapped at runtime by an
  `AnimatorOverrideController`, so adding a capture never means editing the
  controller
- every emote found is wired to the next number key
- stock locomotion is set to loop; captures are set not to loop, because a
  performance that repeats looks like a glitch

---

## Step 4 — the game

`C:\Users\Anuvrat\PoseStreamGame` — a separate Unity project.

| Key | Does |
|---|---|
| **W A S D** | move |
| **Right-drag** | orbit the camera |
| **1 … 8** | play a captured emote |
| **Esc** | cancel an emote |

The character stands still while an emote plays: a captured performance sliding
across the floor looks wrong, and the point is to watch it.

### Locomotion is missing until you add it

There are no walk or run clips in the project yet, so the character slides while
idling. Download from [mixamo.com](https://mixamo.com) with the same account the
YBot model came from, as **FBX for Unity, without skin**, and drop them in
`Assets\Locomotion\`:

- `Idle.fbx`
- `Walking.fbx` (tick *In Place*)
- `Running.fbx` (tick *In Place*, optional)

Then **PoseStream → Build game scene**. The builder picks them up by filename
and builds a blend tree from idle to walk.

---

## Verifying it worked

Two checks run headless, and both are worth re-running after changing anything:

```powershell
# the capture imports as a valid humanoid avatar
Unity.exe -batchmode -quit -projectPath <game> -executeMethod PoseStreamPipeline.Verify

# the capture actually moves the game character
Unity.exe -batchmode -quit -projectPath <game> -executeMethod VerifyEmote.Run
```

`VerifyEmote` samples the clip onto the character in the scene and measures bone
movement. It catches the failure that matters: everything imports, the avatar is
valid, the scene builds — and the character still does not move, because the
retarget silently failed.

Last run on a 13.5 s capture:

```
avatar      : YBotAvatar  human=True
hand travel : 75.0 cm
head travel : 12.2 cm
no NaN      : True
upright     : True
RESULT      : PASS - the capture drives the character
```

---

## Known limits

- **Hands.** Fingers are captured but unreliable at full-body distance, where
  hands are detected on roughly 2% of frames. Emotes that depend on finger
  detail will not survive the trip.
- **Feet.** Ankle confidence is about 0.48 and toes 0.30 from a desk webcam, so
  footwork slides. Keep emotes upper-body where you can.
- **No root motion.** The game drives movement in code and the capture's
  translation is ignored during locomotion, so an emote that walks you across
  the room will play on the spot.
- **One person.** The subject lock keeps the skeleton on one body; a second
  person in frame can still confuse it. Press **L** in the app to re-lock.
