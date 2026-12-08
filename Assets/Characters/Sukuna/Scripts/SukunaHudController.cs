using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Faithfully constructs and animates Sukuna's persistent lower-left VR HUD from the SVG mockup:
///  - Dark charcoal angled panel in the lower-left of the player's view.
///  - CURSED ENERGY bar (bright cyan #27C5F5 over dark teal #196A7D) that smoothly interpolates to its target.
///  - HEALTH bar (bright green #2CE636 over dark green #1D7A22) that drops on damage while a faint red
///    sliver quickly squeezes from the lost health width down to zero and shakes the health progress bar.
/// </summary>
[DisallowMultipleComponent]
public class SukunaHudController : MonoBehaviour
{
    [Header("References")]
    public SukunaStats stats;
    public Transform xrCamera;

    [Header("Lower-Left View Placement (Camera-Local Meters, Auto-Scaled)")]
    [Tooltip("Camera-local offset in meters (negative X = left, negative Y = bottom, positive Z = forward).")]
    public Vector3 cameraLocalOffsetMeters = new Vector3(-0.43f, -0.30f, 0.85f);
    [Tooltip("Perspectival tilt matching the SVG mockup's angled lower-left look.")]
    public Vector3 hudLocalEulerAngles = new Vector3(14f, 24f, 5f);
    [Tooltip("Physical UI scale factor in meters per UI pixel.")]
    public float hudScaleMetersPerPixel = 0.00058f;

    [Header("Animation Tuning")]
    [Tooltip("Smooth speed for the Cursed Energy bar moving to its target.")]
    public float ceSmoothSpeed = 12f;
    [Tooltip("Duration (seconds) for the faint red damage sliver to squeeze down to zero.")]
    public float damageSliverDuration = 0.32f;
    [Tooltip("Duration (seconds) of the health bar shake on taking damage.")]
    public float healthShakeDuration = 0.24f;
    [Tooltip("Shake amplitude in UI pixels.")]
    public float healthShakeAmplitudePx = 7f;

    // UI Elements
    private Canvas _hudCanvas;
    private SlantedBarGraphic _ceFillBar;
    private SlantedBarGraphic _healthFillBar;
    private SlantedBarGraphic _healthDamageSliver;
    private RectTransform _healthBarGroupRect;
    private Vector2 _healthBarBasePos;

    // Accessibility theming (GameSettings: High Contrast / Simplified Text / Legible Text)
    private RectTransform _canvasRect;
    private Image _panelImage;
    private Text _ceLabel;
    private Text _healthLabel;
    private SlantedBarGraphic _ceTrack;
    private SlantedBarGraphic _healthTrack;

    // Runtime animation state
    private float _displayedCe01 = 1f;
    private float _sliverStart01;
    private float _sliverEnd01;
    private float _sliverTimer;
    private float _shakeTimer;
    private float _worldScale = 1f;

    private void Awake()
    {
        if (stats == null)
            stats = GetComponent<SukunaStats>();

        var bodyDriver = GetComponent<SukunaBodyTrackingDriver>();
        if (xrCamera == null && bodyDriver != null && bodyDriver.xrCamera != null)
            xrCamera = bodyDriver.xrCamera;
        if (xrCamera == null && Camera.main != null)
            xrCamera = Camera.main.transform;

        DetectWorldScale();
        BuildHudCanvas();
    }

    private void OnEnable()
    {
        if (stats != null)
            stats.OnHealthDamaged += HandleHealthDamaged;
        GameSettings.Changed += HandleSettingsChanged;
        ApplyAccessibilityTheme();
    }

    private void OnDisable()
    {
        if (stats != null)
            stats.OnHealthDamaged -= HandleHealthDamaged;
        GameSettings.Changed -= HandleSettingsChanged;
    }

    private void Start()
    {
        if (stats != null)
        {
            _displayedCe01 = stats.CursedEnergyNormalized;
            if (_ceFillBar != null) _ceFillBar.SetRange(0f, _displayedCe01);
            if (_healthFillBar != null) _healthFillBar.SetRange(0f, stats.HealthNormalized);
        }
    }

    private void DetectWorldScale()
    {
        // Note: When parented to xrCamera (which is already under XR Origin at scale 100),
        // camera-local coordinates are in real-world meters (scale 1)!
        // If not parented to xrCamera, fall back to world scale.
        _worldScale = 1f;
    }

    private void BuildHudCanvas()
    {
        GameObject canvasGo = new GameObject("Sukuna_LowerLeft_HUD");
        if (xrCamera != null)
        {
            canvasGo.transform.SetParent(xrCamera, false);
            canvasGo.transform.localPosition = cameraLocalOffsetMeters;
            canvasGo.transform.localRotation = Quaternion.Euler(hudLocalEulerAngles);
        }

        _hudCanvas = canvasGo.AddComponent<Canvas>();
        _hudCanvas.renderMode = RenderMode.WorldSpace;
        _hudCanvas.worldCamera = xrCamera != null ? xrCamera.GetComponent<Camera>() : Camera.main;
        _hudCanvas.sortingOrder = 100;

        RectTransform canvasRect = canvasGo.GetComponent<RectTransform>();
        _canvasRect = canvasRect;
        canvasRect.sizeDelta = new Vector2(360f, 152f);
        float s = hudScaleMetersPerPixel * _worldScale;
        canvasRect.localScale = new Vector3(s, s, s);

        // Dark charcoal backing plate matching the SVG mockup (#343436)
        GameObject panelGo = new GameObject("HUD_Panel");
        panelGo.transform.SetParent(canvasGo.transform, false);
        Image panelImg = panelGo.AddComponent<Image>();
        _panelImage = panelImg;
        panelImg.color = new Color(0.205f, 0.205f, 0.215f, 0.94f);
        RectTransform panelRect = panelGo.GetComponent<RectTransform>();
        panelRect.anchorMin = Vector2.zero;
        panelRect.anchorMax = Vector2.one;
        panelRect.offsetMin = Vector2.zero;
        panelRect.offsetMax = Vector2.zero;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font == null)
            font = Resources.GetBuiltinResource<Font>("Arial.ttf");

        // --- TOP SECTION: CURSED ENERGY ---
        _ceLabel = CreateLabel(panelGo.transform, "CE_Label", "CURSED ENERGY", font, 20, new Vector2(18f, -8f), new Vector2(324f, 26f));

        GameObject ceTrackGo = CreateBarContainer(panelGo.transform, "CE_BarGroup", new Vector2(18f, -36f), new Vector2(324f, 22f));
        // Dark teal empty CE track (#196A7D)
        SlantedBarGraphic ceTrack = CreateSlantedGraphic(ceTrackGo.transform, "CE_Track", new Color(0.098f, 0.416f, 0.490f, 1f), -9f);
        _ceTrack = ceTrack;
        ceTrack.SetRange(0f, 1f);
        // Bright cyan CE fill (#27C5F5)
        _ceFillBar = CreateSlantedGraphic(ceTrackGo.transform, "CE_Fill", new Color(0.153f, 0.773f, 0.961f, 1f), -9f);
        _ceFillBar.SetRange(0f, 1f);

        // --- BOTTOM SECTION: HEALTH ---
        _healthLabel = CreateLabel(panelGo.transform, "Health_Label", "HEALTH", font, 30, new Vector2(18f, -66f), new Vector2(324f, 36f));

        GameObject hpGroupGo = CreateBarContainer(panelGo.transform, "Health_BarGroup", new Vector2(18f, -108f), new Vector2(324f, 28f));
        _healthBarGroupRect = hpGroupGo.GetComponent<RectTransform>();
        _healthBarBasePos = _healthBarGroupRect.anchoredPosition;

        // Dark green empty health track (#1D7A22)
        SlantedBarGraphic hpTrack = CreateSlantedGraphic(hpGroupGo.transform, "Health_Track", new Color(0.114f, 0.478f, 0.133f, 1f), -10f);
        _healthTrack = hpTrack;
        hpTrack.SetRange(0f, 1f);
        // Bright green health fill (#2CE636)
        _healthFillBar = CreateSlantedGraphic(hpGroupGo.transform, "Health_Fill", new Color(0.173f, 0.902f, 0.212f, 1f), -10f);
        _healthFillBar.SetRange(0f, 1f);
        // Faint red damage sliver that squeezes from lost health width down to zero
        _healthDamageSliver = CreateSlantedGraphic(hpGroupGo.transform, "Health_DamageSliver", new Color(1.0f, 0.18f, 0.18f, 0.58f), -10f);
        _healthDamageSliver.SetRange(0f, 0f);
    }

    private static Text CreateLabel(Transform parent, string name, string content, Font font, int fontSize, Vector2 topLeftPos, Vector2 size)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        Text txt = go.AddComponent<Text>();
        txt.text = content;
        txt.font = font;
        txt.fontSize = fontSize;
        txt.fontStyle = FontStyle.BoldAndItalic;
        txt.color = Color.white;
        txt.alignment = TextAnchor.MiddleLeft;
        txt.horizontalOverflow = HorizontalWrapMode.Overflow;
        txt.verticalOverflow = VerticalWrapMode.Overflow;

        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = topLeftPos;
        rt.sizeDelta = size;
        return txt;
    }

    private static GameObject CreateBarContainer(Transform parent, string name, Vector2 topLeftPos, Vector2 size)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        RectTransform rt = go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = topLeftPos;
        rt.sizeDelta = size;
        return go;
    }

    private static SlantedBarGraphic CreateSlantedGraphic(Transform parent, string name, Color color, float slantOffset)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        SlantedBarGraphic g = go.AddComponent<SlantedBarGraphic>();
        g.color = color;
        g.topSlantOffset = slantOffset;
        g.raycastTarget = false;

        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        return g;
    }

    private void HandleSettingsChanged(SettingsChange change)
    {
        if ((change & (SettingsChange.Contrast | SettingsChange.Text)) != 0)
            ApplyAccessibilityTheme();
    }

    /// <summary>
    /// Re-styles the HUD for the current accessibility settings:
    ///  - High Contrast: opaque black panel with white border, outlined text, darker tracks behind brighter fills.
    ///  - Simplified Text: upright bold font (no italics) in sentence case.
    ///  - Legible Text: larger labels and a 20% larger HUD.
    /// </summary>
    private void ApplyAccessibilityTheme()
    {
        if (_panelImage == null)
            return;

        bool hc = GameSettings.HighContrast;

        _panelImage.color = hc ? Color.black : new Color(0.205f, 0.205f, 0.215f, 0.94f);
        UiTheme.SetOutline(_panelImage, Color.white, hc ? 3f : 0f);

        if (_ceTrack != null)
            _ceTrack.color = hc ? new Color(0.02f, 0.16f, 0.20f, 1f) : new Color(0.098f, 0.416f, 0.490f, 1f);
        if (_ceFillBar != null)
            _ceFillBar.color = hc ? new Color(0.35f, 0.90f, 1f, 1f) : new Color(0.153f, 0.773f, 0.961f, 1f);
        if (_healthTrack != null)
            _healthTrack.color = hc ? new Color(0.03f, 0.18f, 0.04f, 1f) : new Color(0.114f, 0.478f, 0.133f, 1f);
        if (_healthFillBar != null)
            _healthFillBar.color = hc ? new Color(0.35f, 1f, 0.35f, 1f) : new Color(0.173f, 0.902f, 0.212f, 1f);
        if (_healthDamageSliver != null)
            _healthDamageSliver.color = hc ? new Color(1f, 0.1f, 0.1f, 0.9f) : new Color(1.0f, 0.18f, 0.18f, 0.58f);

        StyleLabel(_ceLabel, "Cursed Energy", 20, hc);
        StyleLabel(_healthLabel, "Health", 30, hc);

        if (_canvasRect != null)
        {
            float s = hudScaleMetersPerPixel * _worldScale * (GameSettings.LegibleText ? 1.2f : 1f);
            _canvasRect.localScale = new Vector3(s, s, s);
        }
    }

    private static void StyleLabel(Text label, string content, int baseSize, bool highContrast)
    {
        if (label == null)
            return;
        label.text = UiTheme.Caps(content);
        label.fontSize = UiTheme.FontSize(baseSize);
        label.fontStyle = GameSettings.SimplifiedText ? FontStyle.Bold : FontStyle.BoldAndItalic;
        label.color = Color.white;
        UiTheme.SetOutline(label, Color.black, highContrast ? 1.5f : 0f);
    }

    private void HandleHealthDamaged(float oldHealth, float newHealth, float maxHealth)
    {
        if (maxHealth <= 0f) return;

        float old01 = Mathf.Clamp01(oldHealth / maxHealth);
        float new01 = Mathf.Clamp01(newHealth / maxHealth);

        // If a sliver is already squeezing, keep its current outer edge so rapid hits stack cleanly
        float currentOuter = _sliverTimer > 0f ? Mathf.Max(_sliverEnd01, old01) : old01;
        _sliverStart01 = new01;
        _sliverEnd01 = currentOuter;
        _sliverTimer = damageSliverDuration;
        _shakeTimer = healthShakeDuration;

        if (_healthFillBar != null)
            _healthFillBar.SetRange(0f, new01);
        if (_healthDamageSliver != null)
            _healthDamageSliver.SetRange(_sliverStart01, _sliverEnd01);
    }

    private void Update()
    {
        if (stats == null)
            return;

        float dt = Time.deltaTime;

        // 1. Cursed Energy: smoothly move CE bar to target with no extra animation
        float targetCe01 = stats.CursedEnergyNormalized;
        float ceLerp = 1f - Mathf.Exp(-ceSmoothSpeed * dt);
        _displayedCe01 = Mathf.Lerp(_displayedCe01, targetCe01, ceLerp);
        if (_ceFillBar != null)
            _ceFillBar.SetRange(0f, _displayedCe01);

        // 2. Health fill
        float targetHp01 = stats.HealthNormalized;
        if (_healthFillBar != null)
            _healthFillBar.SetRange(0f, targetHp01);

        // 3. Faint red damage sliver squeezing width from lost health down to zero
        if (_sliverTimer > 0f)
        {
            _sliverTimer -= dt;
            float t = 1f - Mathf.Clamp01(_sliverTimer / Mathf.Max(0.001f, damageSliverDuration));
            // Smooth ease-out squeeze toward _sliverStart01
            float eased = 1f - (1f - t) * (1f - t);
            float curEnd = Mathf.Lerp(_sliverEnd01, _sliverStart01, eased);
            if (_healthDamageSliver != null)
                _healthDamageSliver.SetRange(_sliverStart01, curEnd);
        }
        else if (_healthDamageSliver != null)
        {
            _healthDamageSliver.SetRange(0f, 0f);
        }

        // 4. Health progress bar shake on damage
        if (_healthBarGroupRect != null)
        {
            if (_shakeTimer > 0f)
            {
                _shakeTimer -= dt;
                float decay = Mathf.Clamp01(_shakeTimer / Mathf.Max(0.001f, healthShakeDuration));
                float amp = healthShakeAmplitudePx * decay;
                Vector2 jitter = new Vector2(
                    Mathf.Sin(Time.time * 85f) * amp,
                    Mathf.Cos(Time.time * 110f) * amp * 0.65f
                );
                _healthBarGroupRect.anchoredPosition = _healthBarBasePos + jitter;
            }
            else
            {
                _healthBarGroupRect.anchoredPosition = _healthBarBasePos;
            }
        }
    }
}
