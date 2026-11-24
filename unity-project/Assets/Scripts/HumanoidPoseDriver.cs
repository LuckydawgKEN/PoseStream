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
    [Serializable] class Root { public float x, y, s; }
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
        if (driveFingers) BuildFingers();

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
            Vector3 rootTarget = rootStartPos + off;
            // The ground lock below OWNS Y. Lerping Y here as well made the two
            // pull against each other every frame, so the body settled on a blend
            // of both targets and the planted foot never reached the floor.
            if (groundLock && ankleRestSet) rootTarget.y = transform.position.y;
            transform.position = Vector3.Lerp(transform.position, rootTarget,
                                              Time.deltaTime * moveSmooth);
        }

        if (driveArms)
            foreach (var s in armSegs)
                Apply(s.bone, s.restDir, (V(p.pose[s.b]) - V(p.pose[s.a])), s.restRot);

        if (driveLegs)
            foreach (var s in legSegs)
                Apply(s.bone, s.restDir, (V(p.pose[s.b]) - V(p.pose[s.a])), s.restRot);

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

        if (driveFingers)
        {
            ApplyHand(lhandSegs, p.lhand);
            ApplyHand(rhandSegs, p.rhand);
        }

        // ---------------- GROUND LOCK ----------------
        // MUST be last: the limb rotations above have just moved the feet, so we
        // settle the body only after we know where they ended up. We push the
        // whole avatar up/down until the LOWEST foot sits back at standing height
        // above the floor -- so he plants instead of floating or sinking.
        if (groundLock && ankleRestSet && lFootT != null && rFootT != null)
        {
            float lowest  = Mathf.Min(lFootT.position.y, rFootT.position.y);
            float desired = groundY + ankleRestHeight;
            float delta   = desired - lowest;
            Vector3 pos = transform.position;
            pos.y += delta * Mathf.Clamp01(Time.deltaTime * groundSnap);
            transform.position = pos;
        }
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
        bone.rotation = Quaternion.Slerp(bone.rotation, target, Time.deltaTime * smooth);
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
