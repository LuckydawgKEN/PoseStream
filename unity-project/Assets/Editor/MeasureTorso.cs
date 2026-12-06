using System.Linq;
using UnityEditor.SceneManagement;
using UnityEngine;

/// Measures the avatar's torso cross-section from its skinned mesh, in the same
/// frame the driver's collision uses (hips->upper chest axis, shoulder lateral).
public static class MeasureTorso
{
    public static void Run()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        var drv = Object.FindObjectsByType<HumanoidPoseDriver>(FindObjectsInactive.Exclude).First(d => d.isActiveAndEnabled);
        var anim = drv.GetComponent<Animator>();
        Transform hips = anim.GetBoneTransform(HumanBodyBones.Hips);
        Transform chest = anim.GetBoneTransform(HumanBodyBones.UpperChest) ?? anim.GetBoneTransform(HumanBodyBones.Chest);
        Transform lu = anim.GetBoneTransform(HumanBodyBones.LeftUpperArm), ru = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
        float sw = Vector3.Distance(lu.position, ru.position);
        Vector3 b = hips.position, t = chest.position, up = (t - b).normalized;
        Vector3 lat = Vector3.ProjectOnPlane(lu.position - ru.position, up).normalized, fw = Vector3.Cross(lat, up);
        float len = Vector3.Dot(t - b, up);
        var pts = new System.Collections.Generic.List<Vector3>();
        foreach (var smr in drv.GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            var m = new Mesh(); smr.BakeMesh(m, true);
            foreach (var v in m.vertices) pts.Add(smr.transform.TransformPoint(v));
        }
        Debug.Log($"###TORSO### shoulderWidth={sw:F3} hips->chest={len:F3}");
        for (int i = 0; i <= 4; i++)
        {
            float h = len * i / 4f;
            Vector3 c = b + up * h;
            // vertices in this height band that are not arms (|x| < 0.4*sw... keep generous then take percentile)
            var band = pts.Where(p => Mathf.Abs(Vector3.Dot(p - c, up)) < 0.02f).Select(p => (x: Vector3.Dot(p - c, lat), z: Vector3.Dot(p - c, fw)))
                          .Where(q => Mathf.Abs(q.x) < 0.7f * sw).ToList();
            if (band.Count == 0) continue;
            float xr = band.Select(q => Mathf.Abs(q.x)).OrderBy(v => v).ElementAt((int)(band.Count * 0.95f));
            float zf = band.Select(q => q.z).Max(), zb = band.Select(q => q.z).Min();
            Debug.Log($"###TORSO### h={h:F2} n={band.Count} halfWidth={xr:F3} ({xr / sw:F2} sw) front={zf:F3} ({zf / sw:F2} sw) back={zb:F3}");
        }
    }
}
