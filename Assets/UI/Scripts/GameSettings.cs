using System;
using UnityEngine;

public enum PlayableCharacter
{
    Sukuna = 0,
    Gojo = 1
}

/// <summary>Which part of the settings changed (lets listeners skip expensive rebuilds).</summary>
[Flags]
public enum SettingsChange
{
    None = 0,
    Character = 1 << 0,
    Contrast = 1 << 1,
    Text = 1 << 2,
    Height = 1 << 3,
    All = Character | Contrast | Text | Height
}

/// <summary>
/// Central, persistent (PlayerPrefs) game + accessibility settings.
/// Any UI (HUD, menus, achievements, tutorials) can read these values and subscribe to <see cref="Changed"/>.
/// </summary>
public static class GameSettings
{
    public const float MinHeightOffsetMeters = -0.75f;
    public const float MaxHeightOffsetMeters = 0.75f;
    public const float HeightStepMeters = 0.05f;

    private const string Prefix = "CS417.Settings.";
    private const string KeyCharacter = Prefix + "Character";
    private const string KeyHighContrast = Prefix + "HighContrast";
    private const string KeySimplifiedText = Prefix + "SimplifiedText";
    private const string KeyLegibleText = Prefix + "LegibleText";
    private const string KeyHeightOffset = Prefix + "HeightOffsetMeters";

    private static bool _loaded;
    private static PlayableCharacter _character;
    private static bool _highContrast;
    private static bool _simplifiedText;
    private static bool _legibleText;
    private static float _heightOffsetMeters;

    /// <summary>Raised whenever any setting changes, with flags describing what changed.</summary>
    public static event Action<SettingsChange> Changed;

    /// <summary>Selected sorcerer. (Gojo currently has no gameplay functionality.)</summary>
    public static PlayableCharacter Character
    {
        get { EnsureLoaded(); return _character; }
        set { EnsureLoaded(); if (_character == value) return; _character = value; Raise(SettingsChange.Character); }
    }

    /// <summary>High contrast UI: opaque black panels, white outlines, bright yellow accents.</summary>
    public static bool HighContrast
    {
        get { EnsureLoaded(); return _highContrast; }
        set { EnsureLoaded(); if (_highContrast == value) return; _highContrast = value; Raise(SettingsChange.Contrast); }
    }

    /// <summary>Simplified text: plain upright font, no italics or ALL CAPS, extra line spacing.</summary>
    public static bool SimplifiedText
    {
        get { EnsureLoaded(); return _simplifiedText; }
        set { EnsureLoaded(); if (_simplifiedText == value) return; _simplifiedText = value; Raise(SettingsChange.Text); }
    }

    /// <summary>Legible text: larger text everywhere.</summary>
    public static bool LegibleText
    {
        get { EnsureLoaded(); return _legibleText; }
        set { EnsureLoaded(); if (_legibleText == value) return; _legibleText = value; Raise(SettingsChange.Text); }
    }

    /// <summary>Vertical offset (meters) added to the player's tracked eye height.</summary>
    public static float HeightOffsetMeters
    {
        get { EnsureLoaded(); return _heightOffsetMeters; }
        set
        {
            EnsureLoaded();
            float v = Mathf.Clamp(value, MinHeightOffsetMeters, MaxHeightOffsetMeters);
            if (Mathf.Approximately(_heightOffsetMeters, v)) return;
            _heightOffsetMeters = v;
            Raise(SettingsChange.Height);
        }
    }

    public static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        _character = (PlayableCharacter)Mathf.Clamp(PlayerPrefs.GetInt(KeyCharacter, 0), 0, 1);
        _highContrast = PlayerPrefs.GetInt(KeyHighContrast, 0) == 1;
        _simplifiedText = PlayerPrefs.GetInt(KeySimplifiedText, 0) == 1;
        _legibleText = PlayerPrefs.GetInt(KeyLegibleText, 0) == 1;
        _heightOffsetMeters = Mathf.Clamp(PlayerPrefs.GetFloat(KeyHeightOffset, 0f), MinHeightOffsetMeters, MaxHeightOffsetMeters);
    }

    public static void Save()
    {
        EnsureLoaded();
        PlayerPrefs.SetInt(KeyCharacter, (int)_character);
        PlayerPrefs.SetInt(KeyHighContrast, _highContrast ? 1 : 0);
        PlayerPrefs.SetInt(KeySimplifiedText, _simplifiedText ? 1 : 0);
        PlayerPrefs.SetInt(KeyLegibleText, _legibleText ? 1 : 0);
        PlayerPrefs.SetFloat(KeyHeightOffset, _heightOffsetMeters);
        PlayerPrefs.Save();
    }

    /// <summary>Resets accessibility + height to defaults (keeps the selected character).</summary>
    public static void ResetToDefaults()
    {
        EnsureLoaded();
        _highContrast = false;
        _simplifiedText = false;
        _legibleText = false;
        _heightOffsetMeters = 0f;
        Raise(SettingsChange.Contrast | SettingsChange.Text | SettingsChange.Height);
    }

    private static void Raise(SettingsChange change)
    {
        Changed?.Invoke(change);
    }

    // Supports "Enter Play Mode Options" with domain reload disabled.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        _loaded = false;
        Changed = null;
    }
}
