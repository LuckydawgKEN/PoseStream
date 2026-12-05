using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Headless check that a captured emote really drives the game character.
///
/// The risk this catches: the clip imports, the avatar is valid, the scene
/// builds -- and the character still does not move, because the humanoid
/// retarget silently failed. Sampling the clip onto the actual character in
/// the scene and measuring bone movement is the only way to know without
/// entering play mode.
/// </summary>
public static class VerifyEmote
{
    public static void Run()
    {
        var sb = new StringBuilder("###VERIFY###\n");
        EditorSceneManager.OpenScene("Assets/Scenes/Game.unity");

        var ec = Object.FindFirstObjectByType<EmoteCharacter>();
        if (ec == null) { Debug.LogError("No EmoteCharacter in the scene"); return; }
        var anim = ec.GetComponent<Animator>();
        sb.AppendLine("character   : " + ec.gameObject.name);
        sb.AppendLine("avatar      : " + (anim.avatar ? anim.avatar.name : "NONE")
                      + "  human=" + (anim.avatar && anim.avatar.isHuman));
        sb.AppendLine("emotes      : " + ec.emotes.Count);
        sb.AppendLine("placeholder : " + (ec.emotePlaceholder ? ec.emotePlaceholder.name : "NONE"));

        if (ec.emotes.Count == 0 || ec.emotes[0].clip == null)
        { Debug.Log(sb.ToString()); System.Console.WriteLine(sb.ToString()); return; }

        var clip = ec.emotes[0].clip;
        var go = ec.gameObject;
        Transform lhand = anim.GetBoneTransform(HumanBodyBones.LeftHand);
        Transform rhand = anim.GetBoneTransform(HumanBodyBones.RightHand);
        Transform head = anim.GetBoneTransform(HumanBodyBones.Head);
        Transform hips = anim.GetBoneTransform(HumanBodyBones.Hips);
        if (lhand == null || head == null)
        { sb.AppendLine("ERROR: character has no humanoid bone transforms"); Debug.LogError(sb.ToString()); return; }

        AnimationMode.StartAnimationMode();
        var samples = new[] { 0f, clip.length * 0.25f, clip.length * 0.5f, clip.length * 0.75f, clip.length - 0.01f };
        Vector3 firstL = Vector3.zero, firstH = Vector3.zero;
        float maxHandTravel = 0f, maxHeadTravel = 0f;
        bool nan = false, upright = true;

        for (int i = 0; i < samples.Length; i++)
        {
            AnimationMode.BeginSampling();
            AnimationMode.SampleAnimationClip(go, clip, samples[i]);
            AnimationMode.EndSampling();

            Vector3 l = lhand.position, h = head.position, hp = hips.position;
            if (float.IsNaN(l.x) || float.IsNaN(h.x)) nan = true;
            if (!(h.y > hp.y)) upright = false;
            if (i == 0) { firstL = l; firstH = h; }
            maxHandTravel = Mathf.Max(maxHandTravel, (l - firstL).magnitude);
            maxHeadTravel = Mathf.Max(maxHeadTravel, (h - firstH).magnitude);
            sb.AppendLine(string.Format("  t={0,5:0.00}s  lhand=({1,6:0.00},{2,6:0.00},{3,6:0.00})  head.y={4:0.00}  hips.y={5:0.00}",
                                        samples[i], l.x, l.y, l.z, h.y, hp.y));
        }
        AnimationMode.StopAnimationMode();

        sb.AppendLine("hand travel : " + (maxHandTravel * 100f).ToString("0.0") + " cm");
        sb.AppendLine("head travel : " + (maxHeadTravel * 100f).ToString("0.0") + " cm");
        sb.AppendLine("no NaN      : " + !nan);
        sb.AppendLine("upright     : " + upright);
        bool moved = maxHandTravel > 0.02f;
        sb.AppendLine("RESULT      : " + ((moved && !nan && upright)
            ? "PASS - the capture drives the character"
            : "FAIL - character did not move as expected"));

        Debug.Log(sb.ToString());
        System.Console.WriteLine(sb.ToString());
    }
}
