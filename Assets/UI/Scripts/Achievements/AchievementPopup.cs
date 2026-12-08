using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem.XR;
using UnityEngine.InputSystem.XR.Haptics;
using UnityEngine.UI;

/// <summary>
/// Small "Achievement Unlocked" toast in the upper-right corner of the view, styled like Sukuna's HUD
/// (charcoal angled panel, slanted bars, bold-italic white text) with a gold badge. Slides in, holds,
/// slides out; several unlocks queue up. Waits while the settings page is open.
/// </summary>
[DisallowMultipleComponent]
public class AchievementPopup : MonoBehaviour
{
    [Header("References (auto-found if empty)")]
    public Transform xrCamera;

    [Header("Placement (camera-local meters, like the HUD)")]
    public Vector3 cameraLocalOffsetMeters = new Vector3(0.30f, 0.17f, 0.85f);
    public Vector3 localEulerAngles = new Vector3(-10f, 20f, 3f);
    public float metersPerPixel = 0.00058f;

    [Header("Timing")]
    public float holdSeconds = 4f;
    public float animSeconds = 0.3f;
    [Tooltip("Slide distance in UI pixels.")]
    public float slidePixels = 80f;

    private const float Width = 380f;

    private static readonly Color HudPanel = new Color(0.205f, 0.205f, 0.215f, 0.94f);
    private static readonly Color HudCyan = new Color(0.153f, 0.773f, 0.961f, 1f);
    private static readonly Color Gold = new Color(1f, 0.78f, 0.22f, 1f);
    private static readonly Color DarkGold = new Color(0.55f, 0.38f, 0.05f, 1f);

    private readonly Queue<AchievementDefinition> _queue = new Queue<AchievementDefinition>();
    private AchievementDefinition _current;
    private GameObject _canvasGo;
    private CanvasGroup _group;
    private RectTransform _content;
    private float _t; // time since current toast started
    private bool _dirty;

    public bool IsShowing => _current != null;

    private void OnEnable() => GameSettings.Changed += OnSettingsChanged;
    private void OnDisable() => GameSettings.Changed -= OnSettingsChanged;

    private void OnDestroy()
    {
        if (_canvasGo != null) Destroy(_canvasGo);
    }

    private void OnSettingsChanged(SettingsChange change)
    {
        if ((change & (SettingsChange.Contrast | SettingsChange.Text)) != 0)
            _dirty = true;
    }

    public void Enqueue(AchievementDefinition def)
    {
        if (def != null)
            _queue.Enqueue(def);
    }

    private void Update()
    {
        if (SettingsMenu.IsOpen)
        {
            if (_canvasGo != null && _canvasGo.activeSelf) _canvasGo.SetActive(false);
            return;
        }

        if (_current == null)
        {
            if (_queue.Count == 0) return;
            _current = _queue.Dequeue();
            _t = 0f;
            Build();
            Pulse();
        }

        if (_canvasGo == null || _dirty)
            Build();
        if (!_canvasGo.activeSelf)
            _canvasGo.SetActive(true);

        _t += Time.unscaledDeltaTime;
        float total = animSeconds * 2f + holdSeconds;

        // Slide in from the right, hold, slide back out.
        float k;
        if (_t < animSeconds) k = EaseOut(_t / animSeconds);
        else if (_t < animSeconds + holdSeconds) k = 1f;
        else k = 1f - EaseOut(Mathf.Clamp01((_t - animSeconds - holdSeconds) / animSeconds));

        _group.alpha = k;
        if (_content != null)
            _content.anchoredPosition = new Vector2((1f - k) * slidePixels, 0f);

        if (_t >= total)
        {
            Destroy(_canvasGo);
            _canvasGo = null;
            _current = null;
        }
    }

    private static float EaseOut(float x) => 1f - (1f - x) * (1f - x);

    private void Pulse()
    {
        foreach (var dev in new[] { XRController.leftHand, XRController.rightHand })
        {
            if (dev == null) continue;
            var cmd = SendHapticImpulseCommand.Create(0, 0.35f, 0.12f);
            dev.ExecuteCommand(ref cmd);
        }
    }

    private void ResolveCamera()
    {
        if (xrCamera != null) return;
        var origin = FindAnyObjectByType<Unity.XR.CoreUtils.XROrigin>();
        if (origin != null && origin.Camera != null)
            xrCamera = origin.Camera.transform;
        else if (Camera.main != null)
            xrCamera = Camera.main.transform;
    }

    private void Build()
    {
        _dirty = false;
        ResolveCamera();
        if (_canvasGo != null)
        {
            _canvasGo.SetActive(false);
            Destroy(_canvasGo);
        }

        bool hc = GameSettings.HighContrast;
        Color panelColor = hc ? Color.black : HudPanel;
        Color headerColor = hc ? UiTheme.HighContrastYellow : HudCyan;
        Color badgeColor = hc ? UiTheme.HighContrastYellow : Gold;

        _canvasGo = new GameObject("AchievementPopup_Canvas", typeof(RectTransform));
        if (xrCamera != null)
        {
            _canvasGo.transform.SetParent(xrCamera, false);
            _canvasGo.transform.localPosition = cameraLocalOffsetMeters;
            _canvasGo.transform.localRotation = Quaternion.Euler(localEulerAngles);
        }
        else
        {
            _canvasGo.transform.SetParent(transform, false);
        }

        Canvas canvas = _canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 160;
        _group = _canvasGo.AddComponent<CanvasGroup>();
        _group.interactable = false;
        _group.blocksRaycasts = false;
        _group.alpha = 0f;

        RectTransform root = (RectTransform)_canvasGo.transform;
        root.sizeDelta = new Vector2(Width, 100f);

        // Everything lives under a content rect so it can slide.
        _content = UiTheme.CreateRect(root, "Content");
        UiTheme.Stretch(_content);

        SlantedBarGraphic panel = UiTheme.CreateSlanted(_content, "Panel", panelColor, -14f);
        UiTheme.Stretch(panel.rectTransform);
        UiTheme.SetOutline(panel, Color.white, hc ? 3f : 0f);

        // Gold accent stripe along the bottom (like the HUD bars)
        const float pad = 14f;

        // Badge: gold slanted block with a diamond "gem"
        float badge = 64f;
        RectTransform badgeRt = UiTheme.CreateRect(_content, "Badge");
        UiTheme.SetTopLeft(badgeRt, pad + 4f, pad, badge, badge);
        SlantedBarGraphic badgeBg = UiTheme.CreateSlanted(badgeRt, "Bg", badgeColor, -10f);
        UiTheme.Stretch(badgeBg.rectTransform);
        Image gem = UiTheme.CreateImage(badgeRt, "Gem", hc ? Color.black : DarkGold);
        RectTransform gemRt = gem.rectTransform;
        gemRt.anchorMin = gemRt.anchorMax = new Vector2(0.5f, 0.5f);
        gemRt.pivot = new Vector2(0.5f, 0.5f);
        gemRt.sizeDelta = new Vector2(26f, 26f);
        gemRt.localRotation = Quaternion.Euler(0f, 0f, 45f);
        Image gemShine = UiTheme.CreateImage(gemRt, "Shine", hc ? UiTheme.HighContrastYellow : Gold);
        UiTheme.Stretch(gemShine.rectTransform, 7f);

        // Text
        float tx = pad + badge + 18f;
        float tw = Width - tx - pad;
        float y = pad - 2f;
        y += UiTheme.CreateFittedText(_content, "Header", UiTheme.Caps("Achievement Unlocked"), 14, true, headerColor, tx, y, tw, out _) + 2f;
        y += UiTheme.CreateFittedText(_content, "Title", UiTheme.Caps(_current.title), 24, true, Color.white, tx, y, tw, out _) + 2f;
        y += UiTheme.CreateFittedText(_content, "Description", _current.description, 16, false, hc ? Color.white : new Color(0.82f, 0.82f, 0.86f, 1f), tx, y, tw, out _) + 8f;

        float contentBottom = Mathf.Max(y, pad + badge + 8f);

        SlantedBarGraphic stripe = UiTheme.CreateSlanted(_content, "Stripe", badgeColor, -4f);
        UiTheme.SetTopLeft(stripe.rectTransform, tx, contentBottom, tw, 6f);
        contentBottom += 6f + pad;

        root.sizeDelta = new Vector2(Width, contentBottom);
        root.localScale = Vector3.one * (metersPerPixel * (GameSettings.LegibleText ? 1.2f : 1f));

        if (hc)
        {
            foreach (Text t in _canvasGo.GetComponentsInChildren<Text>())
                UiTheme.SetOutline(t, Color.black, 1.5f);
        }
    }
}
