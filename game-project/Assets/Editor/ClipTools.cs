using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Makes a genuinely time-reversed copy of an animation clip.
///
/// WHY NOT JUST SET THE STATE'S SPEED TO -1
///   That was tried. A self-test on the running build showed the state's
///   normalizedTime starting at 1.026 and counting UP, so the negative speed
///   was not applied and the clip sat clamped past its end on a single frame
///   -- which looks exactly like "the jump animation is missing".
///
///   Reversing the keyframes instead produces an ordinary forward clip, so
///   nothing downstream has to know it was ever reversed: no negative speed,
///   no entry offset, and exit-time transitions work normally again.
/// </summary>
public static class ClipTools
{
    const string OutDir = "Assets/Generated";

    public static AnimationClip MakeReversed(AnimationClip src)
    {
        if (src == null) return null;

        Directory.CreateDirectory(OutDir);
        string outPath = OutDir + "/" + SafeName(src) + "_Reversed.anim";

        var dst = new AnimationClip { frameRate = src.frameRate, legacy = false };
        float len = src.length;

        foreach (var binding in AnimationUtility.GetCurveBindings(src))
        {
            var curve = AnimationUtility.GetEditorCurve(src, binding);
            if (curve == null) continue;

            var keys = curve.keys;
            var flipped = new Keyframe[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                var k = keys[keys.Length - 1 - i];
                // Mirroring time also mirrors the slope, so the tangents swap
                // and change sign -- otherwise the curve kinks at every key.
                flipped[i] = new Keyframe(len - k.time, k.value, -k.outTangent, -k.inTangent)
                {
                    inWeight = k.outWeight,
                    outWeight = k.inWeight,
                    weightedMode = k.weightedMode,
                };
            }
            AnimationUtility.SetEditorCurve(dst, binding, new AnimationCurve(flipped));
        }

        // Carry the humanoid settings across, otherwise the copy imports as a
        // generic clip and will not retarget.
        var srcSettings = AnimationUtility.GetAnimationClipSettings(src);
        srcSettings.loopTime = false;
        AnimationUtility.SetAnimationClipSettings(dst, srcSettings);

        AssetDatabase.DeleteAsset(outPath);
        AssetDatabase.CreateAsset(dst, outPath);
        AssetDatabase.SaveAssets();
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(outPath);
    }

    static string SafeName(AnimationClip c)
    {
        // Every Mixamo clip is called "mixamo.com", so name the copy after the
        // file it came from or they all collide.
        string path = AssetDatabase.GetAssetPath(c);
        string name = string.IsNullOrEmpty(path) ? c.name : Path.GetFileNameWithoutExtension(path);
        return name.Replace(" ", "");
    }
}
