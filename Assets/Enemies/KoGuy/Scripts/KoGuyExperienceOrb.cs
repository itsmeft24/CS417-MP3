using UnityEngine;

public class KoGuyExperienceOrb : MonoBehaviour
{
    private const float DiameterMeters = 0.22f;
    private const float PickupRadiusMeters = 0.6f;
    private const float PickupHeightMeters = 1.25f;

    private Vector3 _groundPosition;
    private float _worldScale;

    public static void Spawn(Vector3 groundPosition, float worldScale)
    {
        // The timed race is over: no new EXP can be earned.
        if (KoGuySpawner.SpawningHalted)
            return;

        GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere.name = "Ko-Guy EXP Orb";
        sphere.GetComponent<SphereCollider>().enabled = false;
        sphere.transform.localScale = Vector3.one * (DiameterMeters * worldScale);
        sphere.transform.position = groundPosition + Vector3.up * (0.3f * worldScale);

        var properties = new MaterialPropertyBlock();
        var green = new Color(0.25f, 1f, 0.12f);
        properties.SetColor("_BaseColor", green);
        properties.SetColor("_Color", green);
        sphere.GetComponent<Renderer>().SetPropertyBlock(properties);

        var orb = sphere.AddComponent<KoGuyExperienceOrb>();
        orb._groundPosition = groundPosition;
        orb._worldScale = worldScale;
    }

    private void Update()
    {
        float height = (0.3f + 0.06f * Mathf.Sin(Time.time * 5f)) * _worldScale;
        transform.position = _groundPosition + Vector3.up * height;

        PlayerStats player = PlayerStats.Active;
        if (player == null || player.health <= 0f)
            return;

        Vector3 offset = player.transform.position - _groundPosition;
        float radius = PickupRadiusMeters * _worldScale;
        if (Mathf.Abs(offset.y) > PickupHeightMeters * _worldScale ||
            offset.x * offset.x + offset.z * offset.z > radius * radius)
            return;

        player.CollectExperienceOrb();
        gameObject.SetActive(false);
        Destroy(gameObject);
    }
}
