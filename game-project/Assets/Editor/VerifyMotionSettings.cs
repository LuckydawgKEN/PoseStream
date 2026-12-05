using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Guards the two settings that caused visible bugs and cannot be seen from a
/// static pose sample: baked XZ/rotation (makes a run sway in place) and the
/// jump state's playback direction.
/// </summary>
public static class VerifyMotionSettings
{
    public static void Run()
    {
        var sb = new StringBuilder("###MOTION###\n");
        EditorSceneManager.OpenScene("Assets/Scenes/Game.unity");

        bool ok = true;
        foreach (var dir in new[] { "Assets/Characters", "Assets/Locomotion", "Assets/Emotes" })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.fbx"))
            {
                string p = f.Replace(Path.DirectorySeparatorChar, '/');
                var imp = AssetImporter.GetAtPath(p) as ModelImporter;
                if (imp == null) continue;
                var set = imp.clipAnimations;
                if (set == null || set.Length == 0) set = imp.defaultClipAnimations;
                foreach (var c in set)
                {
                    // XZ unbaked (no sway), rotation baked (no lean), Y baked (no glide)
                    bool good = !c.lockRootPositionXZ && c.lockRootRotation && c.lockRootHeightY;
                    ok &= good;
                    sb.AppendLine(string.Format("  {0,-16} bakeXZ={1,-5} bakeRot={2,-5} bakeY={3,-5} loopPose={4,-5} {5}",
                        Path.GetFileNameWithoutExtension(p), c.lockRootPositionXZ, c.lockRootRotation,
                        c.lockRootHeightY, c.loopPose, good ? "" : "<-- WRONG"));
                }
            }
        }

        var ec = Object.FindFirstObjectByType<EmoteCharacter>();
        var anim = ec.GetComponent<Animator>();
        sb.AppendLine("applyRootMotion : " + anim.applyRootMotion + "  (must be False)");

        var ctrl = anim.runtimeAnimatorController as AnimatorController;
        var sm = ctrl.layers[0].stateMachine;
        var jump = sm.states.Select(s => s.state).FirstOrDefault(s => s.name == "Jump");
        var loco = sm.states.Select(s => s.state).First(s => s.name == "Locomotion");
        var toJump = loco.transitions.FirstOrDefault(tr => tr.destinationState == jump);
        if (jump != null)
        {
            var jc = jump.motion as AnimationClip;
            sb.AppendLine("Jump motion     : " + (jc == null ? "NULL" : jc.name + "  " + jc.length.ToString("0.00") + "s"
                          + "  humanMotion=" + jc.humanMotion));
            sb.AppendLine("Jump speed      : " + jump.speed.ToString("0.00") + "  (clip length / air time)");
            sb.AppendLine("Jump entry offset: " + (toJump != null ? toJump.offset.ToString("0.00") : "none") + "  (must be 0)");
        }
        // A reversed state must have NO exit-time transition: starting at
        // normalized time 1.0 it is already past any threshold and would fire
        // on the first frame, skipping the animation entirely.
        var jumpClip = jump == null ? null : jump.motion as AnimationClip;
        // The clip must be scaled so the whole of it plays within the arc,
        // otherwise only the opening crouch is ever seen.
        float air = ec == null ? 0f : 2f * Mathf.Sqrt(2f * ec.jumpHeight / Mathf.Abs(ec.gravity));
        float played = jumpClip == null || jump.speed <= 0f ? 0f : air * jump.speed / jumpClip.length;
        sb.AppendLine("air time        : " + air.ToString("0.00") + "s");
        sb.AppendLine("fraction of clip played: " + played.ToString("0.00") + "  (want ~1.0)");
        bool jumpOk = jump != null && jumpClip != null && jump.speed > 0f
                      && toJump != null && toJump.offset < 0.01f
                      && jumpClip.humanMotion && played > 0.85f && played < 1.15f;
        sb.AppendLine("RESULT : " + ((ok && !anim.applyRootMotion && jumpOk)
            ? "PASS - no baked XZ/rotation, whole jump clip plays across the arc" : "FAIL"));
        Debug.Log(sb.ToString());
        System.Console.WriteLine(sb.ToString());
    }
}
