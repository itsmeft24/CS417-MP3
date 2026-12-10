using UnityEngine;
using UnityEngine.Rendering;

public class KoGuyExperienceOrb : MonoBehaviour
{
    private const float DiameterMeters = 0.36f;
    private const float HoverHeightMeters = 0.72f;
    private const float MagnetRadiusMeters = 3.5f;
    private const float MagnetSpeedMetersPerSec = 9.0f;
    private const float PickupRadiusMeters = 1.45f;
    private const float PickupHeightMeters = 3.5f;

    private static Material _sharedOrbMat;

    private Vector3 _groundPosition;
    private float _worldScale;
    private float _bobPhase;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        _sharedOrbMat = null;
    }

    private static Material GetOrbMaterial()
    {
        if (_sharedOrbMat != null)
            return _sharedOrbMat;

        Shader sh = Shader.Find("Universal Render Pipeline/Unlit")
                    ?? Shader.Find("Unlit/Color")
                    ?? Shader.Find("Sprites/Default");
        _sharedOrbMat = new Material(sh) { name = "M_KoGuy_ExpOrb_Runtime" };
        Color glowGreen = new Color(0.32f, 1.0f, 0.22f, 1f) * 2.2f;
        glowGreen.a = 1f;
        if (_sharedOrbMat.HasProperty("_BaseColor")) _sharedOrbMat.SetColor("_BaseColor", glowGreen);
        if (_sharedOrbMat.HasProperty("_Color")) _sharedOrbMat.SetColor("_Color", glowGreen);
        return _sharedOrbMat;
    }

    public static void Spawn(Vector3 groundPosition, float worldScale)
    {
        // The timed race is over or we are in multiplayer: no new EXP can be earned.
        if (KoGuySpawner.SpawningHalted || JJK.Networking.MultiplayerModeState.IsNetplayLobbyOrMatch)
            return;

        float safeScale = Mathf.Max(0.01f, worldScale);

        GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere.name = "Ko-Guy EXP Orb";
        var col = sphere.GetComponent<SphereCollider>();
        if (col != null)
            Destroy(col);

        sphere.transform.localScale = Vector3.one * (DiameterMeters * safeScale);
        sphere.transform.position = groundPosition + Vector3.up * (HoverHeightMeters * safeScale);

        var mr = sphere.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            mr.sharedMaterial = GetOrbMaterial();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        var orb = sphere.AddComponent<KoGuyExperienceOrb>();
        orb._groundPosition = groundPosition;
        orb._worldScale = safeScale;
        orb._bobPhase = Random.Range(0f, Mathf.PI * 2f);
    }

    private void Update()
    {
        float pulse = 1f + 0.12f * Mathf.Sin(Time.time * 6f + _bobPhase);
        transform.localScale = Vector3.one * (DiameterMeters * _worldScale * pulse);

        PlayerStats player = PlayerStats.Active;
        if (player == null || player.health <= 0f)
        {
            float idleHeight = (HoverHeightMeters + 0.08f * Mathf.Sin(Time.time * 5f + _bobPhase)) * _worldScale;
            transform.position = _groundPosition + Vector3.up * idleHeight;
            return;
        }

        // Measure against actual HMD / locomotion center when available so room-scale stepping works cleanly
        Vector3 playerPos = PlayerLocomotion.Active != null
            ? PlayerLocomotion.Active.WorldCenter
            : (Camera.main != null ? Camera.main.transform.position : player.transform.position);

        Vector3 offset = playerPos - _groundPosition;
        float horizSq = offset.x * offset.x + offset.z * offset.z;
        float horizDist = Mathf.Sqrt(horizSq);
        bool withinHeight = Mathf.Abs(offset.y) <= PickupHeightMeters * _worldScale;

        // Smooth magnetic pull when the player approaches
        float magnetRadius = MagnetRadiusMeters * _worldScale;
        if (withinHeight && horizDist <= magnetRadius && horizDist > 0.001f)
        {
            Vector3 horizDir = new Vector3(offset.x / horizDist, 0f, offset.z / horizDist);
            float step = Mathf.Min(horizDist, MagnetSpeedMetersPerSec * _worldScale * Time.deltaTime);
            _groundPosition += horizDir * step;
            offset = playerPos - _groundPosition;
            horizSq = offset.x * offset.x + offset.z * offset.z;
        }

        float height = (HoverHeightMeters + 0.08f * Mathf.Sin(Time.time * 5f + _bobPhase)) * _worldScale;
        transform.position = _groundPosition + Vector3.up * height;

        float pickupRadius = PickupRadiusMeters * _worldScale;
        if (!withinHeight || horizSq > pickupRadius * pickupRadius)
            return;

        player.CollectExperienceOrb();
        gameObject.SetActive(false);
        Destroy(gameObject);
    }
}
