using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

/// <summary>Color set for one theme (normal or high contrast).</summary>
public struct UiPalette
{
    public Color PanelBg;
    public Color PanelBorder;
    public Color Text;
    public Color SubText;
    public Color Accent;
    public Color AccentText;
    public Color ButtonBg;
    public Color ButtonHover;
    public Color ButtonPressed;
    public Color ButtonText;
    public Color ButtonHoverText;
    public Color FocusRing;
    public Color ToggleOff;
    public Color ToggleOn;
    public Color KnobOff;
    public Color KnobOn;
    public Color ToggleOffText;
    public Color ToggleOnText;
    public Color SliderTrack;
    public Color SliderFill;
    public Color Divider;
    public bool UseOutlines;
}

/// <summary>
/// Shared look-and-feel for every runtime-built menu (settings, achievements, tutorials, mentor dialog).
/// Reads <see cref="GameSettings"/> so accessibility modes apply consistently everywhere.
/// </summary>
public static class UiTheme
{
    public static readonly Color SukunaRed = Hex(0xE0314B);
    public static readonly Color GojoBlue = Hex(0x3FA9F5);
    public static readonly Color HighContrastYellow = Hex(0xFFD400);

    private static Font _font;
    private static Material _overlayMaterial;

    // ---------- Text ----------

    /// <summary>Multiplier applied to every font size (Legible Text mode).</summary>
    public static float TextScale => GameSettings.LegibleText ? 1.35f : 1f;

    public static int FontSize(int baseSize) => Mathf.RoundToInt(baseSize * TextScale);

    /// <summary>Headings: stylized bold-italic normally; upright bold in Simplified Text mode.</summary>
    public static FontStyle HeadingStyle => GameSettings.SimplifiedText ? FontStyle.Bold : FontStyle.BoldAndItalic;

    /// <summary>Body copy: italic normally (anime style); upright regular in Simplified Text mode.</summary>
    public static FontStyle BodyStyle => GameSettings.SimplifiedText ? FontStyle.Normal : FontStyle.Italic;

    public static float LineSpacing => GameSettings.SimplifiedText ? 1.2f : 1f;

    /// <summary>ALL CAPS normally; the original (sentence/title case) text in Simplified Text mode.</summary>
    public static string Caps(string s) => GameSettings.SimplifiedText || s == null ? s : s.ToUpperInvariant();

    public static Font Font
    {
        get
        {
            if (_font == null)
            {
                _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (_font == null)
                    _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
            return _font;
        }
    }

    // ---------- Colors ----------

    public static Color CharacterColor(PlayableCharacter c) => c == PlayableCharacter.Gojo ? GojoBlue : SukunaRed;

    public static UiPalette Current => GameSettings.HighContrast ? HighContrastPalette() : NormalPalette(CharacterColor(GameSettings.Character));

    private static UiPalette NormalPalette(Color accent)
    {
        return new UiPalette
        {
            PanelBg = new Color(0.11f, 0.11f, 0.12f, 0.96f),
            PanelBorder = accent,
            Text = Color.white,
            SubText = new Color(0.78f, 0.78f, 0.82f, 1f),
            Accent = accent,
            AccentText = Color.white,
            ButtonBg = new Color(0.21f, 0.21f, 0.23f, 1f),
            ButtonHover = new Color(0.30f, 0.30f, 0.33f, 1f),
            ButtonPressed = new Color(0.40f, 0.40f, 0.44f, 1f),
            ButtonText = Color.white,
            ButtonHoverText = Color.white,
            FocusRing = Color.white,
            ToggleOff = new Color(0.36f, 0.36f, 0.39f, 1f),
            ToggleOn = accent,
            KnobOff = new Color(0.85f, 0.85f, 0.88f, 1f),
            KnobOn = Color.white,
            ToggleOffText = new Color(0.9f, 0.9f, 0.92f, 1f),
            ToggleOnText = Color.white,
            SliderTrack = new Color(0.32f, 0.32f, 0.35f, 1f),
            SliderFill = accent,
            Divider = new Color(1f, 1f, 1f, 0.12f),
            UseOutlines = false
        };
    }

    private static UiPalette HighContrastPalette()
    {
        return new UiPalette
        {
            PanelBg = Color.black,
            PanelBorder = Color.white,
            Text = Color.white,
            SubText = Color.white,
            Accent = HighContrastYellow,
            AccentText = Color.black,
            ButtonBg = Color.black,
            ButtonHover = HighContrastYellow,
            ButtonPressed = Color.white,
            ButtonText = Color.white,
            ButtonHoverText = Color.black,
            FocusRing = HighContrastYellow,
            ToggleOff = Color.black,
            ToggleOn = HighContrastYellow,
            KnobOff = Color.white,
            KnobOn = Color.black,
            ToggleOffText = Color.white,
            ToggleOnText = Color.black,
            SliderTrack = new Color(0.25f, 0.25f, 0.25f, 1f),
            SliderFill = HighContrastYellow,
            Divider = Color.white,
            UseOutlines = true
        };
    }

    public static Color Hex(uint rgb, float a = 1f)
    {
        return new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, a);
    }

    // ---------- Rendering ----------

    /// <summary>UI material that ignores depth so menus are never hidden inside buildings or enemies.</summary>
    public static Material OverlayMaterial
    {
        get
        {
            if (_overlayMaterial == null)
            {
                _overlayMaterial = new Material(Canvas.GetDefaultCanvasMaterial());
                _overlayMaterial.name = "M_UI_Overlay_Runtime";
                _overlayMaterial.SetInt("unity_GUIZTestMode", (int)CompareFunction.Always);
            }
            return _overlayMaterial;
        }
    }

    // ---------- Builders ----------

    public static RectTransform CreateRect(Transform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    /// <summary>Positions a rect by its top-left corner (pixels, y grows downward) inside its parent.</summary>
    public static void SetTopLeft(RectTransform rt, float x, float y, float w, float h)
    {
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(x, -y);
        rt.sizeDelta = new Vector2(w, h);
    }

    public static void Stretch(RectTransform rt, float inset = 0f)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = new Vector2(inset, inset);
        rt.offsetMax = new Vector2(-inset, -inset);
    }

    public static Image CreateImage(Transform parent, string name, Color color)
    {
        RectTransform rt = CreateRect(parent, name);
        Image img = rt.gameObject.AddComponent<Image>();
        img.color = color;
        img.raycastTarget = false;
        img.material = OverlayMaterial;
        return img;
    }

    public static SlantedBarGraphic CreateSlanted(Transform parent, string name, Color color, float slant)
    {
        RectTransform rt = CreateRect(parent, name);
        SlantedBarGraphic g = rt.gameObject.AddComponent<SlantedBarGraphic>();
        g.color = color;
        g.topSlantOffset = slant;
        g.raycastTarget = false;
        g.material = OverlayMaterial;
        g.SetRange(0f, 1f);
        return g;
    }

    public static Text CreateText(Transform parent, string name, string content, int baseSize, bool heading, Color color, TextAnchor align = TextAnchor.UpperLeft)
    {
        RectTransform rt = CreateRect(parent, name);
        Text t = rt.gameObject.AddComponent<Text>();
        t.font = Font;
        t.text = content;
        t.fontSize = FontSize(baseSize);
        t.fontStyle = heading ? HeadingStyle : BodyStyle;
        t.lineSpacing = LineSpacing;
        t.color = color;
        t.alignment = align;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        t.material = OverlayMaterial;
        return t;
    }

    /// <summary>Creates wrapped text at (x, y) with width w and sizes its height to fit. Returns the height used.</summary>
    public static float CreateFittedText(Transform parent, string name, string content, int baseSize, bool heading, Color color,
        float x, float y, float w, out Text text, TextAnchor align = TextAnchor.UpperLeft)
    {
        text = CreateText(parent, name, content, baseSize, heading, color, align);
        RectTransform rt = text.rectTransform;
        SetTopLeft(rt, x, y, w, 10f);
        float h = Mathf.Ceil(Mathf.Max(text.preferredHeight, text.fontSize * 1.15f));
        rt.sizeDelta = new Vector2(w, h);
        return h;
    }

    /// <summary>Adds (or updates) an outline effect; disabled when distance is 0.</summary>
    public static Outline SetOutline(Graphic g, Color color, float distance)
    {
        if (g == null) return null;
        Outline o = g.GetComponent<Outline>();
        if (o == null)
            o = g.gameObject.AddComponent<Outline>();
        o.effectColor = color;
        o.effectDistance = new Vector2(distance, -distance);
        o.useGraphicAlpha = false;
        o.enabled = distance > 0f;
        return o;
    }
}
