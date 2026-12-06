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

        Type T = typeof(HumanoidPoseDriver);
        Type packetT = T.GetNestedType("Packet", BindingFlags.NonPublic);
        T.GetMethod("Start", F).Invoke(drv, null);

        object lRig = T.GetField("lRig", F).GetValue(drv), rRig = T.GetField("rRig", F).GetValue(drv);
        if (lRig == null || rRig == null) { Fail("palm rigs not built (palmRelativeFingers off?)"); return; }
        var apply = T.GetMethod("ApplyPalmHand", F);
        var calibrate = T.GetMethod("Calibrate", F);

        // avatar rest-pose palm-side signs, before anything is driven
        float restL = AvatarCurl(lRig), restR = AvatarCurl(rRig);

        int n = 0, withBody = 0, hl = 0, hr = 0, nan = 0;
        double humL = 0, humR = 0, avL = 0, avR = 0;
        bool calibrated = false;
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
            apply.Invoke(drv, new object[] { lRig, lh, 1f / 30f });
            apply.Invoke(drv, new object[] { rRig, rh, 1f / 30f });
            if (lh != null && lh.Length >= 21) { hl++; humL += HumanCurl(lh); avL += AvatarCurl(lRig); }
            if (rh != null && rh.Length >= 21) { hr++; humR += HumanCurl(rh); avR += AvatarCurl(rRig); }
            if (HasNaN(lRig) || HasNaN(rRig)) nan++;
        }

        bool okL = hl == 0 || Math.Sign(humL) == Math.Sign(restL);
        bool okR = hr == 0 || Math.Sign(humR) == Math.Sign(restR);
        Debug.Log("###HANDS### packets=" + n + " body=" + withBody + " lhand=" + hl + " rhand=" + hr);
        Debug.Log($"###HANDS### avatar rest curl  L={restL:F3} R={restR:F3}");
        Debug.Log($"###HANDS### human mean curl   L={(hl > 0 ? humL / hl : 0):F3} R={(hr > 0 ? humR / hr : 0):F3}");
        Debug.Log($"###HANDS### avatar mean curl  L={(hl > 0 ? avL / hl : 0):F3} R={(hr > 0 ? avR / hr : 0):F3}");
        Debug.Log("###HANDS### NaN frames=" + nan);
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
