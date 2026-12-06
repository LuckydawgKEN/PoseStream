using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// On-screen interface: the emote list, the controls, and a caption naming the
/// emote that is playing.
///
/// The caption matters more than it looks. The argument this demo makes is
/// "the locomotion is stock, the emotes are ours", and that is invisible unless
/// the screen says so while the emote plays.
///
/// Built in code, like the capture app's interface, so there are no prefabs or
/// scene references to come unwired, and it works in a standalone build.
/// </summary>
public class GameHud : MonoBehaviour
{
    public EmoteCharacter character;

    static readonly Color Panel = new Color(0.086f, 0.106f, 0.149f, 0.94f);
    static readonly Color Ink = new Color(0.91f, 0.94f, 0.97f, 1f);
    static readonly Color Muted = new Color(0.74f, 0.79f, 0.86f, 1f);
    static readonly Color Accent = new Color(0.20f, 0.65f, 1.00f, 1f);

    Font font;
    Text caption, captionSub;
    GameObject captionBox;

    void Start()
    {
        if (character == null) character = Object.FindFirstObjectByType<EmoteCharacter>();
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        Build();
    }

    static RectTransform RT(GameObject g) { return (RectTransform)g.transform; }

    GameObject Node(string name, Transform parent)
    {
        var g = new GameObject(name, typeof(RectTransform));
        g.transform.SetParent(parent, false);
        return g;
    }

    Image Box(string name, Transform parent, Color c)
    {
        var i = Node(name, parent).AddComponent<Image>();
        i.color = c; i.raycastTarget = false;
        return i;
    }

    Text Label(string name, Transform parent, string s, int size, Color c, TextAnchor a, FontStyle st = FontStyle.Normal)
    {
        var t = Node(name, parent).AddComponent<Text>();
        t.font = font; t.text = s; t.fontSize = size; t.color = c;
        t.alignment = a; t.fontStyle = st; t.raycastTarget = false;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        return t;
    }

    static void Place(GameObject g, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
    {
        var rt = RT(g);
        rt.anchorMin = rt.anchorMax = anchor; rt.pivot = pivot;
        rt.anchoredPosition = pos; rt.sizeDelta = size;
    }

    static void Fill(GameObject g, float l = 0, float b = 0, float r = 0, float t = 0)
    {
        var rt = RT(g);
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(l, b); rt.offsetMax = new Vector2(-r, -t);
    }

    void Build()
    {
        var go = new GameObject("HUD", typeof(RectTransform));
        go.transform.SetParent(transform, false);
        var canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.pixelPerfect = true;
        var scaler = go.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1600, 900);
        scaler.matchWidthOrHeight = 0.5f;

        // ---- emote list, top left ----
        int n = character != null ? character.Emotes.Count : 0;
        float h = 92f + Mathf.Max(1, n) * 34f;
        var panel = Box("Emotes", go.transform, Panel);
        Place(panel.gameObject, new Vector2(0, 1), new Vector2(0, 1), new Vector2(24, -24), new Vector2(400, h));

        Label("Title", panel.transform, "EMOTES", 20, Ink, TextAnchor.UpperLeft, FontStyle.Bold)
            .rectTransform.anchoredPosition = new Vector2(0, 0);
        Place(panel.transform.Find("Title").gameObject, new Vector2(0, 1), new Vector2(0, 1), new Vector2(22, -18), new Vector2(360, 26));
        var sub = Label("Sub", panel.transform, "captured with PoseStream", 16, Accent, TextAnchor.UpperLeft);
        Place(sub.gameObject, new Vector2(0, 1), new Vector2(0, 1), new Vector2(22, -44), new Vector2(360, 22));

        for (int i = 0; i < n; i++)
        {
            var e = character.Emotes[i];
            string key = e.key.ToString().Replace("Alpha", "");
            var row = Label("E" + i, panel.transform, "[" + key + "]   " + e.name, 19,
                            e.clip != null ? Ink : new Color(1f, 0.55f, 0.45f, 1f), TextAnchor.UpperLeft);
            Place(row.gameObject, new Vector2(0, 1), new Vector2(0, 1), new Vector2(22, -74 - i * 34), new Vector2(360, 28));
        }
        if (n == 0)
        {
            var none = Label("None", panel.transform, "No emotes imported yet.", 18, new Color(1f, 0.72f, 0.2f), TextAnchor.UpperLeft);
            Place(none.gameObject, new Vector2(0, 1), new Vector2(0, 1), new Vector2(22, -74), new Vector2(360, 28));
        }

        // ---- controls, bottom left ----
        var ctrl = Box("Controls", go.transform, Panel);
        Place(ctrl.gameObject, new Vector2(0, 0), new Vector2(0, 0), new Vector2(24, 24), new Vector2(400, 120));
        string runHint = (character != null && character.CanRun)
            ? (character.holdToRun ? "Shift  run" : "Shift  toggle run")
            : "Shift  run (no run clip)";
        var c1 = Label("C1", ctrl.transform, "WASD  move      " + runHint + "      Esc  cancel", 17, Muted, TextAnchor.UpperLeft);
        Place(c1.gameObject, new Vector2(0, 1), new Vector2(0, 1), new Vector2(22, -20), new Vector2(360, 24));
        var c2 = Label("C2", ctrl.transform, "Right-drag  look around      Wheel  zoom", 17, Muted, TextAnchor.UpperLeft);
        Place(c2.gameObject, new Vector2(0, 1), new Vector2(0, 1), new Vector2(22, -48), new Vector2(360, 24));
        string jumpHint = (character != null && character.CanJump) ? "Space  jump      " : "";
        var c3 = Label("C3", ctrl.transform, jumpHint + "Number keys  emote", 17, Muted, TextAnchor.UpperLeft);
        Place(c3.gameObject, new Vector2(0, 1), new Vector2(0, 1), new Vector2(22, -72), new Vector2(360, 24));

        // ---- caption, bottom centre: only while an emote plays ----
        captionBox = Box("Caption", go.transform, new Color(0.03f, 0.04f, 0.06f, 0.82f)).gameObject;
        Place(captionBox, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 40), new Vector2(760, 86));
        caption = Label("Name", captionBox.transform, "", 30, Ink, TextAnchor.UpperCenter, FontStyle.Bold);
        Place(caption.gameObject, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -12), new Vector2(720, 36));
        captionSub = Label("Sub", captionBox.transform, "", 18, Accent, TextAnchor.UpperCenter);
        Place(captionSub.gameObject, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -50), new Vector2(720, 26));
        captionBox.SetActive(false);
    }

    void Update()
    {
        if (character == null || captionBox == null) return;
        bool on = character.IsEmoting && !string.IsNullOrEmpty(character.CurrentEmote);
        if (captionBox.activeSelf != on) captionBox.SetActive(on);
        if (on)
        {
            caption.text = character.CurrentEmote;
            captionSub.text = "motion captured with PoseStream  -  not a stock animation";
        }
    }
}
