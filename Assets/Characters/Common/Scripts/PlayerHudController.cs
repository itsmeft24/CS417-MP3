using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Shared persistent lower-left VR HUD for any playable character (Sukuna, Satoru, etc.).
/// Displays Cursed Energy (smooth cyan bar), Health (green bar with red damage sliver & shake) and
/// Combo (orange bar that grows with each landed hit, pulses when full, and shatters back to zero on damage).
/// </summary>
[DisallowMultipleComponent]
public class PlayerHudController : MonoBehaviour
{
    [Header("References")]
    public PlayerStats stats;
    public Transform xrCamera;

    [Header("Lower-Left View Placement (Camera-Local Meters)")]
    public Vector3 cameraLocalOffsetMeters = new Vector3(-0.43f, -0.30f, 0.85f);
    public Vector3 hudLocalEulerAngles = new Vector3(14f, 24f, 5f);
    public float hudScaleMetersPerPixel = 0.00058f;

    [Header("Animation Tuning")]
    public float ceSmoothSpeed = 12f;
    public float damageSliverDuration = 0.36f;
    public float healthShakeDuration = 0.38f;
    public float healthShakeAmplitudePx = 18f;
    public float comboSmoothSpeed = 14f;
    [Tooltip("Seconds for the lost-combo sliver to drain after taking damage.")]
    public float comboResetDuration = 0.45f;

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
    private Text _experienceLabel;
    private int _shownExperience = -1;
    private SlantedBarGraphic _ceTrack;
    private SlantedBarGraphic _healthTrack;

    // Combo bar
    private Text _comboLabel;
    private Text _comboCountText;
    private SlantedBarGraphic _comboTrack;
    private SlantedBarGraphic _comboFill;
    private SlantedBarGraphic _comboLostSliver;
    private RectTransform _comboGroupRect;
    private Vector2 _comboBasePos;
    private float _displayedCombo01;
    private float _comboLostFrom01;
    private float _comboLostTimer;
    private float _comboShakeTimer;
    private float _comboPopTimer;
    private int _shownComboHits = -1;
    private bool _shownComboFull;

    private float _displayedCe01 = 1f;
    private float _sliverStart01;
    private float _sliverEnd01;
    private float _sliverTimer;
    private float _shakeTimer;

    protected virtual void Awake()
    {
        if (stats == null)
            stats = GetComponent<PlayerStats>();

        var bodyDriver = GetComponent<PlayerBodyTrackingDriver>();
        if (xrCamera == null && bodyDriver != null && bodyDriver.xrCamera != null)
            xrCamera = bodyDriver.xrCamera;
        if (xrCamera == null && Camera.main != null)
            xrCamera = Camera.main.transform;

        BuildHudCanvas();
    }

    protected virtual void OnEnable()
    {
        if (_hudCanvas != null)
            _hudCanvas.gameObject.SetActive(true);
        if (stats != null)
        {
            stats.OnHealthDamaged += HandleHealthDamaged;
            stats.OnComboChanged += HandleComboChanged;
            stats.OnComboReset += HandleComboReset;
        }
        GameSettings.Changed += HandleSettingsChanged;
        ApplyAccessibilityTheme();
    }

    protected virtual void OnDisable()
    {
        if (_hudCanvas != null)
            _hudCanvas.gameObject.SetActive(false);
        if (stats != null)
        {
            stats.OnHealthDamaged -= HandleHealthDamaged;
            stats.OnComboChanged -= HandleComboChanged;
            stats.OnComboReset -= HandleComboReset;
        }
        GameSettings.Changed -= HandleSettingsChanged;
    }

    protected virtual void Start()
    {
        if (stats != null)
        {
            _displayedCe01 = stats.CursedEnergyNormalized;
            if (_ceFillBar != null) _ceFillBar.SetRange(0f, _displayedCe01);
            if (_healthFillBar != null) _healthFillBar.SetRange(0f, stats.HealthNormalized);
            _displayedCombo01 = stats.ComboNormalized;
            if (_comboFill != null) _comboFill.SetRange(0f, _displayedCombo01);
        }
    }

    private void BuildHudCanvas()
    {
        GameObject canvasGo = new GameObject($"{gameObject.name}_LowerLeft_HUD");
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
        canvasRect.sizeDelta = new Vector2(360f, 204f);
        canvasRect.localScale = Vector3.one * hudScaleMetersPerPixel;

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

        _ceLabel = CreateLabel(panelGo.transform, "CE_Label", "CURSED ENERGY", font, 20, new Vector2(18f, -8f), new Vector2(324f, 26f));
        GameObject ceTrackGo = CreateBarContainer(panelGo.transform, "CE_BarGroup", new Vector2(18f, -36f), new Vector2(324f, 22f));
        SlantedBarGraphic ceTrack = CreateSlantedGraphic(ceTrackGo.transform, "CE_Track", new Color(0.098f, 0.416f, 0.490f, 1f), -9f);
        _ceTrack = ceTrack;
        ceTrack.SetRange(0f, 1f);
        _ceFillBar = CreateSlantedGraphic(ceTrackGo.transform, "CE_Fill", new Color(0.153f, 0.773f, 0.961f, 1f), -9f);
        _ceFillBar.SetRange(0f, 1f);

        _healthLabel = CreateLabel(panelGo.transform, "Health_Label", "HEALTH", font, 30, new Vector2(18f, -66f), new Vector2(174f, 36f));
        _experienceLabel = CreateLabel(panelGo.transform, "EXP_Label", "EXP 0", font, 20, new Vector2(192f, -66f), new Vector2(150f, 36f));
        _experienceLabel.alignment = TextAnchor.MiddleRight;
        GameObject hpGroupGo = CreateBarContainer(panelGo.transform, "Health_BarGroup", new Vector2(18f, -108f), new Vector2(324f, 28f));
        _healthBarGroupRect = hpGroupGo.GetComponent<RectTransform>();
        _healthBarBasePos = _healthBarGroupRect.anchoredPosition;

        SlantedBarGraphic hpTrack = CreateSlantedGraphic(hpGroupGo.transform, "Health_Track", new Color(0.114f, 0.478f, 0.133f, 1f), -10f);
        _healthTrack = hpTrack;
        hpTrack.SetRange(0f, 1f);
        _healthFillBar = CreateSlantedGraphic(hpGroupGo.transform, "Health_Fill", new Color(0.173f, 0.902f, 0.212f, 1f), -10f);
        _healthFillBar.SetRange(0f, 1f);
        _healthDamageSliver = CreateSlantedGraphic(hpGroupGo.transform, "Health_DamageSliver", new Color(1.0f, 0.18f, 0.18f, 0.58f), -10f);
        _healthDamageSliver.SetRange(0f, 0f);

        // --- COMBO (below health) ---
        _comboLabel = CreateLabel(panelGo.transform, "Combo_Label", "COMBO", font, 20, new Vector2(18f, -144f), new Vector2(200f, 26f));
        _comboCountText = CreateLabel(panelGo.transform, "Combo_Count", "", font, 20, new Vector2(142f, -144f), new Vector2(200f, 26f));
        _comboCountText.alignment = TextAnchor.MiddleRight;

        GameObject comboGroupGo = CreateBarContainer(panelGo.transform, "Combo_BarGroup", new Vector2(18f, -172f), new Vector2(324f, 18f));
        _comboGroupRect = comboGroupGo.GetComponent<RectTransform>();
        _comboBasePos = _comboGroupRect.anchoredPosition;
        _comboTrack = CreateSlantedGraphic(comboGroupGo.transform, "Combo_Track", new Color(0.42f, 0.18f, 0.04f, 1f), -7f);
        _comboTrack.SetRange(0f, 1f);
        _comboFill = CreateSlantedGraphic(comboGroupGo.transform, "Combo_Fill", new Color(1f, 0.54f, 0.12f, 1f), -7f);
        _comboFill.SetRange(0f, 0f);
        _comboLostSliver = CreateSlantedGraphic(comboGroupGo.transform, "Combo_LostSliver", new Color(1f, 0.18f, 0.18f, 0.7f), -7f);
        _comboLostSliver.SetRange(0f, 0f);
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
        RectTransform rt = go.AddComponent<RectTransform>(); // a plain GameObject has no RectTransform until one is added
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
        StyleLabel(_experienceLabel, $"EXP {Mathf.Max(0, _shownExperience)}", 20, hc);
        StyleLabel(_comboLabel, "Combo", 20, hc);
        if (_comboCountText != null)
        {
            _comboCountText.fontSize = UiTheme.FontSize(20);
            _comboCountText.fontStyle = GameSettings.SimplifiedText ? FontStyle.Bold : FontStyle.BoldAndItalic;
            UiTheme.SetOutline(_comboCountText, Color.black, hc ? 1.5f : 0f);
        }
        if (_comboTrack != null)
            _comboTrack.color = hc ? new Color(0.20f, 0.08f, 0.0f, 1f) : new Color(0.42f, 0.18f, 0.04f, 1f);
        if (_comboLostSliver != null)
            _comboLostSliver.color = hc ? new Color(1f, 0.1f, 0.1f, 0.9f) : new Color(1f, 0.18f, 0.18f, 0.7f);
        _shownComboHits = -1; // force label refresh

        if (_canvasRect != null)
        {
            float s = hudScaleMetersPerPixel * (GameSettings.LegibleText ? 1.2f : 1f);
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

    private void HandleComboChanged(float combo, float max)
    {
        if (max > 0f && combo / max > _displayedCombo01 + 0.0001f)
            _comboPopTimer = 0.18f; // small "pop" on every hit
    }

    private void HandleComboReset(float lostCombo, int hitsLost)
    {
        if (lostCombo <= 0f) return;
        // Red sliver drains from the old fill back to zero while the bar shakes.
        _comboLostFrom01 = Mathf.Max(_displayedCombo01, stats != null && stats.maxCombo > 0f ? lostCombo / stats.maxCombo : 0f);
        _comboLostTimer = comboResetDuration;
        _comboShakeTimer = healthShakeDuration;
        _displayedCombo01 = 0f;
        if (_comboFill != null) _comboFill.SetRange(0f, 0f);
    }

    private void UpdateCombo(float dt)
    {
        if (_comboFill == null || stats == null)
            return;

        bool hc = GameSettings.HighContrast;
        float target = stats.ComboNormalized;
        float k = 1f - Mathf.Exp(-comboSmoothSpeed * dt);
        _displayedCombo01 = target < _displayedCombo01 ? target : Mathf.Lerp(_displayedCombo01, target, k);
        _comboFill.SetRange(0f, _displayedCombo01);

        // Fill color: orange normally, pulsing toward bright gold when full (ability ready).
        Color baseFill = hc ? new Color(1f, 0.6f, 0.1f, 1f) : new Color(1f, 0.54f, 0.12f, 1f);
        Color readyFill = hc ? UiTheme.HighContrastYellow : new Color(1f, 0.88f, 0.35f, 1f);
        bool full = stats.IsComboFull;
        float pulse = full ? 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6f) : 0f;
        _comboFill.color = Color.Lerp(baseFill, readyFill, full ? 0.4f + 0.6f * pulse : 0f);

        // Hit counter / READY label
        if (_comboCountText != null && (stats.ComboHits != _shownComboHits || full != _shownComboFull))
        {
            _shownComboHits = stats.ComboHits;
            _shownComboFull = full;
            string hits = stats.ComboHits > 0 ? $"x{stats.ComboHits}" : "";
            _comboCountText.text = full ? (hits + "  " + UiTheme.Caps("Ready")).Trim() : hits;
            _comboCountText.color = full ? readyFill : Color.white;
        }

        // Lost-combo sliver drain
        if (_comboLostSliver != null)
        {
            if (_comboLostTimer > 0f)
            {
                _comboLostTimer -= dt;
                float t = 1f - Mathf.Clamp01(_comboLostTimer / Mathf.Max(0.001f, comboResetDuration));
                float eased = 1f - (1f - t) * (1f - t);
                _comboLostSliver.SetRange(0f, Mathf.Lerp(_comboLostFrom01, 0f, eased));
            }
            else
            {
                _comboLostSliver.SetRange(0f, 0f);
            }
        }

        // Shake on reset, pop on hit
        if (_comboGroupRect != null)
        {
            Vector2 offset = Vector2.zero;
            if (_comboShakeTimer > 0f)
            {
                _comboShakeTimer -= dt;
                float amp = healthShakeAmplitudePx * Mathf.Clamp01(_comboShakeTimer / Mathf.Max(0.001f, healthShakeDuration));
                offset = new Vector2(Mathf.Sin(Time.time * 85f) * amp, Mathf.Cos(Time.time * 110f) * amp * 0.65f);
            }
            _comboGroupRect.anchoredPosition = _comboBasePos + offset;

            float scale = 1f;
            if (_comboPopTimer > 0f)
            {
                _comboPopTimer -= dt;
                scale = 1f + 0.08f * Mathf.Clamp01(_comboPopTimer / 0.18f);
            }
            _comboGroupRect.localScale = new Vector3(1f, scale, 1f);
        }
    }

    private void HandleHealthDamaged(float oldHealth, float newHealth, float maxHealth)
    {
        if (maxHealth <= 0f) return;

        float old01 = Mathf.Clamp01(oldHealth / maxHealth);
        float new01 = Mathf.Clamp01(newHealth / maxHealth);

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

    protected virtual void Update()
    {
        if (stats == null)
            return;

        float dt = Time.deltaTime;

        UpdateCombo(dt);

        if (stats.Experience != _shownExperience)
        {
            _shownExperience = stats.Experience;
            _experienceLabel.text = $"EXP {_shownExperience}";
        }

        float targetCe01 = stats.CursedEnergyNormalized;
        float ceLerp = 1f - Mathf.Exp(-ceSmoothSpeed * dt);
        _displayedCe01 = Mathf.Lerp(_displayedCe01, targetCe01, ceLerp);
        if (_ceFillBar != null)
            _ceFillBar.SetRange(0f, _displayedCe01);

        float targetHp01 = stats.HealthNormalized;
        if (_healthFillBar != null)
            _healthFillBar.SetRange(0f, targetHp01);

        if (_sliverTimer > 0f)
        {
            _sliverTimer -= dt;
            float t = 1f - Mathf.Clamp01(_sliverTimer / Mathf.Max(0.001f, damageSliverDuration));
            float eased = 1f - (1f - t) * (1f - t);
            float curEnd = Mathf.Lerp(_sliverEnd01, _sliverStart01, eased);
            if (_healthDamageSliver != null)
                _healthDamageSliver.SetRange(_sliverStart01, curEnd);
        }
        else if (_healthDamageSliver != null)
        {
            _healthDamageSliver.SetRange(0f, 0f);
        }

        if (_healthBarGroupRect != null)
        {
            if (_shakeTimer > 0f)
            {
                _shakeTimer -= dt;
                float decay = Mathf.Clamp01(_shakeTimer / Mathf.Max(0.001f, healthShakeDuration));
                float amp = healthShakeAmplitudePx * decay;
                Vector2 jitter = new Vector2(
                    Mathf.Sin(Time.time * 95f) * amp,
                    Mathf.Cos(Time.time * 125f) * amp * 0.8f
                );
                _healthBarGroupRect.anchoredPosition = _healthBarBasePos + jitter;

                // Pronounced full-HUD recoil shake + crimson impact flash on hit
                if (_hudCanvas != null && xrCamera != null)
                {
                    float cardAmp = 0.016f * decay;
                    _hudCanvas.transform.localPosition = cameraLocalOffsetMeters + new Vector3(
                        Mathf.Sin(Time.time * 88f) * cardAmp,
                        Mathf.Cos(Time.time * 114f) * cardAmp * 0.75f,
                        0f);
                }
                if (_panelImage != null)
                {
                    Color basePanel = GameSettings.HighContrast ? Color.black : new Color(0.205f, 0.205f, 0.215f, 0.94f);
                    _panelImage.color = Color.Lerp(basePanel, new Color(0.65f, 0.08f, 0.08f, 0.96f), decay * 0.65f);
                }
            }
            else
            {
                _healthBarGroupRect.anchoredPosition = _healthBarBasePos;
                if (_hudCanvas != null && xrCamera != null)
                    _hudCanvas.transform.localPosition = cameraLocalOffsetMeters;
                if (_panelImage != null)
                    _panelImage.color = GameSettings.HighContrast ? Color.black : new Color(0.205f, 0.205f, 0.215f, 0.94f);
            }
        }
    }
}
