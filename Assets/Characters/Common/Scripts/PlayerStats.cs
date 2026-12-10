using System;
using UnityEngine;

/// <summary>
/// Shared character Health (0..100) and Cursed Energy (0..100) stats component for playable characters
/// (Sukuna, Satoru, etc.), with smooth CE regeneration (0 -> 100 in 5 seconds).
/// </summary>
[DisallowMultipleComponent]
public class PlayerStats : MonoBehaviour
{
    public static PlayerStats Active { get; private set; }

    [Header("Health")]
    public float maxHealth = 100f;
    public float health = 100f;

    [Header("Cursed Energy")]
    public float maxCursedEnergy = 100f;
    public float cursedEnergy = 100f;
    [Tooltip("Seconds to replenish Cursed Energy from 0 to Max (100).")]
    public float ceFullRegenSeconds = 5f;

    [Header("Combo")]
    [Tooltip("Combo meter capacity. Domain Expansion requires and spends a full meter.")]
    public float maxCombo = 100f;
    [Tooltip("Combo gained each time an attack hits an enemy.")]
    public float comboPerHit = 10f;
    public float combo = 0f;

    /// <summary>Consecutive hits since the combo was last reset.</summary>
    public int ComboHits { get; private set; }
    public int Experience { get; internal set; }
    public const int FirstTechniqueExperience = 3;
    public const int SecondTechniqueExperience = 7;
    public const int DomainExpansionExperience = 15;

    public bool HasFirstTechnique => Experience >= FirstTechniqueExperience;
    public bool HasSecondTechnique => Experience >= SecondTechniqueExperience;
    public bool HasDomainExpansion => Experience >= DomainExpansionExperience;
    public bool CanCastDomain => HasDomainExpansion && IsComboFull;

    public void CollectExperienceOrb()
    {
        bool hadDomain = HasDomainExpansion;
        Experience++;
        if (!hadDomain && HasDomainExpansion)
            AnyDomainUnlocked?.Invoke(this);
    }

    // Game-wide events (fire for whichever character is playing; used by achievements).
    /// <summary>A cursed technique was cast (cursed energy was spent).</summary>
    public static event Action<PlayerStats> AnyTechniqueUsed;
    /// <summary>A combo meter just became full.</summary>
    public static event Action<PlayerStats> AnyComboMaxed;
    /// <summary>Experience just reached the Domain Expansion threshold.</summary>
    public static event Action<PlayerStats> AnyDomainUnlocked;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticEvents()
    {
        AnyTechniqueUsed = null;
        AnyComboMaxed = null;
        AnyDomainUnlocked = null;
    }

    public event Action<float, float, float> OnHealthDamaged;
    /// <summary>(currentCombo, maxCombo)</summary>
    public event Action<float, float> OnComboChanged;
    /// <summary>Fired once when the combo meter becomes full.</summary>
    public event Action OnComboFull;
    /// <summary>Fired when the combo is lost to damage: (comboLost, hitsLost).</summary>
    public event Action<float, int> OnComboReset;
    public event Action<float, float> OnHealthChanged;
    public event Action<float, float> OnCursedEnergyChanged;

    public float HealthNormalized => maxHealth > 0f ? Mathf.Clamp01(health / maxHealth) : 0f;
    public float CursedEnergyNormalized => maxCursedEnergy > 0f ? Mathf.Clamp01(cursedEnergy / maxCursedEnergy) : 0f;
    public float ComboNormalized => maxCombo > 0f ? Mathf.Clamp01(combo / maxCombo) : 0f;
    public bool IsComboFull => maxCombo > 0f && combo >= maxCombo - 0.001f;

    protected virtual void Awake()
    {
        Active = this;
        health = Mathf.Clamp(health, 0f, maxHealth);
        cursedEnergy = Mathf.Clamp(cursedEnergy, 0f, maxCursedEnergy);
    }

    protected virtual void OnEnable()
    {
        Active = this;
        KoGuyController.AnyHit += HandleEnemyHit;
        JJK.Networking.MultiplayerCombatEvents.OnLocalAttackHitRemotePlayer += HandleRemotePlayerHit;
    }

    protected virtual void OnDisable()
    {
        KoGuyController.AnyHit -= HandleEnemyHit;
        JJK.Networking.MultiplayerCombatEvents.OnLocalAttackHitRemotePlayer -= HandleRemotePlayerHit;
        if (Active == this)
            Active = null;
    }

    private void HandleEnemyHit(KoGuyController enemy)
    {
        // Only the active player character earns combo.
        if (Active == this)
            AddComboHit();
    }

    private void HandleRemotePlayerHit(JJK.Networking.RemoteTechniqueKind technique, float damage)
    {
        // Hitting the other player in PvP builds combo identically to hitting Ko-Guys.
        if (Active == this)
            AddComboHit();
    }

    /// <summary>Registers a landed attack: +comboPerHit (capped at maxCombo).</summary>
    public void AddComboHit()
    {
        ComboHits++;
        bool wasFull = IsComboFull;
        combo = Mathf.Min(maxCombo, combo + comboPerHit);
        OnComboChanged?.Invoke(combo, maxCombo);
        if (!wasFull && IsComboFull)
        {
            OnComboFull?.Invoke();
            AnyComboMaxed?.Invoke(this);
        }
    }

    /// <summary>Clears the combo (called automatically when the player takes damage).</summary>
    public void ResetCombo()
    {
        if (combo <= 0f && ComboHits == 0)
            return;
        float lost = combo;
        int hitsLost = ComboHits;
        combo = 0f;
        ComboHits = 0;
        OnComboChanged?.Invoke(combo, maxCombo);
        OnComboReset?.Invoke(lost, hitsLost);
    }

    /// <summary>
    /// Succeeds only when the combo meter is full, and empties it.
    /// </summary>
    public bool TrySpendFullCombo()
    {
        if (!IsComboFull)
            return false;
        combo = 0f;
        ComboHits = 0;
        OnComboChanged?.Invoke(combo, maxCombo);
        return true;
    }

    protected virtual void OnDestroy()
    {
        if (Active == this)
            Active = null;
    }

    protected virtual void Update()
    {
        if (cursedEnergy < maxCursedEnergy && ceFullRegenSeconds > 0.001f)
        {
            float regenRate = maxCursedEnergy / ceFullRegenSeconds;
            cursedEnergy = Mathf.Min(maxCursedEnergy, cursedEnergy + regenRate * Time.deltaTime);
            OnCursedEnergyChanged?.Invoke(cursedEnergy, maxCursedEnergy);
        }
    }

    public void TakeDamage(float amount)
    {
        if (amount <= 0f || health <= 0f)
            return;

        float oldHealth = health;
        health = Mathf.Max(0f, health - amount);

        if (health < oldHealth)
        {
            OnHealthDamaged?.Invoke(oldHealth, health, maxHealth);
            OnHealthChanged?.Invoke(health, maxHealth);
            ResetCombo();
            if (health <= 0f && Active == this && !JJK.Networking.MultiplayerCombatEvents.IsMultiplayerActive)
                RespawnAfterDefeat();
        }
    }

    /// <summary>Resets health, CE, and combo for a fresh 1v1 multiplayer match while preserving unlocked EXP.</summary>
    public void ResetForMultiplayerMatch(int carriedExperience)
    {
        Experience = Mathf.Max(Experience, carriedExperience);
        health = maxHealth;
        cursedEnergy = maxCursedEnergy;
        combo = 0f;
        ComboHits = 0;
        OnHealthChanged?.Invoke(health, maxHealth);
        OnCursedEnergyChanged?.Invoke(cursedEnergy, maxCursedEnergy);
        OnComboChanged?.Invoke(combo, maxCombo);
    }

    private void RespawnAfterDefeat()
    {
        Experience = 0;
        TutorialManager.Instance?.ShowDefeat();

        RemoveEffects<SatoruDomainExpansionController>();
        RemoveEffects<SukunaDomainExpansionController>();
        RemoveEffects<DismantleSlashProjectile>();
        RemoveEffects<DismantleGridProjectile>();
        RemoveEffects<LimitlessBlueProjectile>();
        RemoveEffects<LimitlessRedProjectile>();

        KoGuySpawner.ClearWaveAfterDefeat();
        var switcher = FindAnyObjectByType<PlayerCharacterSwitcher>();
        if (switcher != null)
            switcher.ReturnToStart(this);

        health = maxHealth;
        cursedEnergy = maxCursedEnergy;
        OnHealthChanged?.Invoke(health, maxHealth);
        OnCursedEnergyChanged?.Invoke(cursedEnergy, maxCursedEnergy);
    }

    private static void RemoveEffects<T>() where T : Component
    {
        foreach (T effect in FindObjectsByType<T>(FindObjectsSortMode.None))
        {
            effect.gameObject.SetActive(false);
            Destroy(effect.gameObject);
        }
    }

    public bool TrySpendCursedEnergy(float cost)
    {
        if (cost <= 0f)
            return true;
        if (cursedEnergy < cost)
            return false;

        cursedEnergy = Mathf.Max(0f, cursedEnergy - cost);
        OnCursedEnergyChanged?.Invoke(cursedEnergy, maxCursedEnergy);
        AnyTechniqueUsed?.Invoke(this);
        return true;
    }
}
