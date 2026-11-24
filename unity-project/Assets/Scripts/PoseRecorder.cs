using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.Animations;
#endif

/// <summary>
/// Records the live motion-captured performance into a real Unity AnimationClip
/// (.anim), so a take can be replayed, edited, put on a Timeline, or exported --
/// without the webcam or the Python sender running.
///
/// HOW IT WORKS
///   Unity's GameObjectRecorder samples a transform hierarchy every frame and
///   bakes it into an AnimationClip. We bind it to the avatar root, so every
///   bone the driver rotates gets captured automatically. No per-bone wiring.
///
/// USAGE (in Play mode)
///   Press R, or click the Record button, to start.
///   Press R again (or Stop) to save.
///   The clip lands in Assets/Recordings/ and is selected in the Project window.
///
/// NOTE: GameObjectRecorder is an EDITOR class, so recording works while you
/// play in the Editor -- which is how the demo runs. A standalone build would
/// need a runtime writer instead (see the app work).
/// </summary>
public class PoseRecorder : MonoBehaviour
{
    [Tooltip("What to record. Leave empty to record this object and all its bones.")]
    public Transform target;

    [Tooltip("Folder inside Assets/ where takes are saved.")]
    public string saveFolder = "Recordings";

    [Tooltip("Show the on-screen Record button.")]
    public bool showButton = true;

    public bool IsRecording { get; private set; }
    public float RecordedSeconds { get; private set; }

#if UNITY_EDITOR
    GameObjectRecorder recorder;
#endif

    void Start()
    {
        if (target == null) target = transform;
    }

    void LateUpdate()
    {
        // LateUpdate so we sample AFTER the driver has posed the bones this frame.
#if UNITY_EDITOR
        if (IsRecording && recorder != null)
        {
            recorder.TakeSnapshot(Time.deltaTime);
            RecordedSeconds += Time.deltaTime;
        }
#endif
    }

    public void ToggleRecording()
    {
        if (IsRecording) StopAndSave();
        else StartRecording();
    }

    public void StartRecording()
    {
#if UNITY_EDITOR
        if (!Application.isPlaying) { Debug.LogWarning("PoseRecorder: press Play first."); return; }
        if (target == null) target = transform;

        recorder = new GameObjectRecorder(target.gameObject);
        // Record every Transform under the avatar -> all driven bones, plus the
        // root, so whole-body travel is captured too.
        recorder.BindComponentsOfType<Transform>(target.gameObject, true);

        RecordedSeconds = 0f;
        IsRecording = true;
        Debug.Log("PoseRecorder: recording...");
#else
        Debug.LogWarning("PoseRecorder: recording is Editor-only in this version.");
#endif
    }

    public void StopAndSave()
    {
#if UNITY_EDITOR
        if (!IsRecording || recorder == null) return;
        IsRecording = false;

        if (RecordedSeconds < 0.1f)
        {
            Debug.LogWarning("PoseRecorder: take too short, discarded.");
            recorder = null;
            return;
        }

        string dir = System.IO.Path.Combine("Assets", saveFolder);
        if (!AssetDatabase.IsValidFolder(dir))
            AssetDatabase.CreateFolder("Assets", saveFolder);

        string name = "PoseStream_Take_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".anim";
        string path = System.IO.Path.Combine(dir, name).Replace("\\", "/");

        var clip = new AnimationClip { frameRate = 60f };
        AssetDatabase.CreateAsset(clip, path);
        recorder.SaveToClip(clip);          // bakes the sampled curves in
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        recorder = null;
        Debug.Log($"PoseRecorder: saved {RecordedSeconds:F1}s -> {path}");

        // select it so it is obvious where the take went
        var saved = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (saved != null) Selection.activeObject = saved;
#endif
    }

    void OnGUI()
    {
        if (!showButton || !Application.isPlaying) return;

        var style = new GUIStyle(GUI.skin.button) { fontSize = 16 };
        // Clear of BOTH overlays: AppUI's panel covers y 16..252 and the driver's
        // own built-in GUI ends at y 101, so y=264 never collides with either.
        var r = new Rect(12, 264, 240, 42);

        if (IsRecording)
        {
            GUI.color = new Color(1f, 0.4f, 0.4f);
            if (GUI.Button(r, $"■  Stop & Save  ({RecordedSeconds:F1}s)", style)) StopAndSave();
            GUI.color = Color.white;
        }
        else
        {
            if (GUI.Button(r, "●  Record take", style)) StartRecording();
        }
    }

    void Update()
    {
        // No legacy Input here: this project uses the new Input System, where
        // Input.GetKeyDown throws. The on-screen button is the control.
    }
}
