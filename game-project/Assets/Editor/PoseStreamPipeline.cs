using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Import-side half of the PoseStream pipeline.
///
///     PoseStream app -> take.bvh -> Blender (bvh_to_fbx.py) -> take.fbx -> HERE
///
/// Every captured FBX is configured as a HUMANOID rig. That is the whole trick:
/// Unity builds an Avatar from the Mixamo bone names, and a humanoid clip plays
/// on any other humanoid character regardless of proportions. So a performance
/// captured on one body drives the game's character with no retargeting work of
/// our own -- which is also why the Blender step does not attempt to retarget.
///
/// Characters keep their mesh; emote files are animation only, so the clip can
/// be dropped onto whichever character the game is using.
/// </summary>
public static class PoseStreamPipeline
{
    const string CharacterDir = "Assets/Characters";
    const string EmoteDir = "Assets/Emotes";
    const string LocomotionDir = "Assets/Locomotion";

    [MenuItem("PoseStream/Configure imported rigs")]
    public static void Configure()
    {
        var log = new StringBuilder();
        int n = 0;
        foreach (var path in AllFbx())
        {
            bool isCharacter = path.StartsWith(CharacterDir, StringComparison.OrdinalIgnoreCase);
            if (ConfigureOne(path, isCharacter, log)) n++;
        }
        AssetDatabase.Refresh();
        log.AppendLine("configured " + n + " file(s)");
        Debug.Log(log.ToString());
    }

    static IEnumerable<string> AllFbx()
    {
        foreach (var dir in new[] { CharacterDir, EmoteDir, LocomotionDir })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.fbx", SearchOption.AllDirectories))
                yield return f.Replace('\\', '/');
        }
    }

    static bool ConfigureOne(string path, bool isCharacter, StringBuilder log)
    {
        var imp = AssetImporter.GetAtPath(path) as ModelImporter;
        if (imp == null) { log.AppendLine("no importer: " + path); return false; }

        bool changed = false;
        if (imp.animationType != ModelImporterAnimationType.Human)
        {
            imp.animationType = ModelImporterAnimationType.Human;
            imp.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            changed = true;
        }
        // An emote carries motion only: the game already has the character, and
        // importing a second copy of the mesh for every emote would be waste.
        bool wantMesh = isCharacter;
        if (imp.importAnimation != true) { imp.importAnimation = true; changed = true; }
        var wantedMesh = wantMesh ? ModelImporterMeshCompression.Off : ModelImporterMeshCompression.Off;
        if (!wantMesh && imp.importVisibility) { imp.importVisibility = false; changed = true; }

        // Captures are already at the rate they were exported at; resampling
        // would only blur them.
        if (imp.resampleCurves) { imp.resampleCurves = false; changed = true; }

        if (changed) imp.SaveAndReimport();

        // Mixamo skins carry their textures packed inside the FBX, and Unity
        // leaves the materials blank until they are extracted to real files.
        // Extracting next to the model (Textures/<model>/) lets the importer's
        // name search find them, so swapping the character needs no manual
        // material work.
        if (isCharacter) ExtractTextures(path, imp, log);
        log.AppendLine((changed ? "set  " : "ok   ") + path);
        return true;
    }

    static void ExtractTextures(string path, ModelImporter imp, StringBuilder log)
    {
        string dir = Path.GetDirectoryName(path).Replace(Path.DirectorySeparatorChar, '/') + "/Textures/"
                     + Path.GetFileNameWithoutExtension(path);
        if (Directory.Exists(dir) && Directory.GetFiles(dir).Length > 0) return;   // done before
        Directory.CreateDirectory(dir);
        if (!imp.ExtractTextures(dir)) { log.AppendLine("     no packed textures in " + path); return; }
        AssetDatabase.Refresh();
        imp.materialLocation = ModelImporterMaterialLocation.InPrefab;
        imp.materialSearch = ModelImporterMaterialSearch.Everywhere;
        imp.SaveAndReimport();
        log.AppendLine("     textures extracted to " + dir);
    }

    /// <summary>Batchmode entry: configure, then report what Unity made of each file.</summary>
    public static void Verify()
    {
        Configure();
        var report = new StringBuilder();
        report.AppendLine("###REPORT###");
        foreach (var path in AllFbx())
        {
            var imp = (ModelImporter)AssetImporter.GetAtPath(path);
            var all = AssetDatabase.LoadAllAssetsAtPath(path);
            var avatar = all.OfType<Avatar>().FirstOrDefault();
            var clips = all.OfType<AnimationClip>().Where(c => !c.name.StartsWith("__")).ToList();
            var mesh = all.OfType<SkinnedMeshRenderer>().Any() || all.OfType<Mesh>().Any();

            report.AppendLine("FILE " + path);
            report.AppendLine("   animationType : " + imp.animationType);
            report.AppendLine("   avatar        : " + (avatar == null ? "NONE" : avatar.name));
            report.AppendLine("   avatar valid  : " + (avatar != null && avatar.isValid));
            report.AppendLine("   avatar human  : " + (avatar != null && avatar.isHuman));
            report.AppendLine("   has mesh      : " + mesh);
            foreach (var c in clips)
                report.AppendLine("   clip          : " + c.name + "  " + c.length.ToString("0.00") + "s  "
                                  + c.frameRate.ToString("0") + "fps  humanMotion=" + c.humanMotion
                                  + "  loop=" + c.isLooping);
            if (avatar != null && !avatar.isValid)
                report.AppendLine("   WHY INVALID   : see the Console for the avatar mapping errors");
        }
        Debug.Log(report.ToString());
        Console.WriteLine(report.ToString());
    }
}
