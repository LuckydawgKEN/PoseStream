using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

/// <summary>
/// Drives a HUMANOID avatar from the PoseStream UDP feed (port 5005):
/// spine, head, both arms, and (optionally) fingers, via rotation retargeting.
///
/// SETUP
///   1. Put a Humanoid-rigged character in the scene (Mixamo Idle.fbx, Rig = Humanoid).
///   2. Add this component to that character (it has the Animator).
///   3. Set the Animator's "Controller" to None, so no clip fights our rotations.
///   4. Press Play. Stand in a T-POSE facing the camera (hands open), and press
///      C to CALIBRATE. The avatar then follows you.
///
/// Retargeting idea: for each bone we know the limb DIRECTION it should point
/// (from two landmarks). At calibration we record the bone's rest rotation and
/// the limb's rest direction; each frame we rotate from rest-dir to current-dir.
/// </summary>
[RequireComponent(typeof(Animator))]
public class HumanoidPoseDriver : MonoBehaviour
{
    [Header("Network")] public int port = 5005;
    [Header("Retargeting")]
    public bool driveArms = true;
    public bool driveHeadSpine = true;
    public bool driveFingers = true;
    [Tooltip("Drive hips->knee->ankle->foot from the pose stream. Needs your legs visible in the camera frame.")]
    public bool driveLegs = true;

    [Header("Hands (v0.21)")]
    [Tooltip("Drive fingers relative to the PALM: no calibration needed, and a bad first detection can no longer skew every finger. Off = the original first-sight rest-pose method.")]
    public bool palmRelativeFingers = true;
    [Tooltip("Turn the wrist (hand bone) to match your palm whenever the hand is detected.")]
    public bool driveWrist = true;
    [Range(1f, 30f)] public float fingerSmooth = 14f;
    [Tooltip("Most the wrist may BEND (tilt relative to the forearm) away from rest, in degrees. Stops a bad detection snapping the wrist.")]
    public float maxWristAngle = 75f;
    [Tooltip("Most the hand may ROLL about the forearm, in degrees. Turning the palm to face the camera for a wave needs ~90: the forearm is not rolled by the arm retargeting, so the roll lands here.")]
    public float maxWristRoll = 120f;
    [Tooltip("Align the wrist through the torso frame captured at calibration. Off = trust the camera axes directly (measured to give more natural wrist bends).")]
    public bool wristUseTorsoOffset = false;
    [Tooltip("Most a finger segment may bend away from the avatar's relaxed pose, in degrees.")]
    public float maxFingerAngle = 110f;
    [Tooltip("Seconds without a hand before it starts blending back to the idle pose.")]
    public float handLostRelaxAfter = 0.4f;
    [Tooltip("Seconds for a newly detected hand to blend in. A hand is usually first found already raised, so without this the palm SNAPS ~80 deg into place in 3-4 frames (measured in a recorded take).")]
    public float handBlendIn = 0.45f;
    [Tooltip("Seconds to blend back to the idle pose once the hand is lost.")]
    public float handBlendOut = 0.6f;
    [Tooltip("While the arm is RAISED, keep the last tracked hand pose when detection drops out, instead of fading to the idle pose. The idle pose belongs to a hanging arm: on a raised arm it looks limp, and fading out and back in on every dropout made a wave pump (measured: 5 full wrist sweeps in a short take).")]
    public bool holdHandWhileRaised = true;
    [Tooltip("Longest a raised hand is held without any detection, seconds.")]
    public float handHoldMax = 4f;
    [Range(1f, 30f)] public float wristSmooth = 8f;
    [Tooltip("Fastest the wrist may turn, degrees per second.")]
    public float maxWristSpeed = 360f;

    [Header("Arms (v0.23)")]
    [Tooltip("Turn upper arm and forearm about their own length so the elbow bends in the same plane as yours. FromToRotation alone leaves that roll arbitrary, which twisted the elbow.")]
    public bool alignElbowHinge = true;
    [Tooltip("Share of the palm's roll carried by the FOREARM instead of the wrist. Real forearms do most of the pronation; putting it all on the hand bone made a candy-wrapper wrist.")]
    [Range(0f, 1f)] public float forearmRollShare = 0.6f;
    [Tooltip("Most the forearm may roll, degrees.")]
    public float maxForearmRoll = 90f;

    [Header("Jump (v0.24.1)")]
    [Tooltip("Lift the avatar when your hips rise above where they would be standing at your current distance. The floor and foot locks pause while airborne, so a jump is not pinned to the ground.")]
    public bool detectJumps = true;
    [Tooltip("Hip rise (metres) above the standing estimate that counts as leaving the ground.")]
    public float jumpEnter = 0.07f;
    [Tooltip("Hip rise (metres) below which you have landed.")]
    public float jumpExit = 0.035f;
    [Tooltip("How far the avatar is lifted per metre of measured hip rise.")]
    public float jumpScale = 1.0f;
    /// <summary>True while a jump is in progress.</summary>
    public bool IsAirborne => airborne;
    bool airborne; float jumpLift, takeoffY;

    [Header("Feet (v0.22)")]
    [Tooltip("Keep a planted foot flat at its standing angle. Toe landmarks are the least reliable thing the body model tracks (confidence ~0.3-0.5 from a webcam) and steering a standing foot with them made the avatar stand on tiptoe.")]
    public bool flatFeetWhenPlanted = true;
    [Tooltip("A foot counts as lifted when its ankle is this much higher than the other ankle, metres. Only then does it follow the toe data.")]
    public float footLiftHeight = 0.08f;
    [Tooltip("Ankle and toe confidence needed to follow the toe data on a lifted foot. Below it the foot follows the shin rigidly.")]
    [Range(0f, 1f)] public float footMinVisibility = 0.7f;

    [Tooltip("While both feet are planted and still, hold the body's position until it has really moved by more than rootDeadband. The position comes from the hips in the image, whose jitter made a standing avatar slide.")]
    public bool lockRootWhenPlanted = true;
    [Tooltip("Metres the body must move (with feet planted) before it follows.")]
    public float rootDeadband = 0.05f;
    [Tooltip("Ankle speed below which a foot counts as still, m/s.")]
    public float footStillSpeed = 0.25f;

    [Header("Body collision (v0.22)")]
    [Tooltip("Stop elbows and hands passing through the torso and head. Your torso and the avatar's differ in shape, so crossed arms that rest on yours went straight through his.")]
    public bool armBodyCollision = true;
    [Tooltip("Torso half-width, and depth in FRONT of / BEHIND the spine, as fractions of shoulder width. Measured from the YBot mesh: the spine sits toward the back, so the body extends 0.14-0.18 m in front of it.")]
    public float torsoHalfWidth = 0.42f, torsoHalfDepth = 0.46f, torsoBackDepth = 0.40f;
    [Tooltip("Extra clearance for the hand, metres.")]
    public float handClearance = 0.035f;
    [Tooltip("Head sphere radius, metres.")]
    public float headRadius = 0.13f;

    [Header("Root motion (whole body travels with you)")]
    [Tooltip("Move the whole avatar as you move around, instead of pinning the hips in one spot.")]
    public bool driveRoot = true;
    [Tooltip("Metres the avatar moves sideways for a full width of camera frame.")]
    public float moveScaleX = 2.5f;
    [Tooltip("Vertical travel (crouch/jump). 0 by default: image Y also changes when you simply lean or walk closer, so it lies a lot.")]
    public float moveScaleY = 0f;
    [Tooltip("Metres toward/away from camera as your apparent size changes.")]
    public float moveScaleZ = 1.5f;
    [Header("Safety clamps (stop him flying off the stage)")]
    public float maxOffsetX = 1.5f;
    public float maxOffsetY = 0.4f;
    public float maxOffsetZ = 1.5f;

    [Header("Ground lock (keeps his feet on the floor)")]
    [Tooltip("Push the body up/down each frame so the LOWEST foot stays on the floor. This is what stops him floating.")]
    public bool groundLock = true;
    [Tooltip("Y height of the floor in the scene.")]
    public float groundY = 0f;
    [Range(1f, 30f)] public float groundSnap = 12f;
    [Tooltip("How fast the body follows your position (lower = smoother/laggier).")]
    [Range(1f, 30f)] public float moveSmooth = 8f;
    [Tooltip("Flip if the avatar slides the wrong way left/right.")]
    public bool invertMoveX = false;
    [Range(1f, 30f)] public float smooth = 18f;
    [Tooltip("Seconds after pressing C before it captures (time to get into T-pose)")]
    public float calibrateCountdown = 3f;
    float calibAt = 0f;

    // ---- public surface so an external UI can show state and drive calibration ----
    [Tooltip("Draw the built-in debug overlay. Turn OFF when AppUI is present, or you get two overlays.")]
    public bool showBuiltInGUI = true;

    /// <summary>Is pose data arriving right now?</summary>
    public bool IsReceiving => (Environment.TickCount - lastRecvTicks) < 500;
    /// <summary>Has a calibration been captured?</summary>
    public bool IsCalibrated => calibrated;
    /// <summary>Seconds left on the calibration countdown, or 0 if not counting.</summary>
    public float CalibrateIn => calibAt > 0f ? Mathf.Max(0f, calibAt - Time.time) : 0f;
    /// <summary>Start the calibration countdown (same as clicking the button).</summary>
    public void RequestCalibration() { calibAt = Time.time + calibrateCountdown; }

    // ---- JSON shapes (match pose_sender payload) ----
    [Serializable] class LM  { public float x, y, z, v; }
    [Serializable] class Vec { public float x, y, z; }
    // Where the person IS in the camera frame (0..1) + how big they look.
    // s = shoulder width; bigger means closer to the camera.
    [Serializable] class Root { public float x, y, s, a; }   // a = frame aspect (w/h), 0 from older senders
    [Serializable] class Packet { public long t; public LM[] pose; public Vec neck; public Root root; public LM[] lhand; public LM[] rhand; }

    // ---- networking (own thread; blocking Receive never freezes Unity) ----
    UdpClient client; Thread thread; volatile bool running;
    readonly object gate = new object(); Packet latest; bool hasData;
    volatile int lastRecvTicks = -100000;   // for detecting whether data is flowing NOW

    Animator anim;
    bool calibrated;

    // MediaPipe world coords -> Unity (Y is down in MediaPipe, so flip it)
    static Vector3 V(LM l)  => new Vector3(l.x, -l.y, l.z);
    static Vector3 V(Vec l) => new Vector3(l.x, -l.y, l.z);

    // A driven segment: a bone that should point along (pB - pA).
    class Seg { public Transform bone; public int a, b; public Quaternion restRot; public Vector3 restDir; public bool restSet; }
    readonly List<Seg> armSegs   = new List<Seg>();
    readonly List<Seg> legSegs   = new List<Seg>();
    readonly List<Seg> lhandSegs = new List<Seg>();
    readonly List<Seg> rhandSegs = new List<Seg>();

    // ---- palm-relative hands (v0.21) ----
    // Each finger segment stores its rest rotation and rest direction in the
    // HAND BONE's space, plus the avatar's palm basis in that space. A human
    // finger direction is expressed in the human palm basis, carried into the
    // avatar palm basis, and the segment is swung to point that way. Nothing
    // depends on when the hand was first seen or on how the wrist is rolled.
    class FSeg { public Transform bone; public int a, b; public Quaternion restLocal; public Vector3 restDirHB;
                 public Quaternion target; public bool hasTarget; }
    class HandRig
    {
        public Transform hand;
        public readonly List<FSeg> segs = new List<FSeg>();
        public Quaternion basisLocal = Quaternion.identity;   // avatar palm basis, hand-bone space
        public Quaternion handRestLocal = Quaternion.identity;
        public float lastSeen = -999f;
        public float clock;                 // own time base: deterministic, and testable headless
        public float weight;                // 0 = idle pose, 1 = fully tracked
        public Quaternion wristTarget; public bool hasWristTarget;
        public float rollDeg;               // last wrist roll, for continuity across the +-180 seam
        public float totalRoll;             // palm roll relative to an unrolled forearm (v0.23)
        public float appliedForearmRoll;    // the part the forearm carried this frame
        public bool ok;
    }
    HandRig lRig, rRig;
    // Rotation taking the AVATAR's torso frame to YOUR torso frame, captured at
    // calibration. Needed only for the wrist, which is driven absolutely.
    Quaternion torsoOffset = Quaternion.identity;
    bool torsoOffsetSet;

    // head + spine are driven from computed midpoints, handled specially
    Transform head, spine;
    Quaternion headRest, spineRest;
    Vector3 headRestDir, spineRestDir;

    // root motion: where the avatar stood at calibration, and what your position
    // and apparent size were at that moment. Everything is relative to those, so
    // "calibrate" also means "this spot is the avatar's origin".
    Vector3 rootStartPos;
    float restRootX, restRootY, restRootS;
    bool rootRestSet;

    // ground lock: how high the ankle sits above the floor when standing normally
    Transform lFootT, rFootT;
    float ankleRestHeight;
    bool ankleRestSet;

    void Start()
    {
        anim  = GetComponent<Animator>();
        head  = anim.GetBoneTransform(HumanBodyBones.Head);
        spine = anim.GetBoneTransform(HumanBodyBones.Spine);
        rootStartPos = transform.position;   // the spot the avatar travels around
        lFootT = anim.GetBoneTransform(HumanBodyBones.LeftFoot);
        rFootT = anim.GetBoneTransform(HumanBodyBones.RightFoot);
        if (lFootT != null && rFootT != null)
        {
            // ankle height above the floor in the rest pose = what "standing" means
            ankleRestHeight = Mathf.Min(lFootT.position.y, rFootT.position.y) - groundY;
            ankleRestSet = true;
        }

        if (driveArms)
        {
            AddSeg(armSegs, HumanBodyBones.LeftUpperArm,  11, 13);
            AddSeg(armSegs, HumanBodyBones.LeftLowerArm,  13, 15);
            AddSeg(armSegs, HumanBodyBones.RightUpperArm, 12, 14);
            AddSeg(armSegs, HumanBodyBones.RightLowerArm, 14, 16);
        }
        // LEGS: MediaPipe pose indices
        //   23 L hip  25 L knee  27 L ankle  31 L foot-index
        //   24 R hip  26 R knee  28 R ankle  32 R foot-index
        if (driveLegs)
        {
            AddSeg(legSegs, HumanBodyBones.LeftUpperLeg,  23, 25);   // hip  -> knee
            AddSeg(legSegs, HumanBodyBones.LeftLowerLeg,  25, 27);   // knee -> ankle
            AddSeg(legSegs, HumanBodyBones.LeftFoot,      27, 31);   // ankle-> toes
            AddSeg(legSegs, HumanBodyBones.RightUpperLeg, 24, 26);
            AddSeg(legSegs, HumanBodyBones.RightLowerLeg, 26, 28);
            AddSeg(legSegs, HumanBodyBones.RightFoot,     28, 32);
        }
        if (driveFingers)
        {
            if (palmRelativeFingers) { lRig = BuildPalmRig(true); rRig = BuildPalmRig(false); }
            else BuildFingers();
        }
        if (driveArms && (alignElbowHinge || forearmRollShare > 0f)) ProbeElbowHinges();

        Debug.Log($"HumanoidPoseDriver listening on {port}. Stand in T-pose facing the camera, press C to calibrate.");
    }

    void AddSeg(List<Seg> list, HumanBodyBones bone, int a, int b)
    {
        var t = anim.GetBoneTransform(bone);
        if (t != null) list.Add(new Seg { bone = t, a = a, b = b });
    }

    void BuildFingers()
    {
        // landmark chains within a 21-point hand (proximal->intermediate->distal)
        int[][] chain = {
            new[]{1,2,3,4},     // thumb
            new[]{5,6,7,8},     // index
            new[]{9,10,11,12},  // middle
            new[]{13,14,15,16}, // ring
            new[]{17,18,19,20}, // pinky
        };
        HumanBodyBones[][] L = {
            new[]{HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftThumbIntermediate, HumanBodyBones.LeftThumbDistal},
            new[]{HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal},
            new[]{HumanBodyBones.LeftMiddleProximal,HumanBodyBones.LeftMiddleIntermediate,HumanBodyBones.LeftMiddleDistal},
            new[]{HumanBodyBones.LeftRingProximal,  HumanBodyBones.LeftRingIntermediate,  HumanBodyBones.LeftRingDistal},
            new[]{HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal},
        };
        HumanBodyBones[][] R = {
            new[]{HumanBodyBones.RightThumbProximal, HumanBodyBones.RightThumbIntermediate, HumanBodyBones.RightThumbDistal},
            new[]{HumanBodyBones.RightIndexProximal, HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal},
            new[]{HumanBodyBones.RightMiddleProximal,HumanBodyBones.RightMiddleIntermediate,HumanBodyBones.RightMiddleDistal},
            new[]{HumanBodyBones.RightRingProximal,  HumanBodyBones.RightRingIntermediate,  HumanBodyBones.RightRingDistal},
            new[]{HumanBodyBones.RightLittleProximal, HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal},
        };
        for (int f = 0; f < 5; f++)
            for (int j = 0; j < 3; j++)
            {
                AddSeg(lhandSegs, L[f][j], chain[f][j], chain[f][j + 1]);
                AddSeg(rhandSegs, R[f][j], chain[f][j], chain[f][j + 1]);
            }
    }

    static readonly int[][] FingerChain = {
        new[]{1,2,3,4}, new[]{5,6,7,8}, new[]{9,10,11,12}, new[]{13,14,15,16}, new[]{17,18,19,20} };
    static readonly string[] FingerNames = { "Thumb", "Index", "Middle", "Ring", "Little" };
    static readonly string[] FingerParts = { "Proximal", "Intermediate", "Distal" };

    // Palm basis: forward along the middle finger's metacarpal, "up" = palm
    // normal from (forward x index->little). Built the same way for the human
    // hand and for the avatar, so the two line up anatomically.
    static Quaternion PalmBasis(Vector3 fwd, Vector3 across)
    {
        Vector3 n = Vector3.Cross(fwd, across);
        if (fwd.sqrMagnitude < 1e-12f || n.sqrMagnitude < 1e-12f) return Quaternion.identity;
        return Quaternion.LookRotation(fwd.normalized, n.normalized);
    }

    HandRig BuildPalmRig(bool left)
    {
        var r = new HandRig();
        string side = left ? "Left" : "Right";
        Transform Bone(string n) => anim.GetBoneTransform((HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), side + n));
        r.hand = Bone("Hand");
        Transform idx = Bone("IndexProximal"), mid = Bone("MiddleProximal"), lit = Bone("LittleProximal");
        if (r.hand == null || idx == null || mid == null || lit == null) return r;

        Quaternion inv = Quaternion.Inverse(r.hand.rotation);
        r.basisLocal = PalmBasis(inv * (mid.position - r.hand.position), inv * (idx.position - lit.position));
        r.handRestLocal = r.hand.localRotation;
        for (int f = 0; f < 5; f++)
            for (int j = 0; j < 3; j++)
            {
                Transform bone = Bone(FingerNames[f] + FingerParts[j]);
                if (bone == null) continue;
                Vector3 dirW = Vector3.zero;
                if (j < 2)
                {
                    Transform next = Bone(FingerNames[f] + FingerParts[j + 1]);
                    if (next != null) dirW = next.position - bone.position;
                }
                else if (bone.childCount > 0) dirW = bone.GetChild(0).position - bone.position;   // Mixamo "...4" tip
                else if (bone.parent != null) dirW = bone.position - bone.parent.position;
                if (dirW.sqrMagnitude < 1e-10f) continue;
                r.segs.Add(new FSeg { bone = bone, a = FingerChain[f][j], b = FingerChain[f][j + 1],
                                      restLocal = inv * bone.rotation, restDirHB = (inv * dirW).normalized });
            }
        r.ok = r.segs.Count > 0;
        if (!r.ok) Debug.LogWarning("PoseDriver: no finger bones found for " + side + " hand");
        return r;
    }

    void ApplyPalmHand(HandRig r, LM[] h, float dt)
    {
        if (r == null || !r.ok) return;
        r.clock += dt;
        bool seen = h != null && h.Length >= 21;
        if (seen)
        {
            r.lastSeen = r.clock;
            // human palm basis, from wrist(0), index MCP(5), middle MCP(9), pinky MCP(17)
            Quaternion bh = PalmBasis(V(h[9]) - V(h[0]), V(h[5]) - V(h[17]));

            if (driveWrist && r.hand.parent != null && (torsoOffsetSet || !wristUseTorsoOffset))
            {
                // want: hand.rotation * basisLocal == inverse(offset) * bh
                Quaternion off = wristUseTorsoOffset ? torsoOffset : Quaternion.identity;
                Quaternion targetW = Quaternion.Inverse(off) * bh * Quaternion.Inverse(r.basisLocal);
                Quaternion parentRot = r.hand.parent.rotation;
                Quaternion targetLocal = Quaternion.Inverse(parentRot) * targetW;
                // Limit ROLL (about the forearm) and BEND separately: a wave needs
                // ~90 deg of roll but only a modest bend, and one shared limit
                // pinned the wrist at the limit most of the time (measured 74%).
                Vector3 axis = Quaternion.Inverse(parentRot) * (r.hand.position - r.hand.parent.position);
                Quaternion delta = targetLocal * Quaternion.Inverse(r.handRestLocal);   // in forearm space
                SwingTwist(delta, axis, out Quaternion swing, out Quaternion twist);
                // Roll as a signed angle, unwrapped to stay next to last frame's.
                // Near +-180 the same palm can read as +179 or -179; clamping each
                // reading independently flipped the target between +limit and
                // -limit, a 240 deg jump. Unwrap first, then clamp.
                Vector3 an = axis.normalized;
                float roll = 2f * Mathf.Atan2(Vector3.Dot(new Vector3(twist.x, twist.y, twist.z), an), twist.w) * Mathf.Rad2Deg;
                roll = r.rollDeg + Mathf.DeltaAngle(r.rollDeg, roll);
                // the forearm already carries appliedForearmRoll; what is left is
                // measured here, so the total is their sum (converges in a frame)
                r.totalRoll = Mathf.Clamp(r.appliedForearmRoll + roll, -180f, 180f);
                roll = Mathf.Clamp(roll, -maxWristRoll, maxWristRoll);
                r.rollDeg = roll;
                twist = Quaternion.AngleAxis(roll, an);
                swing = Quaternion.RotateTowards(Quaternion.identity, swing, maxWristAngle);
                r.wristTarget = swing * twist * r.handRestLocal;
                r.hasWristTarget = true;
            }

            Quaternion toHandSpace = r.basisLocal * Quaternion.Inverse(bh);
            foreach (var s in r.segs)
            {
                Vector3 d = V(h[s.b]) - V(h[s.a]);
                if (d.sqrMagnitude < 1e-10f) continue;
                Quaternion swing = Quaternion.FromToRotation(s.restDirHB, toHandSpace * d.normalized);
                swing = Quaternion.RotateTowards(Quaternion.identity, swing, maxFingerAngle);
                s.target = swing * s.restLocal;          // hand-bone space
                s.hasTarget = true;
            }
            r.weight = Mathf.MoveTowards(r.weight, 1f, dt / Mathf.Max(handBlendIn, 1e-3f));
        }
        else if (r.clock - r.lastSeen > handLostRelaxAfter
                 && (!holdHandWhileRaised || ForearmHanging(r) || r.clock - r.lastSeen > handHoldMax))
        {
            r.rollDeg = Mathf.MoveTowards(r.rollDeg, 0f, 180f * dt);   // forget the roll as the hand relaxes
            // hand gone: fade from its LAST tracked pose back to idle, instead of
            // freezing mid-gesture -- and so re-acquiring starts from where it is
            r.weight = Mathf.MoveTowards(r.weight, 0f, dt / Mathf.Max(handBlendOut, 1e-3f));
        }

        // Eased blend between the idle pose and the tracked pose. Ease-in/out so
        // the palm accelerates into the wave and settles, rather than jumping.
        float w = Mathf.SmoothStep(0f, 1f, r.weight);
        if (driveWrist && r.hasWristTarget)
        {
            Quaternion goal = Quaternion.Slerp(r.handRestLocal, r.wristTarget, w);
            Quaternion next = Quaternion.Slerp(r.hand.localRotation, goal, Damp(wristSmooth, dt));
            r.hand.localRotation = Quaternion.RotateTowards(r.hand.localRotation, next, maxWristSpeed * dt);
        }
        float kf = Damp(fingerSmooth, dt);
        foreach (var s in r.segs)
        {
            if (!s.hasTarget) continue;
            Quaternion goalLocal = Quaternion.Slerp(s.restLocal, s.target, w);
            s.bone.rotation = Quaternion.Slerp(s.bone.rotation, r.hand.rotation * goalLocal, kf);
        }
    }

    Vector3 prevAnkleL, prevAnkleR, heldOff; bool ankleHistSet, heldOffSet;

    // ---------------------------------------------------------------- feet
    void ApplyFoot(Seg foot, Packet p)
    {
        int ankle = foot.a, otherAnkle = foot.a == 27 ? 28 : 27;
        bool lifted = V(p.pose[ankle]).y - V(p.pose[otherAnkle]).y > footLiftHeight;
        float vis = Mathf.Min(p.pose[foot.a].v, p.pose[foot.b].v);
        if (lifted && vis >= footMinVisibility)
        {   // a raised, clearly seen foot: follow the data (kicks, steps)
            Apply(foot.bone, foot.restDir, V(p.pose[foot.b]) - V(p.pose[foot.a]), foot.restRot);
            return;
        }
        Quaternion target = foot.restRot;            // planted: flat, as calibrated
        if (lifted)
        {   // raised but poorly seen: ride rigidly on the shin
            foreach (var shin in legSegs)
                if (shin.b == foot.a)
                {
                    Vector3 cur = V(p.pose[shin.b]) - V(p.pose[shin.a]);
                    if (cur.sqrMagnitude > 1e-8f)
                        target = Quaternion.FromToRotation(shin.restDir, cur.normalized) * foot.restRot;
                    break;
                }
        }
        foot.bone.rotation = Quaternion.Slerp(foot.bone.rotation, target, Damp(smooth, frameDt));
    }

    // ------------------------------------------------------- body collision
    Transform cHips, cChest, cHead, cLUp, cLLow, cLHand, cRUp, cRLow, cRHand;
    float shoulderWidth;

    void CacheCollisionBones()
    {
        cHips = anim.GetBoneTransform(HumanBodyBones.Hips);
        cChest = anim.GetBoneTransform(HumanBodyBones.UpperChest) ?? anim.GetBoneTransform(HumanBodyBones.Chest);
        cHead = anim.GetBoneTransform(HumanBodyBones.Head);
        cLUp = anim.GetBoneTransform(HumanBodyBones.LeftUpperArm);  cRUp = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
        cLLow = anim.GetBoneTransform(HumanBodyBones.LeftLowerArm); cRLow = anim.GetBoneTransform(HumanBodyBones.RightLowerArm);
        cLHand = anim.GetBoneTransform(HumanBodyBones.LeftHand);    cRHand = anim.GetBoneTransform(HumanBodyBones.RightHand);
        if (cLUp != null && cRUp != null) shoulderWidth = Vector3.Distance(cLUp.position, cRUp.position);
    }

    void ResolveArmCollisions()
    {
        if (cHips == null) CacheCollisionBones();
        if (cHips == null || cChest == null || cLUp == null || cRUp == null || shoulderWidth < 1e-4f) return;
        // torso frame from the CURRENT pose
        Vector3 bottom = cHips.position, top = cChest.position;
        Vector3 up = (top - bottom).normalized;
        Vector3 lat = Vector3.ProjectOnPlane(cLUp.position - cRUp.position, up).normalized;
        Vector3 fwd = Vector3.Cross(lat, up);
        // the avatar faces the camera: make "forward" point at it
        Camera cam = Camera.main;
        if (cam != null && Vector3.Dot(fwd, cam.transform.position - top) < 0f) fwd = -fwd;
        float rx = torsoHalfWidth * shoulderWidth, rz = torsoHalfDepth * shoulderWidth, rzb = torsoBackDepth * shoulderWidth;

        foreach (var arm in new[] { (cLUp, cLLow, cLHand), (cRUp, cRLow, cRHand) })
        {
            if (arm.Item1 == null || arm.Item2 == null || arm.Item3 == null) continue;
            PushOutOfTorso(arm.Item1, arm.Item2.position, bottom, top, up, lat, fwd, rx, rz, rzb);              // elbow
            PushOutOfTorso(arm.Item2, arm.Item3.position, bottom, top, up, lat, fwd, rx + handClearance, rz + handClearance, rzb + handClearance); // wrist
            // With arms crossed the elbow is outside one side and the wrist the
            // other, while the MIDDLE of the forearm goes through the belly.
            // Clear points along the forearm by swinging the whole arm.
            for (int k = 1; k <= 3; k++)
            {
                Vector3 mid = Vector3.Lerp(arm.Item2.position, arm.Item3.position, k * 0.25f);
                PushOutOfTorso(arm.Item1, mid, bottom, top, up, lat, fwd, rx, rz, rzb);
            }
            if (cHead != null)
            {
                PushOutOfSphere(arm.Item2, arm.Item3.position, cHead.position, headRadius + handClearance);
                PushOutOfSphere(arm.Item1, arm.Item2.position, cHead.position, headRadius);
            }
        }
    }

    // Rotate `pivot` so point `pt` (a child joint) leaves the elliptical torso
    // column, by the smallest swing. Pushes outward from the spine axis, which
    // for arms crossed in front means forward -- in front of the belly.
    static void PushOutOfTorso(Transform pivot, Vector3 pt, Vector3 bottom, Vector3 top, Vector3 up,
                               Vector3 lat, Vector3 fwd, float rx, float rzFront, float rzBack)
    {
        float h = Vector3.Dot(pt - bottom, up), len = Vector3.Dot(top - bottom, up);
        if (h < 0f || h > len) return;
        Vector3 c = bottom + up * h;
        float x = Vector3.Dot(pt - c, lat), z = Vector3.Dot(pt - c, fwd);
        float rz = z >= 0f ? rzFront : rzBack;
        float e = Mathf.Sqrt((x * x) / (rx * rx) + (z * z) / (rz * rz));
        if (e >= 1f) return;
        if (e < 1e-4f) { z = rzFront; x = 0f; e = 1f; }
        Vector3 target = c + lat * (x / e) + fwd * (z / e);
        Quaternion q = Quaternion.FromToRotation(pt - pivot.position, target - pivot.position);
        pivot.rotation = q * pivot.rotation;
    }

    static void PushOutOfSphere(Transform pivot, Vector3 pt, Vector3 centre, float radius)
    {
        Vector3 d = pt - centre;
        float dist = d.magnitude;
        if (dist >= radius || dist < 1e-5f) return;
        Vector3 target = centre + d / dist * radius;
        Quaternion q = Quaternion.FromToRotation(pt - pivot.position, target - pivot.position);
        pivot.rotation = q * pivot.rotation;
    }

    // Exponential smoothing factor that behaves the same at any frame rate:
    // 1 - e^(-rate*dt). The old rate*dt over-smoothed at high fps and
    // under-smoothed at low fps (16 fps while screen recording).
    static float Damp(float rate, float dt) => 1f - Mathf.Exp(-rate * Mathf.Max(dt, 0f));

    // ---------------------------------------------------------------- arms
    class ArmHinge { public Vector3 upperAxis, upperHinge, lowerAxis, lowerHinge; public bool ok; }
    ArmHinge lHinge, rHinge;

    // Measure each elbow's real hinge axis on THIS avatar: bend the elbow
    // through the humanoid muscle system and see which way the forearm moves.
    // Axes are stored in each bone's local space, so they hold in any pose.
    void ProbeElbowHinges()
    {
        lHinge = new ArmHinge(); rHinge = new ArmHinge();
        if (anim == null || anim.avatar == null || !anim.avatar.isHuman) return;
        var bones = new List<Transform>();
        foreach (HumanBodyBones hb in Enum.GetValues(typeof(HumanBodyBones)))
        {
            if (hb == HumanBodyBones.LastBone) continue;
            var t = anim.GetBoneTransform(hb);
            if (t != null) bones.Add(t);
        }
        var saved = new Quaternion[bones.Count];
        for (int i = 0; i < bones.Count; i++) saved[i] = bones[i].localRotation;
        Vector3 rootPos = transform.position; Quaternion rootRot = transform.rotation;
        Transform hips = anim.GetBoneTransform(HumanBodyBones.Hips);
        Vector3 hipsLocal = hips != null ? hips.localPosition : Vector3.zero;
        try
        {
            var hph = new HumanPoseHandler(anim.avatar, transform);
            var pose = new HumanPose();
            hph.GetHumanPose(ref pose);
            foreach (var side in new[] { ("Left", lHinge), ("Right", rHinge) })
            {
                int mi = Array.IndexOf(HumanTrait.MuscleName, side.Item1 + " Forearm Stretch");
                if (mi < 0) continue;
                Transform up = anim.GetBoneTransform(side.Item1 == "Left" ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
                Transform lo = anim.GetBoneTransform(side.Item1 == "Left" ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
                Transform hd = anim.GetBoneTransform(side.Item1 == "Left" ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
                if (up == null || lo == null || hd == null) continue;
                float keep = pose.muscles[mi];
                pose.muscles[mi] = 1f;   hph.SetHumanPose(ref pose);
                Vector3 straight = (hd.position - lo.position).normalized;
                pose.muscles[mi] = 0f;   hph.SetHumanPose(ref pose);
                Vector3 bent = (hd.position - lo.position).normalized;
                Vector3 hinge = Vector3.Cross(straight, bent);
                pose.muscles[mi] = keep;
                if (hinge.sqrMagnitude < 1e-6f) continue;
                hinge.Normalize();
                side.Item2.upperHinge = Quaternion.Inverse(up.rotation) * hinge;
                side.Item2.lowerHinge = Quaternion.Inverse(lo.rotation) * hinge;
                side.Item2.ok = true;
            }
            hph.SetHumanPose(ref pose);
            hph.Dispose();
        }
        catch (Exception e) { Debug.LogWarning("PoseDriver: elbow hinge probe failed: " + e.Message); }
        // put the avatar back exactly as it was
        for (int i = 0; i < bones.Count; i++) bones[i].localRotation = saved[i];
        if (hips != null) hips.localPosition = hipsLocal;
        transform.SetPositionAndRotation(rootPos, rootRot);
        foreach (var side in new[] { ("Left", lHinge), ("Right", rHinge) })
        {
            Transform up = anim.GetBoneTransform(side.Item1 == "Left" ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
            Transform lo = anim.GetBoneTransform(side.Item1 == "Left" ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
            Transform hd = anim.GetBoneTransform(side.Item1 == "Left" ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            if (up == null || lo == null || hd == null) { side.Item2.ok = false; continue; }
            side.Item2.upperAxis = (Quaternion.Inverse(up.rotation) * (lo.position - up.position)).normalized;
            side.Item2.lowerAxis = (Quaternion.Inverse(lo.rotation) * (hd.position - lo.position)).normalized;
        }
        Debug.Log($"PoseDriver: elbow hinges L={(lHinge.ok ? "ok" : "none")} R={(rHinge.ok ? "ok" : "none")}");
    }

    // Rotate target rotation T about the bone's own axis so that its local hinge
    // axis lines up with the wanted hinge normal (projected off the bone axis).
    static Quaternion AlignTwist(Quaternion T, Vector3 axisLocal, Vector3 hingeLocal, Vector3 wantNormal, float weight)
    {
        Vector3 axis = T * axisLocal;
        Vector3 have = Vector3.ProjectOnPlane(T * hingeLocal, axis);
        Vector3 want = Vector3.ProjectOnPlane(wantNormal, axis);
        if (have.sqrMagnitude < 1e-8f || want.sqrMagnitude < 1e-8f) return T;
        float ang = Vector3.SignedAngle(have, want, axis) * weight;
        return Quaternion.AngleAxis(ang, axis) * T;
    }

    void ApplyArms(Packet p)
    {
        if (lHinge == null) ProbeElbowHinges();
        // armSegs: L upper (11-13), L lower (13-15), R upper (12-14), R lower (14-16)
        for (int i = 0; i + 1 < armSegs.Count; i += 2)
        {
            Seg up = armSegs[i], lo = armSegs[i + 1];
            bool left = up.a == 11;
            ArmHinge hg = left ? lHinge : rHinge;
            HandRig rig = left ? lRig : rRig;
            Vector3 u = V(p.pose[up.b]) - V(p.pose[up.a]);
            Vector3 l = V(p.pose[lo.b]) - V(p.pose[lo.a]);
            if (u.sqrMagnitude < 1e-8f || l.sqrMagnitude < 1e-8f) continue;
            Quaternion uT = Quaternion.FromToRotation(up.restDir, u.normalized) * up.restRot;
            Quaternion lT = Quaternion.FromToRotation(lo.restDir, l.normalized) * lo.restRot;
            if (alignElbowHinge && hg != null && hg.ok)
            {
                // the elbow plane is only defined once the elbow is bent
                float bend = Vector3.Angle(u, l);
                float w = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(12f, 35f, bend));
                if (w > 0f)
                {
                    Vector3 n = Vector3.Cross(u, l);
                    uT = AlignTwist(uT, hg.upperAxis, hg.upperHinge, n, w);
                    lT = AlignTwist(lT, hg.lowerAxis, hg.lowerHinge, n, w);
                }
            }
            float applied = 0f;
            if (forearmRollShare > 0f && rig != null && rig.ok && hg != null)
            {
                float wHand = Mathf.SmoothStep(0f, 1f, rig.weight);
                applied = Mathf.Clamp(forearmRollShare * rig.totalRoll, -maxForearmRoll, maxForearmRoll) * wHand;
                Vector3 axis = hg.ok ? lT * hg.lowerAxis : l.normalized;
                lT = Quaternion.AngleAxis(applied, axis) * lT;
                rig.appliedForearmRoll = applied;
            }
            float k = Damp(smooth, frameDt);
            up.bone.rotation = Quaternion.Slerp(up.bone.rotation, uT, k);
            lo.bone.rotation = Quaternion.Slerp(lo.bone.rotation, lT, k);
        }
    }

    // Is this arm hanging down (where the idle hand pose looks natural)?
    static bool ForearmHanging(HandRig r)
    {
        if (r.hand.parent == null) return true;
        Vector3 fa = r.hand.position - r.hand.parent.position;
        return fa.sqrMagnitude > 1e-8f && Vector3.Dot(fa.normalized, Vector3.down) > 0.6f;
    }

    // Split q into a twist about `axis` and the remaining swing (q = swing * twist).
    static void SwingTwist(Quaternion q, Vector3 axis, out Quaternion swing, out Quaternion twist)
    {
        Vector3 a = axis.normalized;
        Vector3 v = new Vector3(q.x, q.y, q.z);
        Vector3 p = Vector3.Dot(v, a) * a;
        float m = Mathf.Sqrt(p.sqrMagnitude + q.w * q.w);
        twist = m > 1e-6f ? new Quaternion(p.x / m, p.y / m, p.z / m, q.w / m) : Quaternion.identity;
        swing = q * Quaternion.Inverse(twist);
    }

    // Torso frame from left/right shoulder and hip/neck midpoints (same recipe
    // for you and for the avatar).
    static Quaternion TorsoFrame(Vector3 lSh, Vector3 rSh, Vector3 hipMid)
    {
        Vector3 up = (lSh + rSh) * 0.5f - hipMid;
        Vector3 across = lSh - rSh;
        Vector3 fwd = Vector3.Cross(across, up);
        if (fwd.sqrMagnitude < 1e-12f || up.sqrMagnitude < 1e-12f) return Quaternion.identity;
        return Quaternion.LookRotation(fwd.normalized, up.normalized);
    }

    void CaptureTorsoOffset(Packet p)
    {
        Transform la = anim.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        Transform ra = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
        Transform hips = anim.GetBoneTransform(HumanBodyBones.Hips);
        if (la == null || ra == null || hips == null) return;
        Quaternion avatar = TorsoFrame(la.position, ra.position, hips.position);
        Quaternion user = TorsoFrame(V(p.pose[11]), V(p.pose[12]), (V(p.pose[23]) + V(p.pose[24])) * 0.5f);
        torsoOffset = user * Quaternion.Inverse(avatar);
        torsoOffsetSet = true;
    }

    // -------------------------------------------------- networking
    void Receive()
    {
        try
        {
            // Bind with SO_REUSEADDR so a leaked socket from a previous Play
            // session (very common in the Editor) doesn't block us.
            client = new UdpClient();
            client.ExclusiveAddressUse = false;
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            Debug.Log("PoseDriver: bound & listening on UDP " + port);
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (running)
            {
                byte[] data = client.Receive(ref any);
                var p = JsonUtility.FromJson<Packet>(System.Text.Encoding.UTF8.GetString(data));
                if (p != null) { lock (gate) { latest = p; hasData = true; } lastRecvTicks = Environment.TickCount; }
            }
        }
        catch (Exception e) { if (running) Debug.LogWarning("PoseDriver: " + e.Message); }
    }

    // -------------------------------------------------- per-frame apply
    void Update()
    {
        Packet p; lock (gate) { p = latest; }
        bool flowing = (Environment.TickCount - lastRecvTicks) < 500;
        // Only a real LOSS OF DATA cancels a pending calibration. A packet with
        // no body in it (the sender still sends one when just a hand is visible)
        // only means "nothing to apply this frame" -- zeroing calibAt here killed
        // the countdown whenever body gating flickered for a single frame.
        if (!flowing) { calibAt = 0f; return; }
        if (p == null || p.pose == null || p.pose.Length < 33) return;

        if (calibAt > 0f && Time.time >= calibAt) { Calibrate(p); calibAt = 0f; }
        if (!calibrated) return;
        ApplyPacket(p, Time.deltaTime);
    }

    // Everything one frame does with one packet. Separate from Update so the
    // headless checks run exactly this code with a fixed time step.
    float frameDt;
    void ApplyPacket(Packet p, float dt)
    {
        frameDt = dt;

        // ---------------- ROOT MOTION ----------------
        // Move the WHOLE avatar so the hips travel with you instead of being
        // pinned. All three axes are measured against the calibration pose:
        //   sideways : how far your hips moved across the frame
        //   depth    : how much bigger/smaller you look (bigger = stepped closer)
        //   vertical : how far your hips moved up/down in frame (crouch/jump)
        // Only trust root data when your hips are ACTUALLY inside the frame.
        // (root.y > 1 means the hips are below the bottom edge -- MediaPipe
        // extrapolates there, and using it buried the avatar under the floor.)
        bool rootUsable = driveRoot && rootRestSet && p.root != null
                          && p.root.s > 1e-5f && restRootS > 1e-5f
                          && p.root.x > 0f && p.root.x < 1f
                          && p.root.y > 0f && p.root.y < 1f;
        if (rootUsable)
        {
            float dx = p.root.x - restRootX;                  // +ve = moved right in frame
            float dy = restRootY - p.root.y;                  // image Y grows downward -> flip
            // Apparent size is a very touchy depth proxy: leaning toward the
            // camera can double it. Clamp it so depth can never run away.
            float sizeRatio = Mathf.Clamp(p.root.s / restRootS, 0.6f, 1.6f);
            float dz = -(sizeRatio - 1f);                     // bigger = closer = toward -Z

            if (invertMoveX) dx = -dx;
            Vector3 off = new Vector3(dx * moveScaleX, dy * moveScaleY, dz * moveScaleZ);
            // hard clamp: he can never leave the stage or pass through the camera
            off.x = Mathf.Clamp(off.x, -maxOffsetX, maxOffsetX);
            off.y = Mathf.Clamp(off.y, -maxOffsetY, maxOffsetY);
            off.z = Mathf.Clamp(off.z, -maxOffsetZ, maxOffsetZ);
            // ---- jump: hips higher in the image than standing would put them.
            // Perspective scales the hip's offset from the image centre with
            // apparent size, so walking toward/away from the camera is not a jump.
            float rise = 0f;
            if (detectJumps)
            {
                float aspect = p.root.a > 0.1f ? p.root.a : 16f / 9f;
                float swM = (V(p.pose[11]) - V(p.pose[12])).magnitude;                 // shoulder width, metres
                float yStand = 0.5f + (restRootY - 0.5f) * (p.root.s / restRootS);      // where standing hips would be
                rise = (yStand - p.root.y) / aspect / p.root.s * swM;                   // image height -> metres
                if (!airborne && rise > jumpEnter) { airborne = true; if (jumpLift <= 0.005f) takeoffY = transform.position.y; }
                else if (airborne && rise < jumpExit) airborne = false;
            }
            else airborne = false;
            jumpLift = Mathf.Lerp(jumpLift, airborne ? Mathf.Max(0f, rise) * jumpScale : 0f, Damp(20f, frameDt));

            if (lockRootWhenPlanted && !airborne)
            {
                // feet planted & still -> only follow once past a dead zone
                Vector3 la = V(p.pose[27]), ra = V(p.pose[28]);
                bool planted = Mathf.Abs(la.y - ra.y) < footLiftHeight;
                bool still = false;
                if (ankleHistSet && frameDt > 1e-4f)
                {
                    float vl = (la - prevAnkleL).magnitude / frameDt, vr = (ra - prevAnkleR).magnitude / frameDt;
                    still = vl < footStillSpeed && vr < footStillSpeed;
                }
                prevAnkleL = la; prevAnkleR = ra; ankleHistSet = true;
                if (!heldOffSet) { heldOff = off; heldOffSet = true; }
                if (planted && still)
                {
                    Vector3 d = off - heldOff; d.y = 0f;
                    float m = d.magnitude;
                    if (m > rootDeadband) heldOff += d * ((m - rootDeadband) / m);   // drag the anchor
                }
                else heldOff = off;
                off = new Vector3(heldOff.x, off.y, heldOff.z);
            }
            Vector3 rootTarget = rootStartPos + off;
            // The ground lock below OWNS Y. Lerping Y here as well made the two
            // pull against each other every frame, so the body settled on a blend
            // of both targets and the planted foot never reached the floor.
            if (groundLock && ankleRestSet) rootTarget.y = transform.position.y;
            if (airborne || jumpLift > 0.005f)
            {
                // in the air: height comes from the measured rise, not the floor
                Vector3 pos = transform.position;
                pos.y = takeoffY + jumpLift;
                transform.position = pos;
                rootTarget.y = pos.y;
            }
            transform.position = Vector3.Lerp(transform.position, rootTarget,
                                              Damp(moveSmooth, frameDt));
        }

        if (driveArms)
        {
            if (alignElbowHinge || forearmRollShare > 0f) ApplyArms(p);
            else
                foreach (var s in armSegs)
                    Apply(s.bone, s.restDir, (V(p.pose[s.b]) - V(p.pose[s.a])), s.restRot);
        }

        if (driveLegs)
            foreach (var s in legSegs)
            {
                if (flatFeetWhenPlanted && (s.a == 27 || s.a == 28)) { ApplyFoot(s, p); continue; }
                Apply(s.bone, s.restDir, (V(p.pose[s.b]) - V(p.pose[s.a])), s.restRot);
            }

        if (driveHeadSpine && head != null)
        {
            Vector3 neck = (V(p.pose[11]) + V(p.pose[12])) * 0.5f;
            Apply(head, headRestDir, (V(p.pose[0]) - neck), headRest);
        }
        if (driveHeadSpine && spine != null)
        {
            Vector3 hip  = (V(p.pose[23]) + V(p.pose[24])) * 0.5f;
            Vector3 nk   = (V(p.pose[11]) + V(p.pose[12])) * 0.5f;
            Apply(spine, spineRestDir, (nk - hip), spineRest);
        }

        // after arms AND spine (the torso has to be where it ends up), before hands
        if (armBodyCollision && driveArms) ResolveArmCollisions();

        if (driveFingers)
        {
            if (palmRelativeFingers)
            {
                ApplyPalmHand(lRig, p.lhand, frameDt);
                ApplyPalmHand(rRig, p.rhand, frameDt);
            }
            else
            {
                ApplyHand(lhandSegs, p.lhand);
                ApplyHand(rhandSegs, p.rhand);
            }
        }

        // ---------------- GROUND LOCK ----------------
        // MUST be last: the limb rotations above have just moved the feet, so we
        // settle the body only after we know where they ended up. We push the
        // whole avatar up/down until the LOWEST foot sits back at standing height
        // above the floor -- so he plants instead of floating or sinking.
        if (groundLock && ankleRestSet && lFootT != null && rFootT != null && !airborne && jumpLift <= 0.005f)
        {
            float lowest  = Mathf.Min(lFootT.position.y, rFootT.position.y);
            float desired = groundY + ankleRestHeight;
            float delta   = desired - lowest;
            Vector3 pos = transform.position;
            pos.y += delta * Damp(groundSnap, frameDt);
            transform.position = pos;
        }

        // ---------------- FOOT LOCK (v0.23) ----------------
        // After everything else: a planted, still foot keeps its world position.
        // Leg-angle jitter used to swing the feet around under the hips.
        if (airborne) { lPin.on = false; rPin.on = false; lPin.w = 0f; rPin.w = 0f; }   // never pin a foot mid-jump
        else if (footLockIK && driveLegs) { FootLock(true, p); FootLock(false, p); }
    }

    [Header("Foot lock (v0.23)")]
    [Tooltip("Pin a planted, still foot to the floor with two-bone IK on the leg, so leg jitter cannot slide it.")]
    public bool footLockIK = true;
    [Tooltip("Seconds to blend the lock in and out.")]
    public float footLockBlend = 0.15f;
    [Tooltip("Release the lock if the foot would have to stretch further than this from the pin, metres (a real step).")]
    public float footLockRelease = 0.12f;

    class FootPin { public bool on; public Vector3 pos; public float w; public Vector3 prevAnkle; public bool havePrev; }
    readonly FootPin lPin = new FootPin(), rPin = new FootPin();

    void FootLock(bool left, Packet p)
    {
        Transform up = anim.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
        Transform lo = anim.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
        Transform ft = left ? lFootT : rFootT;
        if (up == null || lo == null || ft == null) return;
        FootPin pin = left ? lPin : rPin;
        int ank = left ? 27 : 28, other = left ? 28 : 27;
        Vector3 a = V(p.pose[ank]);
        bool lifted = a.y - V(p.pose[other]).y > footLiftHeight;
        float speed = pin.havePrev && frameDt > 1e-4f ? (a - pin.prevAnkle).magnitude / frameDt : 999f;
        pin.prevAnkle = a; pin.havePrev = true;
        bool planted = !lifted && speed < footStillSpeed;

        if (planted && !pin.on) { pin.on = true; pin.pos = ft.position; }
        if (!planted) pin.on = false;
        if (pin.on && (ft.position - pin.pos).magnitude > footLockRelease) pin.on = false;   // a real step
        pin.w = Mathf.MoveTowards(pin.w, pin.on ? 1f : 0f, frameDt / Mathf.Max(footLockBlend, 1e-3f));
        if (pin.w <= 0f) return;

        Quaternion footRot = ft.rotation;                         // keep the foot's own (flat) orientation
        Vector3 target = Vector3.Lerp(ft.position, pin.pos, pin.w);
        TwoBoneIK(up, lo, ft, target);
        ft.rotation = footRot;
    }

    // Analytic two-bone IK: bend at the middle joint to get the right reach,
    // in the leg's current bend plane, then swing the chain onto the target.
    static void TwoBoneIK(Transform upper, Transform lower, Transform end, Vector3 target)
    {
        Vector3 a = upper.position, b = lower.position, c = end.position;
        float lab = (b - a).magnitude, lcb = (c - b).magnitude;
        if (lab < 1e-4f || lcb < 1e-4f) return;
        float lat = Mathf.Clamp((target - a).magnitude, 0.01f, lab + lcb - 1e-3f);
        float ac_ab0 = Mathf.Acos(Mathf.Clamp(Vector3.Dot((c - a).normalized, (b - a).normalized), -1f, 1f));
        float ba_bc0 = Mathf.Acos(Mathf.Clamp(Vector3.Dot((a - b).normalized, (c - b).normalized), -1f, 1f));
        float ac_ab1 = Mathf.Acos(Mathf.Clamp((lcb * lcb - lab * lab - lat * lat) / (-2f * lab * lat), -1f, 1f));
        float ba_bc1 = Mathf.Acos(Mathf.Clamp((lat * lat - lab * lab - lcb * lcb) / (-2f * lab * lcb), -1f, 1f));
        Vector3 axis = Vector3.Cross(c - a, b - a);
        if (axis.sqrMagnitude < 1e-10f) return;                  // leg dead straight: no bend plane, leave it
        axis.Normalize();
        upper.rotation = Quaternion.AngleAxis((ac_ab1 - ac_ab0) * Mathf.Rad2Deg, axis) * upper.rotation;
        lower.rotation = Quaternion.AngleAxis((ba_bc1 - ba_bc0) * Mathf.Rad2Deg, axis) * lower.rotation;
        c = end.position; a = upper.position;
        upper.rotation = Quaternion.FromToRotation(c - a, target - a) * upper.rotation;
    }

    void ApplyHand(List<Seg> segs, LM[] hand)
    {
        if (hand == null || hand.Length < 21) return;
        foreach (var s in segs)
        {
            Vector3 dir = V(hand[s.b]) - V(hand[s.a]);
            if (!s.restSet)
            {
                // Hands are usually NOT visible at calibration (they are found
                // on only a small fraction of frames at full-body distance), so
                // restRot stayed the ZERO quaternion -- not identity -- and the
                // finger bones went NaN the moment a hand appeared. Capture this
                // segment's rest pose the first time we actually see the hand.
                if (dir.sqrMagnitude < 1e-8f) continue;
                s.restRot = s.bone.rotation;
                s.restDir = dir.normalized;
                s.restSet = true;
                continue;
            }
            Apply(s.bone, s.restDir, dir, s.restRot);
        }
    }

    // rotate `bone` so its rest direction now points along `curDir`
    void Apply(Transform bone, Vector3 restDir, Vector3 curDir, Quaternion restRot)
    {
        if (curDir.sqrMagnitude < 1e-8f) return;
        Quaternion target = Quaternion.FromToRotation(restDir, curDir.normalized) * restRot;
        bone.rotation = Quaternion.Slerp(bone.rotation, target, Damp(smooth, frameDt));
    }

    // capture the rest pose: current bone rotations + current limb directions
    void Calibrate(Packet p)
    {
        foreach (var s in Segs())
        {
            LM[] src = SourceFor(s, p);
            if (src == null || src.Length <= Math.Max(s.a, s.b)) continue;
            s.restRot = s.bone.rotation;
            s.restDir = (V(src[s.b]) - V(src[s.a])).normalized;
            s.restSet = true;
        }
        if (head != null)
        {
            headRest = head.rotation;
            Vector3 neck = (V(p.pose[11]) + V(p.pose[12])) * 0.5f;
            headRestDir = (V(p.pose[0]) - neck).normalized;
        }
        if (spine != null)
        {
            spineRest = spine.rotation;
            Vector3 hip = (V(p.pose[23]) + V(p.pose[24])) * 0.5f;
            Vector3 nk  = (V(p.pose[11]) + V(p.pose[12])) * 0.5f;
            spineRestDir = (nk - hip).normalized;
        }
        // Root reference: your position/size right now becomes the avatar's origin.
        if (p.root != null && p.root.s > 1e-5f)
        {
            restRootX = p.root.x; restRootY = p.root.y; restRootS = p.root.s;
            rootStartPos = transform.position;
            rootRestSet = true;
        }
        CaptureTorsoOffset(p);
        calibrated = true;
        Debug.Log("Calibrated. Move around!");
    }

    IEnumerable<Seg> Segs()
    {
        foreach (var s in armSegs) yield return s;
        foreach (var s in legSegs) yield return s;
        foreach (var s in lhandSegs) yield return s;
        foreach (var s in rhandSegs) yield return s;
    }

    LM[] SourceFor(Seg s, Packet p)
    {
        if (armSegs.Contains(s)) return p.pose;
        if (legSegs.Contains(s)) return p.pose;
        if (lhandSegs.Contains(s)) return p.lhand;
        if (rhandSegs.Contains(s)) return p.rhand;
        return null;
    }

    void OnGUI()
    {
        if (!showBuiltInGUI) return;        // AppUI is drawing instead
        var st = new GUIStyle(GUI.skin.label) { fontSize = 22 };
        bool flowing = (Environment.TickCount - lastRecvTicks) < 500;
        if (!flowing)
        {
            st.normal.textColor = Color.red;
            GUI.Label(new Rect(12, 10, 1100, 40),
                "NO POSE DATA on :" + port + "   -->  run  pose_sender.py  in a terminal", st);
            return;
        }
        st.normal.textColor = Color.white;
        string msg;
        if (calibAt > 0f)
            msg = "Calibrating in " + Mathf.Max(0, Mathf.CeilToInt(calibAt - Time.time)) + "  (get into T-pose, face the camera)";
        else if (!calibrated)
            msg = "Data OK. Stand in a T-POSE facing the camera, then click Calibrate";
        else
            msg = "Calibrated. Click Calibrate to redo.";
        GUI.Label(new Rect(12, 10, 1100, 40), msg, st);
        if (GUI.Button(new Rect(12, 55, 240, 46), "Calibrate (T-pose)"))
            RequestCalibration();
    }

    // The receiver lives on OnEnable/OnDisable rather than Start/OnDisable:
    // Unity does not re-run Start when a component or GameObject is re-enabled,
    // so starting the thread in Start meant one disable killed reception for the
    // rest of the Play session while the overlay wrongly blamed pose_sender.py.
    // (OnEnable runs before Start on first activation; Receive only needs `port`.)
    void OnEnable()
    {
        if (running) return;
        running = true;
        thread = new Thread(Receive) { IsBackground = true };
        thread.Start();
    }

    void OnDisable()         { Stop(); }
    void OnApplicationQuit()  { Stop(); }
    void Stop()
    {
        running = false;
        try { client?.Close(); } catch { }
        try { thread?.Join(200); } catch { }
    }
}
