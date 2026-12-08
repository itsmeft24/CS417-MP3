using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Spawns Ko-Guy enemies randomly around the Shibuya Crossing, keeping at most maxAlive (4) active at once.
/// </summary>
public class KoGuySpawner : MonoBehaviour
{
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

    private void Start()
    {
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

        if (_alive.Count >= maxAlive || koGuyPrefab == null)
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
        float angle = Random.Range(0f, Mathf.PI * 2f);
        float radius = Random.Range(minSpawnRadiusMeters, maxSpawnRadiusMeters) * worldScale;
        Vector3 spawnPos = new Vector3(
            center.x + Mathf.Cos(angle) * radius,
            center.y,
            center.z + Mathf.Sin(angle) * radius
        );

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
