using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Creates the runtime game UI (settings page, VR laser pointer, height adjuster) automatically when a scene
/// loads (including scene reloads such as entering the multiplayer lobby), so nothing has to be added to the
/// scene by hand. Skips creation if a SettingsMenu already exists.
/// </summary>
public static class GameUiBootstrap
{
    private static bool _hooked;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        if (_hooked)
        {
            SceneManager.sceneLoaded -= HandleSceneLoaded;
            _hooked = false;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void RegisterSceneHook()
    {
        if (_hooked) return;
        _hooked = true;
        SceneManager.sceneLoaded += HandleSceneLoaded;
    }

    private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        CreateGameUi();
    }

    private static void CreateGameUi()
    {
        if (Object.FindAnyObjectByType<SettingsMenu>() != null)
            return;

        var go = new GameObject("GameUI");
        go.AddComponent<CharacterHeightAdjuster>();
        go.AddComponent<VrUiPointer>();
        go.AddComponent<SettingsMenu>();
    }
}
