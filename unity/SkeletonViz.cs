using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Hides the character's skinned mesh and draws its skeleton as a ball-and-stick
/// figure (a sphere at every joint, a capsule for every bone) that follows the
/// live driven pose -> a "skeleton / crash-dummy" look. Attach to the avatar.
/// Runs in Play mode (primitives are spawned at Start).
/// </summary>
public class SkeletonViz : MonoBehaviour
{
    public bool  hideMesh      = true;
    public float jointSize     = 0.06f;   // sphere diameter (scene units)
    public float boneThickness = 0.03f;   // capsule diameter
    public Color color         = new Color(1f, 0.85f, 0.2f);  // amber

    class Link { public Transform a, b; public Transform vis; }
    readonly List<Transform> joints   = new List<Transform>();
    readonly List<Transform> jointVis = new List<Transform>();
    readonly List<Link>      links    = new List<Link>();
    Material mat;

    void Start()
    {
        var smrs = GetComponentsInChildren<SkinnedMeshRenderer>();
        if (smrs.Length == 0) { Debug.LogWarning("SkeletonViz: no SkinnedMeshRenderer found."); return; }

        // one shared material that works in URP *or* Built-in
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        mat = new Material(sh);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Color"))     mat.SetColor("_Color", color);

        var boneSet = new HashSet<Transform>();
        foreach (var smr in smrs) foreach (var b in smr.bones) if (b != null) boneSet.Add(b);

        foreach (var b in boneSet)
        {
            joints.Add(b);
            jointVis.Add(MakePrimitive(PrimitiveType.Sphere));
            if (b.parent != null && boneSet.Contains(b.parent))
                links.Add(new Link { a = b.parent, b = b, vis = MakePrimitive(PrimitiveType.Capsule) });
        }

        if (hideMesh) foreach (var smr in smrs) smr.enabled = false;
        LateUpdate();   // place immediately so it doesn't flash a frame at origin
    }

    Transform MakePrimitive(PrimitiveType type)
    {
        var go  = GameObject.CreatePrimitive(type);
        var col = go.GetComponent<Collider>(); if (col) Destroy(col);
        go.GetComponent<Renderer>().sharedMaterial = mat;
        go.transform.SetParent(null, true);
        return go.transform;
    }

    void LateUpdate()   // after HumanoidPoseDriver.Update() has moved the bones
    {
        for (int i = 0; i < joints.Count; i++)
        {
            if (joints[i] == null) continue;
            jointVis[i].position   = joints[i].position;
            jointVis[i].localScale = Vector3.one * jointSize;
        }
        foreach (var l in links)
        {
            if (l.a == null || l.b == null) continue;
            Vector3 pa = l.a.position, pb = l.b.position, d = pb - pa;
            float len = d.magnitude;
            l.vis.position = (pa + pb) * 0.5f;
            if (len > 1e-5f) l.vis.up = d / len;
            l.vis.localScale = new Vector3(boneThickness, Mathf.Max(len * 0.5f, 1e-4f), boneThickness);
        }
    }

    void OnDestroy()
    {
        foreach (var t in jointVis) if (t) Destroy(t.gameObject);
        foreach (var l in links)    if (l.vis) Destroy(l.vis.gameObject);
    }
}
