using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Head-locked tutorial popup styled like Sukuna's HUD (charcoal angled panel, slanted cyan bar, bold-italic white
/// text), with the mentor's portrait and name tag in the top-left corner.
///  - Pages auto-advance after a reading delay (the slanted bar drains to show time left).
///  - Press A/B or X/Y (with grip released) or Space/Enter to skip to the next page.
///  - Pages with an objective (e.g. "perform Dismantle") wait until the player does it.
/// Follows High Contrast / Simplified Text / Legible Text, and hides while the settings page is open.
/// </summary>
[DisallowMultipleComponent]
public class TutorialPopup : MonoBehaviour
{
    [Header("References (auto-found if empty)")]
    public Transform xrCamera;

    [Header("Placement (camera-local meters, like the HUD)")]
    public Vector3 cameraLocalOffsetMeters = new Vector3(0.17f, -0.15f, 0.85f);
    public Vector3 localEulerAngles = new Vector3(9f, -12f, -2f);
    public float metersPerPixel = 0.00058f;

    [Header("Timing")]
    [Tooltip("Base seconds a page stays up, plus secondsPerWord for each word.")]
    public float baseSecondsPerPage = 3f;
    public float secondsPerWord = 0.32f;
    [Tooltip("Objective pages give up waiting after this long (seconds).")]
    public float objectiveTimeout = 30f;
    public float fadeSeconds = 0.2f;

    [Header("Style")]
    [Tooltip("Red accent instead of cyan (used for mentor warnings, e.g. 'not enough cursed energy').")]
    public bool warningStyle;

    private const float Width = 560f;

    // HUD palette (from SukunaHudController)
    private static readonly Color HudPanel = new Color(0.205f, 0.205f, 0.215f, 0.94f);
    private static readonly Color HudCyan = new Color(0.153f, 0.773f, 0.961f, 1f);
    private static readonly Color HudTeal = new Color(0.098f, 0.416f, 0.490f, 1f);

    public bool IsShowing { get; private set; }
    public event Action Finished;

    private GameObject _canvasGo;
    private CanvasGroup _group;
    private SlantedBarGraphic _timerFill;
    private Text _promptText;

    private TutorialTopic _topic;
    private string _customTitle;
    private static readonly Color WarningRed = new Color(1f, 0.32f, 0.28f, 1f);
    private static readonly Color WarningTrack = new Color(0.40f, 0.08f, 0.07f, 1f);
    private MentorInfo _mentor;
    private TutorialPage[] _pages;
    private int _pageIndex;
    private float _pageTimer;
    private float _pageDuration;
    private float _alpha;
    private bool _closing;
    private bool _dirty;

    private InputAction _nextAction;
    private InputAction _leftGrip;
    private InputAction _rightGrip;

    private void Awake()
    {
        _nextAction = new InputAction("TutorialNext", InputActionType.Button);
        _nextAction.AddBinding("<XRController>{RightHand}/primaryButton");
        _nextAction.AddBinding("<XRController>{RightHand}/secondaryButton");
        _nextAction.AddBinding("<XRController>{LeftHand}/primaryButton");
        _nextAction.AddBinding("<XRController>{LeftHand}/secondaryButton");
        _nextAction.AddBinding("<Keyboard>/space");
        _nextAction.AddBinding("<Keyboard>/enter");

        _leftGrip = new InputAction("TutorialLeftGrip", InputActionType.Value, "<XRController>{LeftHand}/grip");
        _rightGrip = new InputAction("TutorialRightGrip", InputActionType.Value, "<XRController>{RightHand}/grip");
    }

    private void OnEnable()
    {
        _nextAction.Enable();
        _leftGrip.Enable();
        _rightGrip.Enable();
        GameSettings.Changed += OnSettingsChanged;
    }

    private void OnDisable()
    {
        _nextAction.Disable();
        _leftGrip.Disable();
        _rightGrip.Disable();
        GameSettings.Changed -= OnSettingsChanged;
    }

    private void OnDestroy()
    {
        _nextAction.Dispose();
        _leftGrip.Dispose();
        _rightGrip.Dispose();
        if (_canvasGo != null) Destroy(_canvasGo);
    }

    private void OnSettingsChanged(SettingsChange change)
    {
        if ((change & (SettingsChange.Contrast | SettingsChange.Text)) != 0)
            _dirty = true;
    }

    // ------------------------------------------------------------------ API

    public void Show(TutorialTopic topic, MentorInfo mentor, TutorialPage[] pages)
    {
        _topic = topic;
        _customTitle = null;
        ShowPages(mentor, pages);
    }

    /// <summary>Shows pages under a custom title (e.g. a mentor warning) instead of a tutorial topic.</summary>
    public void Show(string title, MentorInfo mentor, TutorialPage[] pages)
    {
        _customTitle = title;
        ShowPages(mentor, pages);
    }

    private void ShowPages(MentorInfo mentor, TutorialPage[] pages)
    {
        if (pages == null || pages.Length == 0)
        {
            Finished?.Invoke();
            return;
        }

        _mentor = mentor;
        _pages = pages;
        _pageIndex = 0;
        _closing = false;
        _alpha = 0f;
        IsShowing = true;
        StartPage();
    }

    /// <summary>Call when the player does something a page may be waiting for.</summary>
    public void NotifyObjective(TutorialObjective objective)
    {
        if (!IsShowing || _closing || _pages == null) return;
        if (_pages[_pageIndex].Objective == objective)
            NextPage();
    }

    public void Skip()
    {
        if (IsShowing) NextPage();
    }

    // ------------------------------------------------------------------ flow

    private void StartPage()
    {
        TutorialPage page = _pages[_pageIndex];
        int words = string.IsNullOrEmpty(page.Text) ? 0 : page.Text.Split(' ').Length;
        float readingFactor = GameSettings.SimplifiedText || GameSettings.LegibleText ? 1.3f : 1f;
        _pageDuration = page.Objective == TutorialObjective.None
            ? (baseSecondsPerPage + words * secondsPerWord) * readingFactor
            : objectiveTimeout;
        _pageTimer = 0f;
        Build();
    }

    private void NextPage()
    {
        if (_closing) return;
        if (_pageIndex + 1 < _pages.Length)
        {
            _pageIndex++;
            StartPage();
        }
        else
        {
            _closing = true;
        }
    }

    private bool GripHeld()
    {
        return _leftGrip.ReadValue<float>() > 0.5f || _rightGrip.ReadValue<float>() > 0.5f;
    }

    private void Update()
    {
        if (!IsShowing)
            return;

        bool hiddenBySettings = SettingsMenu.IsOpen;
        if (_canvasGo != null && _canvasGo.activeSelf == hiddenBySettings)
            _canvasGo.SetActive(!hiddenBySettings);
        if (hiddenBySettings)
            return;

        if (_dirty || _canvasGo == null)
            Build();

        float dt = Time.unscaledDeltaTime;

        if (!_closing)
        {
            // Face buttons double as part of the Dismantle sign, so only count them as "next" with grips released.
            if (_nextAction.WasPressedThisFrame() && !GripHeld())
            {
                NextPage();
            }
            else
            {
                _pageTimer += dt;
                if (_pageTimer >= _pageDuration)
                    NextPage();
            }
        }

        // Fade in / out
        float target = _closing ? 0f : 1f;
        _alpha = Mathf.MoveTowards(_alpha, target, dt / Mathf.Max(0.01f, fadeSeconds));
        if (_group != null) _group.alpha = _alpha;

        if (_closing && _alpha <= 0f)
        {
            IsShowing = false;
            if (_canvasGo != null) Destroy(_canvasGo);
            _canvasGo = null;
            Finished?.Invoke();
            return;
        }

        // Timer bar (drains); objective pages pulse instead
        if (_timerFill != null)
        {
            bool objective = _pages[_pageIndex].Objective != TutorialObjective.None;
            float v = objective
                ? 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 2.5f))
                : 1f - Mathf.Clamp01(_pageTimer / Mathf.Max(0.01f, _pageDuration));
            _timerFill.SetRange(0f, v);
        }
    }

    // ------------------------------------------------------------------ building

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
        Color textColor = Color.white;
        Color subTextColor = hc ? Color.white : new Color(0.80f, 0.80f, 0.84f, 1f);
        Color barTrack = hc ? new Color(0.02f, 0.16f, 0.20f, 1f) : (warningStyle ? WarningTrack : HudTeal);
        Color barFill = hc ? UiTheme.HighContrastYellow : (warningStyle ? WarningRed : HudCyan);
        Color titleColor = hc ? Color.white : (warningStyle ? WarningRed : HudCyan);
        string titleText = _customTitle ?? TutorialContent.TopicTitle(_topic);
        Color mentorColor = hc ? Color.white : _mentor.Color;

        _canvasGo = new GameObject("TutorialPopup_Canvas", typeof(RectTransform));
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
        canvas.sortingOrder = 150;
        _group = _canvasGo.AddComponent<CanvasGroup>();
        _group.alpha = _alpha;
        _group.interactable = false;
        _group.blocksRaycasts = false;

        RectTransform root = (RectTransform)_canvasGo.transform;
        root.sizeDelta = new Vector2(Width, 200f);

        // Charcoal angled backing panel
        SlantedBarGraphic panel = UiTheme.CreateSlanted(root, "Panel", panelColor, -18f);
        UiTheme.Stretch(panel.rectTransform);
        UiTheme.SetOutline(panel, Color.white, hc ? 3f : 0f);

        const float pad = 18f;

        // ---- Mentor corner: portrait + name tag
        float portraitSize = 96f;
        RectTransform portrait = UiTheme.CreateRect(root, "MentorPortrait");
        UiTheme.SetTopLeft(portrait, pad + 6f, pad, portraitSize, portraitSize);
        BuildPortrait(portrait, mentorColor, hc);

        float tagW = portraitSize + 26f;
        RectTransform tagRt = UiTheme.CreateRect(root, "MentorNameTag");
        float tagH = Mathf.Round(26f * UiTheme.TextScale);
        UiTheme.SetTopLeft(tagRt, pad, pad + portraitSize + 6f, tagW, tagH);
        SlantedBarGraphic tagBg = UiTheme.CreateSlanted(tagRt, "Bg", mentorColor, -8f);
        UiTheme.Stretch(tagBg.rectTransform);
        Text tagText = UiTheme.CreateText(tagRt, "Name", UiTheme.Caps(_mentor.Name), 16, true, new Color(0.08f, 0.08f, 0.09f, 1f), TextAnchor.MiddleCenter);
        UiTheme.Stretch(tagText.rectTransform);
        tagText.horizontalOverflow = HorizontalWrapMode.Overflow;
        float mentorBottom = pad + portraitSize + 6f + tagH;

        // ---- Text column
        float tx = pad + tagW + 18f;
        float tw = Width - tx - pad;
        float y = pad - 2f;
        y += UiTheme.CreateFittedText(root, "Title", UiTheme.Caps(titleText), 24, true, titleColor, tx, y, tw, out _) + 6f;
        y += UiTheme.CreateFittedText(root, "Body", _pages[_pageIndex].Text, 20, false, textColor, tx, y, tw, out _) + 12f;

        float contentBottom = Mathf.Max(y, mentorBottom + 10f);

        // ---- Timer bar (slanted, like the CE bar)
        RectTransform barRt = UiTheme.CreateRect(root, "TimerBar");
        UiTheme.SetTopLeft(barRt, tx, contentBottom, tw, 10f);
        SlantedBarGraphic track = UiTheme.CreateSlanted(barRt, "Track", barTrack, -5f);
        UiTheme.Stretch(track.rectTransform);
        _timerFill = UiTheme.CreateSlanted(barRt, "Fill", barFill, -5f);
        UiTheme.Stretch(_timerFill.rectTransform);
        contentBottom += 10f + 6f;

        // ---- Footer: page counter + prompt
        bool objective = _pages[_pageIndex].Objective != TutorialObjective.None;
        string pageText = $"{_pageIndex + 1} / {_pages.Length}";
        float footH = UiTheme.CreateFittedText(root, "PageCounter", pageText, 15, true, subTextColor, tx, contentBottom, tw * 0.3f, out _);
        string prompt = objective
            ? "Try it now!  (A / X to skip)"
            : (_pageIndex + 1 < _pages.Length ? "A / X: next" : "A / X: close");
        UiTheme.CreateFittedText(root, "Prompt", prompt, 15, objective, objective ? barFill : subTextColor,
            tx + tw * 0.3f, contentBottom, tw * 0.7f, out _promptText, TextAnchor.UpperRight);
        contentBottom += footH + pad;

        root.sizeDelta = new Vector2(Width, contentBottom);
        float s = metersPerPixel * (GameSettings.LegibleText ? 1.2f : 1f);
        root.localScale = Vector3.one * s;

        // Outline text in high contrast for readability over bright scenery
        if (hc)
        {
            foreach (Text t in _canvasGo.GetComponentsInChildren<Text>())
                if (t != tagText) UiTheme.SetOutline(t, Color.black, 1.5f);
        }

        _canvasGo.SetActive(!SettingsMenu.IsOpen);
    }

    private void BuildPortrait(RectTransform portrait, Color mentorColor, bool hc)
    {
        MentorExpression expression = (_pages != null && _pageIndex >= 0 && _pageIndex < _pages.Length)
            ? _pages[_pageIndex].Expression
            : MentorExpression.Neutral;

        MentorPortraitSet portraitSet = MentorPortraitSet.Load();
        Sprite sprite = portraitSet != null ? portraitSet.GetSprite(_mentor.Name, expression) : null;
        if (sprite == null && !string.IsNullOrEmpty(_mentor.PortraitResource))
            sprite = Resources.Load<Sprite>(_mentor.PortraitResource);

        SlantedBarGraphic frame = UiTheme.CreateSlanted(portrait, "Frame", mentorColor, -10f);
        UiTheme.Stretch(frame.rectTransform);

        SlantedBarGraphic inner = UiTheme.CreateSlanted(portrait, "PortraitBacking", hc ? Color.black : new Color(0.12f, 0.12f, 0.13f, 1f), -9f);
        UiTheme.Stretch(inner.rectTransform, 5f);

        if (sprite != null)
        {
            Image img = UiTheme.CreateImage(portrait, "Portrait", Color.white);
            img.sprite = sprite;
            img.preserveAspect = true;
            UiTheme.Stretch(img.rectTransform, 5f);
            return;
        }

        Text initials = UiTheme.CreateText(portrait, "Initials", _mentor.Initials, 54, true, mentorColor, TextAnchor.MiddleCenter);
        initials.fontSize = 54; // portrait text stays fixed so it fits the frame
        initials.horizontalOverflow = HorizontalWrapMode.Overflow;
        UiTheme.Stretch(initials.rectTransform);
    }
}
