using System;
using UnityEngine;

public enum TechniqueFailReason
{
    NotLearned,
    NotEnoughCursedEnergy,
    ComboNotFull
}

/// <summary>
/// Mentor warnings when the player tries a technique they can't use yet:
///  - a hand sign for a technique they haven't unlocked (not enough EXP),
///  - a technique cast without enough cursed energy,
///  - a Domain Expansion sign without a full Combo meter (or before the domain is unlocked).
/// Shows a short HUD-style popup (red accent, top-center of view) with the vessel's mentor
/// (Uraume for Ryomen Sukuna, Kusakabe for Gojo Satoru) saying which technique failed and why.
/// Identical warnings are rate-limited so holding a sign doesn't spam popups.
/// </summary>
public static class TechniqueWarnings
{
    /// <summary>Seconds before the same technique + reason can warn again.</summary>
    public static float RepeatCooldownSeconds = 4f;

    /// <summary>Raised for every warning shown: (technique, reason).</summary>
    public static event Action<string, TechniqueFailReason> Reported;

    private static TutorialPopup _popup;
    private static string _lastKey;
    private static float _lastTime = -999f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Reported = null;
        _popup = null;
        _lastKey = null;
        _lastTime = -999f;
    }

    // ------------------------------------------------------------------ reporting API (called by gameplay code)

    /// <summary>The player signed a technique that unlocks at <paramref name="requiredExp"/> EXP.</summary>
    public static void ReportNotLearned(PlayerStats stats, string technique, int requiredExp)
    {
        int current = stats != null ? stats.Experience : 0;
        Show(technique, TechniqueFailReason.NotLearned,
            IsGojo
                ? $"Not yet, Okkotsu-kun. {technique} unlocks at {requiredExp} EXP and you've only got {current}. Exorcise Ko-Guys and grab their green orbs."
                : $"Kenjaku-dono, {technique} is still sealed within the vessel. It unlocks at {requiredExp} EXP, and you hold {current}. Exorcise the Ko-Guys and claim their orbs.",
            IsGojo ? MentorExpression.Concerned : MentorExpression.Irritated);
    }

    /// <summary>The player cast a technique costing <paramref name="cost"/> cursed energy without enough of it.</summary>
    public static void ReportNotEnoughCursedEnergy(PlayerStats stats, string technique, float cost)
    {
        int current = stats != null ? Mathf.FloorToInt(stats.cursedEnergy) : 0;
        int need = Mathf.CeilToInt(cost);
        Show(technique, TechniqueFailReason.NotEnoughCursedEnergy,
            IsGojo
                ? $"You're running on empty, Okkotsu-kun. {technique} costs {need} cursed energy and you've got {current}. Give it a second to refill."
                : $"Kenjaku-dono, {technique} needs {need} cursed energy and you have only {current}. Let it refill for a moment.",
            MentorExpression.Concerned);
    }

    /// <summary>
    /// The player made their Domain Expansion sign but can't cast it: reports "not learned" if the domain isn't
    /// unlocked yet, otherwise "combo not full".
    /// </summary>
    public static void ReportDomainBlocked(PlayerStats stats, string domainName)
    {
        if (stats == null)
            return;

        if (!stats.HasDomainExpansion)
        {
            ReportNotLearned(stats, domainName, PlayerStats.DomainExpansionExperience);
            return;
        }

        if (!stats.IsComboFull)
        {
            int pct = Mathf.FloorToInt(stats.ComboNormalized * 100f);
            Show(domainName, TechniqueFailReason.ComboNotFull,
                IsGojo
                    ? $"{domainName} needs a full Combo meter, Okkotsu-kun. You're at {pct}%. Keep landing hits, and don't get tagged or it resets."
                    : $"Kenjaku-dono, {domainName} demands a full Combo meter. Yours stands at {pct}%. Strike without being struck.",
                IsGojo ? MentorExpression.Concerned : MentorExpression.Irritated);
        }
    }

    // ------------------------------------------------------------------ display

    private static bool IsGojo => GameSettings.Character == PlayableCharacter.Gojo;

    private static string ReasonTitle(TechniqueFailReason reason)
    {
        switch (reason)
        {
            case TechniqueFailReason.NotLearned: return "Not Learned Yet";
            case TechniqueFailReason.NotEnoughCursedEnergy: return "Not Enough Cursed Energy";
            case TechniqueFailReason.ComboNotFull: return "Combo Not Full";
            default: return reason.ToString();
        }
    }

    private static void Show(string technique, TechniqueFailReason reason, string message, MentorExpression expression)
    {
        string key = technique + "|" + reason;
        float now = Time.unscaledTime;
        if (key == _lastKey && (now - _lastTime < RepeatCooldownSeconds || (_popup != null && _popup.IsShowing)))
            return;
        _lastKey = key;
        _lastTime = now;

        Reported?.Invoke(technique, reason);

        TutorialPopup popup = EnsurePopup();
        if (popup == null)
            return;

        string title = $"Can't use {technique}: {ReasonTitle(reason)}";
        popup.Show(title, TutorialContent.MentorFor(GameSettings.Character), new[] { new TutorialPage(message, expression) });
    }

    private static TutorialPopup EnsurePopup()
    {
        if (_popup != null)
            return _popup;

        var go = new GameObject("TechniqueWarningPopup");
        _popup = go.AddComponent<TutorialPopup>();
        _popup.warningStyle = true;
        // Top-center of view, clear of the tutorial (lower-right), HUD (lower-left) and achievements (upper-right).
        _popup.cameraLocalOffsetMeters = new Vector3(0f, 0.10f, 0.85f);
        _popup.localEulerAngles = new Vector3(-7f, 0f, 0f);
        _popup.baseSecondsPerPage = 2.5f;
        _popup.secondsPerWord = 0.25f;
        return _popup;
    }
}
