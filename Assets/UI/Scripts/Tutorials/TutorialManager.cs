using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Runs the introductory mentor tutorials and shows each technique lesson when the player unlocks it.
/// </summary>
[DisallowMultipleComponent]
public class TutorialManager : MonoBehaviour
{
    [Header("Flow")]
    public bool playOnStart = true;
    [Tooltip("Off: tutorials play every session (handy for demos). On: each tutorial is only ever shown once.")]
    public bool rememberCompleted = false;

    [Header("Triggers (seconds / real-world meters)")]
    public float firstTutorialDelay = 1.5f;
    [Tooltip("Show Cursed Energy & Health after this long even if no energy was spent and no damage taken.")]
    public float cursedEnergyFallbackDelay = 15f;
    [Tooltip("Show Cursed Spirits when a Ko-Guy is within this distance of the player...")]
    public float spiritProximityMeters = 10f;
    [Tooltip("...or after this long, whichever comes first.")]
    public float cursedSpiritsFallbackDelay = 10f;
    [Tooltip("Pause between one tutorial ending and the next trigger being checked.")]
    public float gapBetweenTutorials = 2f;

    private const string SeenPrefix = "CS417.Tutorial.Seen.";

    private TutorialPopup _popup;
    private PlayerStats _stats;
    private readonly HashSet<TutorialTopic> _completed = new HashSet<TutorialTopic>();
    private int _popupInterruption;
    private bool _repeatTechniqueLessons;
    private Transform _camera;
    private float _worldScale = 1f;

    private bool _energySpent;
    private bool _tookDamage;
    private float _lastCe = -1f;

    public static TutorialManager Instance { get; private set; }

    private void Awake()
    {
        Instance = this;
        _popup = GetComponent<TutorialPopup>();
        if (_popup == null)
            _popup = gameObject.AddComponent<TutorialPopup>();
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        Unhook();
    }

    private void Start()
    {
        if (JJK.Networking.MultiplayerModeState.IsNetplayLobbyOrMatch)
            return;

        Update();

        var origin = FindAnyObjectByType<Unity.XR.CoreUtils.XROrigin>();
        if (origin != null)
        {
            _worldScale = Mathf.Max(0.0001f, Mathf.Abs(origin.transform.lossyScale.x));
            if (origin.Camera != null) _camera = origin.Camera.transform;
        }
        if (_camera == null && Camera.main != null)
            _camera = Camera.main.transform;

        if (playOnStart)
            StartCoroutine(RunSequence());
    }

    private void Update()
    {
        if (_stats == PlayerStats.Active)
            return;

        Unhook();
        _stats = PlayerStats.Active;
        Hook();
    }

    private void Hook()
    {
        if (_stats != null)
        {
            _lastCe = _stats.cursedEnergy;
            _stats.OnCursedEnergyChanged += HandleCursedEnergyChanged;
            _stats.OnHealthDamaged += HandleHealthDamaged;
        }
    }

    private void Unhook()
    {
        if (_stats != null)
        {
            _stats.OnCursedEnergyChanged -= HandleCursedEnergyChanged;
            _stats.OnHealthDamaged -= HandleHealthDamaged;
        }
    }

    private void HandleCursedEnergyChanged(float current, float max)
    {
        if (_lastCe >= 0f && current < _lastCe - 0.001f)
            _energySpent = true;
        _lastCe = current;
    }

    private void HandleHealthDamaged(float oldHealth, float newHealth, float maxHealth)
    {
        _tookDamage = true;
    }

    public void ShowDefeat()
    {
        _popupInterruption++;
        _repeatTechniqueLessons = true;
        _completed.RemoveWhere(IsTechniqueTopic);

        PlayableCharacter vessel = GameSettings.Character;
        _popup.Show(TutorialTopic.Defeat, TutorialContent.MentorFor(vessel),
            TutorialContent.Pages(vessel, TutorialTopic.Defeat));
    }

    // ------------------------------------------------------------------ sequence

    /// <summary>Restarts all tutorials from the beginning (e.g. from a "Replay tutorials" button).</summary>
    public void Replay()
    {
        StopAllCoroutines();
        _completed.Clear();
        foreach (TutorialTopic t in System.Enum.GetValues(typeof(TutorialTopic)))
            PlayerPrefs.DeleteKey(SeenPrefix + t);
        _energySpent = false;
        _tookDamage = false;
        StartCoroutine(RunSequence());
    }

    private IEnumerator RunSequence()
    {
        // Let the settings page open (it opens in its own Start), then wait for Start Game.
        yield return null;
        yield return WaitWhileSettingsOpen();
        yield return WaitRealtime(firstTutorialDelay);
        yield return ShowTopic(TutorialTopic.Intro);
        yield return ShowTopic(TutorialTopic.Punch);
        StartCoroutine(ShowUnlockedTechniques());

        yield return WaitRealtime(gapBetweenTutorials);
        yield return WaitForTrigger(() => _energySpent || _tookDamage, cursedEnergyFallbackDelay);
        yield return ShowTopic(TutorialTopic.CursedEnergyAndHealth);

        yield return WaitRealtime(gapBetweenTutorials);
        yield return WaitForTrigger(AnySpiritNearby, cursedSpiritsFallbackDelay);
        yield return ShowTopic(TutorialTopic.CursedSpirits);
    }

    private IEnumerator ShowUnlockedTechniques()
    {
        while (true)
        {
            yield return null;
            if (_popup.IsShowing || SettingsMenu.IsOpen || PlayerStats.Active == null)
                continue;

            PlayerStats stats = PlayerStats.Active;
            bool gojo = GameSettings.Character == PlayableCharacter.Gojo;
            TutorialTopic first = gojo ? TutorialTopic.Red : TutorialTopic.Dismantle;
            TutorialTopic second = gojo ? TutorialTopic.Blue : TutorialTopic.Cleave;
            TutorialTopic domain = gojo ? TutorialTopic.UnlimitedVoid : TutorialTopic.MalevolentShrine;

            if (stats.HasFirstTechnique && !IsCompleted(first))
                yield return ShowTopic(first);
            else if (stats.HasSecondTechnique && !IsCompleted(second))
                yield return ShowTopic(second);
            else if (stats.HasDomainExpansion && !IsCompleted(domain))
                yield return ShowTopic(domain);
        }
    }

    private static bool IsTechniqueTopic(TutorialTopic topic) =>
        topic >= TutorialTopic.Dismantle && topic <= TutorialTopic.UnlimitedVoid;

    private bool IsCompleted(TutorialTopic topic) =>
        _completed.Contains(topic) ||
        (rememberCompleted && !(_repeatTechniqueLessons && IsTechniqueTopic(topic)) &&
            PlayerPrefs.GetInt(SeenPrefix + topic, 0) == 1);

    private IEnumerator ShowTopic(TutorialTopic topic)
    {
        if (IsCompleted(topic))
            yield break;

        int interruption = _popupInterruption;
        while (SettingsMenu.IsOpen || _popup.IsShowing)
        {
            if (IsTechniqueTopic(topic) && interruption != _popupInterruption)
                yield break;
            yield return null;
        }
        if (IsTechniqueTopic(topic) && interruption != _popupInterruption)
            yield break;

        PlayableCharacter vessel = GameSettings.Character;
        interruption = _popupInterruption;
        _popup.Show(topic, TutorialContent.MentorFor(vessel), TutorialContent.Pages(vessel, topic));
        while (_popup.IsShowing && interruption == _popupInterruption)
            yield return null;

        if (interruption != _popupInterruption)
            yield break;

        _completed.Add(topic);
        PlayerPrefs.SetInt(SeenPrefix + topic, 1);
        PlayerPrefs.Save();
    }

    private static IEnumerator WaitWhileSettingsOpen()
    {
        while (SettingsMenu.IsOpen)
            yield return null;
    }

    private static IEnumerator WaitRealtime(float seconds)
    {
        float t = 0f;
        while (t < seconds)
        {
            if (!SettingsMenu.IsOpen) t += Time.unscaledDeltaTime;
            yield return null;
        }
    }

    private static IEnumerator WaitForTrigger(System.Func<bool> condition, float fallbackSeconds)
    {
        float t = 0f;
        while (!condition() && t < fallbackSeconds)
        {
            if (!SettingsMenu.IsOpen) t += Time.unscaledDeltaTime;
            yield return null;
        }
    }

    private float _nextSpiritCheck;
    private bool _spiritNear;

    private bool AnySpiritNearby()
    {
        if (Time.unscaledTime < _nextSpiritCheck)
            return _spiritNear;
        _nextSpiritCheck = Time.unscaledTime + 0.25f;

        _spiritNear = false;
        if (_camera == null) return false;

        float maxDist = spiritProximityMeters * _worldScale;
        Vector3 p = _camera.position;
        foreach (KoGuyController spirit in FindObjectsByType<KoGuyController>())
        {
            Vector3 d = spirit.transform.position - p;
            d.y = 0f;
            if (d.sqrMagnitude <= maxDist * maxDist)
            {
                _spiritNear = true;
                break;
            }
        }
        return _spiritNear;
    }
}
