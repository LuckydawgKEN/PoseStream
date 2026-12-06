using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

/// <summary>
/// Wires a character's textures to its materials on import.
///
/// Mixamo skins reference their textures by the absolute path they had on
/// Mixamo's servers (".../passive_marker_man.fbm/MocapSuit02_diffuse.png"),
/// which Unity's own search does not resolve, so the materials import blank.
/// PoseStreamPipeline extracts the packed textures to
/// Assets/Characters/Textures/&lt;model&gt;/; this matches each material's texture
/// by FILE NAME against that folder. Only materials that actually reference a
/// texture get one -- Markerman's marker-ball material stays plain.
/// </summary>
public class SkinTextureHook : AssetPostprocessor
{
    public override uint GetVersion() { return 2; }

    void OnPreprocessMaterialDescription(MaterialDescription desc, Material mat, AnimationClip[] _)
    {
        if (!assetPath.StartsWith("Assets/Characters/")) return;
        string dir = "Assets/Characters/Textures/" + Path.GetFileNameWithoutExtension(assetPath);
        if (!Directory.Exists(dir)) return;

        var diffuse = Find(desc, dir, new[] { "diffuse", "albedo", "basecolor", "color" }, "DiffuseColor");
        if (diffuse != null)
        {
            mat.mainTexture = diffuse;
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", diffuse);   // URP
            mat.color = Color.white;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
        }
        var normal = Find(desc, dir, new[] { "normal" }, "NormalMap", "Bump");
        if (normal != null && mat.HasProperty("_BumpMap"))
        {
            mat.SetTexture("_BumpMap", normal);
            mat.EnableKeyword("_NORMALMAP");
        }
        Debug.Log("SkinTextureHook: " + desc.materialName + " diffuse=" + (diffuse ? diffuse.name : "-")
                  + " normal=" + (normal ? normal.name : "-"));
    }

    /// <summary>
    /// The texture for a material slot. Only slots the material really has
    /// are filled. The path is used when it survives import; Mixamo's old
    /// FBX 6.1 files lose it (Unity reports the slot with an empty path), so
    /// fall back to the extracted texture whose name says what it is for, or
    /// the only texture there is.
    /// </summary>
    static Texture Find(MaterialDescription desc, string dir, string[] roleWords, params string[] props)
    {
        foreach (var p in props)
        {
            if (!desc.TryGetProperty(p, out TexturePropertyDescription t)) continue;
            if (t.texture != null) return t.texture;
            if (!string.IsNullOrEmpty(t.relativePath))
            {
                string file = t.relativePath.Substring(t.relativePath.LastIndexOfAny(new[] { (char)92, (char)47 }) + 1);
                var byPath = AssetDatabase.LoadAssetAtPath<Texture>(dir + "/" + file);
                if (byPath != null) return byPath;
            }
            var files = Directory.GetFiles(dir);
            var images = System.Array.FindAll(files, f => !f.EndsWith(".meta"));
            foreach (var word in roleWords)
                foreach (var f in images)
                    if (Path.GetFileNameWithoutExtension(f).ToLowerInvariant().Contains(word))
                        return AssetDatabase.LoadAssetAtPath<Texture>(f.Replace(Path.DirectorySeparatorChar, '/'));
            if (images.Length == 1 && props[0] == "DiffuseColor")
                return AssetDatabase.LoadAssetAtPath<Texture>(images[0].Replace(Path.DirectorySeparatorChar, '/'));
        }
        return null;
    }
}
