using System;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Opening settings page (also reopened with the left controller's Menu button, or Esc in the editor).
///  - Vessel select: Ryomen Sukuna / Gojo Satoru (Gojo has no gameplay yet; the choice is saved and recolors the UI).
///  - Accessibility: High Contrast, Simplified Text, Legible Text.
///  - Character Height slider (eye-level offset) with +/- steps and "match character eye level".
/// The game is paused (Time.timeScale = 0) while the page is open. The panel floats in front of the player,
/// re-centers when they turn away, and is drawn on top of the world so buildings can't hide it.
/// Built entirely at runtime, like the existing Sukuna HUD; created automatically by <see cref="GameUiBootstrap"/>.
/// </summary>
[DefaultExecutionOrder(90)]
public class SettingsMenu : MonoBehaviour
{
    public static SettingsMenu Instance { get; private set; }
    public static bool IsOpen => Instance != null && Instance._open;

    /// <summary>Raised when the page opens / closes (e.g. to start the tutorial after the first close).</summary>
    public static event Action Opened;
    public static event Action Closed;

    [Header("References (auto-found if empty)")]
    public Transform xrCamera;

    [Header("Behaviour")]
    public bool openOnStart = true;
    public bool pauseGameWhileOpen = true;
    [Tooltip("On: the panel floats in front of the player's head and follows them.\n" +
             "Off: the panel stays where this GameObject is placed in the scene (it only moves in front of the " +
             "player when reopened with the Menu button).")]
    public bool followPlayer = true;

    [Header("Placement (real-world meters, auto-scaled)")]
    public float distanceMeters = 1.35f;
    public float verticalOffsetMeters = -0.12f;
    public float metersPerPixel = 0.00088f;
    [Tooltip("Re-center the panel when the player turns further than this from it (degrees).")]
    public float recenterAngle = 35f;
    public float followSpeed = 4f;

    private const float PanelWidth = 1240f;
    private const float Pad = 40f;
    private const float ColumnGap = 48f;

    private Canvas _canvas;
    private RectTransform _canvasRect;
    private bool _open;
    private bool _dirty;
    private bool _hasStartedGame;
    private float _prevTimeScale = 1f;
    private float _worldScale = 1f;

    private Vector3 _anchorDir = Vector3.forward;
    private bool _recentering;
    private int _snapFrames;

    private VrSlider _heightSlider;
    private VrSlider _musicSlider;
    private VrSlider _sfxSlider;
    private Text _musicValueText;
    private Text _sfxValueText;
    private Text _heightValueText;
    private Text _eyeHeightText;
    private Text _startLabel;
    private float _eyeMessageUntil;

    private InputAction _toggleAction;

    // ------------------------------------------------------------------ lifecycle

    private void Awake()
    {
        Instance = this;
        GameSettings.EnsureLoaded();

        _toggleAction = new InputAction("ToggleSettingsMenu", InputActionType.Button);
        _toggleAction.AddBinding("<XRController>{LeftHand}/menu");
        _toggleAction.AddBinding("<XRController>{LeftHand}/menuButton");
        _toggleAction.AddBinding("<Keyboard>/escape");
    }

    private void OnEnable()
    {
        GameSettings.Changed += OnSettingsChanged;
        _toggleAction.Enable();
    }

    private void OnDisable()
    {
        GameSettings.Changed -= OnSettingsChanged;
        _toggleAction.Disable();
    }

    private void Start()
    {
        ResolveCamera();
        if (openOnStart && !JJK.Networking.MultiplayerModeState.IsNetplayLobbyOrMatch)
            Open();
    }

    private void OnDestroy()
    {
        if (_open && pauseGameWhileOpen)
        {
            Time.timeScale = _prevTimeScale;
            AudioListener.pause = false;
        }
        _toggleAction?.Dispose();
        if (Instance == this)
            Instance = null;
    }

    private void Update()
    {
        if (_toggleAction.WasPressedThisFrame())
        {
            if (_open) Close();
            else Open();
        }

        if (!_open)
            return;

        if (_dirty || _canvas == null)
            Rebuild();

        UpdateLiveLabels();
    }

    private void LateUpdate()
    {
        if (!_open || _canvas == null)
            return;

        if (followPlayer)
            UpdatePlacement();
        else if (_snapFrames > 0)
            SnapAnchorInFrontOfPlayer();
    }

    private void SnapAnchorInFrontOfPlayer()
    {
        if (xrCamera == null)
        {
            ResolveCamera();
            if (xrCamera == null) return;
        }

        _snapFrames--;
        Vector3 camPos = xrCamera.position;
        Vector3 pos = camPos + FlatForward() * (distanceMeters * _worldScale) + Vector3.up * (verticalOffsetMeters * _worldScale);
        transform.position = pos;
        Vector3 look = pos - camPos;
        look.y = 0f;
        if (look.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.LookRotation(look, Vector3.up);
    }

    // Shows roughly where the panel will appear when placed in the scene (it's built at runtime).
    private void OnDrawGizmos()
    {
        if (followPlayer || Application.isPlaying)
            return;

        var origin = FindAnyObjectByType<XROrigin>();
        float worldScale = origin != null ? Mathf.Abs(origin.transform.lossyScale.x) : 1f;
        float w = PanelWidth * metersPerPixel * worldScale;
        float h = 820f * metersPerPixel * worldScale;
        Gizmos.color = new Color(0.88f, 0.19f, 0.29f, 1f);
        Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
        Gizmos.DrawWireCube(Vector3.zero, new Vector3(w, h, 0f));
        Gizmos.DrawLine(Vector3.zero, Vector3.forward * (0.3f * worldScale)); // arrow: reader looks along this
    }

    // ------------------------------------------------------------------ open / close

    public void Open()
    {
        if (_open) return;
        _open = true;
        ResolveCamera();

        if (_canvas == null || _dirty)
            Rebuild();
        _canvas.gameObject.SetActive(true);
        if (_startLabel != null)
            _startLabel.text = _hasStartedGame ? "Resume" : "Start Game";

        // Follow mode: let head tracking settle, then lock the panel in front of the player.
        // Scene-anchored mode: stay where placed on first open; move in front of the player when reopened.
        _snapFrames = (followPlayer || _hasStartedGame) ? 30 : 0;
        _recentering = false;

        if (pauseGameWhileOpen)
        {
            _prevTimeScale = Time.timeScale > 0f ? Time.timeScale : 1f;
            Time.timeScale = 0f;
            AudioListener.pause = true;
        }

        Opened?.Invoke();
    }

    public void Close()
    {
        if (!_open) return;
        _open = false;
        GameSettings.Save();

        if (_canvas != null)
            _canvas.gameObject.SetActive(false);

        if (pauseGameWhileOpen)
        {
            Time.timeScale = _prevTimeScale;
            AudioListener.pause = false;
        }

        _hasStartedGame = true;
        Closed?.Invoke();
    }

    private void OnSettingsChanged(SettingsChange change)
    {
        if ((change & (SettingsChange.Character | SettingsChange.Contrast | SettingsChange.Text)) != 0)
            _dirty = true; // rebuild next frame (never mid-click)

        if ((change & SettingsChange.Audio) != 0)
        {
            if (_musicSlider != null) _musicSlider.SetValueWithoutNotify(GameSettings.MusicVolume);
            if (_sfxSlider != null) _sfxSlider.SetValueWithoutNotify(GameSettings.SfxVolume);
            if (_musicValueText != null) _musicValueText.text = FormatPercent(GameSettings.MusicVolume);
            if (_sfxValueText != null) _sfxValueText.text = FormatPercent(GameSettings.SfxVolume);
        }

        if ((change & SettingsChange.Height) != 0)
        {
            if (_heightSlider != null)
                _heightSlider.SetValueWithoutNotify(GameSettings.HeightOffsetMeters);
            if (_heightValueText != null)
                _heightValueText.text = "Offset: " + FormatOffset(GameSettings.HeightOffsetMeters);
        }
    }

    // ------------------------------------------------------------------ placement

    private void ResolveCamera()
    {
        if (xrCamera == null)
        {
            var origin = FindAnyObjectByType<XROrigin>();
            if (origin != null && origin.Camera != null)
                xrCamera = origin.Camera.transform;
            else if (Camera.main != null)
                xrCamera = Camera.main.transform;
        }

        if (xrCamera != null && xrCamera.parent != null)
            _worldScale = Mathf.Max(0.0001f, Mathf.Abs(xrCamera.parent.lossyScale.x));
    }

    private Vector3 FlatForward()
    {
        Vector3 f = xrCamera.forward;
        f.y = 0f;
        if (f.sqrMagnitude < 0.0001f)
        {
            f = -xrCamera.up;
            f.y = 0f;
        }
        return f.sqrMagnitude < 0.0001f ? Vector3.forward : f.normalized;
    }

    private void UpdatePlacement()
    {
        if (xrCamera == null)
        {
            ResolveCamera();
            if (xrCamera == null) return;
        }

        float dt = Time.unscaledDeltaTime;
        Vector3 fwd = FlatForward();
        bool snap = false;

        if (_snapFrames > 0)
        {
            _snapFrames--;
            _anchorDir = fwd;
            snap = true;
        }
        else
        {
            if (Vector3.Angle(_anchorDir, fwd) > recenterAngle)
                _recentering = true;

            if (_recentering)
            {
                _anchorDir = Vector3.Slerp(_anchorDir, fwd, 1f - Mathf.Exp(-followSpeed * dt)).normalized;
                if (Vector3.Angle(_anchorDir, fwd) < 2f)
                    _recentering = false;
            }
        }

        Vector3 camPos = xrCamera.position;
        Vector3 target = camPos + _anchorDir * (distanceMeters * _worldScale) + Vector3.up * (verticalOffsetMeters * _worldScale);
        Transform t = _canvas.transform;
        t.position = snap ? target : Vector3.Lerp(t.position, target, 1f - Mathf.Exp(-followSpeed * 2f * dt));

        Vector3 look = t.position - camPos;
        if (look.sqrMagnitude > 0.0001f)
            t.rotation = Quaternion.LookRotation(look, Vector3.up);
    }

    // ------------------------------------------------------------------ live labels

    private void UpdateLiveLabels()
    {
        if (_eyeHeightText == null || Time.unscaledTime < _eyeMessageUntil)
            return;

        var adj = CharacterHeightAdjuster.Instance;
        string s;
        if (adj != null && adj.TrackedHeadHeightMeters > 0.3f)
            s = $"Your eye level: {adj.EyeHeightMeters:0.00} m   ·   Character: {adj.CharacterEyeHeightMeters:0.00} m";
        else
            s = "Raise or lower your in-game eye level (useful for seated play).";

        if (_eyeHeightText.text != s)
            _eyeHeightText.text = s;
    }

    private static string FormatOffset(float v)
    {
        if (Mathf.Abs(v) < 0.0005f) v = 0f;
        return (v >= 0f ? "+" : "") + v.ToString("0.00") + " m";
    }

    // ------------------------------------------------------------------ building

    private void Rebuild()
    {
        _dirty = false;

        Vector3 oldPos = Vector3.zero;
        Quaternion oldRot = Quaternion.identity;
        bool hadOld = _canvas != null;
        if (hadOld)
        {
            oldPos = _canvas.transform.position;
            oldRot = _canvas.transform.rotation;
            GameObject old = _canvas.gameObject;
            old.SetActive(false); // unregister widgets immediately
            Destroy(old);
        }

        UiPalette p = UiTheme.Current;
        float s = UiTheme.TextScale;

        var go = new GameObject("SettingsMenu_Canvas", typeof(RectTransform));
        go.transform.SetParent(transform, false);
        _canvas = go.AddComponent<Canvas>();
        _canvas.renderMode = RenderMode.WorldSpace;
        _canvas.sortingOrder = 500;
        if (xrCamera != null)
            _canvas.worldCamera = xrCamera.GetComponent<Camera>();
        _canvasRect = (RectTransform)go.transform;
        _canvasRect.sizeDelta = new Vector2(PanelWidth, 1000f);
        go.AddComponent<VrUiSurface>();
        Transform root = go.transform;

        // Background + accent stripe
        Image bg = UiTheme.CreateImage(root, "Panel", p.PanelBg);
        UiTheme.Stretch(bg.rectTransform);
        UiTheme.SetOutline(bg, p.PanelBorder, p.UseOutlines ? 4f : 0f);

        SlantedBarGraphic stripe = UiTheme.CreateSlanted(root, "AccentStripe", p.Accent, -14f);
        RectTransform srt = stripe.rectTransform;
        srt.anchorMin = new Vector2(0f, 1f);
        srt.anchorMax = new Vector2(1f, 1f);
        srt.pivot = new Vector2(0.5f, 1f);
        srt.sizeDelta = new Vector2(0f, 10f);
        srt.anchoredPosition = Vector2.zero;

        float inner = PanelWidth - 2f * Pad;
        float colW = (inner - ColumnGap) * 0.5f;
        float y = Pad;

        y += UiTheme.CreateFittedText(root, "Title", UiTheme.Caps("Settings"), 50, true, p.Text, Pad, y, inner, out _) + 6f;
        y += UiTheme.CreateFittedText(root, "Subtitle", "Choose your vessel and set up accessibility before you play.",
            22, false, p.SubText, Pad, y, inner, out _) + 28f;

        float colTop = y;

        // ---- Left column: character + height
        float lx = Pad;
        float ly = colTop;
        ly += SectionHeader(root, "Vessel", lx, ly, colW, p);
        ly += BuildCharacterCards(root, lx, ly, colW, p, s) + 30f;
        ly += SectionHeader(root, "Character Height", lx, ly, colW, p);
        ly += BuildHeightBlock(root, lx, ly, colW, p, s);

        // ---- Right column: accessibility
        float rx = Pad + colW + ColumnGap;
        float ry = colTop;
        ry += SectionHeader(root, "Accessibility", rx, ry, colW, p);
        ry += BuildToggle(root, rx, ry, colW, p, s, "High Contrast Mode",
            "Solid black panels, white outlines and bright yellow highlights.",
            GameSettings.HighContrast, v => GameSettings.HighContrast = v) + 14f;
        ry += BuildToggle(root, rx, ry, colW, p, s, "Simplified Text",
            "Plain upright font: no italics or all-caps, with extra line spacing.",
            GameSettings.SimplifiedText, v => GameSettings.SimplifiedText = v) + 14f;
        ry += BuildToggle(root, rx, ry, colW, p, s, "Legible Text",
            "Makes all text larger and easier to read.",
            GameSettings.LegibleText, v => GameSettings.LegibleText = v) + 30f;

        // ---- Right column: audio
        ry += SectionHeader(root, "Audio", rx, ry, colW, p);
        ry += BuildVolumeRow(root, rx, ry, colW, p, s, "Music",
            () => GameSettings.MusicVolume, v => GameSettings.MusicVolume = v, out _musicSlider, out _musicValueText) + 16f;
        ry += BuildVolumeRow(root, rx, ry, colW, p, s, "Sound Effects",
            () => GameSettings.SfxVolume, v => GameSettings.SfxVolume = v, out _sfxSlider, out _sfxValueText);

        y = Mathf.Max(ly, ry) + 28f;

        Image divider = UiTheme.CreateImage(root, "Divider", p.Divider);
        UiTheme.SetTopLeft(divider.rectTransform, Pad, y, inner, 2f);
        y += 2f + 24f;

        // ---- Bottom buttons
        float btnH = Mathf.Round(66f * s);
        BuildButton(root, "ResetButton", "Reset to Defaults", Pad, y, colW * 0.7f, btnH, p, false, 24,
            GameSettings.ResetToDefaults, out _);
        BuildButton(root, "StartButton", _hasStartedGame ? "Resume" : "Start Game", rx, y, colW, btnH, p, true, 28,
            Close, out _startLabel);
        y += btnH + 20f;

        y += UiTheme.CreateFittedText(root, "Hint",
            "Point a controller and pull the trigger to select. On a slider, push the thumbstick left/right for fine steps. " +
            "Press the Menu button on your left controller to reopen this page.",
            18, false, p.SubText, Pad, y, inner, out _, TextAnchor.UpperCenter);
        y += Pad;

        _canvasRect.sizeDelta = new Vector2(PanelWidth, y);
        float parentScale = Mathf.Max(0.0001f, Mathf.Abs(transform.lossyScale.x));
        _canvasRect.localScale = Vector3.one * (metersPerPixel * _worldScale / parentScale);

        if (!followPlayer)
        {
            // Scene-anchored: the canvas sits exactly on this GameObject (its forward points away from the reader).
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
        }
        else if (hadOld)
        {
            go.transform.position = oldPos;
            go.transform.rotation = oldRot;
        }

        go.SetActive(_open);
    }

    private static float SectionHeader(Transform parent, string title, float x, float y, float w, UiPalette p)
    {
        float h = UiTheme.CreateFittedText(parent, "Header_" + title, UiTheme.Caps(title), 24, true, p.Accent, x, y, w, out _);
        Image line = UiTheme.CreateImage(parent, "HeaderLine_" + title, p.Divider);
        UiTheme.SetTopLeft(line.rectTransform, x, y + h + 4f, w, 2f);
        return h + 18f;
    }

    private VrButton BuildButton(Transform parent, string name, string label, float x, float y, float w, float h,
        UiPalette p, bool primary, int fontSize, Action onClick, out Text labelText)
    {
        RectTransform rt = UiTheme.CreateRect(parent, name);
        UiTheme.SetTopLeft(rt, x, y, w, h);

        SlantedBarGraphic bg = UiTheme.CreateSlanted(rt, "Bg", p.ButtonBg, -12f);
        UiTheme.Stretch(bg.rectTransform);

        labelText = UiTheme.CreateText(rt, "Label", UiTheme.Caps(label), fontSize, true, p.ButtonText, TextAnchor.MiddleCenter);
        UiTheme.Stretch(labelText.rectTransform, 6f);

        VrButton b = rt.gameObject.AddComponent<VrButton>();
        b.background = bg;
        b.labels = new[] { labelText };
        b.onClick = onClick;
        b.ApplyPalette(p, primary);
        return b;
    }

    private float BuildCharacterCards(Transform parent, float x, float y, float w, UiPalette p, float s)
    {
        const float gap = 16f;
        float cardW = (w - gap) * 0.5f;
        float h0 = BuildCharacterCard(parent, PlayableCharacter.Sukuna, "Ryomen Sukuna", "User: Kenjaku", "The Slain Calamity", x, y, cardW, p, out RectTransform a);
        float h1 = BuildCharacterCard(parent, PlayableCharacter.Gojo, "Gojo Satoru", "User: Okkotsu Yuta", "The Fallen Sensei", x + cardW + gap, y, cardW, p, out RectTransform b);
        float h = Mathf.Max(h0, h1);
        a.sizeDelta = new Vector2(cardW, h);
        b.sizeDelta = new Vector2(cardW, h);
        return h;
    }

    private float BuildCharacterCard(Transform parent, PlayableCharacter character, string title, string userLabel, string caption,
        float x, float y, float w, UiPalette p, out RectTransform rt)
    {
        bool selected = GameSettings.Character == character;
        rt = UiTheme.CreateRect(parent, "Card_" + character);
        UiTheme.SetTopLeft(rt, x, y, w, 100f);

        SlantedBarGraphic bg = UiTheme.CreateSlanted(rt, "Bg", p.ButtonBg, -14f);
        UiTheme.Stretch(bg.rectTransform);

        // Character color chip (keeps each sorcerer identifiable even when the card isn't selected)
        Image chip = UiTheme.CreateImage(rt, "ColorChip", GameSettings.HighContrast ? Color.white : UiTheme.CharacterColor(character));
        UiTheme.SetTopLeft(chip.rectTransform, 18f, 18f, 10f, 10f);

        const float inPad = 20f;
        float innerW = w - 2f * inPad;
        float cy = 16f;
        cy += UiTheme.CreateFittedText(rt, "Name", UiTheme.Caps(title), 30, true, p.Text, inPad + 18f, cy, innerW - 18f, out Text nameText) + 2f;
        cy += UiTheme.CreateFittedText(rt, "User", userLabel, 19, true, p.Text, inPad, cy, innerW, out Text userText) + 2f;
        cy += UiTheme.CreateFittedText(rt, "Caption", caption, 17, false, p.Text, inPad, cy, innerW, out Text capText) + 6f;
        cy += UiTheme.CreateFittedText(rt, "Status", selected ? UiTheme.Caps("Selected") : "Select", 16, true, p.Text,
            inPad, cy, innerW, out Text statusText) + 16f;

        VrButton b = rt.gameObject.AddComponent<VrButton>();
        b.background = bg;
        b.labels = new[] { nameText, userText, capText, statusText };
        b.onClick = () => GameSettings.Character = character;
        b.ApplyPalette(p);
        b.SetSelected(selected);
        return cy;
    }

    private float BuildToggle(Transform parent, float x, float y, float w, UiPalette p, float s,
        string title, string description, bool isOn, Action<bool> setter)
    {
        const float rowPad = 18f;
        float switchW = Mathf.Round(96f * s);
        float switchH = Mathf.Round(44f * s);
        float textW = w - 2f * rowPad - switchW - 18f;

        RectTransform rt = UiTheme.CreateRect(parent, "Toggle_" + title);
        UiTheme.SetTopLeft(rt, x, y, w, 100f);

        SlantedBarGraphic bg = UiTheme.CreateSlanted(rt, "Bg", p.ButtonBg, -10f);
        UiTheme.Stretch(bg.rectTransform);

        float ty = rowPad;
        ty += UiTheme.CreateFittedText(rt, "Title", title, 24, true, p.Text, rowPad, ty, textW, out Text titleText) + 4f;
        ty += UiTheme.CreateFittedText(rt, "Description", description, 18, false, p.Text, rowPad, ty, textW, out Text descText);
        float h = Mathf.Max(ty + rowPad, switchH + 2f * rowPad);
        rt.sizeDelta = new Vector2(w, h);

        // Switch: track + knob + ON/OFF word (state is never shown by color alone)
        Image track = UiTheme.CreateImage(rt, "SwitchTrack", isOn ? p.ToggleOn : p.ToggleOff);
        UiTheme.SetTopLeft(track.rectTransform, w - rowPad - switchW, (h - switchH) * 0.5f, switchW, switchH);
        UiTheme.SetOutline(track, p.PanelBorder, p.UseOutlines ? 2f : 0f);

        float knobSize = switchH - 10f;
        Image knob = UiTheme.CreateImage(track.rectTransform, "Knob", isOn ? p.KnobOn : p.KnobOff);
        UiTheme.SetTopLeft(knob.rectTransform, isOn ? switchW - knobSize - 5f : 5f, 5f, knobSize, knobSize);

        Text state = UiTheme.CreateText(track.rectTransform, "State", isOn ? "ON" : "OFF", 16, true,
            isOn ? p.ToggleOnText : p.ToggleOffText, TextAnchor.MiddleCenter);
        float stateW = switchW - knobSize - 10f;
        UiTheme.SetTopLeft(state.rectTransform, isOn ? 5f : knobSize + 5f, 0f, stateW, switchH);

        VrButton b = rt.gameObject.AddComponent<VrButton>();
        b.background = bg;
        b.labels = new[] { titleText, descText };
        b.onClick = () => setter(!isOn);
        b.ApplyPalette(p);
        return h;
    }

    private float BuildHeightBlock(Transform parent, float x, float y, float w, UiPalette p, float s)
    {
        float startY = y;

        y += UiTheme.CreateFittedText(parent, "HeightValue", "Offset: " + FormatOffset(GameSettings.HeightOffsetMeters),
            26, true, p.Text, x, y, w, out _heightValueText) + 2f;
        y += UiTheme.CreateFittedText(parent, "EyeHeight", "Raise or lower your in-game eye level (useful for seated play).",
            18, false, p.SubText, x, y, w, out _eyeHeightText) + 14f;

        // [-] slider [+]
        float rowH = Mathf.Round(60f * s);
        float stepBtnW = rowH;
        const float gap = 12f;

        BuildButton(parent, "HeightMinus", "-", x, y, stepBtnW, rowH, p, false, 34, () => StepHeight(-1), out _);
        BuildButton(parent, "HeightPlus", "+", x + w - stepBtnW, y, stepBtnW, rowH, p, false, 34, () => StepHeight(+1), out _);

        float sliderX = x + stepBtnW + gap;
        float sliderW = w - 2f * (stepBtnW + gap);
        RectTransform sliderRt = UiTheme.CreateRect(parent, "HeightSlider");
        UiTheme.SetTopLeft(sliderRt, sliderX, y, sliderW, rowH);

        float handleW = Mathf.Round(28f * s);
        float handleH = Mathf.Round(46f * s);
        float trackH = Mathf.Round(14f * s);

        Image trackImg = UiTheme.CreateImage(sliderRt, "Track", p.SliderTrack);
        RectTransform track = trackImg.rectTransform;
        track.anchorMin = new Vector2(0f, 0.5f);
        track.anchorMax = new Vector2(1f, 0.5f);
        track.pivot = new Vector2(0.5f, 0.5f);
        track.sizeDelta = new Vector2(-handleW, trackH);
        track.anchoredPosition = Vector2.zero;
        UiTheme.SetOutline(trackImg, p.PanelBorder, p.UseOutlines ? 2f : 0f);

        Image fillImg = UiTheme.CreateImage(track, "Fill", p.SliderFill);

        // Center (0 m) tick so the default is easy to find
        Image tick = UiTheme.CreateImage(track, "ZeroTick", p.SubText);
        RectTransform tickRt = tick.rectTransform;
        tickRt.anchorMin = new Vector2(0.5f, 0.5f);
        tickRt.anchorMax = new Vector2(0.5f, 0.5f);
        tickRt.pivot = new Vector2(0.5f, 0.5f);
        tickRt.sizeDelta = new Vector2(3f, trackH + 18f);

        Image handleImg = UiTheme.CreateImage(track, "Handle", p.Text);
        handleImg.rectTransform.sizeDelta = new Vector2(handleW, handleH);
        UiTheme.SetOutline(handleImg, p.FocusRing, 0f);

        VrSlider slider = sliderRt.gameObject.AddComponent<VrSlider>();
        slider.track = track;
        slider.fill = fillImg.rectTransform;
        slider.handle = handleImg.rectTransform;
        slider.trackGraphic = trackImg;
        slider.handleGraphic = handleImg;
        slider.minValue = GameSettings.MinHeightOffsetMeters;
        slider.maxValue = GameSettings.MaxHeightOffsetMeters;
        slider.step = GameSettings.HeightStepMeters;
        slider.handleColor = p.Text;
        slider.focusRingColor = p.FocusRing;
        slider.SetValueWithoutNotify(GameSettings.HeightOffsetMeters);
        slider.onValueChanged = v => GameSettings.HeightOffsetMeters = v;
        slider.RefreshVisual();
        _heightSlider = slider;

        y += rowH + 10f;

        // Range labels under the slider
        UiTheme.CreateFittedText(parent, "MinLabel", FormatOffset(GameSettings.MinHeightOffsetMeters), 16, false, p.SubText,
            sliderX, y, sliderW * 0.5f, out _);
        float labelH = UiTheme.CreateFittedText(parent, "MaxLabel", FormatOffset(GameSettings.MaxHeightOffsetMeters), 16, false, p.SubText,
            sliderX + sliderW * 0.5f, y, sliderW * 0.5f, out _, TextAnchor.UpperRight);
        y += labelH + 14f;

        float matchH = Mathf.Round(54f * s);
        BuildButton(parent, "MatchHeight", "Match Character Eye Level", x, y, w, matchH, p, false, 20, MatchCharacterHeight, out _);
        y += matchH;

        return y - startY;
    }

    private static string FormatPercent(float v01) => Mathf.RoundToInt(v01 * 100f) + "%";

    /// <summary>Title + percentage, then [-] slider [+]. Returns the height used.</summary>
    private float BuildVolumeRow(Transform parent, float x, float y, float w, UiPalette p, float s,
        string title, Func<float> getter, Action<float> setter, out VrSlider slider, out Text valueText)
    {
        float startY = y;
        float value = getter();

        float labelH = UiTheme.CreateFittedText(parent, "VolumeLabel_" + title, title, 22, true, p.Text, x, y, w * 0.65f, out _);
        UiTheme.CreateFittedText(parent, "VolumeValue_" + title, FormatPercent(value), 22, true, p.Text,
            x + w * 0.65f, y, w * 0.35f, out valueText, TextAnchor.UpperRight);
        y += labelH + 8f;

        float rowH = Mathf.Round(54f * s);
        float stepBtnW = rowH;
        const float gap = 12f;
        float step = GameSettings.VolumeStep;

        BuildButton(parent, "VolumeMinus_" + title, "-", x, y, stepBtnW, rowH, p, false, 32,
            () => setter(Mathf.Round((getter() - step) / step) * step), out _);
        BuildButton(parent, "VolumePlus_" + title, "+", x + w - stepBtnW, y, stepBtnW, rowH, p, false, 32,
            () => setter(Mathf.Round((getter() + step) / step) * step), out _);

        float sliderX = x + stepBtnW + gap;
        float sliderW = w - 2f * (stepBtnW + gap);
        RectTransform sliderRt = UiTheme.CreateRect(parent, "VolumeSlider_" + title);
        UiTheme.SetTopLeft(sliderRt, sliderX, y, sliderW, rowH);

        float handleW = Mathf.Round(26f * s);
        float handleH = Mathf.Round(42f * s);
        float trackH = Mathf.Round(14f * s);

        Image trackImg = UiTheme.CreateImage(sliderRt, "Track", p.SliderTrack);
        RectTransform track = trackImg.rectTransform;
        track.anchorMin = new Vector2(0f, 0.5f);
        track.anchorMax = new Vector2(1f, 0.5f);
        track.pivot = new Vector2(0.5f, 0.5f);
        track.sizeDelta = new Vector2(-handleW, trackH);
        track.anchoredPosition = Vector2.zero;
        UiTheme.SetOutline(trackImg, p.PanelBorder, p.UseOutlines ? 2f : 0f);

        Image fillImg = UiTheme.CreateImage(track, "Fill", p.SliderFill);
        Image handleImg = UiTheme.CreateImage(track, "Handle", p.Text);
        handleImg.rectTransform.sizeDelta = new Vector2(handleW, handleH);
        UiTheme.SetOutline(handleImg, p.FocusRing, 0f);

        slider = sliderRt.gameObject.AddComponent<VrSlider>();
        slider.track = track;
        slider.fill = fillImg.rectTransform;
        slider.handle = handleImg.rectTransform;
        slider.trackGraphic = trackImg;
        slider.handleGraphic = handleImg;
        slider.minValue = 0f;
        slider.maxValue = 1f;
        slider.step = step;
        slider.handleColor = p.Text;
        slider.focusRingColor = p.FocusRing;
        slider.SetValueWithoutNotify(value);
        slider.onValueChanged = v => setter(v);
        slider.RefreshVisual();

        y += rowH;
        return y - startY;
    }

    private static void StepHeight(int dir)
    {
        float step = GameSettings.HeightStepMeters;
        float v = GameSettings.HeightOffsetMeters + dir * step;
        GameSettings.HeightOffsetMeters = Mathf.Round(v / step) * step;
    }

    private void MatchCharacterHeight()
    {
        var adj = CharacterHeightAdjuster.Instance;
        if (adj != null && adj.TryGetMatchCharacterOffset(out float offset))
        {
            float step = GameSettings.HeightStepMeters;
            GameSettings.HeightOffsetMeters = Mathf.Round(offset / step) * step;
        }
        else if (_eyeHeightText != null)
        {
            _eyeHeightText.text = "Put on your headset first so your real height can be measured.";
            _eyeMessageUntil = Time.unscaledTime + 3f;
        }
    }
}
