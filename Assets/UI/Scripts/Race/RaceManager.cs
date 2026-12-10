using System;
using System.Collections;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.UI;

public enum SorcererRank
{
    Grade4 = 0,
    Grade3 = 1,
    Grade2 = 2,
    SemiGrade1 = 3,
    Grade1 = 4,
    SpecialGrade = 5
}

/// <summary>
/// Turns a session into a timed race:
///  1. The countdown (default 3:00) starts when the player presses Start Game on the settings page.
///     Gameplay is unchanged while it runs; a HUD-style timer shows at the top of the view.
///  2. At 0:00 every Ko-Guy, projectile and uncollected EXP orb is removed and spawning stops.
///  3. The vessel's mentor appears and ranks the player by the EXP they hold
///     (0-4 Grade 4, 5-9 Grade 3, 10-14 Grade 2, 15-19 Semi-Grade 1, 20-24 Grade 1, 25+ Special Grade).
///  4. A glowing door rises in the center of the crossing (<see cref="RaceExitDoor"/>; not interactable yet).
/// </summary>
[DisallowMultipleComponent]
public class RaceManager : MonoBehaviour
{
    public enum RaceState { WaitingToStart, Running, Finished }

    public static RaceManager Instance { get; private set; }
    public static event Action RaceStarted;
    /// <summary>(final EXP, rank)</summary>
    public static event Action<int, SorcererRank> RaceFinished;

    [Header("Race")]
    public float raceDurationSeconds = 180f;
    [Tooltip("Start when the settings page is closed with Start Game. If off (or there's no settings page), start immediately.")]
    public bool startWhenSettingsClosed = true;

    [Header("Exit Door")]
    [Tooltip("Where the door appears. Empty = the Ko-Guy spawner (center of the crossing).")]
    public Transform doorAnchor;
    [Tooltip("Seconds after the mentor's ranking closes before the door rises.")]
    public float doorDelaySeconds = 0.75f;

    [Header("Timer HUD (camera-local meters)")]
    public Vector3 timerOffsetMeters = new Vector3(0f, 0.21f, 0.85f);
    public Vector3 timerEulerAngles = new Vector3(-13f, 0f, 0f);
    public float timerMetersPerPixel = 0.00058f;
    [Tooltip("The timer turns red and pulses for the last N seconds.")]
    public float warningSeconds = 10f;

    public RaceState State { get; private set; } = RaceState.WaitingToStart;
    public float RemainingSeconds { get; private set; }
    public int FinalExperience { get; private set; }
    public SorcererRank FinalRank { get; private set; }

    private Transform _camera;
    private float _worldScale = 1f;
    private TutorialPopup _resultsPopup;

    // Timer HUD
    private GameObject _timerCanvas;
    private Text _timerLabel;
    private Text _timerValue;
    private SlantedBarGraphic _timerPanel;
    private SlantedBarGraphic _timerBarFill;
    private int _shownSeconds = -1;
    private bool _timerDirty;

    private static readonly Color HudPanel = new Color(0.205f, 0.205f, 0.215f, 0.94f);
    private static readonly Color HudCyan = new Color(0.153f, 0.773f, 0.961f, 1f);
    private static readonly Color HudTeal = new Color(0.098f, 0.416f, 0.490f, 1f);
    private static readonly Color AlarmRed = new Color(1f, 0.30f, 0.26f, 1f);
    private static readonly Color RankGold = new Color(1f, 0.80f, 0.28f, 1f);

    // ------------------------------------------------------------------ lifecycle

    private void Awake()
    {
        Instance = this;
        RemainingSeconds = raceDurationSeconds;
    }

    private void OnEnable() => GameSettings.Changed += OnSettingsChanged;

    private void OnDisable()
    {
        GameSettings.Changed -= OnSettingsChanged;
        SettingsMenu.Closed -= HandleSettingsClosed;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (_timerCanvas != null) Destroy(_timerCanvas);
    }

    private void Start()
    {
        if (JJK.Networking.MultiplayerModeState.IsNetplayLobbyOrMatch)
            return;

        var origin = FindAnyObjectByType<XROrigin>();
        if (origin != null)
        {
            _worldScale = Mathf.Max(0.0001f, Mathf.Abs(origin.transform.lossyScale.x));
            if (origin.Camera != null) _camera = origin.Camera.transform;
        }
        if (_camera == null && Camera.main != null)
            _camera = Camera.main.transform;

        bool waitForSettings = startWhenSettingsClosed && SettingsMenu.Instance != null &&
                               (SettingsMenu.Instance.openOnStart || SettingsMenu.IsOpen);
        if (waitForSettings)
            SettingsMenu.Closed += HandleSettingsClosed;
        else
            StartRace();
    }

    private void HandleSettingsClosed()
    {
        SettingsMenu.Closed -= HandleSettingsClosed;
        StartRace();
    }

    private void OnSettingsChanged(SettingsChange change)
    {
        if ((change & (SettingsChange.Contrast | SettingsChange.Text)) != 0)
            _timerDirty = true;
    }

    // ------------------------------------------------------------------ race flow

    public void StartRace()
    {
        if (State != RaceState.WaitingToStart)
            return;

        State = RaceState.Running;
        RemainingSeconds = raceDurationSeconds;
        BuildTimer();
        RaceStarted?.Invoke();
    }

    private void Update()
    {
        if (_timerDirty && _timerCanvas != null)
            BuildTimer();

        if (State != RaceState.Running)
            return;

        RemainingSeconds = Mathf.Max(0f, RemainingSeconds - Time.deltaTime);
        UpdateTimerVisual();

        if (RemainingSeconds <= 0f)
            FinishRace();
    }

    /// <summary>Ends the race now (also called automatically at 0:00).</summary>
    public void FinishRace()
    {
        if (State == RaceState.Finished)
            return;
        State = RaceState.Finished;
        RemainingSeconds = 0f;

        // Clear the crossing: Ko-Guys, their projectiles and uncollected EXP; no more spawns.
        KoGuySpawner.StopSpawningAndClear();

        // Stop any remaining tutorial steps so the results aren't buried under lessons.
        if (TutorialManager.Instance != null)
            TutorialManager.Instance.StopAllCoroutines();

        PlayerStats player = PlayerStats.Active != null ? PlayerStats.Active : FindAnyObjectByType<PlayerStats>();
        FinalExperience = player != null ? player.Experience : 0;
        FinalRank = RankFor(FinalExperience);

        UpdateTimerVisual();
        RaceFinished?.Invoke(FinalExperience, FinalRank);
        StartCoroutine(ResultsThenDoor());
    }

    private IEnumerator ResultsThenDoor()
    {
        // Wait out the settings page if it happens to be open (popups hide while it is).
        while (SettingsMenu.IsOpen)
            yield return null;

        ShowResults();
        while (_resultsPopup != null && _resultsPopup.IsShowing)
            yield return null;

        yield return new WaitForSecondsRealtime(doorDelaySeconds);
        RaceExitDoor door = RaceExitDoor.Spawn(DoorCenter(), DoorFacing(), _worldScale);
        if (door != null)
        {
            door.interactable = true;
            door.PlayerEntered -= HandleExitDoorEntered;
            door.PlayerEntered += HandleExitDoorEntered;
        }
    }

    private void HandleExitDoorEntered()
    {
        JJK.Networking.MultiplayerModeState.EnterNetplayLobbyAndReloadScene();
    }

    private Vector3 DoorCenter()
    {
        if (doorAnchor != null)
            return doorAnchor.position;
        var spawner = FindAnyObjectByType<KoGuySpawner>();
        if (spawner != null)
            return spawner.transform.position;
        var origin = FindAnyObjectByType<XROrigin>();
        return origin != null ? origin.transform.position : Vector3.zero;
    }

    /// <summary>Door faces the player so its glowing side is what they see first.</summary>
    private Vector3 DoorFacing()
    {
        if (doorAnchor != null)
            return doorAnchor.forward;
        Vector3 toPlayer = _camera != null ? _camera.position - DoorCenter() : Vector3.back;
        toPlayer.y = 0f;
        return toPlayer.sqrMagnitude > 1f ? toPlayer.normalized : Vector3.back;
    }

    // ------------------------------------------------------------------ ranking

    public static SorcererRank RankFor(int experience)
    {
        if (experience >= 25) return SorcererRank.SpecialGrade;
        if (experience >= 20) return SorcererRank.Grade1;
        if (experience >= 15) return SorcererRank.SemiGrade1;
        if (experience >= 10) return SorcererRank.Grade2;
        if (experience >= 5) return SorcererRank.Grade3;
        return SorcererRank.Grade4;
    }

    public static string RankName(SorcererRank rank)
    {
        switch (rank)
        {
            case SorcererRank.SpecialGrade: return "Special Grade Sorcerer";
            case SorcererRank.Grade1: return "Grade 1 Sorcerer";
            case SorcererRank.SemiGrade1: return "Semi-Grade 1 Sorcerer";
            case SorcererRank.Grade2: return "Grade 2 Sorcerer";
            case SorcererRank.Grade3: return "Grade 3 Sorcerer";
            default: return "Grade 4 Sorcerer";
        }
    }

    private void ShowResults()
    {
        if (_resultsPopup == null)
        {
            var go = new GameObject("RaceResultsPopup");
            go.transform.SetParent(transform, false);
            _resultsPopup = go.AddComponent<TutorialPopup>();
            // Center of view: this is the moment that matters.
            _resultsPopup.cameraLocalOffsetMeters = new Vector3(0f, -0.04f, 0.8f);
            _resultsPopup.localEulerAngles = new Vector3(3f, 0f, 0f);
            _resultsPopup.baseSecondsPerPage = 3.5f;
            _resultsPopup.secondsPerWord = 0.33f;
        }

        PlayableCharacter vessel = GameSettings.Character;
        string title = $"Time's Up! Rank: {RankName(FinalRank)}";
        _resultsPopup.Show(title, TutorialContent.MentorFor(vessel), RaceResultsContent.Pages(vessel, FinalExperience, FinalRank));
    }

    // ------------------------------------------------------------------ timer HUD

    private void BuildTimer()
    {
        _timerDirty = false;
        if (_timerCanvas != null)
            Destroy(_timerCanvas);
        if (_camera == null)
            return;

        bool hc = GameSettings.HighContrast;
        const float w = 230f;
        const float h = 92f;

        _timerCanvas = new GameObject("RaceTimer_Canvas", typeof(RectTransform));
        _timerCanvas.transform.SetParent(_camera, false);
        _timerCanvas.transform.localPosition = timerOffsetMeters;
        _timerCanvas.transform.localRotation = Quaternion.Euler(timerEulerAngles);
        Canvas canvas = _timerCanvas.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 110;

        RectTransform root = (RectTransform)_timerCanvas.transform;
        root.sizeDelta = new Vector2(w, h);
        root.localScale = Vector3.one * (timerMetersPerPixel * (GameSettings.LegibleText ? 1.2f : 1f));

        _timerPanel = UiTheme.CreateSlanted(root, "Panel", hc ? Color.black : HudPanel, -12f);
        UiTheme.Stretch(_timerPanel.rectTransform);
        UiTheme.SetOutline(_timerPanel, Color.white, hc ? 3f : 0f);

        _timerLabel = UiTheme.CreateText(root, "Label", "", 16, true, hc ? Color.white : HudCyan, TextAnchor.MiddleCenter);
        UiTheme.SetTopLeft(_timerLabel.rectTransform, 0f, 6f, w, 22f);
        _timerLabel.horizontalOverflow = HorizontalWrapMode.Overflow;

        _timerValue = UiTheme.CreateText(root, "Value", "", 40, true, Color.white, TextAnchor.MiddleCenter);
        UiTheme.SetTopLeft(_timerValue.rectTransform, 0f, 26f, w, 46f);
        _timerValue.horizontalOverflow = HorizontalWrapMode.Overflow;

        RectTransform barRt = UiTheme.CreateRect(root, "Bar");
        UiTheme.SetTopLeft(barRt, 18f, h - 16f, w - 36f, 7f);
        SlantedBarGraphic track = UiTheme.CreateSlanted(barRt, "Track", hc ? new Color(0.02f, 0.16f, 0.20f, 1f) : HudTeal, -4f);
        UiTheme.Stretch(track.rectTransform);
        _timerBarFill = UiTheme.CreateSlanted(barRt, "Fill", hc ? UiTheme.HighContrastYellow : HudCyan, -4f);
        UiTheme.Stretch(_timerBarFill.rectTransform);

        if (hc)
        {
            UiTheme.SetOutline(_timerLabel, Color.black, 1.5f);
            UiTheme.SetOutline(_timerValue, Color.black, 1.5f);
        }

        _shownSeconds = -1;
        UpdateTimerVisual();
    }

    private void UpdateTimerVisual()
    {
        if (_timerCanvas == null || _timerValue == null)
            return;

        bool hc = GameSettings.HighContrast;

        if (State == RaceState.Finished)
        {
            _timerLabel.text = UiTheme.Caps("Rank");
            _timerValue.text = UiTheme.Caps(RankName(FinalRank).Replace(" Sorcerer", ""));
            _timerValue.fontSize = UiTheme.FontSize(28);
            _timerValue.color = hc ? UiTheme.HighContrastYellow : RankGold;
            _timerBarFill.SetRange(0f, 0f);
            return;
        }

        int secs = Mathf.CeilToInt(RemainingSeconds);
        if (secs != _shownSeconds)
        {
            _shownSeconds = secs;
            _timerLabel.text = UiTheme.Caps("Time Left");
            _timerValue.text = $"{secs / 60}:{secs % 60:00}";
        }

        bool alarm = RemainingSeconds <= warningSeconds;
        float pulse = alarm ? 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 8f) : 0f;
        Color calm = Color.white;
        Color alarmColor = hc ? UiTheme.HighContrastYellow : AlarmRed;
        _timerValue.color = alarm ? Color.Lerp(alarmColor, Color.white, pulse * 0.35f) : calm;
        _timerValue.rectTransform.localScale = Vector3.one * (alarm ? 1f + 0.06f * pulse : 1f);

        _timerBarFill.SetRange(0f, raceDurationSeconds > 0f ? RemainingSeconds / raceDurationSeconds : 0f);
        _timerBarFill.color = alarm ? alarmColor : (hc ? UiTheme.HighContrastYellow : HudCyan);
    }
}

/// <summary>
/// Mentor lines for the end-of-race ranking. PLACEHOLDER dialogue - replace freely.
/// </summary>
public static class RaceResultsContent
{
    public static TutorialPage[] Pages(PlayableCharacter vessel, int experience, SorcererRank rank)
    {
        string rankName = RaceManager.RankName(rank);
        bool gojo = vessel == PlayableCharacter.Gojo;

        string intro = gojo
            ? $"Time's up, Okkotsu-kun. The crossing's clear. You finished with {experience} EXP."
            : $"Time is up, Kenjaku-dono. The crossing has been purged of those insects. You finished with {experience} EXP.";

        string verdict = $"Your rank: {rankName}. " + (gojo ? KusakabeComment(rank) : UraumeComment(rank));
        MentorExpression verdictExpression = ExpressionForRank(rank);

        string door = gojo
            ? "Something just opened up in the middle of the crossing. Go take a look."
            : "A door has opened at the heart of the crossing. Go and see what lies beyond it.";

        return new[]
        {
            new TutorialPage(intro, MentorExpression.Neutral),
            new TutorialPage(verdict, verdictExpression),
            new TutorialPage(door, gojo ? MentorExpression.Concerned : MentorExpression.Neutral)
        };
    }

    private static MentorExpression ExpressionForRank(SorcererRank rank)
    {
        switch (rank)
        {
            case SorcererRank.SpecialGrade:
            case SorcererRank.Grade1:
            case SorcererRank.SemiGrade1:
                return MentorExpression.Neutral;
            case SorcererRank.Grade2:
                return MentorExpression.Concerned;
            default:
                return MentorExpression.Irritated;
        }
    }

    private static string UraumeComment(SorcererRank rank)
    {
        switch (rank)
        {
            case SorcererRank.SpecialGrade: return "Impressive. You've managed to match Sukuna-sama's output.";
            case SorcererRank.Grade1: return "Few in Shibuya could stand before you.";
            case SorcererRank.SemiGrade1: return "The sorcerers would begin to fear you.";
            case SorcererRank.Grade2: return "I suppose any sorcerer would need time to adjust to such a divine vessel.";
            case SorcererRank.Grade3: return "Are you even trying, Kenjaku-dono?";
            default: return "A disgrace to the original user of this vessel.";
        }
    }

    private static string KusakabeComment(SorcererRank rank)
    {
        switch (rank)
        {
            case SorcererRank.SpecialGrade: return "Of course. You really are a prodigy.";
            case SorcererRank.Grade1: return "Yeah, you're the real deal.";
            case SorcererRank.SemiGrade1: return "Now we're talking.";
            case SorcererRank.Grade2: return "Still unrefined, but you're doing better. Keep it up.";
            case SorcererRank.Grade3: return "I've seen you perform better in your own body, Okkotsu-kun.";
            default: return "I suppose you're still a student, after all...";
        }
    }
}
