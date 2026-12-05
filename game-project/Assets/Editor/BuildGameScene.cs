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

    /// <summary>Half-width of the playable area, in metres.</summary>
    const float ArenaHalf = 12f;

    // Must match EmoteCharacter's defaults: the jump clip is time-scaled to the
    // arc these produce, so if one changes the other has to follow.
    const float JumpHeight = 1.1f;
    const float JumpGravity = 18f;

    /// <summary>Play the jump clip backwards. See the Jump state below.</summary>
    const bool ReverseJump = false;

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
        AnimationClip jump = PickClip(loco, "jump");
        if (walk == null) walk = run;          // only a run clip: use it for both
        log.AppendLine("emotes: " + emotes.Count + "   locomotion: " + loco.Count);
        // Every Mixamo FBX names its clip "mixamo.com", so log the source file
        // instead -- otherwise there is no way to tell what got picked.
        System.Func<AnimationClip, string> src = c =>
            c == null ? "none" : Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(c));
        log.AppendLine("  idle=" + src(idle) + "  walk=" + src(walk) + "  run=" + src(run)
                       + "  jump=" + src(jump));

        // Stock locomotion must loop; a capture is a performance and must not.
        // Configure EVERY clip in the folders, not only the ones wired up:
        // an unconfigured spare (Start Walking, Stop Walking) is a trap for
        // whoever wires it next, and costs nothing to set now.
        ConfigureClip(idle, true);
        ConfigureClip(walk, true);
        ConfigureClip(run, true);
        ConfigureClip(jump, false);   // a looping jump would never land
        foreach (var kv in loco)
        {
            var c = kv.Value;
            if (c == idle || c == walk || c == run || c == jump) continue;
            // Spares are transition clips (start/stop); they are one-shots.
            ConfigureClip(c, false);
        }
        foreach (var kv in emotes) ConfigureClip(kv.Value, false);

        // ---- controller ------------------------------------------------------
        AnimationClip placeholder = emotes.Values.FirstOrDefault();
        var ctrl = BuildController(idle, walk, run, jump, placeholder);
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
        // A Unity plane is 10 m across at scale 1, so this matches the arena.
        floor.transform.localScale = new Vector3(ArenaHalf * 2f / 10f, 1, ArenaHalf * 2f / 10f);
        var mat = new Material(Shader.Find("Standard"));
        mat.color = new Color(0.17f, 0.19f, 0.24f);
        mat.SetFloat("_Glossiness", 0.15f);
        mat.mainTexture = GridTexture();
        mat.mainTextureScale = new Vector2(30, 30);
        AssetDatabase.CreateAsset(mat, "Assets/Scenes/Floor.mat");
        floor.GetComponent<Renderer>().sharedMaterial = mat;

        BuildBarriers(ArenaHalf);

        var actor = (GameObject)PrefabUtility.InstantiatePrefab(charPrefab);
        actor.name = "Player";
        actor.transform.position = Vector3.zero;
        var anim = actor.GetComponent<Animator>() ?? actor.AddComponent<Animator>();
        anim.avatar = charAvatar;
        anim.applyRootMotion = false;      // movement is driven by code, not the clip
        anim.runtimeAnimatorController = ctrl;

        var cc = actor.AddComponent<CharacterController>();
        cc.height = 1.7f; cc.radius = 0.28f; cc.center = new Vector3(0, 0.85f, 0);
        // Unity's default 0.08 skin width leaves a visible gap under the feet.
        // 10% of the radius is the documented guidance and is small enough not to see.
        cc.skinWidth = 0.028f;
        cc.stepOffset = 0.3f;

        var ec = actor.AddComponent<EmoteCharacter>();
        ec.idleClip = idle; ec.walkClip = walk; ec.runClip = run; ec.jumpClip = jump;
        ec.cameraRig = camGo.transform;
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

        actor.AddComponent<JumpSelfTest>();   // inert without -selftest

        PlantFeet(actor, cc, idle);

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

    /// <summary>
    /// Import settings every clip needs here, and why.
    ///
    ///   loopPose           a looping cycle whose first and last frames differ
    ///                      snaps once per loop -- this is the leg snap
    ///   lockRootHeightY    without it the clip's own root height is applied on
    ///                      top of the character controller, so the character
    ///                      floats; "based upon feet" plants it on the floor
    ///   lockRootPositionXZ movement is driven by code, so the clip must not
    ///                      also translate the character
    ///   lockRootRotation   likewise for turning
    ///
    /// Reads clipAnimations and falls back to defaultClipAnimations: once an
    /// override exists, the defaults are no longer what the importer applies.
    /// </summary>
    static void ConfigureClip(AnimationClip clip, bool loop)
    {
        if (clip == null) return;
        string path = AssetDatabase.GetAssetPath(clip);
        var imp = AssetImporter.GetAtPath(path) as ModelImporter;
        if (imp == null) return;

        var anims = imp.clipAnimations;
        if (anims == null || anims.Length == 0) anims = imp.defaultClipAnimations;
        if (anims == null || anims.Length == 0) return;

        for (int i = 0; i < anims.Length; i++)
        {
            anims[i].loopTime = loop;
            anims[i].loopPose = loop;

            // Horizontal travel must stay AS root motion: applyRootMotion is
            // off, so Unity discards it and the body plays in place. Baking XZ
            // into the pose instead makes the body oscillate around its centre
            // of mass every stride -- that was the run swaying left and right.
            anims[i].lockRootPositionXZ = false;

            // Rotation is the opposite: it must be BAKED. Left as root motion
            // it is discarded along with the travel, and whatever orientation
            // the clip was authored with stays in the pose -- the character
            // then walks leaning. Based Upon Body Orientation squares it up.
            anims[i].lockRootRotation = true;
            anims[i].keepOriginalOrientation = false;

            // Height is the exception: bake it, or the vertical bob of a walk
            // is discarded with the rest of the root motion and the character
            // glides. Based Upon Original keeps the authored height, so the
            // feet stay where the animator put them.
            anims[i].lockRootHeightY = true;
            anims[i].keepOriginalPositionY = true;
            anims[i].heightFromFeet = false;
        }
        imp.clipAnimations = anims;
        imp.SaveAndReimport();
    }

    static AnimatorController BuildController(AnimationClip idle, AnimationClip walk, AnimationClip run, AnimationClip jump, AnimationClip emoteSample)
    {
        Directory.CreateDirectory("Assets/Scenes");
        if (File.Exists(CtrlPath)) AssetDatabase.DeleteAsset(CtrlPath);
        var ctrl = AnimatorController.CreateAnimatorControllerAtPath(CtrlPath);
        ctrl.AddParameter("Speed", AnimatorControllerParameterType.Float);
        ctrl.AddParameter("Emote", AnimatorControllerParameterType.Trigger);
        ctrl.AddParameter("Jump", AnimatorControllerParameterType.Trigger);
        ctrl.AddParameter("Airborne", AnimatorControllerParameterType.Bool);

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

        if (jump != null)
        {
            // The jump clip is 2.60s; the arc it has to cover is about 0.70s.
            // Left at speed 1 only the first ~30% ever plays -- the crouch and
            // launch, running while the character is already in the air, which
            // is what made it look reversed. Scaling the clip to the measured
            // air time plays the whole thing (crouch, launch, air, land) across
            // the arc, in step with it.
            //
            // ReverseJump exists because reversal was the first thing tried; it
            // is off because, once the clip is scaled, forward is the direction
            // that matches the arc. Flip it to compare.
            var jumpState = sm.AddState("Jump");
            var jumpMotion = ReverseJump ? (ClipTools.MakeReversed(jump) ?? jump) : jump;
            jumpState.motion = jumpMotion;

            float airTime = 2f * Mathf.Sqrt(2f * JumpHeight / JumpGravity);
            jumpState.speed = Mathf.Clamp(jumpMotion.length / Mathf.Max(airTime, 0.05f), 0.1f, 8f);

            var toJump = loco.AddTransition(jumpState);
            toJump.AddCondition(AnimatorConditionMode.If, 0, "Jump");
            toJump.hasExitTime = false;
            toJump.duration = 0.06f;      // snappy: a slow blend reads as lag

            // Leave on Airborne going false rather than on exit time, so a
            // short hop does not keep playing the clip's landing after the
            // character is already standing.
            var land = jumpState.AddTransition(loco);
            land.AddCondition(AnimatorConditionMode.IfNot, 0, "Airborne");
            land.hasExitTime = false;
            land.duration = 0.15f;

            // No exit-time fallback here. The clip runs BACKWARDS from
            // normalized time 1.0, so any hasExitTime transition is already
            // past its threshold on the first frame and fires instantly --
            // which looked like the jump animation had been removed. Landing
            // is driven by the Airborne bool, which the character script
            // clears the moment the controller touches the ground.
        }

        EditorUtility.SetDirty(ctrl);
        AssetDatabase.SaveAssets();
        return ctrl;
    }

    /// <summary>
    /// Walls round the arena so the character cannot walk off the stage.
    ///
    /// Each side is a short visible wall with a much taller invisible collider
    /// above it: the wall reads as a boundary without blocking the view of the
    /// character, and the tall collider stops a jump clearing it (the jump
    /// peaks at about 1.1 m, so a 1.2 m wall alone would be escapable).
    /// </summary>
    static void BuildBarriers(float half)
    {
        var root = new GameObject("Barriers");
        var mat = new Material(Shader.Find("Standard"));
        mat.color = new Color(0.12f, 0.15f, 0.21f);
        mat.SetFloat("_Glossiness", 0.35f);
        AssetDatabase.CreateAsset(mat, "Assets/Scenes/Barrier.mat");

        const float visibleHeight = 1.0f;
        const float thickness = 0.4f;
        const float blockHeight = 6f;      // invisible part, too tall to jump

        var sides = new[]
        {
            new { pos = new Vector3(0, 0, half), size = new Vector3(half * 2f + thickness, 1f, thickness) },
            new { pos = new Vector3(0, 0, -half), size = new Vector3(half * 2f + thickness, 1f, thickness) },
            new { pos = new Vector3(half, 0, 0), size = new Vector3(thickness, 1f, half * 2f + thickness) },
            new { pos = new Vector3(-half, 0, 0), size = new Vector3(thickness, 1f, half * 2f + thickness) },
        };

        int i = 0;
        foreach (var s in sides)
        {
            var side = new GameObject("Barrier" + (++i));
            side.transform.SetParent(root.transform);
            side.transform.position = s.pos;

            // The collider: tall, invisible, covers the whole wall.
            var box = side.AddComponent<BoxCollider>();
            box.size = new Vector3(s.size.x, blockHeight, s.size.z);
            box.center = new Vector3(0, blockHeight * 0.5f, 0);

            // The visible part: a short wall at the bottom.
            var vis = GameObject.CreatePrimitive(PrimitiveType.Cube);
            vis.name = "Visible";
            Object.DestroyImmediate(vis.GetComponent<BoxCollider>());  // the parent has it
            vis.transform.SetParent(side.transform, false);
            vis.transform.localScale = new Vector3(s.size.x, visibleHeight, s.size.z);
            vis.transform.localPosition = new Vector3(0, visibleHeight * 0.5f, 0);
            vis.GetComponent<Renderer>().sharedMaterial = mat;
        }
    }

    /// <summary>
    /// Puts the soles on the floor.
    ///
    /// Two things lift a character off the ground and neither is obvious:
    /// CharacterController rests its capsule skinWidth above the surface, and
    /// a clip's idle pose rarely puts the feet exactly at the rig's origin.
    /// Rather than guess a magic number, sample the idle clip, measure the
    /// lowest rendered vertex, and move the capsule by exactly that much.
    ///
    /// The measurement must come from BakeMesh. SkinnedMeshRenderer.bounds
    /// reports the bind pose no matter what pose is sampled, which silently
    /// returns the same number for every clip -- it measures the model, not
    /// the pose. And it has to be the sole of the shoe, not the toe joint,
    /// because the sole is what you see hovering.
    /// </summary>
    static void PlantFeet(GameObject actor, CharacterController cc, AnimationClip idle)
    {
        if (idle == null) return;
        var skins = actor.GetComponentsInChildren<SkinnedMeshRenderer>();
        if (skins.Length == 0) return;

        float sole = float.MaxValue;
        var baked = new Mesh();
        AnimationMode.StartAnimationMode();
        for (int i = 0; i < 6; i++)
        {
            AnimationMode.BeginSampling();
            AnimationMode.SampleAnimationClip(actor, idle, idle.length * i / 6f);
            AnimationMode.EndSampling();
            foreach (var s in skins)
            {
                s.BakeMesh(baked, true);
                var m = s.transform.localToWorldMatrix;
                foreach (var v in baked.vertices)
                    sole = Mathf.Min(sole, m.MultiplyPoint3x4(v).y);
            }
        }
        AnimationMode.StopAnimationMode();
        Object.DestroyImmediate(baked);

        float offset = sole - actor.transform.position.y;   // + hovering, - sunk
        cc.center = new Vector3(cc.center.x, cc.height * 0.5f + cc.skinWidth + offset, cc.center.z);
        Debug.Log("PlantFeet: sole sits " + (offset * 100f).ToString("0.0")
                  + " cm above the origin at idle; capsule centre y = " + cc.center.y.ToString("0.000"));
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
