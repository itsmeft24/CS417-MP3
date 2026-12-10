using UnityEngine;
using UnityEngine.SceneManagement;

namespace JJK.Networking
{
    /// <summary>
    /// Cross-scene state that persists across SceneManager.LoadScene when transitioning
    /// from the single-player exit door into the multiplayer LAN lobby.
    /// </summary>
    public static class MultiplayerModeState
    {
        /// <summary>Set right before reloading the scene when touching the RaceExitDoor.</summary>
        public static bool PendingLobbyReload;

        /// <summary>True once the scene has reloaded into the multiplayer lobby / match flow.</summary>
        public static bool IsNetplaySessionActive;

        /// <summary>True if the local player created (hosted) the current room.</summary>
        public static bool IsHost;

        /// <summary>Current room name created or joined.</summary>
        public static string CurrentRoomName = string.Empty;

        /// <summary>EXP earned in single-player carried over across scene reload into the 1v1 match.</summary>
        public static int CarriedExperience;

        /// <summary>True if we are either pending reload into netplay or currently in the netplay lobby/match.</summary>
        public static bool IsNetplayLobbyOrMatch => PendingLobbyReload || IsNetplaySessionActive;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            PendingLobbyReload = false;
            IsNetplaySessionActive = false;
            IsHost = false;
            CurrentRoomName = string.Empty;
            CarriedExperience = 0;
        }

        /// <summary>
        /// Triggers a clean scene reload into the multiplayer lobby (killing KoGuySpawner on load).
        /// </summary>
        public static void EnterNetplayLobbyAndReloadScene()
        {
            if (PendingLobbyReload)
                return;

            CarriedExperience = PlayerStats.Active != null ? PlayerStats.Active.Experience : 0;
            PendingLobbyReload = true;
            IsNetplaySessionActive = true;
            IsHost = false;
            CurrentRoomName = string.Empty;

            // Ensure timeScale is normal before reloading
            Time.timeScale = 1f;
            AudioListener.pause = false;

            Scene active = SceneManager.GetActiveScene();
            SceneManager.LoadScene(active.buildIndex);
        }
    }
}
