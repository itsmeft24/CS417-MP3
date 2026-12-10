using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Spawns Ko-Guy enemies randomly around the Shibuya Crossing, keeping at most maxAlive (4) active at once.
/// </summary>
public class KoGuySpawner : MonoBehaviour
{
    private const int SpawnPositionAttempts = 16;
    private const float DefeatBreatherSeconds = 6f;
    [Header("Spawner Settings")]
    public GameObject koGuyPrefab;
    public int maxAlive = 4;
    public float respawnDelaySeconds = 1.5f;

    [Header("Shibuya Crossing Spawn Area (Real-World Meters, Auto-Scaled)")]
    public float minSpawnRadiusMeters = 5f;
    public float maxSpawnRadiusMeters = 18f;
    public float worldScale = 100f;

    private readonly List<KoGuyController> _alive = new List<KoGuyController>(4);
    private Transform _sukunaTransform;
    private float _respawnTimer;
    private float _resumeSpawningAt;

    /// <summary>True once the timed race has ended: no more Ko-Guys spawn.</summary>
    public static bool SpawningHalted { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => SpawningHalted = false;

    /// <summary>Ends the hunt for good: removes every Ko-Guy, projectile and uncollected EXP orb and stops spawning.</summary>
    public static void StopSpawningAndClear()
    {
        SpawningHalted = true;
        ClearWaveAfterDefeat();
    }

    public static void ClearWaveAfterDefeat()
    {
        foreach (KoGuySpawner spawner in FindObjectsByType<KoGuySpawner>(FindObjectsSortMode.None))
        {
            spawner._alive.Clear();
            spawner._respawnTimer = 0f;
            spawner._resumeSpawningAt = Time.time + DefeatBreatherSeconds;
        }

        foreach (KoGuyController enemy in FindObjectsByType<KoGuyController>(FindObjectsSortMode.None))
            RemoveFromPlay(enemy);
        foreach (KoGuyProjectile projectile in FindObjectsByType<KoGuyProjectile>(FindObjectsSortMode.None))
            RemoveFromPlay(projectile);
        foreach (KoGuyExperienceOrb orb in FindObjectsByType<KoGuyExperienceOrb>(FindObjectsSortMode.None))
            RemoveFromPlay(orb);
    }

    private static void RemoveFromPlay(Component target)
    {
        target.gameObject.SetActive(false);
        Destroy(target.gameObject);
    }

    private void Awake()
    {
        if (SpawningHalted || JJK.Networking.MultiplayerModeState.IsNetplayLobbyOrMatch)
        {
            gameObject.SetActive(false);
            Destroy(gameObject);
        }
    }

    private void Start()
    {
        if (SpawningHalted || JJK.Networking.MultiplayerModeState.IsNetplayLobbyOrMatch)
        {
            gameObject.SetActive(false);
            Destroy(gameObject);
            return;
        }

        if (PlayerStats.Active != null)
            _sukunaTransform = PlayerStats.Active.transform;
        else
        {
            var playerDriver = FindAnyObjectByType<PlayerBodyTrackingDriver>();
            if (playerDriver != null)
                _sukunaTransform = playerDriver.transform;
        }

        // Spawn initial wave up to maxAlive
        for (int i = 0; i < maxAlive; i++)
            SpawnOne();
    }

    private void Update()
    {
        // Clean up any destroyed references
        for (int i = _alive.Count - 1; i >= 0; i--)
        {
            if (_alive[i] == null)
                _alive.RemoveAt(i);
        }

        if (SpawningHalted || _alive.Count >= maxAlive || koGuyPrefab == null || Time.time < _resumeSpawningAt)
            return;

        _respawnTimer += Time.deltaTime;
        if (_respawnTimer >= respawnDelaySeconds)
        {
            _respawnTimer = 0f;
            SpawnOne();
        }
    }

    private void SpawnOne()
    {
        if (koGuyPrefab == null || _alive.Count >= maxAlive)
            return;

        Vector3 center = transform.position;
        Vector3 spawnPos = center;
        bool foundOpenPosition = false;
        for (int attempt = 0; attempt < SpawnPositionAttempts; attempt++)
        {
            float angle = Random.Range(0f, Mathf.PI * 2f);
            float radius = Random.Range(minSpawnRadiusMeters, maxSpawnRadiusMeters) * worldScale;
            spawnPos = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
            if (KoGuyController.IsPositionClear(spawnPos, worldScale))
            {
                foundOpenPosition = true;
                break;
            }
        }

        if (!foundOpenPosition)
            return;

        Quaternion spawnRot = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
        GameObject go = Instantiate(koGuyPrefab, spawnPos, spawnRot);
        go.name = $"KoGuy_{_alive.Count + 1}";

        KoGuyController ctrl = go.GetComponent<KoGuyController>();
        if (ctrl != null)
        {
            ctrl.ConfigureSpawnArea(center, center.y, worldScale, _sukunaTransform);
            ctrl.OnKilled += HandleKoGuyKilled;
            _alive.Add(ctrl);
        }
    }

    private void HandleKoGuyKilled(KoGuyController killed)
    {
        if (killed != null)
            killed.OnKilled -= HandleKoGuyKilled;
        _alive.Remove(killed);
    }
}
