using UnityEngine;

/// <summary>
/// Listens to GameSettings.Character and switches the active playable character between Sukuna and Gojo Satoru,
/// both on scene startup and live whenever the player changes character in the Settings Menu.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-50)]
public class PlayerCharacterSwitcher : MonoBehaviour
{
    [Header("Scene Characters")]
    public GameObject sukunaCharacter;
    public GameObject gojoCharacter;

    [Header("Optional Fallback Prefabs")]
    public GameObject gojoPrefab;

    private Transform _xrOrigin;
    private Pose _startingOriginPose;
    private Pose _startingCharacterPose;

    private void Awake()
    {
        EnsureReferences();
        ApplyCharacter(GameSettings.Character, initialSetup: true);
    }

    private void Start()
    {
        PlayerStats player = PlayerStats.Active;
        if (player == null)
            return;

        _startingCharacterPose = new Pose(player.transform.position, player.transform.rotation);
        var locomotion = player.GetComponent<PlayerLocomotion>();
        _xrOrigin = locomotion != null ? locomotion.xrOriginTransform : null;
        if (_xrOrigin != null)
            _startingOriginPose = new Pose(_xrOrigin.position, _xrOrigin.rotation);
    }

    public void ReturnToStart(PlayerStats player)
    {
        if (_xrOrigin != null)
            _xrOrigin.SetPositionAndRotation(_startingOriginPose.position, _startingOriginPose.rotation);
        player.transform.SetPositionAndRotation(_startingCharacterPose.position, _startingCharacterPose.rotation);
    }

    private void OnEnable()
    {
        GameSettings.Changed += HandleSettingsChanged;
    }

    private void OnDisable()
    {
        GameSettings.Changed -= HandleSettingsChanged;
    }

    private void HandleSettingsChanged(SettingsChange change)
    {
        if ((change & SettingsChange.Character) != 0)
            ApplyCharacter(GameSettings.Character, initialSetup: false);
    }

    private void EnsureReferences()
    {
        if (sukunaCharacter == null)
        {
            var sukunaStats = FindAnyObjectByType<SukunaStats>(FindObjectsInactive.Include);
            if (sukunaStats != null)
                sukunaCharacter = sukunaStats.gameObject;
        }

        if (gojoCharacter == null)
        {
            var satoruGest = FindAnyObjectByType<SatoruGestureRecognizer>(FindObjectsInactive.Include);
            if (satoruGest != null)
                gojoCharacter = satoruGest.gameObject;
        }

        if (gojoCharacter == null && gojoPrefab != null)
        {
            Vector3 pos = sukunaCharacter != null ? sukunaCharacter.transform.position : Vector3.zero;
            Quaternion rot = sukunaCharacter != null ? sukunaCharacter.transform.rotation : Quaternion.identity;
            gojoCharacter = Instantiate(gojoPrefab, pos, rot);
            gojoCharacter.name = "Satoru";
            gojoCharacter.SetActive(false);
        }

        // Copy XR rig references from Sukuna to Gojo if any are unassigned
        if (sukunaCharacter != null && gojoCharacter != null)
        {
            var sukDriver = sukunaCharacter.GetComponent<PlayerBodyTrackingDriver>();
            var gojoDriver = gojoCharacter.GetComponent<PlayerBodyTrackingDriver>();
            if (sukDriver != null && gojoDriver != null)
            {
                if (gojoDriver.ovrBody == null) gojoDriver.ovrBody = sukDriver.ovrBody;
                if (gojoDriver.trackingSpace == null) gojoDriver.trackingSpace = sukDriver.trackingSpace;
                if (gojoDriver.xrCamera == null) gojoDriver.xrCamera = sukDriver.xrCamera;
            }

            var sukGest = sukunaCharacter.GetComponent<PlayerGestureRecognizer>();
            var gojoGest = gojoCharacter.GetComponent<PlayerGestureRecognizer>();
            if (sukGest != null && gojoGest != null && gojoGest.xrCamera == null)
                gojoGest.xrCamera = sukGest.xrCamera;
        }
    }

    public void ApplyCharacter(PlayableCharacter selected, bool initialSetup)
    {
        EnsureReferences();

        GameObject target = selected == PlayableCharacter.Gojo ? gojoCharacter : sukunaCharacter;
        GameObject other = selected == PlayableCharacter.Gojo ? sukunaCharacter : gojoCharacter;

        if (target == null)
            return;

        // Carry over current transform & stats when switching live
        if (!initialSetup && other != null && other.activeSelf)
        {
            target.transform.SetPositionAndRotation(other.transform.position, other.transform.rotation);

            var fromStats = other.GetComponent<PlayerStats>();
            var toStats = target.GetComponent<PlayerStats>();
            if (fromStats != null && toStats != null)
            {
                toStats.health = fromStats.health;
                toStats.cursedEnergy = fromStats.cursedEnergy;
                toStats.Experience = fromStats.Experience;
            }
        }

        if (other != null && other.activeSelf)
            other.SetActive(false);

        if (!target.activeSelf)
            target.SetActive(true);
    }
}
