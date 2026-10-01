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
    [Tooltip("Hold the avatar in a clean T-pose until you calibrate (so a T-pose calibration lines up), then release into mirroring the moment calibration completes.")]
    public bool forceTPoseOnStart = true;
    [Range(1f, 30f)] public float smooth = 18f;
    [Tooltip("How much to trust the noisy single-camera depth axis for arms. 0 = ignore depth (arms track the screen plane only, most stable), 1 = full 3D.")]
    [Range(0f, 1f)] public float armDepthWeight = 0.3f;
    [Tooltip("If MediaPipe's confidence for an arm joint is below this, HOLD that segment instead of moving to a low-confidence (often out-of-frame) guess.")]
    [Range(0f, 1f)] public float armMinVisibility = 0.5f;
    [Tooltip("Seconds after pressing C before it captures (time to get into T-pose)")]
    public float calibrateCountdown = 3f;
    float calibAt = 0f;

    // ---- JSON shapes (match pose_sender payload) ----
    [Serializable] class LM  { public float x, y, z, v; }
    [Serializable] class Vec { public float x, y, z; }
    [Serializable] class Packet { public long t; public LM[] pose; public Vec neck; public LM[] lhand; public LM[] rhand; }

    // ---- networking (own thread; blocking Receive never freezes Unity) ----
    UdpClient client; Thread thread; volatile bool running;
    readonly object gate = new object(); Packet latest; bool hasData;
    volatile int lastRecvTicks = -100000;   // for detecting whether data is flowing NOW

    Animator anim;
    bool calibrated;

    // MediaPipe world coords -> Unity (Y is down in MediaPipe, so flip it)
    static Vector3 V(LM l)  => new Vector3(l.x, -l.y, l.z);
    static Vector3 V(Vec l) => new Vector3(l.x, -l.y, l.z);
    // Hand world landmarks use the opposite depth (Z) convention, which makes
    // fingers curl the wrong way (backward, over the back of the hand). Flip Z
    // for hands so the curl folds toward the palm.
    static Vector3 Vh(LM l) => new Vector3(l.x, -l.y, -l.z);

    // A driven segment: a bone that should point along (pB - pA).
    class Seg { public Transform bone; public int a, b; public Quaternion restRot; public Vector3 restDir; }
    readonly List<Seg> armSegs   = new List<Seg>();
    readonly List<Seg> lhandSegs = new List<Seg>();
    readonly List<Seg> rhandSegs = new List<Seg>();

    // head + spine are driven from computed midpoints, handled specially
    Transform head, spine;
    Quaternion headRest, spineRest;
    Vector3 headRestDir, spineRestDir;

    void Start()
    {
        anim  = GetComponent<Animator>();
        head  = anim.GetBoneTransform(HumanBodyBones.Head);
        spine = anim.GetBoneTransform(HumanBodyBones.Spine);

        if (driveArms)
        {
            AddSeg(armSegs, HumanBodyBones.LeftUpperArm,  11, 13);
            AddSeg(armSegs, HumanBodyBones.LeftLowerArm,  13, 15);
            AddSeg(armSegs, HumanBodyBones.RightUpperArm, 12, 14);
            AddSeg(armSegs, HumanBodyBones.RightLowerArm, 14, 16);
        }
        if (driveFingers) BuildFingers();

        running = true;
        thread = new Thread(Receive) { IsBackground = true };
        thread.Start();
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
            // session (very common in the Editor) doesn't block us. We bind to
            // LOOPBACK (127.0.0.1) specifically, not IPAddress.Any: pose_sender
            // sends to 127.0.0.1, and Windows delivers a loopback packet to the
            // MOST-SPECIFIC matching socket -- so a leaked 0.0.0.0 socket from a
            // previous session can no longer shadow (steal) our packets.
            client = new UdpClient();
            client.ExclusiveAddressUse = false;
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
            // Time out the blocking Receive every 500ms so that when Stop() sets
            // running=false, this thread wakes, sees it, and exits cleanly --
            // releasing the socket instead of leaking it for the next session.
            client.Client.ReceiveTimeout = 500;
            Debug.Log("PoseDriver: bound & listening on UDP 127.0.0.1:" + port);
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (running)
            {
                try
                {
                    byte[] data = client.Receive(ref any);
                    var p = JsonUtility.FromJson<Packet>(System.Text.Encoding.UTF8.GetString(data));
                    if (p != null) { lock (gate) { latest = p; hasData = true; } lastRecvTicks = Environment.TickCount; }
                }
                catch (SocketException) { /* recv timeout -> loop back and re-check running */ }
            }
        }
        catch (Exception e) { if (running) Debug.LogWarning("PoseDriver: " + e.Message); }
    }

    // -------------------------------------------------- per-frame apply
    // MUST be LateUpdate, not Update: a Humanoid Animator re-applies its pose
    // between Update() and LateUpdate(), so driving bones in Update() gets partly
    // overwritten (looks like the arms' range of motion is clamped). Running here,
    // after the Animator, makes our rotations final.
    void LateUpdate()
    {
        Packet p; lock (gate) { p = latest; }
        bool flowing = (Environment.TickCount - lastRecvTicks) < 500;
        if (!flowing || p == null || p.pose == null || p.pose.Length < 33) { calibAt = 0f; return; }

        if (calibAt > 0f && Time.time >= calibAt) { Calibrate(p); calibAt = 0f; }
        if (!calibrated)
        {
            // Hold a clean T-pose to calibrate against. Runs every frame (in
            // LateUpdate, after the Animator) so it actually holds, and stops the
            // instant `calibrated` becomes true -> mirroring takes over.
            if (forceTPoseOnStart) ForceTPose();
            return;
        }

        if (driveArms)
            foreach (var s in armSegs)
            {
                // Low confidence usually means the joint left the frame; MediaPipe
                // then guesses (badly, often "arm hanging down"). Hold instead.
                if (p.pose[s.a].v < armMinVisibility || p.pose[s.b].v < armMinVisibility) continue;
                Apply(s.bone, s.restDir, DampZ(V(p.pose[s.b]) - V(p.pose[s.a])), s.restRot);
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

        if (driveFingers)
        {
            ApplyHand(lhandSegs, p.lhand);
            ApplyHand(rhandSegs, p.rhand);
        }
    }

    void ApplyHand(List<Seg> segs, LM[] hand)
    {
        if (hand == null || hand.Length < 21) return;
        foreach (var s in segs)
            Apply(s.bone, s.restDir, (Vh(hand[s.b]) - Vh(hand[s.a])), s.restRot);
    }

    // The single-camera depth (Z) estimate is very noisy, so we shrink it for the
    // arms -> they track the reliable screen plane (up/down/left-right) and ignore
    // the flaky forward/back axis. armDepthWeight=1 restores full 3D.
    Vector3 DampZ(Vector3 v) { v.z *= armDepthWeight; return v; }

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
            bool isHand = lhandSegs.Contains(s) || rhandSegs.Contains(s);
            Vector3 dir = isHand ? (Vh(src[s.b]) - Vh(src[s.a]))     // hands: flipped-Z frame
                                 : (V(src[s.b]) - V(src[s.a]));
            if (armSegs.Contains(s)) dir = DampZ(dir);   // match the damping used when driving
            s.restDir = dir.normalized;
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
        calibrated = true;
        Debug.Log("Calibrated. Move around!");
    }

    IEnumerable<Seg> Segs()
    {
        foreach (var s in armSegs) yield return s;
        foreach (var s in lhandSegs) yield return s;
        foreach (var s in rhandSegs) yield return s;
    }

    LM[] SourceFor(Seg s, Packet p)
    {
        if (armSegs.Contains(s)) return p.pose;
        if (lhandSegs.Contains(s)) return p.lhand;
        if (rhandSegs.Contains(s)) return p.rhand;
        return null;
    }

    void OnGUI()
    {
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
            calibAt = Time.time + calibrateCountdown;
    }

    // Aim the arm bones horizontally into a clean T-pose. Idempotent, so it's
    // safe to call every frame while waiting to calibrate.
    void ForceTPose()
    {
        var lua = anim.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        var lla = anim.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        var lh  = anim.GetBoneTransform(HumanBodyBones.LeftHand);
        var rua = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
        var rla = anim.GetBoneTransform(HumanBodyBones.RightLowerArm);
        var rh  = anim.GetBoneTransform(HumanBodyBones.RightHand);
        if (lua == null || lla == null || rua == null || rla == null) return;
        Vector3 axis = lua.position - rua.position; axis.y = 0f; axis.Normalize();  // horizontal, toward left
        AimBone(lua, lla, axis);
        if (lh != null) AimBone(lla, lh, axis);
        AimBone(rua, rla, -axis);
        if (rh != null) AimBone(rla, rh, -axis);
    }

    void AimBone(Transform b, Transform child, Vector3 dir)
    {
        Vector3 cur = (child.position - b.position).normalized;
        if (cur.sqrMagnitude > 1e-8f) b.rotation = Quaternion.FromToRotation(cur, dir) * b.rotation;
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
