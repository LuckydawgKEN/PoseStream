using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

/// <summary>
/// Receives the recognised gesture from gesture/infer.py (UDP :5006) and makes
/// the avatar react VISIBLY, so the gesture AI is something an examiner can see
/// instead of a label scrolling in a terminal.
///
/// infer.py sends the label as PLAIN TEXT ("both_up"), not JSON, and only when
/// the recognised gesture CHANGES -- so every packet that arrives already *is*
/// the event we want to react to. No de-duplication needed on this side.
///
/// SETUP
///   1. Add this component to the same avatar that has HumanoidPoseDriver.
///   2. Press Play (or Start, in the app), then in a separate terminal:
///        .venv\Scripts\python.exe src\gesture\infer.py
///      (needs models/gesture_mlp.joblib -- train.py must have been run first)
///   3. Strike a pose. The avatar flashes and the label shows on screen.
///
/// infer.py opens its OWN camera, so it cannot run beside the app while the
/// app holds the webcam -- one process per camera. Use a second camera, or run
/// it against the Editor. Folding the classifier into pose_sender.py so one
/// capture feeds both is the real fix, and is not done yet.
///
/// It only tints materials, never bone rotations, so it cannot fight the
/// driver's retargeting. Port 5006 is separate from the pose stream on 5005.
/// </summary>
public class GestureReceiver : MonoBehaviour
{
    [Header("Network")] public int port = 5006;

    [Header("Reaction")]
    [Tooltip("Renderers to flash. Leave empty to use every renderer on this avatar. Set this to the SkeletonViz capsules if you are demoing the skeleton view (its mesh is hidden, so flashing it would be invisible).")]
    public Renderer[] tintTargets;
    [Tooltip("Seconds the flash takes to fade back to the normal colour.")]
    public float flashSeconds = 0.6f;
    [Tooltip("Draw the built-in gesture label. Turn OFF when AppUI is present, or you get two overlays.")]
    public bool showBuiltInGUI = true;

    // ---- networking (own thread; a blocking Receive never freezes Unity) ----
    UdpClient client; Thread thread; volatile bool running;
    volatile string pending;                // label that arrived, not yet reacted to
    volatile int lastRecvTicks = -100000;   // for "is the gesture feed alive?"

    string current = "-";                   // last recognised gesture (for the HUD)
    float flashUntil = -1f;
    Color flashColor = Color.white;
    float lastGestureAt = -1f;

    // ---- read-only API for AppUI (same shape as HumanoidPoseDriver's) ----
    /// <summary>Last recognised gesture, or "-" if none has arrived yet.</summary>
    public string Current => current;
    /// <summary>Has a gesture arrived recently? Labels only come on CHANGE, so this window is long.</summary>
    public bool IsReceiving => (Environment.TickCount - lastRecvTicks) < 10000;
    /// <summary>Seconds since the last gesture fired, or -1 if none has.</summary>
    public float SecondsSinceGesture => lastGestureAt < 0f ? -1f : Time.time - lastGestureAt;
    /// <summary>The colour this gesture flashes, so a UI can match it.</summary>
    public Color GestureColor => flashColor;

    // the tinted materials + their original colours, so a flash can fade back
    Material[] mats; Color[] baseColors;

    void Start()
    {
        var rends = (tintTargets != null && tintTargets.Length > 0)
            ? tintTargets : GetComponentsInChildren<Renderer>();
        // .material (not .sharedMaterial) so we edit a per-instance copy and
        // never write the colour back into the project asset.
        mats = new Material[rends.Length];
        baseColors = new Color[rends.Length];
        for (int i = 0; i < rends.Length; i++)
        {
            mats[i] = rends[i] != null ? rends[i].material : null;   // slot 0 only
            baseColors[i] = ReadColor(mats[i]);
        }

        running = true;
        thread = new Thread(Receive) { IsBackground = true };
        thread.Start();
        Debug.Log($"GestureReceiver listening on UDP {port}. Run src/gesture/infer.py to feed it.");
    }

    // URP calls it _BaseColor, the Built-in pipeline calls it _Color.
    static Color ReadColor(Material m)
    {
        if (m == null) return Color.white;
        if (m.HasProperty("_BaseColor")) return m.GetColor("_BaseColor");
        if (m.HasProperty("_Color"))     return m.GetColor("_Color");
        return Color.white;
    }

    static void WriteColor(Material m, Color c)
    {
        if (m == null) return;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color"))     m.SetColor("_Color", c);
    }

    void Receive()
    {
        try
        {
            // Same SO_REUSEADDR bind as the pose driver: a socket leaked by a
            // previous Play session must not stop us binding this one.
            client = new UdpClient();
            client.ExclusiveAddressUse = false;
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            Debug.Log("GestureReceiver: bound & listening on UDP " + port);
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (running)
            {
                byte[] data = client.Receive(ref any);
                string label = System.Text.Encoding.UTF8.GetString(data).Trim();
                if (label.Length == 0) continue;
                pending = label;                       // hand it to the main thread
                lastRecvTicks = Environment.TickCount;
            }
        }
        catch (Exception e) { if (running) Debug.LogWarning("GestureReceiver: " + e.Message); }
    }

    void Update()
    {
        string got = pending;
        if (got != null)
        {
            pending = null;
            current = got;
            OnGesture(got);
            flashUntil = Time.time + flashSeconds;
            lastGestureAt = Time.time;
        }

        // fade the flash out: k = 1 right after a gesture, 0 once it has faded
        float k = flashUntil > 0f
            ? Mathf.Clamp01((flashUntil - Time.time) / Mathf.Max(flashSeconds, 1e-3f))
            : 0f;
        Tint(k);
    }

    void Tint(float k)
    {
        if (mats == null) return;
        for (int i = 0; i < mats.Length; i++)
            WriteColor(mats[i], Color.Lerp(baseColors[i], flashColor, k));
    }

    /// <summary>
    /// A gesture just fired. One colour per class so the five poses are
    /// distinguishable on the demo video -- and THIS is the hook: add your own
    /// reaction here (play an emote clip, spawn a VFX, swap the camera).
    /// Class names come from pose_core.CLASSES.
    /// </summary>
    void OnGesture(string label)
    {
        switch (label)
        {
            case "tpose":    flashColor = new Color(0.20f, 0.70f, 1.00f); break;   // blue
            case "both_up":  flashColor = new Color(0.30f, 1.00f, 0.30f); break;   // green
            case "left_up":  flashColor = new Color(1.00f, 0.85f, 0.20f); break;   // amber
            case "right_up": flashColor = new Color(1.00f, 0.45f, 0.10f); break;   // orange
            default:         flashColor = new Color(0.85f, 0.85f, 0.85f); break;   // idle / unknown
        }
        Debug.Log("Gesture: " + label);
    }

    void OnGUI()
    {
        if (!showBuiltInGUI) return;        // AppUI is drawing instead
        // labels only arrive when the gesture CHANGES, so a long staleness
        // window -- otherwise holding one pose would read as "feed dead".
        bool flowing = IsReceiving;
        var st = new GUIStyle(GUI.skin.label) { fontSize = 22 };
        st.normal.textColor = flowing ? Color.white : new Color(1f, 1f, 1f, 0.5f);
        GUI.Label(new Rect(12, 112, 1100, 40),
            flowing ? "gesture: " + current
                    : "no gesture feed on :" + port + "   -->  run  src/gesture/infer.py", st);
    }

    void OnDisable()         { Stop(); }
    void OnApplicationQuit() { Stop(); }

    void Stop()
    {
        running = false;
        flashColor = Color.white;
        Tint(0f);                             // put the original colours back
        try { client?.Close(); } catch { }    // unblocks Receive()
        try { thread?.Join(200); } catch { }
    }
}
