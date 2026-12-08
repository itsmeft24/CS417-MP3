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

    public event Action<float, float, float> OnHealthDamaged;
    public event Action<float, float> OnHealthChanged;
    public event Action<float, float> OnCursedEnergyChanged;

    public float HealthNormalized => maxHealth > 0f ? Mathf.Clamp01(health / maxHealth) : 0f;
    public float CursedEnergyNormalized => maxCursedEnergy > 0f ? Mathf.Clamp01(cursedEnergy / maxCursedEnergy) : 0f;

    protected virtual void Awake()
    {
        Active = this;
        health = Mathf.Clamp(health, 0f, maxHealth);
        cursedEnergy = Mathf.Clamp(cursedEnergy, 0f, maxCursedEnergy);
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
        return true;
    }
}
