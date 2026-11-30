using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>
/// The application shell: a real start menu, a camera picker, a side-by-side
/// live view, and a camera-unavailable screen. This is what makes PoseStream
/// behave like a product rather than a scene someone pressed Play on.
///
/// WHY THE UI IS BUILT IN CODE
///   It is genuine Unity UI (Canvas, Image, Text, Button, CanvasScaler), just
///   constructed at runtime instead of authored in the scene. Nothing can be
///   broken by rearranging the hierarchy, there are no prefabs or scene
///   references to go missing, and it is one component to add. Convert it to an
///   authored Canvas later if you want to tweak visuals in the Inspector.
///
/// WHY InputSystemUIInputModule AND NOT StandaloneInputModule
///   This project is set to the new Input System only (activeInputHandler = 1).
///   StandaloneInputModule compiles fine there and then silently never
///   registers a click, so the buttons would look real and do nothing.
///
/// THE CAMERA ONLY OPENS ON "START"
///   VisionLauncher no longer launches from Start(). The webcam light stays off
///   while the menu is up.
/// </summary>
public class AppShell : MonoBehaviour
{
    [Header("Wiring (found automatically when left empty)")]
    public HumanoidPoseDriver driver;
    public VisionLauncher vision;
    public CameraFeed feed;
    public PoseRecorder recorder;      // Editor-only .anim export
    public MotionRecorder motion;      // runtime BVH export - works in the build
    public Camera sceneCamera;

    [Header("Behaviour")]
    [Tooltip("Seconds to wait for the first camera frame before showing the camera-unavailable screen.")]
    [Range(5f, 60f)] public float startTimeout = 20f;
    [Tooltip("Fraction of the window the camera view occupies on the left.")]
    [Range(0.25f, 0.75f)] public float cameraSplit = 0.5f;
    [Tooltip("Countdown before Calibrate captures and before Record starts. Long enough to walk from the keyboard back to where you perform.")]
    [Range(2f, 10f)] public float countdownSeconds = 5f;
    [Tooltip("Beep each second of a countdown, so you know when it lands without watching the screen.")]
    public bool countdownBeeps = true;

    enum Phase { Menu, Starting, Live, Problem }
    Phase phase = Phase.Menu;
    float phaseSince;
    int chosenCam = 1;
    string problemTitle = "", problemBodyText = "";

    // ---------------------------------------------------------------- palette
    static readonly Color Bg       = new Color(0.047f, 0.059f, 0.082f, 1f);
    static readonly Color Card     = new Color(0.086f, 0.106f, 0.149f, 1f);
    static readonly Color Accent   = new Color(0.20f, 0.65f, 1.00f, 1f);
    static readonly Color AccentHi = new Color(0.36f, 0.74f, 1.00f, 1f);
    static readonly Color Subtle   = new Color(1f, 1f, 1f, 0.07f);
    static readonly Color SubtleHi = new Color(1f, 1f, 1f, 0.14f);
    static readonly Color Good     = new Color(0.30f, 0.85f, 0.45f, 1f);
    static readonly Color Warn     = new Color(1.00f, 0.72f, 0.20f, 1f);
    static readonly Color Bad      = new Color(1.00f, 0.42f, 0.42f, 1f);
    static readonly Color Ink      = new Color(0.91f, 0.94f, 0.97f, 1f);
    static readonly Color Muted    = new Color(0.74f, 0.79f, 0.86f, 1f);   // was 0.60/0.66/0.74: too dim to read

    Font font;
    GameObject menuScreen, startingScreen, liveScreen, problemScreen;
    RawImage camView;
    Text camWaiting;
    AspectRatioFitter camFit;
    Text camPickStatus, startingBody, liveStatus, liveStats, problemHead, problemBody, recordLabel, savedText;
    Image statusDot;
    Button calibrateBtn, recordBtn, menuPreviewBtn, livePreviewBtn;
    Text calibrateLabel, menuPreviewLabel, livePreviewLabel, avatarCaption;
    RectTransform camRow;
    readonly List<GameObject> camButtons = new List<GameObject>();
    bool camListShown;

    // ---- countdowns ----
    // You perform 2-3 m from the camera, so anything that needs a button press
    // gives you time to walk back, and shows that time in numbers big enough to
    // read from there. Calibrate used to fire after 3 s, announced in small HUD
    // text, and every take started with you walking away from the keyboard.
    GameObject countdownOverlay, recBadgeGO;
    Text countdownNumber, countdownCaption, recBadge;
    float recordAt = -1f;               // > 0 while a record countdown is running
    float lastCd;                       // driver countdown last frame, to spot it finishing
    float calibratedFlashAt = -999f;
    int lastBeepSecond = -1;
    AudioSource beeper;
    AudioClip beepTick, beepGo;

    // ------------------------------------------------------------------ setup
    void Awake()
    {
        if (driver == null)   driver   = Object.FindFirstObjectByType<HumanoidPoseDriver>();
        if (vision == null)   vision   = Object.FindFirstObjectByType<VisionLauncher>();
        if (feed == null)     feed     = Object.FindFirstObjectByType<CameraFeed>();
        if (recorder == null) recorder = Object.FindFirstObjectByType<PoseRecorder>();
        if (motion == null) motion = Object.FindFirstObjectByType<MotionRecorder>();
        if (sceneCamera == null) sceneCamera = Camera.main;

        // We own the presentation now: silence the older debug overlays so they
        // cannot draw on top of this one.
        if (driver != null) driver.showBuiltInGUI = false;
        if (recorder != null) recorder.showButton = false;
        var legacy = Object.FindFirstObjectByType<AppUI>();
        if (legacy != null) legacy.enabled = false;

        // The shell owns the countdown length, so Calibrate and Record agree.
        if (driver != null) driver.calibrateCountdown = countdownSeconds;

        // Beeps are generated, not loaded: no audio asset to ship or lose.
        beeper = gameObject.AddComponent<AudioSource>();
        beeper.playOnAwake = false;
        beeper.spatialBlend = 0f;
        beepTick = MakeBeep("tick", 880f, 0.09f);
        beepGo = MakeBeep("go", 1320f, 0.25f);

        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        EnsureEventSystem();
        BuildUI();
        GoTo(Phase.Menu);
        if (vision != null) vision.BeginListCameras();
    }

    static AudioClip MakeBeep(string name, float freq, float seconds)
    {
        const int rate = 44100;
        int n = (int)(rate * seconds);
        var data = new float[n];
        for (int i = 0; i < n; i++)
        {
            // short fade in and out, so the beep starts and ends without a click
            float env = Mathf.Min(1f, i / (rate * 0.005f)) * Mathf.Min(1f, (n - i) / (rate * 0.03f));
            data[i] = Mathf.Sin(2f * Mathf.PI * freq * i / rate) * 0.35f * env;
        }
        var clip = AudioClip.Create(name, n, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    void Beep(bool go)
    {
        if (!countdownBeeps || beeper == null) return;
        beeper.PlayOneShot(go ? beepGo : beepTick);
    }

    static void EnsureEventSystem()
    {
        if (Object.FindFirstObjectByType<EventSystem>() != null) return;
        var go = new GameObject("EventSystem");
        go.AddComponent<EventSystem>();
        // New Input System: this module, not StandaloneInputModule.
        go.AddComponent<InputSystemUIInputModule>();
    }

    // ------------------------------------------------------------- UI helpers
    static RectTransform RT(GameObject go) { return (RectTransform)go.transform; }

    GameObject Node(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return go;
    }

    static void Fill(GameObject go, float l = 0, float b = 0, float r = 0, float t = 0)
    {
        var rt = RT(go);
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(l, b); rt.offsetMax = new Vector2(-r, -t);
    }

    static void Place(GameObject go, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
    {
        var rt = RT(go);
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = pivot;
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
    }

    Image Panel(string name, Transform parent, Color c)
    {
        var img = Node(name, parent).AddComponent<Image>();
        img.color = c;
        return img;
    }

    Text Label(string name, Transform parent, string text, int size, Color c,
               TextAnchor align = TextAnchor.UpperLeft, FontStyle style = FontStyle.Normal)
    {
        var t = Node(name, parent).AddComponent<Text>();
        t.font = font; t.text = text; t.fontSize = size; t.color = c;
        t.alignment = align; t.fontStyle = style;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.supportRichText = false;
        return t;
    }

    Button Btn(string name, Transform parent, string text, Color face, Color faceHi,
               Color ink, int size, UnityEngine.Events.UnityAction onClick, out Text label)
    {
        var img = Panel(name, parent, face);
        var b = img.gameObject.AddComponent<Button>();
        b.targetGraphic = img;
        // Hover is handled by HoverTint (it swaps the image colour outright),
        // because tinting through a ColorBlock looks wrong when the primary and
        // secondary buttons start from colours this different. The ColorBlock is
        // left neutral and only carries pressed and disabled.
        var cb = b.colors;
        cb.normalColor = Color.white;
        cb.highlightedColor = Color.white;
        cb.selectedColor = Color.white;
        cb.pressedColor = new Color(0.82f, 0.82f, 0.82f, 1f);
        cb.disabledColor = new Color(1f, 1f, 1f, 0.35f);
        b.colors = cb;
        var hov = img.gameObject.AddComponent<HoverTint>();
        hov.Init(img, face, faceHi);
        b.onClick.AddListener(onClick);

        label = Label("Label", img.transform, text, size, ink, TextAnchor.MiddleCenter, FontStyle.Bold);
        Fill(label.gameObject, 10, 0, 10, 0);
        return b;
    }

    // ----------------------------------------------------------------- build
    void BuildUI()
    {
        var canvasGO = new GameObject("AppCanvas", typeof(RectTransform));
        canvasGO.transform.SetParent(transform, false);
        var canvas = canvasGO.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100;
        // Snap to whole pixels: crisper text and edges. Safe here because the UI
        // is static; pixelPerfect only causes jitter on moving elements.
        canvas.pixelPerfect = true;
        var scaler = canvasGO.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        // Designed at the app's own default window (1600x900), so the UI is
        // drawn 1:1 there. At 1920x1080 it was shrunk to 83% in the app's
        // actual window, pushing small labels down to ~13 px.
        scaler.referenceResolution = new Vector2(1600, 900);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;
        canvasGO.AddComponent<GraphicRaycaster>();

        BuildMenu(canvasGO.transform);
        BuildStarting(canvasGO.transform);
        BuildLive(canvasGO.transform);
        BuildProblem(canvasGO.transform);
    }

    void BuildMenu(Transform root)
    {
        // The menu is NOT an opaque full-screen panel any more. It uses the same
        // split as the live view: menu on the left, the 3D view on the right --
        // so the avatar is visible the moment the app opens, with the camera
        // still off, and a recorded take can be previewed right here.
        menuScreen = Node("Menu", root);
        Fill(menuScreen);

        var side = Panel("Side", menuScreen.transform, Bg);
        var srt = RT(side.gameObject);
        srt.anchorMin = new Vector2(0f, 0f);
        srt.anchorMax = new Vector2(cameraSplit, 1f);
        srt.offsetMin = Vector2.zero; srt.offsetMax = Vector2.zero;

        var card = Panel("Card", menuScreen.transform, Card);
        Place(card.gameObject, new Vector2(cameraSplit * 0.5f, .5f), new Vector2(.5f, .5f), Vector2.zero, new Vector2(680, 720));

        var title = Label("Title", card.transform, "PoseStream", 64, Ink, TextAnchor.UpperCenter, FontStyle.Bold);
        Place(title.gameObject, new Vector2(.5f, 1f), new Vector2(.5f, 1f), new Vector2(0, -46), new Vector2(620, 76));

        var sub = Label("Sub", card.transform, "Markerless motion capture", 24, Muted, TextAnchor.UpperCenter);
        Place(sub.gameObject, new Vector2(.5f, 1f), new Vector2(.5f, 1f), new Vector2(0, -122), new Vector2(620, 30));

        var pick = Label("Pick", card.transform, "CHOOSE A CAMERA", 18, Muted, TextAnchor.UpperLeft, FontStyle.Bold);
        Place(pick.gameObject, new Vector2(0, 1f), new Vector2(0, 1f), new Vector2(48, -180), new Vector2(400, 22));

        var rowGO = Node("CamRow", card.transform);
        Place(rowGO, new Vector2(0, 1f), new Vector2(0, 1f), new Vector2(48, -210), new Vector2(584, 180));
        camRow = RT(rowGO);

        camPickStatus = Label("CamStatus", card.transform, "Looking for cameras...", 20, Muted);
        Place(camPickStatus.gameObject, new Vector2(0, 1f), new Vector2(0, 1f), new Vector2(48, -214), new Vector2(584, 60));

        Text ignore;
        var start = Btn("Start", card.transform, "Start", Accent, AccentHi, Color.white, 30, OnStart, out ignore);
        Place(start.gameObject, new Vector2(.5f, 0f), new Vector2(.5f, 0f), new Vector2(0, 214), new Vector2(584, 72));

        menuPreviewBtn = Btn("Preview", card.transform, "Preview last take", Subtle, SubtleHi, Ink, 22,
                             OnPreview, out menuPreviewLabel);
        Place(menuPreviewBtn.gameObject, new Vector2(.5f, 0f), new Vector2(.5f, 0f), new Vector2(0, 140), new Vector2(584, 58));

        var quit = Btn("Quit", card.transform, "Quit", Subtle, SubtleHi, Ink, 22, OnQuit, out ignore);
        Place(quit.gameObject, new Vector2(.5f, 0f), new Vector2(.5f, 0f), new Vector2(0, 66), new Vector2(584, 58));

        // Inside the card, under Quit: as a separate line below the card it
        // collided with the card's bottom edge in shorter windows.
        var foot = Label("Foot", card.transform,
            "The camera is not opened until you press Start.", 19, Muted, TextAnchor.LowerCenter);
        Place(foot.gameObject, new Vector2(.5f, 0f), new Vector2(.5f, 0f), new Vector2(0, 22), new Vector2(620, 26));

        // Caption under the avatar on the right-hand side. It sits over the 3D
        // floor, which is light grey, so it needs its own dark backing -- plain
        // grey text there was invisible.
        var capBg = Panel("AvatarCaptionBg", menuScreen.transform, new Color(0.03f, 0.04f, 0.06f, 0.72f));
        Place(capBg.gameObject, new Vector2((1f + cameraSplit) * 0.5f, 0f), new Vector2(.5f, 0f),
              new Vector2(0, 20), new Vector2(720, 48));
        avatarCaption = Label("AvatarCaption", capBg.transform, "", 21, Ink, TextAnchor.MiddleCenter);
        Fill(avatarCaption.gameObject, 12, 0, 12, 0);
    }

    void BuildStarting(Transform root)
    {
        startingScreen = Panel("Starting", root, Bg).gameObject;
        Fill(startingScreen);

        var t = Label("Title", startingScreen.transform, "Starting camera", 48, Ink, TextAnchor.LowerCenter, FontStyle.Bold);
        Place(t.gameObject, new Vector2(.5f, .5f), new Vector2(.5f, 0f), new Vector2(0, 30), new Vector2(900, 60));

        startingBody = Label("Body", startingScreen.transform, "", 22, Muted, TextAnchor.UpperCenter);
        Place(startingBody.gameObject, new Vector2(.5f, .5f), new Vector2(.5f, 1f), new Vector2(0, -10), new Vector2(820, 120));

        Text ignore;
        var cancel = Btn("Cancel", startingScreen.transform, "Cancel", Subtle, SubtleHi, Ink, 22, OnStop, out ignore);
        Place(cancel.gameObject, new Vector2(.5f, .5f), new Vector2(.5f, 1f), new Vector2(0, -150), new Vector2(300, 56));
    }

    void BuildLive(Transform root)
    {
        // Same layout as the menu: everything you interact with lives in the
        // LEFT column, and the avatar on the right is never covered. The HUD
        // used to float top-right, where it sat on top of the avatar itself.
        liveScreen = Node("Live", root);
        Fill(liveScreen);

        const float HUD_H = 250f;

        var left = Panel("CamSide", liveScreen.transform, new Color(0.02f, 0.03f, 0.04f, 1f));
        var lrt = RT(left.gameObject);
        lrt.anchorMin = new Vector2(0, 0);
        lrt.anchorMax = new Vector2(cameraSplit, 1);
        lrt.offsetMin = Vector2.zero; lrt.offsetMax = Vector2.zero;

        var tag = Label("Tag", left.transform, "CAMERA  -  what the tracker sees", 18, Muted, TextAnchor.UpperLeft, FontStyle.Bold);
        Place(tag.gameObject, new Vector2(0, 1f), new Vector2(0, 1f), new Vector2(20, -16), new Vector2(520, 24));

        // ---- camera feed: fills the space above the HUD, letterboxed ----
        var feedArea = Node("FeedArea", left.transform);
        Fill(feedArea, 12, HUD_H + 24, 12, 48);

        // Shown until the first frame arrives. An empty RawImage draws solid
        // WHITE, which flashed a bright block at every start-up.
        camWaiting = Label("Waiting", feedArea.transform, "Waiting for the camera...", 22, Muted, TextAnchor.MiddleCenter);
        Fill(camWaiting.gameObject);

        var viewGO = Node("CamView", feedArea.transform);
        Fill(viewGO);
        camView = viewGO.AddComponent<RawImage>();
        camView.color = Color.white;
        camView.enabled = false;            // until there is a texture
        camFit = viewGO.AddComponent<AspectRatioFitter>();
        camFit.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        camFit.aspectRatio = 16f / 9f;

        // ---- HUD: bottom of the left column ----
        var hud = Panel("Hud", left.transform, Card);
        var hrt = RT(hud.gameObject);
        hrt.anchorMin = new Vector2(0f, 0f);
        hrt.anchorMax = new Vector2(1f, 0f);
        hrt.pivot = new Vector2(.5f, 0f);
        hrt.offsetMin = new Vector2(12f, 12f);
        hrt.offsetMax = new Vector2(-12f, 12f + HUD_H);

        statusDot = Panel("Dot", hud.transform, Bad);
        Place(statusDot.gameObject, new Vector2(0, 1f), new Vector2(0, 1f), new Vector2(24, -26), new Vector2(14, 14));

        liveStatus = Label("Status", hud.transform, "", 24, Ink, TextAnchor.UpperLeft, FontStyle.Bold);
        Place(liveStatus.gameObject, new Vector2(0, 1f), new Vector2(0, 1f), new Vector2(48, -16), new Vector2(520, 32));

        liveStats = Label("Stats", hud.transform, "", 19, Muted);
        var srt = RT(liveStats.gameObject);
        srt.anchorMin = new Vector2(0, 1f); srt.anchorMax = new Vector2(1, 1f); srt.pivot = new Vector2(0, 1f);
        srt.offsetMin = new Vector2(24, -104); srt.offsetMax = new Vector2(-24, -54);

        // Four controls in one row, sharing the width evenly.
        var row = Node("Buttons", hud.transform);
        var rrt = RT(row);
        rrt.anchorMin = new Vector2(0, 1f); rrt.anchorMax = new Vector2(1, 1f); rrt.pivot = new Vector2(.5f, 1f);
        rrt.offsetMin = new Vector2(24, -176); rrt.offsetMax = new Vector2(-24, -116);
        var hl = row.AddComponent<HorizontalLayoutGroup>();
        hl.spacing = 10; hl.childControlWidth = true; hl.childControlHeight = true;
        hl.childForceExpandWidth = true; hl.childForceExpandHeight = true;

        calibrateBtn = Btn("Calibrate", row.transform, "Calibrate", Accent, AccentHi, Color.white, 20,
                           OnCalibrate, out calibrateLabel);
        recordBtn = Btn("Record", row.transform, "Record take", Subtle, SubtleHi, Ink, 18, OnRecord, out recordLabel);
        livePreviewBtn = Btn("Preview", row.transform, "Preview take", Subtle, SubtleHi, Ink, 18,
                             OnPreview, out livePreviewLabel);
        Text ignore;
        var stop = Btn("Stop", row.transform, "Stop  [Esc]", Subtle, SubtleHi, Ink, 18, OnStop, out ignore);

        savedText = Label("Saved", hud.transform, "", 17, Good);
        var vrt = RT(savedText.gameObject);
        vrt.anchorMin = new Vector2(0, 0f); vrt.anchorMax = new Vector2(1, 0f); vrt.pivot = new Vector2(0, 0f);
        vrt.offsetMin = new Vector2(24, 10); vrt.offsetMax = new Vector2(-24, 64);

        // ---- countdown overlay: over the avatar side, readable from 2-3 m ----
        var ov = Panel("Countdown", liveScreen.transform, new Color(0f, 0f, 0f, 0.45f));
        ov.raycastTarget = false;
        countdownOverlay = ov.gameObject;
        var ort = RT(countdownOverlay);
        ort.anchorMin = new Vector2(cameraSplit, 0f); ort.anchorMax = new Vector2(1f, 1f);
        ort.offsetMin = Vector2.zero; ort.offsetMax = Vector2.zero;
        countdownNumber = Label("Number", countdownOverlay.transform, "", 300, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
        countdownNumber.raycastTarget = false;
        Fill(countdownNumber.gameObject, 0, 140, 0, 40);
        countdownCaption = Label("Caption", countdownOverlay.transform, "", 34, Color.white, TextAnchor.LowerCenter, FontStyle.Bold);
        countdownCaption.raycastTarget = false;
        Place(countdownCaption.gameObject, new Vector2(.5f, 0f), new Vector2(.5f, 0f), new Vector2(0, 70), new Vector2(760, 90));
        countdownOverlay.SetActive(false);

        // ---- REC badge: big and red, so you can see it is rolling ----
        var badge = Panel("RecBadge", liveScreen.transform, new Color(0.78f, 0.10f, 0.13f, 0.95f));
        badge.raycastTarget = false;
        Place(badge.gameObject, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-24, -24), new Vector2(280, 72));
        recBadge = Label("Text", badge.transform, "", 34, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
        recBadge.raycastTarget = false;
        Fill(recBadge.gameObject);
        recBadgeGO = badge.gameObject;
        recBadgeGO.SetActive(false);
    }

    void BuildProblem(Transform root)
    {
        problemScreen = Panel("Problem", root, Bg).gameObject;
        Fill(problemScreen);

        var card = Panel("Card", problemScreen.transform, Card);
        Place(card.gameObject, new Vector2(.5f, .5f), new Vector2(.5f, .5f), Vector2.zero, new Vector2(900, 620));

        problemHead = Label("Head", card.transform, "Camera unavailable", 44, Bad, TextAnchor.UpperLeft, FontStyle.Bold);
        Place(problemHead.gameObject, new Vector2(0, 1f), new Vector2(0, 1f), new Vector2(48, -40), new Vector2(800, 56));

        problemBody = Label("Body", card.transform, "", 20, Ink);
        Place(problemBody.gameObject, new Vector2(0, 1f), new Vector2(0, 1f), new Vector2(48, -110), new Vector2(804, 330));

        Text ignore;
        var settings = Btn("Settings", card.transform, "Open Windows camera settings", Accent, AccentHi, Color.white, 22,
                           OnOpenCameraSettings, out ignore);
        Place(settings.gameObject, new Vector2(.5f, 0f), new Vector2(.5f, 0f), new Vector2(0, 136), new Vector2(804, 64));

        var retry = Btn("Retry", card.transform, "Try again", Subtle, SubtleHi, Ink, 20, OnStart, out ignore);
        Place(retry.gameObject, new Vector2(0, 0f), new Vector2(0, 0f), new Vector2(48, 62), new Vector2(394, 56));

        var back = Btn("Back", card.transform, "Back to menu", Subtle, SubtleHi, Ink, 20, OnBackToMenu, out ignore);
        Place(back.gameObject, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-48, 62), new Vector2(394, 56));
    }

    // ------------------------------------------------------------ camera list
    void ShowCameraList()
    {
        foreach (var go in camButtons) Destroy(go);
        camButtons.Clear();

        var names = (vision != null && vision.CameraList != null)
                    ? vision.CameraList : new List<string>();

        if (names.Count == 0)
        {
            camPickStatus.gameObject.SetActive(true);
            camPickStatus.text = (vision != null && !string.IsNullOrEmpty(vision.CameraListError))
                ? vision.CameraListError
                : "No cameras found. Plug one in, or start Iriun on your phone, then press Start to retry.";
            camPickStatus.color = Warn;
            return;
        }

        camPickStatus.gameObject.SetActive(false);
        chosenCam = Mathf.Clamp(chosenCam, 1, names.Count);

        for (int i = 0; i < names.Count && i < 4; i++)
        {
            int n = i + 1;
            Text lbl;
            var b = Btn("Cam" + n, camRow, names[i], Subtle, SubtleHi, Ink, 22,
                        delegate { chosenCam = n; PaintCameraButtons(); }, out lbl);
            lbl.alignment = TextAnchor.MiddleLeft;
            Fill(lbl.gameObject, 22, 0, 12, 0);
            Place(b.gameObject, new Vector2(0, 1f), new Vector2(0, 1f), new Vector2(0, -i * 58), new Vector2(584, 50));
            camButtons.Add(b.gameObject);
        }
        PaintCameraButtons();
    }

    void PaintCameraButtons()
    {
        for (int i = 0; i < camButtons.Count; i++)
        {
            bool on = (i + 1) == chosenCam;
            var img = camButtons[i].GetComponent<Image>();
            var hov = camButtons[i].GetComponent<HoverTint>();
            if (hov != null) hov.Init(img, on ? Accent : Subtle, on ? AccentHi : SubtleHi);
            img.color = on ? Accent : Subtle;
            var txt = camButtons[i].GetComponentInChildren<Text>();
            if (txt != null) txt.color = on ? Color.white : Ink;
        }
    }

    // ---------------------------------------------------------------- actions
    void OnPreview()
    {
        if (motion == null) return;
        if (motion.IsPlaying) { motion.StopPlayback(); return; }
        if (!motion.StartPlayback())
        {
            savedNote = motion.LastError ?? "Nothing to preview.";
            savedNoteAt = Time.unscaledTime;
        }
    }

    void OnStart()
    {
        // Hand the rig back to the driver from a clean pose, not mid-replay.
        if (motion != null) motion.StopPlayback();
        if (vision == null) { Problem("Nothing to start", "VisionLauncher is missing from the scene."); return; }

        // The list may never have loaded (no cameras, or we could not ask).
        // Starting anyway on camera 1 is better than refusing to try.
        if (!vision.StartVision(chosenCam))
        {
            Problem("Vision program not found",
                    (string.IsNullOrEmpty(vision.LaunchError) ? "Could not start it." : vision.LaunchError)
                    + "\n\nIn a build, 'vision\\posestream-vision.exe' must sit next to the app.");
            return;
        }
        GoTo(Phase.Starting);
    }

    void OnStop()
    {
        EndCaptureSession();
        if (vision != null) vision.StopVision();
        GoTo(Phase.Menu);
        if (vision != null) vision.BeginListCameras();     // re-scan on the way back
    }

    void OnBackToMenu()
    {
        EndCaptureSession();
        if (vision != null) { vision.StopVision(); vision.BeginListCameras(); }
        GoTo(Phase.Menu);
    }

    void OnCalibrate()
    {
        if (driver == null) return;
        // Calibration reads the CURRENT bone rotations as the rest pose. During a
        // preview those are the replay's, written in LateUpdate -- calibrating
        // then would bake a frame of the old take in as "standing still".
        if (motion != null) motion.StopPlayback();
        driver.RequestCalibration();
    }

    /// <summary>Leaving the live view: never drop a take or leave a countdown armed.</summary>
    void EndCaptureSession()
    {
        recordAt = -1f;
        if (motion != null && motion.IsRecording)
        {
            bool ok = motion.StopAndSave();
            savedNote = ok ? "Saved  " + System.IO.Path.GetFileName(motion.LastSavePath) : "Not saved: " + motion.LastError;
            savedNoteAt = Time.unscaledTime;
        }
    }

    void OnRecord()
    {
        // MotionRecorder, not PoseRecorder: this has to work in the shipped app,
        // and PoseRecorder's GameObjectRecorder only exists in the Editor.
        if (motion == null) { savedNote = "No recorder in the scene."; savedNoteAt = Time.unscaledTime; return; }

        if (recordAt > 0f)                  // pressed again during the countdown: cancel
        {
            recordAt = -1f;
            savedNote = "Recording cancelled.";
            savedNoteAt = Time.unscaledTime;
            return;
        }

        if (motion.IsRecording)
        {
            bool ok = motion.StopAndSave();
            savedNote = ok
                ? "Saved  " + System.IO.Path.GetFileName(motion.LastSavePath)
                  + "\nin " + System.IO.Path.GetDirectoryName(motion.LastSavePath)
                : "Not saved: " + (motion.LastError ?? "unknown error");
            savedNoteAt = Time.unscaledTime;
            return;
        }

        // Count down first, so the take starts with you already in position
        // instead of walking back from the keyboard.
        motion.StopPlayback();
        recordAt = Time.unscaledTime + countdownSeconds;
        lastBeepSecond = -1;
        savedNote = "Get into position...";
        savedNoteAt = Time.unscaledTime;
    }

    string savedNote = "";
    float savedNoteAt = -999f;

    void OnQuit()
    {
        if (vision != null) vision.StopVision();
        Application.Quit();
    }

    void OnOpenCameraSettings()
    {
        // Deep-links straight to Settings > Privacy & security > Camera. A Win32
        // app gets no permission prompt of its own, so pointing at the one
        // global switch is the only thing that actually helps the user.
        Application.OpenURL("ms-settings:privacy-webcam");
    }

    // ----------------------------------------------------------------- phases
    void GoTo(Phase p)
    {
        phase = p;
        phaseSince = Time.unscaledTime;

        if (menuScreen != null)     menuScreen.SetActive(p == Phase.Menu);
        if (startingScreen != null) startingScreen.SetActive(p == Phase.Starting);
        if (liveScreen != null)     liveScreen.SetActive(p == Phase.Live);
        if (problemScreen != null)  problemScreen.SetActive(p == Phase.Problem);

        // Menu and live view share one layout: panel on the left, avatar on the
        // right. The starting and problem screens are opaque and full-window, so
        // the 3D view behind them does not matter.
        if (sceneCamera != null)
            sceneCamera.rect = (p == Phase.Live || p == Phase.Menu)
                ? new Rect(cameraSplit, 0f, 1f - cameraSplit, 1f)
                : new Rect(0f, 0f, 1f, 1f);

        if (p == Phase.Menu) camListShown = false;
    }

    void Problem(string head, string body)
    {
        problemTitle = head;
        problemBodyText = body;
        EndCaptureSession();
        if (vision != null) vision.StopVision();
        GoTo(Phase.Problem);
    }

    string WhyNoCamera()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("The camera did not start. On Windows a desktop app gets no");
        sb.AppendLine("permission popup -- there is one global switch instead, so the");
        sb.AppendLine("usual causes are:");
        sb.AppendLine();
        sb.AppendLine("  1.  Camera access is off for desktop apps.");
        sb.AppendLine("      Settings > Privacy & security > Camera >");
        sb.AppendLine("      \"Let desktop apps access your camera\".");
        sb.AppendLine();
        sb.AppendLine("  2.  Another app already has the camera (Teams, Zoom, Meet,");
        sb.AppendLine("      the Camera app). Close it and try again.");
        sb.AppendLine();
        sb.AppendLine("  3.  Using your phone? Iriun has to be running and connected");
        sb.AppendLine("      on the phone before you press Start.");

        string tail = (vision != null) ? vision.LastOutput : null;
        if (!string.IsNullOrEmpty(tail))
        {
            var lines = tail.TrimEnd().Split('\n');
            int take = Mathf.Min(3, lines.Length);
            sb.AppendLine();
            sb.AppendLine("It reported:");
            for (int i = lines.Length - take; i < lines.Length; i++)
                sb.AppendLine("  " + lines[i].Trim());
        }
        return sb.ToString();
    }

    // ----------------------------------------------------------------- update
    void Update()
    {
        // Esc: leave the live view, or quit from the menu.
        var kb = Keyboard.current;
        if (kb != null && kb.escapeKey.wasPressedThisFrame)
        {
            if (phase == Phase.Live || phase == Phase.Starting) OnStop();
            else if (phase == Phase.Problem) OnBackToMenu();
            else OnQuit();
        }

        // C / R / P: so you can calibrate, record and preview without reaching
        // for the mouse. Deliberately not Enter or Space -- those are the UI's
        // Submit keys and would also fire whichever button last had focus.
        if (kb != null)
        {
            if (phase == Phase.Live)
            {
                if (kb.cKey.wasPressedThisFrame && calibrateBtn != null && calibrateBtn.interactable) OnCalibrate();
                if (kb.rKey.wasPressedThisFrame && recordBtn != null && recordBtn.interactable) OnRecord();
                if (kb.pKey.wasPressedThisFrame && livePreviewBtn != null && livePreviewBtn.interactable) OnPreview();
            }
            else if (phase == Phase.Menu)
            {
                if (kb.pKey.wasPressedThisFrame && menuPreviewBtn != null && menuPreviewBtn.interactable) OnPreview();
            }
        }

        switch (phase)
        {
            case Phase.Menu:
                if (!camListShown && vision != null && vision.CameraListReady)
                {
                    camListShown = true;
                    ShowCameraList();
                }
                UpdateMenuPreview();
                break;

            case Phase.Starting:
                UpdateStarting();
                break;

            case Phase.Live:
                UpdateLive();
                break;

            case Phase.Problem:
                if (problemHead != null) problemHead.text = problemTitle;
                if (problemBody != null) problemBody.text = problemBodyText;
                break;
        }
    }

    void UpdateMenuPreview()
    {
        bool has = motion != null && motion.HasTake;
        bool playing = motion != null && motion.IsPlaying;

        if (menuPreviewBtn != null) menuPreviewBtn.interactable = has || playing;
        if (menuPreviewLabel != null)
            menuPreviewLabel.text = playing ? "Stop preview"
                                  : has ? "Preview last take  (" + motion.TakeLength.ToString("0.0") + "s)   [P]"
                                  : "Preview  -  record a take first";
        if (avatarCaption != null)
            avatarCaption.text = playing
                ? "Previewing take   " + motion.PlayPosition.ToString("0.0") + " / " + motion.TakeLength.ToString("0.0") + " s"
                : "Your avatar  -  press Start to drive it with the camera";
    }

    void UpdateStarting()
    {
        float waited = Time.unscaledTime - phaseSince;
        bool frames = feed != null && feed.Connected;
        bool pose = driver != null && driver.IsReceiving;

        if (frames || pose) { GoTo(Phase.Live); return; }

        // Died on its own: almost always the camera it could not open.
        if (vision != null && !vision.ManualInEditor && vision.ExitCode != null && waited > 1.5f)
        {
            Problem("Camera unavailable", WhyNoCamera());
            return;
        }

        if (waited > startTimeout)
        {
            Problem("Camera did not respond", WhyNoCamera());
            return;
        }

        if (startingBody != null)
        {
            string extra = (vision != null && vision.ManualInEditor)
                ? "\n\nEditor: launchInEditor is off, so run pose_sender.py yourself."
                : "";
            startingBody.text = "Opening the camera and loading the tracking model."
                              + "\nThe first start takes a few seconds."
                              + "\n\n" + waited.ToString("0") + "s" + extra;
        }
    }

    void UpdateLive()
    {
        // Lost the vision process while live.
        if (vision != null && !vision.ManualInEditor && vision.ExitCode != null)
        {
            Problem("Camera stopped", WhyNoCamera());
            return;
        }

        bool haveFrame = feed != null && feed.Texture != null && feed.Connected;
        if (camView != null)
        {
            camView.enabled = haveFrame;    // empty RawImage = solid white block
            if (haveFrame)
            {
                if (camView.texture != feed.Texture) camView.texture = feed.Texture;
                if (camFit != null && feed.Texture.height > 0)
                    camFit.aspectRatio = (float)feed.Texture.width / feed.Texture.height;
            }
        }
        if (camWaiting != null) camWaiting.gameObject.SetActive(!haveFrame);

        bool recv = driver != null && driver.IsReceiving;
        float cd = driver != null ? driver.CalibrateIn : 0f;
        bool cal = driver != null && driver.IsCalibrated;

        string status; Color col;
        if (!recv) { status = "Waiting for you"; col = Warn; }
        else if (cd > 0f) { status = "Hold still - " + Mathf.CeilToInt(cd); col = Warn; }
        else if (!cal) { status = "Ready - press Calibrate  (C)"; col = Warn; }
        else { status = "Tracking you"; col = Good; }

        // A preview overrides the live pose (it writes in LateUpdate, after the
        // driver), so say so rather than claiming we are tracking the user.
        bool playing = motion != null && motion.IsPlaying;
        if (playing) { status = "Previewing take - live paused"; col = Accent; }

        if (liveStatus != null) { liveStatus.text = status; liveStatus.color = col; }
        if (statusDot != null) statusDot.color = col;

        if (livePreviewBtn != null)
            livePreviewBtn.interactable = motion != null && (motion.HasTake || playing) && !motion.IsRecording;
        if (livePreviewLabel != null)
            livePreviewLabel.text = playing ? "Stop  [P]" : "Preview  [P]";

        if (liveStats != null)
        {
            string parts = "";
            if (driver != null)
                parts = (driver.driveArms ? "arms " : "") + (driver.driveLegs ? "legs " : "")
                      + (driver.driveHeadSpine ? "spine " : "") + (driver.driveFingers ? "fingers " : "")
                      + (driver.driveRoot ? "movement" : "");
            liveStats.text = (feed != null ? feed.Fps.ToString("0") + " fps from the camera\n" : "")
                           + "Driving: " + (parts.Trim().Length == 0 ? "nothing" : parts.Trim());
        }

        if (calibrateBtn != null)
        {
            calibrateBtn.interactable = recv && cd <= 0f;
            if (calibrateLabel != null) calibrateLabel.text = cal ? "Re-calibrate  [C]" : "Calibrate  [C]";
        }

        // Record is available in the BUILD too now, not just the Editor.
        // Record countdown reached zero: start rolling.
        if (recordAt > 0f && Time.unscaledTime >= recordAt)
        {
            recordAt = -1f;
            if (motion != null && motion.StartRecording()) { Beep(true); savedNote = ""; }
            else savedNote = "Cannot record: " + (motion != null ? motion.LastError : "no recorder");
            savedNoteAt = Time.unscaledTime;
        }

        // Calibration countdown just finished while data was flowing: say so.
        if (lastCd > 0f && cd <= 0f && recv) { calibratedFlashAt = Time.unscaledTime; Beep(true); }
        lastCd = cd;

        bool rec = motion != null && motion.IsRecording;
        bool counting = recordAt > 0f;
        if (recordLabel != null)
            recordLabel.text = rec ? "Save  " + motion.RecordedSeconds.ToString("0.0") + "s  [R]"
                             : counting ? "Cancel  [R]"
                             : "Record  [R]";

        // ---- big countdown over the avatar ----
        float remaining = 0f; string caption = null; Color numCol = Color.white;
        if (cd > 0f) { remaining = cd; caption = "Stand like the avatar and hold still"; numCol = Warn; }
        else if (counting) { remaining = recordAt - Time.unscaledTime; caption = "Recording starts in"; numCol = Bad; }
        bool flash = Time.unscaledTime - calibratedFlashAt < 1.0f;

        if (countdownOverlay != null)
        {
            bool show = remaining > 0f || flash;
            if (countdownOverlay.activeSelf != show) countdownOverlay.SetActive(show);
            if (remaining > 0f)
            {
                int secs = Mathf.CeilToInt(remaining);
                countdownNumber.text = secs.ToString();
                countdownNumber.color = numCol;
                countdownCaption.text = caption;
                if (secs != lastBeepSecond) { lastBeepSecond = secs; Beep(false); }
            }
            else
            {
                lastBeepSecond = -1;
                if (flash)
                {
                    countdownNumber.text = "GO";
                    countdownNumber.color = Good;
                    countdownCaption.text = "Calibrated - move around";
                }
            }
        }

        if (recBadgeGO != null)
        {
            if (recBadgeGO.activeSelf != rec) recBadgeGO.SetActive(rec);
            if (rec) recBadge.text = "REC  " + motion.RecordedSeconds.ToString("0.0") + "s";
        }
        if (recordBtn != null)
        {
            var img = recordBtn.GetComponent<Image>();
            var hov = recordBtn.GetComponent<HoverTint>();
            var face = rec ? Bad : Subtle;
            var faceHi = rec ? new Color(1f, 0.55f, 0.55f, 1f) : SubtleHi;
            if (hov != null) hov.Init(img, face, faceHi);
            if (img != null) img.color = face;
            recordBtn.interactable = motion != null;
        }

        if (savedText != null)
        {
            // Keep the path up long enough to actually read, then clear it.
            if (rec) savedText.text = "Recording " + motion.FrameCount + " frames...";
            else if (Time.unscaledTime - savedNoteAt < 12f) savedText.text = savedNote;
            else savedText.text = "";
            savedText.color = savedNote.StartsWith("Saved") || rec ? Good : Warn;
        }
    }

    void OnDisable()
    {
        // Never leave the game camera stuck on half the window.
        if (sceneCamera != null) sceneCamera.rect = new Rect(0f, 0f, 1f, 1f);
    }
}

/// <summary>Swaps an Image's colour on hover. Clearer than a ColorBlock tint
/// when the primary and secondary buttons start from very different colours.</summary>
public class HoverTint : MonoBehaviour,
    UnityEngine.EventSystems.IPointerEnterHandler, UnityEngine.EventSystems.IPointerExitHandler
{
    Image img; Color normal, hover;

    public void Init(Image image, Color normalColor, Color hoverColor)
    {
        img = image; normal = normalColor; hover = hoverColor;
        if (img != null) img.color = normal;
    }

    public void OnPointerEnter(UnityEngine.EventSystems.PointerEventData e)
    {
        if (img != null) img.color = hover;
    }

    public void OnPointerExit(UnityEngine.EventSystems.PointerEventData e)
    {
        if (img != null) img.color = normal;
    }
}
