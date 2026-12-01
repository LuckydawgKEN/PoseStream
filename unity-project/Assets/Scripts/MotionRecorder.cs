using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Records the live performance and exports it as BVH -- in the SHIPPED APP,
/// not just the Editor.
///
/// WHY THIS EXISTS ALONGSIDE PoseRecorder
///   PoseRecorder uses GameObjectRecorder, which lives in UnityEditor and
///   therefore cannot exist in a player at all. That made recording an
///   Editor-only feature, so the standalone app -- the thing actually being
///   demonstrated -- could not record anything.
///
/// WHY BVH
///   It is the standard motion-capture interchange format: Blender, Maya and
///   MotionBuilder import it directly, and it is plain text, so a take can be
///   inspected and is not locked inside a Unity project. PoseRecorder's .anim
///   output is still the better choice inside the Editor, and both are kept.
///
/// HOW
///   The joint tree is the Hips subtree of the humanoid rig (the mesh hangs off
///   the avatar root as a sibling, so walking from Hips gives bones only). Rest
///   offsets are captured once at StartRecording; each frame stores the root
///   position and every joint's local rotation. LateUpdate is used so sampling
///   happens after the driver has posed the bones for that frame.
///
///   Unity is left-handed and BVH is right-handed, so positions and rotations
///   are mirrored through the YZ plane on the way out.
/// </summary>
public class MotionRecorder : MonoBehaviour
{
    [Tooltip("The rigged avatar. Found automatically when left empty.")]
    public Animator target;

    [Tooltip("Folder for takes. Relative paths sit next to the app; empty uses the app folder.")]
    public string saveFolder = "Recordings";

    [Tooltip("Also write a CSV of world joint positions, for verifying the BVH or for analysis.")]
    public bool alsoWriteCsv = false;

    [Tooltip("Frame rate of the exported BVH. The app samples every rendered frame -- often 100-300 fps, and it varies -- while tracking only updates at about 30 fps. Exporting at a fixed rate gives correct timing in Blender and files several times smaller.")]
    [Range(10, 120)] public int exportFps = 30;

    public bool IsRecording { get; private set; }
    public float RecordedSeconds { get; private set; }
    public int FrameCount { get { return frames.Count; } }
    /// <summary>Where the last take was written, or null.</summary>
    public string LastSavePath { get; private set; }
    /// <summary>Why the last save failed, or null.</summary>
    public string LastError { get; private set; }

    // ---- skeleton, captured once per take ----
    class Joint
    {
        public Transform t;
        public int parent;          // -1 for the root
        public string name;
        public Vector3 restOffset;  // local position in the rest pose
        public List<int> children = new List<int>();
    }

    readonly List<Joint> joints = new List<Joint>();

    // ---- samples ----
    struct Frame
    {
        public Vector3 rootPos;
        public Quaternion[] local;
        public float t;             // cumulative seconds, for accurate playback
    }

    readonly List<Frame> frames = new List<Frame>();

    // ---- playback ----
    /// <summary>Is the last take currently replaying on the rig?</summary>
    public bool IsPlaying { get; private set; }
    /// <summary>Is there a take in memory to replay?</summary>
    public bool HasTake { get { return frames.Count > 1 && joints.Count > 1; } }
    /// <summary>Length of the take in seconds.</summary>
    public float TakeLength { get { return frames.Count > 1 ? frames[frames.Count - 1].t : 0f; } }
    /// <summary>Where playback has reached, in seconds.</summary>
    public float PlayPosition { get; private set; }

    [Tooltip("Loop the preview instead of stopping at the end.")]
    public bool loopPlayback = true;

    int playCursor;             // monotonic hint so playback does not rescan

    void Awake()
    {
        if (target == null) target = Object.FindFirstObjectByType<Animator>();
    }

    // --------------------------------------------------------------- recording
    public void ToggleRecording()
    {
        if (IsRecording) StopAndSave();
        else StartRecording();
    }

    public bool StartRecording()
    {
        StopPlayback();             // never record a replay of the previous take
        LastError = null;
        LastSavePath = null;
        if (target == null)
        {
            LastError = "No rigged avatar found.";
            return false;
        }

        var hips = target.GetBoneTransform(HumanBodyBones.Hips);
        if (hips == null)
        {
            LastError = "The avatar has no Hips bone (is the rig set to Humanoid?).";
            return false;
        }

        joints.Clear();
        frames.Clear();
        RecordedSeconds = 0f;
        AddJoint(hips, -1);

        if (joints.Count < 2)
        {
            LastError = "Could not read the skeleton under Hips.";
            return false;
        }

        IsRecording = true;
        return true;
    }

    void AddJoint(Transform t, int parent)
    {
        // Skip anything carrying geometry: the mesh is a sibling of Hips on a
        // Mixamo rig, but a stray renderer parented into the bone tree would
        // otherwise end up as a "joint".
        if (t.GetComponent<Renderer>() != null) return;

        int me = joints.Count;
        joints.Add(new Joint
        {
            t = t,
            parent = parent,
            name = Sanitise(t.name),
            restOffset = t.localPosition,
        });
        if (parent >= 0) joints[parent].children.Add(me);

        for (int i = 0; i < t.childCount; i++) AddJoint(t.GetChild(i), me);
    }

    // BVH joint names cannot contain whitespace; Mixamo uses colons too, which
    // some importers dislike.
    static string Sanitise(string n)
    {
        var sb = new StringBuilder(n.Length);
        foreach (char c in n)
            sb.Append(char.IsWhiteSpace(c) || c == ':' ? '_' : c);
        return sb.ToString();
    }

    void LateUpdate()
    {
        // LateUpdate for BOTH directions, and for the same reason: the driver
        // poses the bones in Update, so recording here samples the finished pose
        // rather than a half-applied one, and playback here overwrites the
        // driver instead of being overwritten by it. That means preview works
        // without having to disable the driver.
        if (IsRecording)
        {
            RecordedSeconds += Time.deltaTime;

            var f = new Frame
            {
                rootPos = joints[0].t.position,
                local = new Quaternion[joints.Count],
                t = RecordedSeconds,
            };
            for (int i = 0; i < joints.Count; i++) f.local[i] = joints[i].t.localRotation;
            frames.Add(f);
            return;
        }

        if (IsPlaying) ApplyPlayback();
    }

    // -------------------------------------------------------------- playback
    public void TogglePlayback()
    {
        if (IsPlaying) StopPlayback();
        else StartPlayback();
    }

    // Pose before playback started. Playback writes the Hips' WORLD position,
    // but root motion moves the Avatar transform, not the Hips -- so without
    // restoring this, a preview would leave the Hips displaced inside its parent
    // and the avatar misaligned for the rest of the session.
    Vector3 savedHipsLocalPos;
    Quaternion[] savedLocal;

    public bool StartPlayback()
    {
        LastError = null;
        if (IsRecording) { LastError = "Still recording."; return false; }
        if (!HasTake) { LastError = "Nothing recorded yet."; return false; }

        savedHipsLocalPos = joints[0].t.localPosition;
        savedLocal = new Quaternion[joints.Count];
        for (int i = 0; i < joints.Count; i++)
            savedLocal[i] = joints[i].t != null ? joints[i].t.localRotation : Quaternion.identity;

        PlayPosition = 0f;
        playCursor = 0;
        IsPlaying = true;
        return true;
    }

    public void StopPlayback()
    {
        bool wasPlaying = IsPlaying || PlayPosition > 0f;
        IsPlaying = false;
        PlayPosition = 0f;
        playCursor = 0;

        if (wasPlaying && savedLocal != null && savedLocal.Length == joints.Count)
        {
            joints[0].t.localPosition = savedHipsLocalPos;
            for (int i = 0; i < joints.Count; i++)
                if (joints[i].t != null) joints[i].t.localRotation = savedLocal[i];
        }
        savedLocal = null;
    }

    void ApplyPlayback()
    {
        float len = TakeLength;
        if (len <= 0f) { StopPlayback(); return; }

        PlayPosition += Time.deltaTime;
        if (PlayPosition >= len)
        {
            if (!loopPlayback) { PlayPosition = len; IsPlaying = false; }
            else { PlayPosition -= len; playCursor = 0; }
        }

        // Frames were sampled at a variable rate, so seek by timestamp rather
        // than assuming a fixed step. The cursor only ever moves forward, so a
        // long take costs no more than a short one.
        if (playCursor >= frames.Count) playCursor = 0;
        while (playCursor < frames.Count - 1 && frames[playCursor + 1].t <= PlayPosition) playCursor++;
        while (playCursor > 0 && frames[playCursor].t > PlayPosition) playCursor--;

        var fr = frames[playCursor];
        if (fr.local == null || fr.local.Length != joints.Count) return;

        joints[0].t.position = fr.rootPos;
        for (int i = 0; i < joints.Count; i++)
        {
            if (joints[i].t != null) joints[i].t.localRotation = fr.local[i];
        }
    }

    // ----------------------------------------------------------------- export
    public bool StopAndSave()
    {
        IsRecording = false;
        LastError = null;

        if (frames.Count < 2)
        {
            LastError = "Take too short to save.";
            return false;
        }

        try
        {
            string dir = ResolveFolder();
            Directory.CreateDirectory(dir);
            string stamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string path = Path.Combine(dir, "PoseStream_Take_" + stamp + ".bvh");
            File.WriteAllText(path, BuildBvh(), new UTF8Encoding(false));

            if (alsoWriteCsv)
                File.WriteAllText(Path.ChangeExtension(path, ".worldpos.csv"),
                                  BuildCsv(), new UTF8Encoding(false));

            LastSavePath = path;
            Debug.Log("MotionRecorder: saved " + frames.Count + " frames -> " + path);
            return true;
        }
        catch (System.Exception e)
        {
            LastError = e.Message;
            Debug.LogError("MotionRecorder: save failed -> " + e.Message);
            return false;
        }
    }

    string ResolveFolder()
    {
        string baseDir = Application.isEditor
            ? Directory.GetParent(Application.dataPath).FullName    // the project folder
            : Directory.GetParent(Application.dataPath).FullName;   // the app folder
        if (string.IsNullOrWhiteSpace(saveFolder)) return baseDir;
        if (Path.IsPathRooted(saveFolder)) return saveFolder;

        string dir = Path.Combine(baseDir, saveFolder);
        // A read-only install folder (Program Files) would throw; fall back to
        // the per-user data folder rather than losing the take.
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, ".writable");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return dir;
        }
        catch
        {
            return Path.Combine(Application.persistentDataPath, saveFolder);
        }
    }

    // ---- coordinate conversion -------------------------------------------
    // Unity is left-handed, BVH is right-handed. Mirroring through the YZ plane
    // (negating X) converts between them: a position flips its X, and a
    // rotation becomes (x, -y, -z, w).
    static Vector3 ToBvh(Vector3 p) { return new Vector3(-p.x, p.y, p.z); }

    static Quaternion ToBvh(Quaternion q) { return new Quaternion(q.x, -q.y, -q.z, q.w); }

    const float M_TO_CM = 100f;

    /// <summary>
    /// The take resampled to exportFps: one frame every 1/exportFps seconds,
    /// interpolated between the two recorded frames around that instant (root
    /// position lerped, rotations slerped). Uses the per-frame timestamps, so a
    /// take recorded while the frame rate wandered still comes out evenly timed.
    /// </summary>
    List<Frame> Resampled()
    {
        var res = new List<Frame>();
        if (frames.Count == 0) return res;
        float t0 = frames[0].t, t1 = frames[frames.Count - 1].t;
        int n = Mathf.FloorToInt((t1 - t0) * exportFps) + 1;
        float step = 1f / exportFps;
        int cur = 0;
        for (int k = 0; k < n; k++)
        {
            float time = t0 + k * step;
            while (cur < frames.Count - 2 && frames[cur + 1].t <= time) cur++;
            var a = frames[cur];
            var b = frames[Mathf.Min(cur + 1, frames.Count - 1)];
            float span = b.t - a.t;
            float u = span > 1e-6f ? Mathf.Clamp01((time - a.t) / span) : 0f;
            var fr = new Frame
            {
                rootPos = Vector3.Lerp(a.rootPos, b.rootPos, u),
                local = new Quaternion[joints.Count],
                t = time,
            };
            for (int j = 0; j < joints.Count; j++) fr.local[j] = Quaternion.Slerp(a.local[j], b.local[j], u);
            res.Add(fr);
        }
        return res;
    }

    string BuildBvh()
    {
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(64 * 1024);

        sb.Append("HIERARCHY\n");
        WriteJoint(sb, 0, 0, ci);

        // BVH requires ONE constant frame time. Writing every rendered frame with
        // their AVERAGE spacing gave files at 97-267 fps (varying per take) that
        // Blender showed as barely moving: at its default 24 fps and 250-frame
        // range it played the first second of the take, eleven times too slow.
        var outFrames = Resampled();
        sb.Append("MOTION\n");
        sb.Append("Frames: ").Append(outFrames.Count.ToString(ci)).Append('\n');
        sb.Append("Frame Time: ").Append((1f / exportFps).ToString("0.######", ci)).Append('\n');

        for (int f = 0; f < outFrames.Count; f++)
        {
            var fr = outFrames[f];
            Vector3 rp = ToBvh(fr.rootPos) * M_TO_CM;
            sb.Append(rp.x.ToString("0.####", ci)).Append(' ')
              .Append(rp.y.ToString("0.####", ci)).Append(' ')
              .Append(rp.z.ToString("0.####", ci));

            for (int j = 0; j < joints.Count; j++)
            {
                // Order matters and is easy to get wrong. A BVH reader composes
                // the channels in the order they are DECLARED, left to right:
                // "Yrotation Xrotation Zrotation" means R = Ry * Rx * Rz. Unity's
                // eulerAngles are exactly that composition, so the channels are
                // declared Y, X, Z and the values are emitted in that same order.
                // Declaring Z, X, Y instead (the intuitive reading of Unity's
                // "z then x then y" wording) produces a file that reconstructs
                // only under YXZ -- verified by forward kinematics against
                // Unity's own joint positions -- and Blender would mangle it.
                Vector3 e = ToBvh(fr.local[j]).eulerAngles;
                sb.Append(' ').Append(e.y.ToString("0.####", ci))
                  .Append(' ').Append(e.x.ToString("0.####", ci))
                  .Append(' ').Append(e.z.ToString("0.####", ci));
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    void WriteJoint(StringBuilder sb, int index, int depth, CultureInfo ci)
    {
        var j = joints[index];
        string pad = new string(' ', depth * 2);
        bool isRoot = j.parent < 0;

        sb.Append(pad).Append(isRoot ? "ROOT " : "JOINT ").Append(j.name).Append('\n');
        sb.Append(pad).Append("{\n");

        Vector3 off = ToBvh(isRoot ? Vector3.zero : j.restOffset) * M_TO_CM;
        sb.Append(pad).Append("  OFFSET ")
          .Append(off.x.ToString("0.####", ci)).Append(' ')
          .Append(off.y.ToString("0.####", ci)).Append(' ')
          .Append(off.z.ToString("0.####", ci)).Append('\n');

        sb.Append(pad).Append(isRoot
            ? "  CHANNELS 6 Xposition Yposition Zposition Yrotation Xrotation Zrotation\n"
            : "  CHANNELS 3 Yrotation Xrotation Zrotation\n");

        if (j.children.Count == 0)
        {
            // BVH requires every leaf to declare an End Site. Length is unknown
            // for a terminal bone, so a short stub along Y keeps importers happy.
            sb.Append(pad).Append("  End Site\n");
            sb.Append(pad).Append("  {\n");
            sb.Append(pad).Append("    OFFSET 0 ").Append((0.05f * M_TO_CM).ToString("0.####", ci)).Append(" 0\n");
            sb.Append(pad).Append("  }\n");
        }
        else
        {
            foreach (int c in j.children) WriteJoint(sb, c, depth + 1, ci);
        }

        sb.Append(pad).Append("}\n");
    }

    // Reference dump: world positions straight from Unity. Used to verify that
    // forward kinematics over the BVH reproduces the same skeleton.
    string BuildCsv()
    {
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append("frame");
        for (int j = 0; j < joints.Count; j++)
            sb.Append(',').Append(joints[j].name).Append("_x,")
              .Append(joints[j].name).Append("_y,")
              .Append(joints[j].name).Append("_z");
        sb.Append('\n');

        // Re-derive world positions from the stored local rotations, so the CSV
        // describes the same data the BVH was built from.
        var world = new Vector3[joints.Count];
        var rot = new Quaternion[joints.Count];
        var outFrames = Resampled();        // same frames as the BVH, so they can be compared
        for (int f = 0; f < outFrames.Count; f++)
        {
            var fr = outFrames[f];
            for (int j = 0; j < joints.Count; j++)
            {
                if (joints[j].parent < 0)
                {
                    world[j] = fr.rootPos;
                    rot[j] = fr.local[j];
                }
                else
                {
                    int p = joints[j].parent;
                    world[j] = world[p] + rot[p] * joints[j].restOffset;
                    rot[j] = rot[p] * fr.local[j];
                }
            }
            sb.Append(f.ToString(ci));
            for (int j = 0; j < joints.Count; j++)
                sb.Append(',').Append(world[j].x.ToString("0.#####", ci))
                  .Append(',').Append(world[j].y.ToString("0.#####", ci))
                  .Append(',').Append(world[j].z.ToString("0.#####", ci));
            sb.Append('\n');
        }
        return sb.ToString();
    }
}
