using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Checks the locomotion blend tree is wired the way the character script
/// expects: idle at 0, walk at 0.5, run at 1, each from a different file.
/// Mixamo names every clip "mixamo.com", so a mis-pick is invisible in the
/// Inspector -- this compares the source assets instead.
/// </summary>
public static class VerifyLocomotion
{
    public static void Run()
    {
        var sb = new StringBuilder("###LOCO###\n");
        EditorSceneManager.OpenScene("Assets/Scenes/Game.unity");

        var ec = Object.FindFirstObjectByType<EmoteCharacter>();
        var ctrl = ec.GetComponent<Animator>().runtimeAnimatorController as AnimatorController;
        string Src(AnimationClip c) => c == null ? "none"
            : Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(c));

        sb.AppendLine("idle : " + Src(ec.idleClip));
        sb.AppendLine("walk : " + Src(ec.walkClip));
        sb.AppendLine("run  : " + Src(ec.runClip));
        sb.AppendLine("CanRun / holdToRun : " + ec.CanRun + " / " + ec.holdToRun);
        sb.AppendLine("walkSpeed / runSpeed : " + ec.walkSpeed + " / " + ec.runSpeed);

        var tree = ctrl.layers[0].stateMachine.states
            .Select(s => s.state).FirstOrDefault(s => s.name == "Locomotion")?.motion as BlendTree;
        if (tree == null) { sb.AppendLine("FAIL: Locomotion is not a blend tree"); Log(sb); return; }

        sb.AppendLine("blend parameter : " + tree.blendParameter);
        foreach (var ch in tree.children)
            sb.AppendLine(string.Format("  threshold {0:0.00}  {1}  loop={2}",
                ch.threshold, Src(ch.motion as AnimationClip),
                (ch.motion as AnimationClip)?.isLooping));

        var files = tree.children.Select(c => Src(c.motion as AnimationClip)).ToList();
        bool distinct = files.Distinct().Count() == files.Count;
        bool three = tree.children.Length == 3;
        bool thresholds = three
            && Mathf.Approximately(tree.children[0].threshold, 0f)
            && Mathf.Approximately(tree.children[1].threshold, 0.5f)
            && Mathf.Approximately(tree.children[2].threshold, 1f);
        bool looping = tree.children.All(c => (c.motion as AnimationClip)?.isLooping == true);

        sb.AppendLine("three clips      : " + three);
        sb.AppendLine("distinct sources : " + distinct);
        sb.AppendLine("thresholds 0/.5/1: " + thresholds);
        sb.AppendLine("all looping      : " + looping);
        sb.AppendLine("RESULT : " + ((three && distinct && thresholds && looping && ec.CanRun)
            ? "PASS - Shift will blend idle -> walk -> run" : "FAIL"));
        Log(sb);
    }

    static void Log(StringBuilder sb) { Debug.Log(sb.ToString()); System.Console.WriteLine(sb.ToString()); }
}
