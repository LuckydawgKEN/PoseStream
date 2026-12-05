using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Builds the demo scene and the animator controller from whatever is in the
/// project, so the whole game can be regenerated after dropping in a new
/// capture. Run it from the PoseStream menu, or in batchmode via Build().
///
/// The controller has exactly two states: Locomotion and Emote. Emote's clip is
/// a placeholder named EMOTE_SLOT that EmoteCharacter swaps at runtime through
/// an AnimatorOverrideController, so adding a captured emote never means
/// editing the controller.
/// </summary>
public static class BuildGameScene
{
    const string ScenePath = "Assets/Scenes/Game.unity";
    const string CtrlPath = "Assets/Scenes/CharacterController.controller";
    const string CharDir = "Assets/Characters";
    const string EmoteDir = "Assets/Emotes";
    const string LocoDir = "Assets/Locomotion";

    [MenuItem("PoseStream/Build game scene")]
    public static void Build()
    {
        var log = new StringBuilder("###BUILD###\n");
        PoseStreamPipeline.Configure();

        // ---- find the character --------------------------------------------
        string charPath = Directory.Exists(CharDir)
            ? Directory.GetFiles(CharDir, "*.fbx", SearchOption.AllDirectories).FirstOrDefault()?.Replace('\\', '/')
            : null;
        if (charPath == null) { Debug.LogError("No character FBX in " + CharDir); return; }
        var charPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(charPath);
        var charAvatar = AssetDatabase.LoadAllAssetsAtPath(charPath).OfType<Avatar>().FirstOrDefault();
        log.AppendLine("character: " + charPath + "  avatar=" + (charAvatar ? charAvatar.name : "NONE"));

        // ---- clips ----------------------------------------------------------
        var emotes = LoadClips(EmoteDir);
        var loco = LoadClips(LocoDir);
        AnimationClip idle = PickClip(loco, "idle") ?? LoadClips(CharDir).FirstOrDefault().Value;
        AnimationClip walk = PickClip(loco, "walk");
        AnimationClip run = PickClip(loco, "run") ?? PickClip(loco, "jog") ?? PickClip(loco, "sprint");
        if (walk == null) walk = run;          // only a run clip: use it for both
        log.AppendLine("emotes: " + emotes.Count + "   locomotion: " + loco.Count);
        // Every Mixamo FBX names its clip "mixamo.com", so log the source file
        // instead -- otherwise there is no way to tell what got picked.
        System.Func<AnimationClip, string> src = c =>
            c == null ? "none" : Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(c));
        log.AppendLine("  idle=" + src(idle) + "  walk=" + src(walk) + "  run=" + src(run));

        // Stock locomotion must loop; a capture is a performance and must not.
        SetLoop(idle, true);
        SetLoop(walk, true);
        SetLoop(run, true);
        foreach (var kv in emotes) SetLoop(kv.Value, false);

        // ---- controller ------------------------------------------------------
        AnimationClip placeholder = emotes.Values.FirstOrDefault();
        var ctrl = BuildController(idle, walk, run, placeholder);
        log.AppendLine("controller: " + AssetDatabase.GetAssetPath(ctrl));

        // ---- scene -----------------------------------------------------------
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        var lightGo = new GameObject("Sun");
        var light = lightGo.AddComponent<Light>();
        light.type = LightType.Directional; light.intensity = 1.3f; light.shadows = LightShadows.Soft;
        light.color = new Color(1f, 0.97f, 0.92f);
        lightGo.transform.rotation = Quaternion.Euler(48f, -35f, 0f);

        var camGo = new GameObject("Main Camera");
        var cam = camGo.AddComponent<Camera>();
        camGo.AddComponent<AudioListener>();
        camGo.tag = "MainCamera";
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.075f, 0.090f, 0.120f);
        cam.fieldOfView = 55f;

        // A dark stage with a grid floor, matching the capture app, so the two
        // halves of the project read as one piece of work.
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = cam.backgroundColor;
        RenderSettings.fogStartDistance = 12f;
        RenderSettings.fogEndDistance = 45f;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.22f, 0.25f, 0.32f);
        RenderSettings.ambientEquatorColor = new Color(0.14f, 0.16f, 0.2f);
        RenderSettings.ambientGroundColor = new Color(0.06f, 0.07f, 0.09f);

        var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
        floor.name = "Floor";
        floor.transform.localScale = new Vector3(6, 1, 6);
        var mat = new Material(Shader.Find("Standard"));
        mat.color = new Color(0.17f, 0.19f, 0.24f);
        mat.SetFloat("_Glossiness", 0.15f);
        mat.mainTexture = GridTexture();
        mat.mainTextureScale = new Vector2(30, 30);
        AssetDatabase.CreateAsset(mat, "Assets/Scenes/Floor.mat");
        floor.GetComponent<Renderer>().sharedMaterial = mat;

        var actor = (GameObject)PrefabUtility.InstantiatePrefab(charPrefab);
        actor.name = "Player";
        actor.transform.position = Vector3.zero;
        var anim = actor.GetComponent<Animator>() ?? actor.AddComponent<Animator>();
        anim.avatar = charAvatar;
        anim.applyRootMotion = false;      // movement is driven by code, not the clip
        anim.runtimeAnimatorController = ctrl;

        var cc = actor.AddComponent<CharacterController>();
        cc.height = 1.7f; cc.radius = 0.28f; cc.center = new Vector3(0, 0.85f, 0);

        var ec = actor.AddComponent<EmoteCharacter>();
        ec.idleClip = idle; ec.walkClip = walk; ec.runClip = run; ec.cameraRig = camGo.transform;
        ec.emotePlaceholder = placeholder;
        ec.emotes = new List<EmoteCharacter.Emote>();
        var keys = new[] { KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3, KeyCode.Alpha4,
                           KeyCode.Alpha5, KeyCode.Alpha6, KeyCode.Alpha7, KeyCode.Alpha8 };
        int i = 0;
        foreach (var kv in emotes)
        {
            if (i >= keys.Length) break;
            ec.emotes.Add(new EmoteCharacter.Emote { name = kv.Key, clip = kv.Value, key = keys[i] });
            log.AppendLine("  emote " + (i + 1) + ": " + kv.Key + "  " + kv.Value.length.ToString("0.0") + "s");
            i++;
        }

        var hud = new GameObject("HUD").AddComponent<GameHud>();
        hud.character = ec;

        Directory.CreateDirectory("Assets/Scenes");
        EditorSceneManager.SaveScene(scene, ScenePath);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        log.AppendLine("scene: " + ScenePath);
        log.AppendLine("emotes wired: " + ec.emotes.Count);
        Debug.Log(log.ToString());
        System.Console.WriteLine(log.ToString());
    }

    static Dictionary<string, AnimationClip> LoadClips(string dir)
    {
        var map = new Dictionary<string, AnimationClip>();
        if (!Directory.Exists(dir)) return map;
        foreach (var f in Directory.GetFiles(dir, "*.fbx", SearchOption.AllDirectories))
        {
            string p = f.Replace('\\', '/');
            var clip = AssetDatabase.LoadAllAssetsAtPath(p).OfType<AnimationClip>()
                                    .FirstOrDefault(c => !c.name.StartsWith("__"));
            if (clip != null) map[Path.GetFileNameWithoutExtension(p)] = clip;
        }
        return map;
    }

    /// <summary>
    /// Shortest matching filename wins, so "Walking" is chosen over
    /// "Start Walking" and "Stop Walking" -- those are transition clips, not
    /// the loop a blend tree needs.
    /// </summary>
    static AnimationClip PickClip(Dictionary<string, AnimationClip> map, string contains)
    {
        AnimationClip best = null;
        int bestLen = int.MaxValue;
        foreach (var kv in map)
        {
            string k = kv.Key.ToLowerInvariant();
            if (!k.Contains(contains)) continue;
            if (k.StartsWith("start") || k.StartsWith("stop")) continue;
            if (k.Length < bestLen) { best = kv.Value; bestLen = k.Length; }
        }
        return best;
    }

    static void SetLoop(AnimationClip clip, bool loop)
    {
        if (clip == null) return;
        string path = AssetDatabase.GetAssetPath(clip);
        var imp = AssetImporter.GetAtPath(path) as ModelImporter;
        if (imp == null) return;
        var anims = imp.defaultClipAnimations;
        if (anims == null || anims.Length == 0) return;
        bool changed = false;
        for (int i = 0; i < anims.Length; i++)
            if (anims[i].loopTime != loop) { anims[i].loopTime = loop; changed = true; }
        if (changed) { imp.clipAnimations = anims; imp.SaveAndReimport(); }
    }

    static AnimatorController BuildController(AnimationClip idle, AnimationClip walk, AnimationClip run, AnimationClip emoteSample)
    {
        Directory.CreateDirectory("Assets/Scenes");
        if (File.Exists(CtrlPath)) AssetDatabase.DeleteAsset(CtrlPath);
        var ctrl = AnimatorController.CreateAnimatorControllerAtPath(CtrlPath);
        ctrl.AddParameter("Speed", AnimatorControllerParameterType.Float);
        ctrl.AddParameter("Emote", AnimatorControllerParameterType.Trigger);

        var sm = ctrl.layers[0].stateMachine;

        var loco = sm.AddState("Locomotion");
        if (idle != null && (walk != null || run != null))
        {
            // 1D blend tree keyed to Speed: 0 idle, 0.5 walk, 1 run. The
            // character script sets Speed to half while walking and full while
            // running, so Shift moves the blend rather than just the velocity.
            var tree = new BlendTree { name = "Loco", blendType = BlendTreeType.Simple1D, blendParameter = "Speed" };
            AssetDatabase.AddObjectToAsset(tree, ctrl);
            tree.AddChild(idle, 0f);
            if (walk != null) tree.AddChild(walk, 0.5f);
            if (run != null) tree.AddChild(run, 1f);
            loco.motion = tree;
        }
        else
        {
            loco.motion = idle;      // nothing to blend with yet
        }

        var emote = sm.AddState("Emote");
        emote.motion = emoteSample;  // placeholder; overridden at runtime
        sm.defaultState = loco;

        var toEmote = loco.AddTransition(emote);
        toEmote.AddCondition(AnimatorConditionMode.If, 0, "Emote");
        toEmote.hasExitTime = false;
        toEmote.duration = 0.12f;

        var back = emote.AddTransition(loco);
        back.hasExitTime = true;
        back.exitTime = 0.92f;       // blend out before the capture's last frame
        back.duration = 0.18f;

        EditorUtility.SetDirty(ctrl);
        AssetDatabase.SaveAssets();
        return ctrl;
    }

    static Texture2D GridTexture()
    {
        const int n = 128;
        var t = new Texture2D(n, n);
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                bool line = x < 4 || y < 4;
                px[y * n + x] = line ? new Color32(150, 160, 180, 255) : new Color32(70, 76, 92, 255);
            }
        t.SetPixels32(px); t.Apply();
        AssetDatabase.CreateAsset(t, "Assets/Scenes/Grid.asset");
        return t;
    }
}
