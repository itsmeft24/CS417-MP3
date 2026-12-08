using System.Collections;
using UnityEngine;

/// <summary>
/// Runs the mentor tutorial popups in order, each triggered by gameplay:
///  1. Hand Signs &amp; Techniques - shortly after the player presses Start Game on the settings page.
///     Its "try it" page waits until the player actually performs Dismantle.
///  2. Cursed Energy &amp; Health - the first time cursed energy is spent or the player is hit (or after a fallback delay).
///  3. Cursed Spirits - when a Ko-Guy first comes close (or after a fallback delay).
/// The mentor (Uraume for Ryomen Sukuna, Kusakabe for Satoru Gojo) follows the vessel chosen in settings.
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
    private SukunaStats _stats;
    private SukunaGestureRecognizer _gestures;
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
        _stats = SukunaStats.Instance != null ? SukunaStats.Instance : FindAnyObjectByType<SukunaStats>();
        _gestures = FindAnyObjectByType<SukunaGestureRecognizer>();

        var origin = FindAnyObjectByType<Unity.XR.CoreUtils.XROrigin>();
        if (origin != null)
        {
            _worldScale = Mathf.Max(0.0001f, Mathf.Abs(origin.transform.lossyScale.x));
            if (origin.Camera != null) _camera = origin.Camera.transform;
        }
        if (_camera == null && Camera.main != null)
            _camera = Camera.main.transform;

        Hook();

        if (playOnStart)
            StartCoroutine(RunSequence());
    }

    private void Hook()
    {
        if (_stats != null)
        {
            _lastCe = _stats.cursedEnergy;
            _stats.OnCursedEnergyChanged += HandleCursedEnergyChanged;
            _stats.OnHealthDamaged += HandleHealthDamaged;
        }
        if (_gestures != null)
            _gestures.OnDismantleFlick += HandleDismantleFlick;
    }

    private void Unhook()
    {
        if (_stats != null)
        {
            _stats.OnCursedEnergyChanged -= HandleCursedEnergyChanged;
            _stats.OnHealthDamaged -= HandleHealthDamaged;
        }
        if (_gestures != null)
            _gestures.OnDismantleFlick -= HandleDismantleFlick;
    }

    private void HandleCursedEnergyChanged(float current, float max)
    {
        if (_lastCe >= 0f && current < _lastCe - 0.001f)
        {
            _energySpent = true;
            _popup.NotifyObjective(TutorialObjective.PerformDismantle);
        }
        _lastCe = current;
    }

    private void HandleHealthDamaged(float oldHealth, float newHealth, float maxHealth)
    {
        _tookDamage = true;
    }

    private void HandleDismantleFlick(bool isLeftHand, SukunaGestureRecognizer.FlickDirection direction)
    {
        _popup.NotifyObjective(TutorialObjective.PerformDismantle);
    }

    // ------------------------------------------------------------------ sequence

    /// <summary>Restarts all tutorials from the beginning (e.g. from a "Replay tutorials" button).</summary>
    public void Replay()
    {
        StopAllCoroutines();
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
        yield return ShowTopic(TutorialTopic.HandSigns);

        yield return WaitRealtime(gapBetweenTutorials);
        yield return WaitForTrigger(() => _energySpent || _tookDamage, cursedEnergyFallbackDelay);
        yield return ShowTopic(TutorialTopic.CursedEnergyAndHealth);

        yield return WaitRealtime(gapBetweenTutorials);
        yield return WaitForTrigger(AnySpiritNearby, cursedSpiritsFallbackDelay);
        yield return ShowTopic(TutorialTopic.CursedSpirits);
    }

    private IEnumerator ShowTopic(TutorialTopic topic)
    {
        if (rememberCompleted && PlayerPrefs.GetInt(SeenPrefix + topic, 0) == 1)
            yield break;

        yield return WaitWhileSettingsOpen();

        PlayableCharacter vessel = GameSettings.Character;
        _popup.Show(topic, TutorialContent.MentorFor(vessel), TutorialContent.Pages(vessel, topic));
        while (_popup.IsShowing)
            yield return null;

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
