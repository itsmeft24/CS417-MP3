using System;
using UnityEngine;

// Numbers are saved in the scene and PlayerPrefs - add new ids at the end, don't renumber.
public enum AchievementId
{
    FirstTechnique = 0,
    FirstSpiritExorcised = 1,
    TenBuildingsDestroyed = 2,
    TwentyFiveKoGuysExorcised = 3,
    ComboMaxed = 4,
    DomainUnlocked = 5
}

[Serializable]
public class AchievementDefinition
{
    public AchievementId id;
    public string title;
    [TextArea] public string description;
    [Min(1)] public int target = 1;
}

/// <summary>
/// Tracks achievement progress from gameplay events and shows a corner popup when one unlocks:
///  - First Technique: cast your first cursed technique (any technique that spends cursed energy).
///  - Special Grade: exorcise 25 Ko-Guys.
///  - Flow State: fill the combo meter to the max.
///  - Urban Renewal: destroy 10 buildings (each original building counts once, the first time it's cut apart).
///  - Exorcist: exorcise your first Ko-Guy.
///  - Domain Expansion: unlock your Domain Expansion (reach the experience threshold).
/// </summary>
[DisallowMultipleComponent]
public class AchievementManager : MonoBehaviour
{
    public static AchievementManager Instance { get; private set; }

    /// <summary>Raised when an achievement unlocks.</summary>
    public static event Action<AchievementDefinition> Unlocked;

    [Tooltip("Off: progress resets every session (handy for demos). On: unlocked achievements are saved.")]
    public bool persistAcrossSessions = false;

    public AchievementDefinition[] achievements =
    {
        new AchievementDefinition { id = AchievementId.FirstTechnique, title = "First Technique", description = "Used your first cursed technique.", target = 1 },
        new AchievementDefinition { id = AchievementId.TwentyFiveKoGuysExorcised, title = "Special Grade", description = "Exorcised 25 Ko-Guys.", target = 25 },
        new AchievementDefinition { id = AchievementId.ComboMaxed, title = "Flow State", description = "Filled your combo meter to the max.", target = 1 },
        new AchievementDefinition { id = AchievementId.TenBuildingsDestroyed, title = "Urban Renewal", description = "Destroyed 10 buildings in Shibuya.", target = 10 },
        new AchievementDefinition { id = AchievementId.FirstSpiritExorcised, title = "Exorcist", description = "Exorcised your first Ko-Guy.", target = 1 },
        new AchievementDefinition { id = AchievementId.DomainUnlocked, title = "Domain Expansion", description = "Unlocked your Domain Expansion.", target = 1 },
    };

    private const string Prefix = "CS417.Achievement.";

    private int[] _progress;
    private bool[] _unlocked;
    private AchievementPopup _popup;

    private void Awake()
    {
        Instance = this;
        _popup = GetComponent<AchievementPopup>();
        if (_popup == null)
            _popup = gameObject.AddComponent<AchievementPopup>();

        _progress = new int[achievements.Length];
        _unlocked = new bool[achievements.Length];
        if (persistAcrossSessions)
        {
            for (int i = 0; i < achievements.Length; i++)
            {
                _progress[i] = PlayerPrefs.GetInt(Prefix + achievements[i].id + ".Progress", 0);
                _unlocked[i] = PlayerPrefs.GetInt(Prefix + achievements[i].id + ".Unlocked", 0) == 1;
            }
        }
    }

    private void OnEnable()
    {
        KoGuyController.AnyKilled += HandleSpiritKilled;
        ShibuyaSliceableBuilding.OriginalBuildingDestroyed += HandleBuildingDestroyed;
        PlayerStats.AnyTechniqueUsed += HandleTechniqueUsed;
        PlayerStats.AnyComboMaxed += HandleComboMaxed;
        PlayerStats.AnyDomainUnlocked += HandleDomainUnlocked;
    }

    private void OnDisable()
    {
        KoGuyController.AnyKilled -= HandleSpiritKilled;
        ShibuyaSliceableBuilding.OriginalBuildingDestroyed -= HandleBuildingDestroyed;
        PlayerStats.AnyTechniqueUsed -= HandleTechniqueUsed;
        PlayerStats.AnyComboMaxed -= HandleComboMaxed;
        PlayerStats.AnyDomainUnlocked -= HandleDomainUnlocked;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // ------------------------------------------------------------------ gameplay hooks
    // PlayerStats events are game-wide, so this works for whichever character is active
    // (the character switcher can swap Ryomen Sukuna / Satoru Gojo mid-game).

    private static bool IsPlayer(PlayerStats stats) => stats != null && (PlayerStats.Active == null || PlayerStats.Active == stats);

    private void HandleTechniqueUsed(PlayerStats stats)
    {
        if (IsPlayer(stats)) AddProgress(AchievementId.FirstTechnique);
    }

    private void HandleComboMaxed(PlayerStats stats)
    {
        if (IsPlayer(stats)) AddProgress(AchievementId.ComboMaxed);
    }

    private void HandleDomainUnlocked(PlayerStats stats)
    {
        if (IsPlayer(stats)) AddProgress(AchievementId.DomainUnlocked);
    }

    private void HandleSpiritKilled(KoGuyController spirit)
    {
        AddProgress(AchievementId.FirstSpiritExorcised);
        AddProgress(AchievementId.TwentyFiveKoGuysExorcised);
    }

    private void HandleBuildingDestroyed(ShibuyaSliceableBuilding building) => AddProgress(AchievementId.TenBuildingsDestroyed);

    // ------------------------------------------------------------------ API

    public void AddProgress(AchievementId id, int amount = 1)
    {
        int i = IndexOf(id);
        if (i < 0 || _unlocked[i]) return;

        AchievementDefinition def = achievements[i];
        _progress[i] = Mathf.Min(def.target, _progress[i] + amount);
        if (_progress[i] >= def.target)
        {
            _unlocked[i] = true;
            _popup.Enqueue(def);
            Unlocked?.Invoke(def);
        }
        Save(i);
    }

    public bool IsUnlocked(AchievementId id)
    {
        int i = IndexOf(id);
        return i >= 0 && _unlocked[i];
    }

    public int GetProgress(AchievementId id)
    {
        int i = IndexOf(id);
        return i >= 0 ? _progress[i] : 0;
    }

    public void ResetAll()
    {
        for (int i = 0; i < achievements.Length; i++)
        {
            _progress[i] = 0;
            _unlocked[i] = false;
            PlayerPrefs.DeleteKey(Prefix + achievements[i].id + ".Progress");
            PlayerPrefs.DeleteKey(Prefix + achievements[i].id + ".Unlocked");
        }
        PlayerPrefs.Save();
    }

    private int IndexOf(AchievementId id)
    {
        for (int i = 0; i < achievements.Length; i++)
            if (achievements[i] != null && achievements[i].id == id)
                return i;
        return -1;
    }

    private void Save(int i)
    {
        if (!persistAcrossSessions) return;
        PlayerPrefs.SetInt(Prefix + achievements[i].id + ".Progress", _progress[i]);
        PlayerPrefs.SetInt(Prefix + achievements[i].id + ".Unlocked", _unlocked[i] ? 1 : 0);
        PlayerPrefs.Save();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => Unlocked = null;
}
