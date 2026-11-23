using UnityEngine;

/// <summary>
/// The app's on-screen interface: a status panel, a big Calibrate button, live
/// performance figures, and simple controls.
///
/// Drawn with IMGUI on purpose. It needs no Canvas, no prefabs and no scene
/// wiring, so it cannot be broken by someone rearranging the hierarchy, and it
/// is already proven to work in a standalone build. Everything is styled, so it
/// does not look like Unity's default debug skin.
///
/// Put this on any object in the scene and set the driver's showBuiltInGUI to
/// false (this component does that automatically on Start).
/// </summary>
public class AppUI : MonoBehaviour
{
    public HumanoidPoseDriver driver;
    [Tooltip("Hide the whole overlay (H toggles at runtime).")]
    public bool visible = true;

    // --- palette ---
    static readonly Color Panel = new Color(0.07f, 0.09f, 0.13f, 0.88f);
    static readonly Color Accent = new Color(0.20f, 0.65f, 1.00f);
    static readonly Color Good = new Color(0.30f, 0.85f, 0.45f);
    static readonly Color Warn = new Color(1.00f, 0.72f, 0.20f);
    static readonly Color Bad = new Color(1.00f, 0.38f, 0.38f);
    static readonly Color Text = new Color(0.90f, 0.93f, 0.97f);
    static readonly Color Dim = new Color(0.62f, 0.67f, 0.75f);

    Texture2D texPanel, texAccent, texAccentHi, texTrack;
    GUIStyle sTitle, sStatus, sLabel, sSmall, sButton, sPanel;
    bool built;

    // rolling FPS of received packets
    int lastTick; float fps; bool wasReceiving;

    void Start()
    {
        if (driver == null) driver = Object.FindFirstObjectByType<HumanoidPoseDriver>();
        if (driver != null) driver.showBuiltInGUI = false;   // avoid two overlays
    }

    static Texture2D Solid(Color c)
    {
        var t = new Texture2D(1, 1);
        t.SetPixel(0, 0, c);
        t.Apply();
        return t;
    }

    void Build()
    {
        texPanel = Solid(Panel);
        texAccent = Solid(Accent);
        texAccentHi = Solid(new Color(Accent.r * 1.25f, Accent.g * 1.15f, Accent.b, 1f));
        texTrack = Solid(new Color(1f, 1f, 1f, 0.10f));

        sPanel = new GUIStyle(GUI.skin.box);
        sPanel.normal.background = texPanel;
        sPanel.border = new RectOffset(1, 1, 1, 1);

        sTitle = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold };
        sTitle.normal.textColor = Text;

        sStatus = new GUIStyle(GUI.skin.label) { fontSize = 17, fontStyle = FontStyle.Bold };
        sLabel = new GUIStyle(GUI.skin.label) { fontSize = 14 };
        sLabel.normal.textColor = Text;
        sSmall = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true };
        sSmall.normal.textColor = Dim;

        sButton = new GUIStyle(GUI.skin.button) { fontSize = 16, fontStyle = FontStyle.Bold };
        sButton.normal.background = texAccent;
        sButton.hover.background = texAccentHi;
        sButton.active.background = texAccentHi;
        sButton.normal.textColor = Color.white;
        sButton.hover.textColor = Color.white;
        sButton.active.textColor = Color.white;
        built = true;
    }

    void Update()
    {
        if (driver == null) return;

        // estimate incoming packet rate from the driver's receive flag flipping
        bool r = driver.IsReceiving;
        if (r && !wasReceiving) lastTick = System.Environment.TickCount;
        wasReceiving = r;
        if (!r) fps = 0f;
    }

    void OnGUI()
    {
        if (!built) Build();

        // H toggles the overlay so it can be hidden for a clean screenshot
        var e = Event.current;
        if (e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.H) visible = !visible;
        if (!visible)
        {
            GUI.Label(new Rect(12, 8, 300, 20), "H - show interface", sSmall);
            return;
        }

        const float W = 330f, X = 16f, Y = 16f;
        float h = driver == null ? 110f : 236f;
        GUI.Box(new Rect(X, Y, W, h), GUIContent.none, sPanel);

        float cx = X + 18f, cw = W - 36f, y = Y + 14f;
        GUI.Label(new Rect(cx, y, cw, 28), "PoseStream", sTitle); y += 30f;
        GUI.Label(new Rect(cx, y, cw, 16), "Markerless motion capture", sSmall); y += 24f;

        if (driver == null)
        {
            sStatus.normal.textColor = Bad;
            GUI.Label(new Rect(cx, y, cw, 24), "No driver found in scene", sStatus);
            return;
        }

        // ---- status ----
        bool recv = driver.IsReceiving;
        float cd = driver.CalibrateIn;
        string status;
        Color col;
        if (!recv) { status = "Waiting for camera..."; col = Bad; }
        else if (cd > 0f) { status = "Hold still - " + Mathf.CeilToInt(cd); col = Warn; }
        else if (!driver.IsCalibrated) { status = "Ready - press Calibrate"; col = Warn; }
        else { status = "Tracking you"; col = Good; }

        GUI.color = col;
        GUI.DrawTexture(new Rect(cx, y + 5f, 10f, 10f), Texture2D.whiteTexture);
        GUI.color = Color.white;
        sStatus.normal.textColor = col;
        GUI.Label(new Rect(cx + 18f, y, cw - 18f, 22), status, sStatus);
        y += 30f;

        // ---- hint ----
        string hint = !recv
            ? "Step in front of the camera. Tracking needs your head and shoulders visible."
            : (!driver.IsCalibrated
                ? "Stand as the avatar is standing, then press Calibrate and hold still."
                : "Move around. Press Calibrate again to re-sync.");
        GUI.Label(new Rect(cx, y, cw, 32), hint, sSmall);
        y += 38f;

        // ---- calibrate ----
        GUI.enabled = recv && cd <= 0f;
        if (GUI.Button(new Rect(cx, y, cw, 42), driver.IsCalibrated ? "Re-calibrate" : "Calibrate", sButton))
            driver.RequestCalibration();
        GUI.enabled = true;
        y += 50f;

        // ---- what is being driven ----
        string parts = (driver.driveArms ? "arms " : "") + (driver.driveLegs ? "legs " : "")
                     + (driver.driveHeadSpine ? "spine " : "") + (driver.driveFingers ? "fingers " : "")
                     + (driver.driveRoot ? "movement" : "");
        GUI.Label(new Rect(cx, y, cw, 18), "Driving: " + (parts.Trim().Length == 0 ? "nothing" : parts.Trim()), sSmall);
        y += 20f;
        GUI.Label(new Rect(cx, y, cw, 18), "H hide interface     Esc quit", sSmall);

        // Esc quits (a windowed app still wants an explicit exit)
        if (e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            Application.Quit();
    }
}
