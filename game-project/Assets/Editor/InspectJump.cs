using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class InspectJump
{
    public static void Run()
    {
        var sb = new StringBuilder("###JUMP###\n");
        foreach (var f in Directory.GetFiles("Assets/Locomotion", "*.fbx"))
        {
            string p = f.Replace(Path.DirectorySeparatorChar, '/');
            var clip = AssetDatabase.LoadAllAssetsAtPath(p).OfType<AnimationClip>()
                                    .FirstOrDefault(c => !c.name.StartsWith("__"));
            if (clip == null) continue;
            // Does the clip move the root? If it does, playing it with
            // applyRootMotion off means the character jumps in place visually
            // while code supplies the real arc.
            var bind = AnimationUtility.GetCurveBindings(clip);
            bool rootY = bind.Any(b => b.propertyName.Contains("RootT.y"));
            sb.AppendLine(string.Format("{0,-16} {1,6:0.00}s  {2,3:0}fps  loop={3,-5}  humanMotion={4}  rootMotionY={5}",
                Path.GetFileNameWithoutExtension(p), clip.length, clip.frameRate,
                clip.isLooping, clip.humanMotion, rootY));
        }
        Debug.Log(sb.ToString());
        System.Console.WriteLine(sb.ToString());
    }
}
