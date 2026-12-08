using UnityEngine;

/// <summary>
/// Creates the runtime game UI (settings page, VR laser pointer, height adjuster) automatically when a scene
/// loads, so nothing has to be added to the scene by hand. Skips creation if a SettingsMenu already exists
/// (e.g. you placed one in the scene to tweak its Inspector values).
/// </summary>
public static class GameUiBootstrap
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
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
