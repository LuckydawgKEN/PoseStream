using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Headless check of the palm-relative finger retargeting (v0.21).
///
///   Unity.exe -batchmode -quit -projectPath unity-project -executeMethod VerifyHands.Run
///             -packets C:\path\packets.jsonl
///
/// Replays packets recorded from pose_sender (one JSON packet per line) through
/// HumanoidPoseDriver's real code paths, and checks the thing that can silently
/// go wrong: the PALM SIDE. Human and avatar palm bases are built by the same
/// recipe, but if one hand's data is mirrored relative to the avatar, "towards
/// the palm" becomes "towards the back of the hand" and every finger bends
/// backwards while nothing reports an error.
///
///   human  : mean signed curl of the fingers toward the human palm normal
///   avatar : same, for the avatar's relaxed rest pose
/// Fingers curl toward the palm in both, so the two signs must agree.
/// </summary>
public static class VerifyHands
{
    const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Run()
    {
        string path = Arg("-packets");
        if (path == null || !File.Exists(path)) { Fail("pass -packets <file.jsonl>"); return; }

        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        HumanoidPoseDriver drv = null;
        foreach (var d in UnityEngine.Object.FindObjectsByType<HumanoidPoseDriver>(FindObjectsInactive.Exclude))
            if (d.isActiveAndEnabled) { drv = d; break; }
        if (drv == null) { Fail("no active HumanoidPoseDriver in SampleScene"); return; }

        string renderDir = Arg("-render");
        if (renderDir != null)
        {
            // headless renders: real shaders, not the cyan async placeholder, and
            // re-skin the mesh on every render (no player-loop frames advance here)
            EditorSettings.asyncShaderCompilation = false;
            foreach (var smr in drv.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                smr.forceMatrixRecalculationPerRender = true;
        }
        string variant = Arg("-variant");
        if (variant == "torso") drv.wristUseTorsoOffset = true;
        if (variant == "notorso") drv.wristUseTorsoOffset = false;
        if (variant == "nowrist") drv.driveWrist = false;
        var renderAt = new System.Collections.Generic.HashSet<int>();
        foreach (var t in (Arg("-frames") ?? "").Split(',')) if (int.TryParse(t, out int fi)) renderAt.Add(fi);
        Type T = typeof(HumanoidPoseDriver);
        Type packetT = T.GetNestedType("Packet", BindingFlags.NonPublic);
        T.GetMethod("Start", F).Invoke(drv, null);

        object lRig = T.GetField("lRig", F).GetValue(drv), rRig = T.GetField("rRig", F).GetValue(drv);
        if (lRig == null || rRig == null) { Fail("palm rigs not built (palmRelativeFingers off?)"); return; }
        var apply = T.GetMethod("ApplyPalmHand", F);
        var calibrate = T.GetMethod("Calibrate", F);
        if (Arg("-smooth") != null) { Smoothness(drv, T, packetT, path, lRig, rRig, apply, calibrate); return; }
        if (Arg("-replay") != null) { Replay(drv, T, packetT, path, calibrate, renderDir, renderAt, Arg("-replay")); return; }

        // avatar rest-pose palm-side signs, before anything is driven
        float restL = AvatarCurl(lRig), restR = AvatarCurl(rRig);

        int n = 0, withBody = 0, hl = 0, hr = 0, nan = 0;
        double humL = 0, humR = 0, avL = 0, avR = 0;
        bool calibrated = false;
        var armSegs = (System.Collections.IList)T.GetField("armSegs", F).GetValue(drv);
        var wristAngles = new System.Collections.Generic.List<float>();
        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            object p = JsonUtility.FromJson(line, packetT);
            n++;
            var pose = (Array)packetT.GetField("pose").GetValue(p);
            var lh = (Array)packetT.GetField("lhand").GetValue(p);
            var rh = (Array)packetT.GetField("rhand").GetValue(p);
            if (pose != null && pose.Length >= 33)
            {
                withBody++;
                if (!calibrated) { calibrate.Invoke(drv, new[] { p }); calibrated = true; }
            }
            if (!calibrated) continue;
            // drive the arms exactly as Update() does (without smoothing), so the
            // wrist is judged against a forearm that is where yours is
            if (pose != null && pose.Length >= 33)
                foreach (var sg in armSegs)
                {
                    var st = sg.GetType();
                    var bone = (Transform)st.GetField("bone").GetValue(sg);
                    int a = (int)st.GetField("a").GetValue(sg), b = (int)st.GetField("b").GetValue(sg);
                    Vector3 cur = V(pose.GetValue(b)) - V(pose.GetValue(a));
                    if (cur.sqrMagnitude < 1e-8f) continue;
                    bone.rotation = Quaternion.FromToRotation((Vector3)st.GetField("restDir").GetValue(sg), cur.normalized)
                                    * (Quaternion)st.GetField("restRot").GetValue(sg);
                }
            // apply several times so the per-frame smoothing settles on the target
            for (int rep = 0; rep < 6; rep++)
            {
                apply.Invoke(drv, new object[] { lRig, lh, 1f / 30f });
                apply.Invoke(drv, new object[] { rRig, rh, 1f / 30f });
            }
            Probe(drv, lRig, lh); Probe(drv, rRig, rh);
            if (lh != null && lh.Length >= 21) wristAngles.Add(WristBend(lRig));
            if (rh != null && rh.Length >= 21) wristAngles.Add(WristBend(rRig));
            apply.Invoke(drv, new object[] { lRig, lh, 1f / 30f });
            apply.Invoke(drv, new object[] { rRig, rh, 1f / 30f });
            if (lh != null && lh.Length >= 21) { hl++; humL += HumanCurl(lh); avL += AvatarCurl(lRig); }
            if (rh != null && rh.Length >= 21) { hr++; humR += HumanCurl(rh); avR += AvatarCurl(rRig); }
            if (HasNaN(lRig) || HasNaN(rRig)) nan++;
            if (renderDir != null && renderAt.Contains(n - 1)) Render(drv, renderDir, n - 1, variant ?? "default");
        }

        bool okL = hl == 0 || Math.Sign(humL) == Math.Sign(restL);
        bool okR = hr == 0 || Math.Sign(humR) == Math.Sign(restR);
        Debug.Log("###HANDS### packets=" + n + " body=" + withBody + " lhand=" + hl + " rhand=" + hr);
        Debug.Log($"###HANDS### avatar rest curl  L={restL:F3} R={restR:F3}");
        Debug.Log($"###HANDS### human mean curl   L={(hl > 0 ? humL / hl : 0):F3} R={(hr > 0 ? humR / hr : 0):F3}");
        Debug.Log($"###HANDS### avatar mean curl  L={(hl > 0 ? avL / hl : 0):F3} R={(hr > 0 ? avR / hr : 0):F3}");
        Debug.Log("###HANDS### NaN frames=" + nan);
        string[] vn = { "identity", "rot180x", "rot180y", "rot180z", "noTorso" };
        for (int v = 0; v < vn.Length; v++)
        {
            probe[v].Sort();
            if (probe[v].Count > 0)
                Debug.Log($"###HANDS### probe {vn[v],-9} unclamped wrist bend median={probe[v][probe[v].Count / 2]:F1} p90={probe[v][(int)(probe[v].Count * 0.9f)]:F1}");
        }
        Debug.Log("###HANDS### split identity: ROLL " + Med(twistI) + " | BEND " + Med(swingI));
        Debug.Log("###HANDS### split noTorso : ROLL " + Med(twistN) + " | BEND " + Med(swingN));
        if (wristAngles.Count > 0)
        {
            wristAngles.Sort();
            float maxA = (float)T.GetField("maxWristAngle").GetValue(drv);
            int pinned = wristAngles.FindAll(x => x > maxA - 1f).Count;
            Debug.Log($"###HANDS### wrist bend deg: median={wristAngles[wristAngles.Count / 2]:F1} " +
                      $"p90={wristAngles[(int)(wristAngles.Count * 0.9f)]:F1} at-limit={100f * pinned / wristAngles.Count:F1}%");
        }
        Debug.Log("###HANDS### palm side L=" + (okL ? "OK" : "FLIPPED") + " R=" + (okR ? "OK" : "FLIPPED"));
        Debug.Log("###HANDS### RESULT " + (okL && okR && nan == 0 && hl + hr > 0 ? "PASS" : "FAIL"));
    }

    static readonly int[][] Tips = { new[] { 5, 8 }, new[] { 9, 12 }, new[] { 13, 16 }, new[] { 17, 20 } };

    static Vector3 V(object lm)
    {
        var t = lm.GetType();
        return new Vector3((float)t.GetField("x").GetValue(lm), -(float)t.GetField("y").GetValue(lm),
                           (float)t.GetField("z").GetValue(lm));
    }

    // mean over the four fingers of dot(dir(MCP->tip), palm normal); >0 = curled toward +normal
    static float HumanCurl(Array h)
    {
        Vector3 fwd = V(h.GetValue(9)) - V(h.GetValue(0));
        Vector3 n = Vector3.Cross(fwd, V(h.GetValue(5)) - V(h.GetValue(17))).normalized;
        float s = 0;
        foreach (var t in Tips) s += Vector3.Dot((V(h.GetValue(t[1])) - V(h.GetValue(t[0]))).normalized, n);
        return s / 4f;
    }

    static float AvatarCurl(object rig)
    {
        var rt = rig.GetType();
        var hand = (Transform)rt.GetField("hand").GetValue(rig);
        var basis = (Quaternion)rt.GetField("basisLocal").GetValue(rig);
        Vector3 n = hand.rotation * (basis * Vector3.up);
        var segs = (System.Collections.IList)rt.GetField("segs").GetValue(rig);
        float s = 0; int c = 0;
        // segs are 3 per finger in order thumb,index,middle,ring,little; skip the thumb
        for (int i = 3; i + 2 < segs.Count; i += 3)
        {
            var prox = (Transform)segs[i].GetType().GetField("bone").GetValue(segs[i]);
            var dist = (Transform)segs[i + 2].GetType().GetField("bone").GetValue(segs[i + 2]);
            Vector3 tip = dist.childCount > 0 ? dist.GetChild(0).position : dist.position;
            s += Vector3.Dot((tip - prox.position).normalized, n); c++;
        }
        return c > 0 ? s / c : 0f;
    }

    static readonly System.Collections.Generic.List<float> twistI = new System.Collections.Generic.List<float>(),
        swingI = new System.Collections.Generic.List<float>(), twistN = new System.Collections.Generic.List<float>(),
        swingN = new System.Collections.Generic.List<float>();
    static string Med(System.Collections.Generic.List<float> l) { l.Sort(); return l.Count == 0 ? "-" : $"median={l[l.Count / 2]:F1} p90={l[(int)(l.Count * 0.9f)]:F1}"; }
    static readonly System.Collections.Generic.List<float>[] probe =
        { new System.Collections.Generic.List<float>(), new System.Collections.Generic.List<float>(),
          new System.Collections.Generic.List<float>(), new System.Collections.Generic.List<float>(),
          new System.Collections.Generic.List<float>() };

    // Unclamped wrist target under several candidate frame corrections.
    static void Probe(HumanoidPoseDriver drv, object rig, Array h)
    {
        if (h == null || h.Length < 21) return;
        var rt = rig.GetType();
        var hand = (Transform)rt.GetField("hand").GetValue(rig);
        var basis = (Quaternion)rt.GetField("basisLocal").GetValue(rig);
        var rest = (Quaternion)rt.GetField("handRestLocal").GetValue(rig);
        var off = (Quaternion)typeof(HumanoidPoseDriver).GetField("torsoOffset", F).GetValue(drv);
        Vector3 fwd = V(h.GetValue(9)) - V(h.GetValue(0)), across = V(h.GetValue(5)) - V(h.GetValue(17));
        Quaternion bh = Quaternion.LookRotation(fwd.normalized, Vector3.Cross(fwd, across).normalized);
        Quaternion[] R = { Quaternion.identity, Quaternion.Euler(180, 0, 0), Quaternion.Euler(0, 180, 0), Quaternion.Euler(0, 0, 180), Quaternion.identity };
        Quaternion parent = hand.parent.rotation;
        for (int v = 0; v < R.Length; v++)
        {
            Quaternion o = v == 4 ? Quaternion.identity : off;
            Quaternion tw = Quaternion.Inverse(o) * (R[v] * bh) * Quaternion.Inverse(basis);
            probe[v].Add(Quaternion.Angle(rest, Quaternion.Inverse(parent) * tw));
            if (v == 0 || v == 4)
            {
                // split the change (in the forearm's space) into roll about the forearm and bend
                Quaternion d = (Quaternion.Inverse(parent) * tw) * Quaternion.Inverse(rest);
                Vector3 axis = (Quaternion.Inverse(parent) * (hand.position - hand.parent.position)).normalized;
                Vector3 vv = new Vector3(d.x, d.y, d.z);
                Vector3 pr = Vector3.Dot(vv, axis) * axis;
                Quaternion twist = new Quaternion(pr.x, pr.y, pr.z, d.w);
                float m = Mathf.Sqrt(twist.x * twist.x + twist.y * twist.y + twist.z * twist.z + twist.w * twist.w);
                twist = m > 1e-6f ? new Quaternion(twist.x / m, twist.y / m, twist.z / m, twist.w / m) : Quaternion.identity;
                Quaternion swing = d * Quaternion.Inverse(twist);
                (v == 0 ? twistI : twistN).Add(Quaternion.Angle(Quaternion.identity, twist));
                (v == 0 ? swingI : swingN).Add(Quaternion.Angle(Quaternion.identity, swing));
            }
        }
    }

    static void Render(HumanoidPoseDriver drv, string dir, int idx, string tag)
    {
        Directory.CreateDirectory(dir);
        var anim = drv.GetComponent<Animator>();
        Transform chest = anim.GetBoneTransform(HumanBodyBones.UpperChest) ?? anim.GetBoneTransform(HumanBodyBones.Chest);
        Camera main = Camera.main;
        Vector3 toCam = main.transform.position - chest.position; toCam.y = 0; toCam.Normalize();
        var go = new GameObject("VerifyCam");
        var cam = go.AddComponent<Camera>();
        cam.CopyFrom(main);
        var shots = new[] { (dist: 3.2f, h: -0.25f, name: "full"), (dist: 1.25f, h: 0.0f, name: "hands") };
        foreach (var sh in shots)
        {
            Vector3 target = chest.position + Vector3.up * sh.h;
            go.transform.position = target + toCam * sh.dist + Vector3.up * 0.05f;
            go.transform.LookAt(target);
            cam.fieldOfView = 40f;
            var rt = new RenderTexture(640, 640, 24);
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(640, 640, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 640, 640), 0, 0); tex.Apply();
            File.WriteAllBytes(Path.Combine(dir, $"{tag}_{idx:D4}_{sh.name}.png"), tex.EncodeToPNG());
            RenderTexture.active = null; cam.targetTexture = null;
            UnityEngine.Object.DestroyImmediate(rt); UnityEngine.Object.DestroyImmediate(tex);
        }
        UnityEngine.Object.DestroyImmediate(go);
    }

    // Real-time replay (one packet per 1/30 s frame, one apply each) measuring how
    // far the wrist turns per frame: the "snap" shows up as big single-frame steps.
    static void Smoothness(HumanoidPoseDriver drv, Type T, Type packetT, string path,
                           object lRig, object rRig, MethodInfo apply, MethodInfo calibrate)
    {
        if (Arg("-smooth") == "old")
        {   // reproduce v0.21.0's first build: no blend-in, fast smoothing, no speed cap
            drv.handBlendIn = 0.0001f; drv.handBlendOut = 0.0001f; drv.wristSmooth = 14f; drv.maxWristSpeed = 1e6f;
            drv.holdHandWhileRaised = false;
        }
        if (Arg("-smooth") == "v0211") drv.holdHandWhileRaised = false;   // the build the user tested
        var armSegs = (System.Collections.IList)T.GetField("armSegs", F).GetValue(drv);
        Transform lh = (Transform)lRig.GetType().GetField("hand").GetValue(lRig);
        Transform rh = (Transform)rRig.GetType().GetField("hand").GetValue(rRig);
        var steps = new System.Collections.Generic.List<float>();
        var rollL = new System.Collections.Generic.List<float>();
        int raisedFrames = 0, limp = 0;
        var tgtStep = new System.Collections.Generic.List<float>();
        Quaternion prevT = Quaternion.identity;
        Quaternion pl = lh.localRotation, pr = rh.localRotation;
        bool cal = false;
        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            object p = JsonUtility.FromJson(line, packetT);
            var pose = (Array)packetT.GetField("pose").GetValue(p);
            if (!cal) { if (pose != null && pose.Length >= 33) { calibrate.Invoke(drv, new[] { p }); cal = true; } else continue; }
            if (pose != null && pose.Length >= 33)
                foreach (var sg in armSegs)
                {
                    var st = sg.GetType();
                    var bone = (Transform)st.GetField("bone").GetValue(sg);
                    Vector3 cur = V(pose.GetValue((int)st.GetField("b").GetValue(sg))) - V(pose.GetValue((int)st.GetField("a").GetValue(sg)));
                    if (cur.sqrMagnitude < 1e-8f) continue;
                    bone.rotation = Quaternion.FromToRotation((Vector3)st.GetField("restDir").GetValue(sg), cur.normalized)
                                    * (Quaternion)st.GetField("restRot").GetValue(sg);
                }
            apply.Invoke(drv, new object[] { lRig, packetT.GetField("lhand").GetValue(p), 1f / 30f });
            apply.Invoke(drv, new object[] { rRig, packetT.GetField("rhand").GetValue(p), 1f / 30f });
            steps.Add(Quaternion.Angle(pl, lh.localRotation)); steps.Add(Quaternion.Angle(pr, rh.localRotation));
            foreach (var rig in new[] { lRig, rRig })
            {
                var hnd = (Transform)rig.GetType().GetField("hand").GetValue(rig);
                Vector3 fa = (hnd.position - hnd.parent.position).normalized;
                bool raised = Vector3.Dot(fa, Vector3.down) <= 0.6f;
                float wgt = (float)rig.GetType().GetField("weight").GetValue(rig);
                bool everSeen = (float)rig.GetType().GetField("lastSeen").GetValue(rig) > -100f;
                if (raised && everSeen) { raisedFrames++; if (wgt < 0.5f) limp++; }
            }
            var rt = lRig.GetType();
            rollL.Add((float)rt.GetField("rollDeg").GetValue(lRig));
            var wt = (Quaternion)rt.GetField("wristTarget").GetValue(lRig);
            tgtStep.Add(Quaternion.Angle(prevT, wt)); prevT = wt;
            pl = lh.localRotation; pr = rh.localRotation;
        }
        var sb = new System.Text.StringBuilder();
        for (int i = 40; i < Math.Min(rollL.Count, 160); i++) sb.Append($"{i}:{rollL[i]:F0}/{tgtStep[i]:F0} ");
        Debug.Log("###SMOOTH### L roll/targetStep " + sb);
        // direction reversals of the target roll between consecutive frames (noise flips, motion doesn't)
        int rev = 0, mv = 0;
        for (int i = 2; i < rollL.Count; i++)
        {
            float d1 = rollL[i - 1] - rollL[i - 2], d2 = rollL[i] - rollL[i - 1];
            if (Mathf.Abs(d1) > 3 && Mathf.Abs(d2) > 3) { mv++; if (Mathf.Sign(d1) != Mathf.Sign(d2)) rev++; }
        }
        Debug.Log($"###SMOOTH### roll moves>3deg twice in a row={mv} of which reversals={rev}");
        float travel = 0; foreach (var x in steps) travel += x;
        Debug.Log($"###SMOOTH### mode={Arg("-smooth")} raised-arm frames={raisedFrames} limp (faded to idle while raised)={limp} ({(raisedFrames > 0 ? 100f * limp / raisedFrames : 0):F1}%) total wrist travel={travel:F0} deg");
        steps.Sort();
        int n = steps.Count;
        Debug.Log($"###SMOOTH### mode={Arg("-smooth")} wrist deg/frame: p50={steps[n / 2]:F2} p95={steps[(int)(n * .95f)]:F2} " +
                  $"p99={steps[(int)(n * .99f)]:F2} max={steps[n - 1]:F1} frames>10deg={steps.FindAll(x => x > 10).Count} frames>15deg={steps.FindAll(x => x > 15).Count}");
    }

    // Full real-time replay through the driver's own per-frame code (ApplyPacket):
    // arms, spine, feet, collision, hands, root motion, ground lock.
    //   -set name=value,name=value   toggles public driver fields for A/B runs
    static void Replay(HumanoidPoseDriver drv, Type T, Type packetT, string path, MethodInfo calibrate,
                       string renderDir, System.Collections.Generic.HashSet<int> renderAt, string tag)
    {
        foreach (var kv in (Arg("-set") ?? "").Split(','))
        {
            var parts = kv.Split('=');
            if (parts.Length != 2) continue;
            var f = T.GetField(parts[0]);
            if (f == null) { Debug.LogError("###REPLAY### no field " + parts[0]); continue; }
            f.SetValue(drv, Convert.ChangeType(parts[1], f.FieldType, System.Globalization.CultureInfo.InvariantCulture));
        }
        var applyPacket = T.GetMethod("ApplyPacket", F);
        var anim = drv.GetComponent<Animator>();
        Transform hips = anim.GetBoneTransform(HumanBodyBones.Hips);
        Transform chest = anim.GetBoneTransform(HumanBodyBones.UpperChest) ?? anim.GetBoneTransform(HumanBodyBones.Chest);
        Transform lu = anim.GetBoneTransform(HumanBodyBones.LeftUpperArm), ru = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
        var joints = new[] { anim.GetBoneTransform(HumanBodyBones.LeftLowerArm), anim.GetBoneTransform(HumanBodyBones.RightLowerArm),
                             anim.GetBoneTransform(HumanBodyBones.LeftHand), anim.GetBoneTransform(HumanBodyBones.RightHand) };
        Transform lf = anim.GetBoneTransform(HumanBodyBones.LeftFoot), rf = anim.GetBoneTransform(HumanBodyBones.RightFoot);
        float sw = Vector3.Distance(lu.position, ru.position);
        float rx = drv.torsoHalfWidth * sw, rzF = drv.torsoHalfDepth * sw, rzB = drv.torsoBackDepth * sw;
        Camera cam0 = Camera.main;
        Quaternion lfRest = Quaternion.identity, rfRest = Quaternion.identity;
        int n = 0, inside = 0, frames = 0;
        var footTilt = new System.Collections.Generic.List<float>();
        var elbowTwist = new System.Collections.Generic.List<float>();
        int airFrames = 0; float maxLift = 0f, y0 = drv.transform.position.y; var liftTrace = new System.Text.StringBuilder();
        float slide = 0f; int slideFrames = 0; Vector3 plf = Vector3.zero, prf = Vector3.zero; bool havePrevFeet = false;
        var wristRoll = new System.Collections.Generic.List<float>();
        var hingeL = T.GetField("lHinge", F).GetValue(drv); var hingeR = T.GetField("rHinge", F).GetValue(drv);
        Transform luA = anim.GetBoneTransform(HumanBodyBones.LeftUpperArm), llA = anim.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        Transform ruA = anim.GetBoneTransform(HumanBodyBones.RightUpperArm), rlA = anim.GetBoneTransform(HumanBodyBones.RightLowerArm);
        object lRigR = T.GetField("lRig", F).GetValue(drv), rRigR = T.GetField("rRig", F).GetValue(drv);
        bool cal = false;
        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            object p = JsonUtility.FromJson(line, packetT);
            var pose = (Array)packetT.GetField("pose").GetValue(p);
            if (pose == null || pose.Length < 33) { n++; continue; }
            if (!cal) { calibrate.Invoke(drv, new[] { p }); cal = true; lfRest = lf.rotation; rfRest = rf.rotation; }
            applyPacket.Invoke(drv, new object[] { p, 1f / 30f });
            frames++;
            if (drv.IsAirborne) airFrames++;
            float lift = drv.transform.position.y - y0;
            if (frames > 30) maxLift = Mathf.Max(maxLift, lift);
            if (n >= 95 && n <= 130) liftTrace.Append($"{n}:{100 * lift:F0}{(drv.IsAirborne ? "*" : "")} ");
            // same elliptical torso test the driver uses (no clearance): is anything still inside?
            Vector3 b = hips.position, t = chest.position, up = (t - b).normalized;
            Vector3 lat = Vector3.ProjectOnPlane(lu.position - ru.position, up).normalized, fw = Vector3.Cross(lat, up);
            if (cam0 != null && Vector3.Dot(fw, cam0.transform.position - t) < 0f) fw = -fw;
            var pts = new System.Collections.Generic.List<Vector3>();
            foreach (var j in joints) pts.Add(j.position);
            for (int k = 1; k <= 3; k++) { pts.Add(Vector3.Lerp(joints[0].position, joints[2].position, k * .25f)); pts.Add(Vector3.Lerp(joints[1].position, joints[3].position, k * .25f)); }
            foreach (var jp in pts)
            {
                float h = Vector3.Dot(jp - b, up);
                if (h < 0 || h > Vector3.Dot(t - b, up)) continue;
                Vector3 c = b + up * h; float x = Vector3.Dot(jp - c, lat), z = Vector3.Dot(jp - c, fw);
                float rz = z >= 0 ? rzF : rzB;
                if ((x * x) / (rx * rx) + (z * z) / (rz * rz) < 0.81f) { inside++; break; }   // >10% deep
            }
            // elbow twist: a clean hinge has the upper-arm and forearm hinge axes equal
            foreach (var hz in new[] { (hingeL, luA, llA, 11, 13, 15), (hingeR, ruA, rlA, 12, 14, 16) })
            {
                if (hz.Item1 == null) break;
                var ht = hz.Item1.GetType();
                if (!(bool)ht.GetField("ok").GetValue(hz.Item1)) continue;
                Vector3 uu = V(pose.GetValue(hz.Item5)) - V(pose.GetValue(hz.Item4)), ll = V(pose.GetValue(hz.Item6)) - V(pose.GetValue(hz.Item5));
                if (Vector3.Angle(uu, ll) < 35f) continue;            // only meaningful with the elbow bent
                Vector3 a1 = hz.Item2.rotation * (Vector3)ht.GetField("upperHinge").GetValue(hz.Item1);
                Vector3 a2 = hz.Item3.rotation * (Vector3)ht.GetField("lowerHinge").GetValue(hz.Item1);
                elbowTwist.Add(Vector3.Angle(a1, a2));
            }
            foreach (var rg in new[] { lRigR, rRigR })
                if (rg != null && (float)rg.GetType().GetField("weight").GetValue(rg) > 0.9f)
                    wristRoll.Add(Mathf.Abs((float)rg.GetType().GetField("rollDeg").GetValue(rg)));
            // foot sliding: horizontal motion of the avatar's feet while both are planted
            {
                Vector3 lp = lf.position, rp = rf.position;
                float ly = V(pose.GetValue(27)).y, ry = V(pose.GetValue(28)).y;
                if (havePrevFeet && Mathf.Abs(ly - ry) < 0.05f)
                {
                    Vector3 a1 = lp - plf, a2 = rp - prf; a1.y = 0; a2.y = 0;
                    slide += (a1.magnitude + a2.magnitude) * 0.5f; slideFrames++;
                }
                plf = lp; prf = rp; havePrevFeet = true;
            }
            float la = V(pose.GetValue(27)).y, ra = V(pose.GetValue(28)).y;
            if (Mathf.Abs(la - ra) < 0.05f) { footTilt.Add(Quaternion.Angle(lf.rotation, lfRest)); footTilt.Add(Quaternion.Angle(rf.rotation, rfRest)); }
            if (renderDir != null && renderAt.Contains(n)) Render(drv, renderDir, n, tag);
            n++;
        }
        footTilt.Sort(); elbowTwist.Sort(); wristRoll.Sort();
        Func<System.Collections.Generic.List<float>, string> md = l => l.Count == 0 ? "-" : $"median={l[l.Count / 2]:F1} p90={l[(int)(l.Count * .9f)]:F1} (n={l.Count})";
        Debug.Log($"###REPLAY### {tag}: elbow twist deg {md(elbowTwist)} | hand-bone roll deg {md(wristRoll)}");
        Debug.Log($"###REPLAY### {tag}: airborne frames={airFrames} max body lift={100 * maxLift:F1} cm | lift cm (frame:cm, *=airborne) {liftTrace}");
        Debug.Log($"###REPLAY### {tag}: planted-foot slide = {(slideFrames > 0 ? 1000f * slide / slideFrames : 0):F1} mm/frame over {slideFrames} frames (total {100f * slide:F0} cm)");
        Debug.Log($"###REPLAY### {tag}: frames={frames} arm-in-torso frames={inside} ({100f * inside / Math.Max(frames, 1):F1}%) " +
                  $"planted-foot tilt from standing deg: median={(footTilt.Count > 0 ? footTilt[footTilt.Count / 2] : 0):F1} p90={(footTilt.Count > 0 ? footTilt[(int)(footTilt.Count * .9f)] : 0):F1}");
    }

    static float WristBend(object rig)
    {
        var rt = rig.GetType();
        var hand = (Transform)rt.GetField("hand").GetValue(rig);
        return Quaternion.Angle((Quaternion)rt.GetField("handRestLocal").GetValue(rig), hand.localRotation);
    }

    static bool HasNaN(object rig)
    {
        var segs = (System.Collections.IList)rig.GetType().GetField("segs").GetValue(rig);
        foreach (var sg in segs)
        {
            var q = ((Transform)sg.GetType().GetField("bone").GetValue(sg)).rotation;
            if (float.IsNaN(q.x) || float.IsNaN(q.y) || float.IsNaN(q.z) || float.IsNaN(q.w)) return true;
        }
        return false;
    }

    static string Arg(string name)
    {
        var a = Environment.GetCommandLineArgs();
        for (int i = 0; i < a.Length - 1; i++) if (a[i] == name) return a[i + 1];
        return null;
    }

    static void Fail(string why) { Debug.LogError("###HANDS### RESULT FAIL - " + why); }
}
