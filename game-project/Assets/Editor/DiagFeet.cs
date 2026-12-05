using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Why is the character floating, and why do the legs snap?
///
/// Both are usually clip import settings rather than code:
///   * floating  -> Root Transform Position (Y) not baked into the pose, so the
///                  clip's own root height is applied on top of the controller
///   * snapping  -> Loop Pose off, so the first and last frames of a looping
///                  cycle do not match and it jumps every loop
/// This prints the settings and the measured foot height so we fix the cause.
/// </summary>
public static class DiagFeet
{
    public static void Run()
    {
        var sb = new StringBuilder("###FEET###\n");
        EditorSceneManager.OpenScene("Assets/Scenes/Game.unity");

        var ec = Object.FindFirstObjectByType<EmoteCharacter>();
        var anim = ec.GetComponent<Animator>();
        var cc = ec.GetComponent<CharacterController>();

        sb.AppendLine("Player.y        : " + ec.transform.position.y.ToString("0.000"));
        sb.AppendLine("CC height/center: " + cc.height + " / " + cc.center
                      + "  skinWidth=" + cc.skinWidth.ToString("0.000"));
        sb.AppendLine("CC bottom (y)   : " + (ec.transform.position.y + cc.center.y - cc.height * 0.5f).ToString("0.000"));

        var smrs = ec.GetComponentsInChildren<SkinnedMeshRenderer>();
        foreach (var s in smrs)
            sb.AppendLine("mesh bounds minY: " + s.bounds.min.y.ToString("0.000") + "   (" + s.name + ")");

        var foot = anim.GetBoneTransform(HumanBodyBones.LeftFoot);
        var toe = anim.GetBoneTransform(HumanBodyBones.LeftToes);
        if (foot) sb.AppendLine("LeftFoot bone y : " + foot.position.y.ToString("0.000"));
        if (toe) sb.AppendLine("LeftToes bone y : " + toe.position.y.ToString("0.000"));

        var floor = GameObject.Find("Floor");
        if (floor) sb.AppendLine("floor top y     : " + floor.GetComponent<Renderer>().bounds.max.y.ToString("0.000"));

        // The bind pose tells us nothing about where the feet land once a clip
        // is playing -- sample each clip and measure the real gap.
        sb.AppendLine();
        sb.AppendLine("lowest foot while the clip plays (0 = on the floor):");
        AnimationMode.StartAnimationMode();
        foreach (var c in new[] { ec.idleClip, ec.walkClip, ec.runClip, ec.jumpClip })
        {
            if (c == null) continue;
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                AnimationMode.BeginSampling();
                AnimationMode.SampleAnimationClip(ec.gameObject, c, c.length * i / 8f);
                AnimationMode.EndSampling();
                var lf = anim.GetBoneTransform(HumanBodyBones.LeftToes) ?? anim.GetBoneTransform(HumanBodyBones.LeftFoot);
                var rf = anim.GetBoneTransform(HumanBodyBones.RightToes) ?? anim.GetBoneTransform(HumanBodyBones.RightFoot);
                float y = Mathf.Min(lf.position.y, rf.position.y);
                lo = Mathf.Min(lo, y); hi = Mathf.Max(hi, y);
            }
            // BakeMesh, not Renderer.bounds: bounds report the bind pose
            // regardless of what is sampled, so every clip looks identical.
            float soleLo = float.MaxValue;
            var skins = ec.GetComponentsInChildren<SkinnedMeshRenderer>();
            var baked = new Mesh();
            for (int i = 0; i < 8; i++)
            {
                AnimationMode.BeginSampling();
                AnimationMode.SampleAnimationClip(ec.gameObject, c, c.length * i / 8f);
                AnimationMode.EndSampling();
                foreach (var s in skins)
                {
                    s.BakeMesh(baked, true);
                    var mtx = s.transform.localToWorldMatrix;
                    foreach (var v in baked.vertices) soleLo = Mathf.Min(soleLo, mtx.MultiplyPoint3x4(v).y);
                }
            }
            Object.DestroyImmediate(baked);
            sb.AppendLine(string.Format("  {0,-14} toe {1,6:0.000}..{2,6:0.000}   SOLE lowest {3,6:0.000} m",
                Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(c)), lo, hi, soleLo));
        }
        AnimationMode.StopAnimationMode();

        sb.AppendLine();
        sb.AppendLine("clip import settings:");
        foreach (var dir in new[] { "Assets/Characters", "Assets/Locomotion", "Assets/Emotes" })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.fbx"))
            {
                string p = f.Replace(Path.DirectorySeparatorChar, '/');
                var imp = AssetImporter.GetAtPath(p) as ModelImporter;
                if (imp == null) continue;
                // clipAnimations holds the overrides; defaults are stale once set.
                var set = imp.clipAnimations;
                if (set == null || set.Length == 0) set = imp.defaultClipAnimations;
                foreach (var c in set)
                {
                    sb.AppendLine(string.Format(
                        "  {0,-16} loopTime={1,-5} loopPose={2,-5} bakeY={3,-5} feetY={4,-5} bakeXZ={5,-5} bakeRot={6,-5}",
                        Path.GetFileNameWithoutExtension(p),
                        c.loopTime, c.loopPose, c.lockRootHeightY, c.heightFromFeet,
                        c.lockRootPositionXZ, c.lockRootRotation));
                }
            }
        }
        Debug.Log(sb.ToString());
        System.Console.WriteLine(sb.ToString());
    }
}
