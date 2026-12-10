using UnityEngine;
using JJK.Networking;

/// <summary>
/// Gojo Satoru's Cursed Technique Lapse: Blue.
/// Fires forward at high speed, decelerates smoothly to zero and settles, then generates an
/// attractive singularity force for 5 seconds that pulls in building debris and alive Ko-Guys
/// (explicitly ignoring dead Ko-Guy debris pieces) so they cluster around the outside of the orb
/// without obscuring Blue itself.
/// </summary>
public class LimitlessBlueProjectile : MonoBehaviour
{
    private Vector3 _travelDirection;
    private float _speed;
    private float _deceleration;
    private float _orbRadius;
    private float _startVisualRadius;
    private float _expandTimer;
    private float _expandDuration = 0.18f;
    private float _attractionRadius;
    private float _pullAcceleration;
    private float _shellDampRate;
    private float _settledDuration;
    private float _settledTimer;
    private bool _isSettled;
    private bool _initialized;
    private bool _isRemoteReplica;

    public void Initialize(
        Vector3 startPosition,
        Vector3 travelDirection,
        float initialSpeed,
        float deceleration,
        float orbRadius,
        float attractionRadius,
        float pullAcceleration,
        float shellDampRate,
        float settledDuration,
        float startVisualRadius = -1f,
        bool isRemoteReplica = false)
    {
        _isRemoteReplica = isRemoteReplica;
        transform.position = startPosition;
        _orbRadius = orbRadius;
        _startVisualRadius = startVisualRadius > 0f ? Mathf.Min(startVisualRadius, orbRadius) : orbRadius * 0.16f;
        _expandTimer = 0f;
        transform.localScale = Vector3.one * (_startVisualRadius * 2f);

        _travelDirection = travelDirection.normalized;
        _speed = initialSpeed;
        _deceleration = Mathf.Max(0.01f, deceleration);
        _attractionRadius = attractionRadius;
        _pullAcceleration = pullAcceleration;
        _shellDampRate = shellDampRate;
        _settledDuration = settledDuration;
        _settledTimer = 0f;
        _isSettled = false;
        _initialized = true;
    }

    private void Update()
    {
        if (!_initialized)
            return;

        float dt = Time.deltaTime;
        if (dt <= 0.00001f)
            return;

        // Smoothly grow from compact fingertip birth size to full orb size as it leaves the finger
        if (_expandTimer < _expandDuration)
        {
            _expandTimer += dt;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(_expandTimer / _expandDuration));
            float curR = Mathf.Lerp(_startVisualRadius, _orbRadius, t);
            transform.localScale = Vector3.one * (curR * 2f);
        }

        if (!_isSettled)
        {
            transform.position += _travelDirection * (_speed * dt);
            _speed = Mathf.MoveTowards(_speed, 0f, _deceleration * dt);
            if (_speed <= 0.001f)
            {
                _speed = 0f;
                _isSettled = true;
                _settledTimer = 0f;
            }
            return;
        }

        // Settled: attract alive Ko-Guys and building debris toward the outside shell of Blue
        ApplyAttraction(dt);

        _settledTimer += dt;
        if (_settledTimer >= _settledDuration)
            Destroy(gameObject);
    }

    private void ApplyAttraction(float dt)
    {
        Vector3 center = transform.position;
        float rSq = _attractionRadius * _attractionRadius;

        // 1. Alive Ko-Guys only in single-player (Ko-Guys do not exist in multiplayer)
        if (!MultiplayerCombatEvents.IsMultiplayerActive)
        {
            var enemies = KoGuyController.ActiveEnemies;
            for (int i = 0; i < enemies.Count; i++)
            {
                KoGuyController enemy = enemies[i];
                if (enemy == null || !enemy.IsAlive)
                    continue;

                float distSq = (enemy.WorldCenter - center).sqrMagnitude;
                if (distSq > rSq)
                    continue;

                // Keep enemies outside the orb so they don't obscure Blue itself
                float shellRadius = _orbRadius * 1.45f + enemy.WorldHitRadius * 0.95f;
                enemy.PullTowardOrbShell(center, shellRadius, _pullAcceleration, _shellDampRate, dt);
            }
        }
        else if (_isRemoteReplica && PlayerLocomotion.Active != null)
        {
            // Remote opponent's Blue pulls the local player toward its outer shell
            PlayerLocomotion localMove = PlayerLocomotion.Active;
            float distSq = (localMove.WorldCenter - center).sqrMagnitude;
            if (distSq <= rSq)
            {
                float shellRadius = _orbRadius * 1.45f + localMove.WorldHitRadius;
                localMove.PullTowardOrbShell(center, shellRadius, _pullAcceleration * 0.7f, _shellDampRate, dt);
            }
        }

        // 2. Building debris chunks
        var chunks = HeavySlicedChunk.ActiveChunks;
        for (int i = 0; i < chunks.Count; i++)
        {
            HeavySlicedChunk chunk = chunks[i];
            if (chunk == null)
                continue;

            float distSq = (chunk.WorldCenter - center).sqrMagnitude;
            if (distSq > rSq)
                continue;

            float clampedChunkR = Mathf.Min(chunk.WorldRadius, _orbRadius * 3.5f);
            float shellRadius = _orbRadius * 1.55f + clampedChunkR * 0.65f;
            chunk.PullTowardOrbShell(center, shellRadius, _pullAcceleration * 0.85f, _shellDampRate, dt);
        }
    }
}
