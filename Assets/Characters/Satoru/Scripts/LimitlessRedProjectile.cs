using System.Collections.Generic;
using UnityEngine;
using JJK.Networking;

/// <summary>
/// Gojo Satoru's Cursed Technique Reversal: Red.
/// Travels forward at constant high speed until far away from the player:
///  - Continuously pushes nearby alive Ko-Guys and building debris radially away, while moving fast
///    enough that a dead-on shot cannot be outpaced by repulsion.
///  - Direct contact with an alive Ko-Guy immediately explodes him.
///  - Colliding with static objects (buildings, walls, props) punches a clean cylindrical hole
///    straight through the mesh without creating any debris.
/// </summary>
public class LimitlessRedProjectile : MonoBehaviour
{
    private Vector3 _travelDirection;
    private float _speed;
    private float _orbRadius;
    private float _startVisualRadius;
    private float _expandTimer;
    private float _expandDuration = 0.14f;
    private float _holeRadius;
    private float _repulsionRadius;
    private float _repulsionAcceleration;
    private float _maxDistance;
    private float _distanceTraveled;
    private bool _initialized;
    private bool _isRemoteReplica;
    private bool _hitRemotePlayer;

    private readonly HashSet<GameObject> _carvedMeshIds = new HashSet<GameObject>();
    private readonly RaycastHit[] _hitBuffer = new RaycastHit[32];

    public void Initialize(
        Vector3 startPosition,
        Vector3 travelDirection,
        float speed,
        float orbRadius,
        float holeRadius,
        float repulsionRadius,
        float repulsionAcceleration,
        float maxDistance,
        float startVisualRadius = -1f,
        bool isRemoteReplica = false)
    {
        _isRemoteReplica = isRemoteReplica;
        _hitRemotePlayer = false;
        transform.position = startPosition;
        _orbRadius = orbRadius;
        _startVisualRadius = startVisualRadius > 0f ? Mathf.Min(startVisualRadius, orbRadius) : orbRadius * 0.16f;
        _expandTimer = 0f;
        transform.localScale = Vector3.one * (_startVisualRadius * 2f);

        _travelDirection = travelDirection.normalized;
        _speed = speed;
        _orbRadius = orbRadius;
        _holeRadius = holeRadius;
        _repulsionRadius = repulsionRadius;
        _repulsionAcceleration = repulsionAcceleration;
        _maxDistance = maxDistance;
        _distanceTraveled = 0f;
        _initialized = true;
    }

    private void Update()
    {
        if (!_initialized)
            return;

        float dt = Time.deltaTime;
        if (dt <= 0.00001f)
            return;

        if (_expandTimer < _expandDuration)
        {
            _expandTimer += dt;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(_expandTimer / _expandDuration));
            float curR = Mathf.Lerp(_startVisualRadius, _orbRadius, t);
            transform.localScale = Vector3.one * (curR * 2f);
        }

        Vector3 prevPos = transform.position;
        float step = _speed * dt;
        Vector3 nextPos = prevPos + _travelDirection * step;
        transform.position = nextPos;
        _distanceTraveled += step;

        // 1. Direct contact hits (Ko-Guys in single-player, or remote opponent in multiplayer — attacker-authoritative)
        if (!_isRemoteReplica)
        {
            if (!MultiplayerCombatEvents.IsMultiplayerActive)
                CheckKoGuyDirectHits(prevPos, step);
            else
                CheckRemotePlayerDirectHit(prevPos, step);
        }

        // 2. Apply repulsive blast to nearby targets & building debris (remote replica pushes local opponent)
        ApplyRepulsion(dt);

        // 3. Attacker punches clean debris-free holes and broadcasts them reliably to the opponent
        if (!_isRemoteReplica)
            CheckStaticObjectHoleCarving(prevPos, step);

        if (_distanceTraveled >= _maxDistance)
            Destroy(gameObject);
    }

    private void CheckRemotePlayerDirectHit(Vector3 prevPos, float step)
    {
        if (_hitRemotePlayer)
            return;

        RemotePlayerAvatarController remote = RemotePlayerAvatarController.ActiveRemote;
        if (remote == null)
            return;

        float contactR = _orbRadius + remote.WorldHitRadius;
        Vector3 toRemote = remote.WorldCenter - prevPos;
        float proj = Mathf.Clamp(Vector3.Dot(toRemote, _travelDirection), 0f, step);
        Vector3 closest = prevPos + _travelDirection * proj;

        if ((remote.WorldCenter - closest).sqrMagnitude <= contactR * contactR)
        {
            _hitRemotePlayer = true;
            MultiplayerCombatEvents.RaiseLocalAttackHitRemotePlayer(RemoteTechniqueKind.Red);
        }
    }

    private void CheckKoGuyDirectHits(Vector3 prevPos, float step)
    {
        var enemies = KoGuyController.ActiveEnemies;
        for (int i = enemies.Count - 1; i >= 0; i--)
        {
            KoGuyController enemy = enemies[i];
            if (enemy == null || !enemy.IsAlive)
                continue;

            float contactR = _orbRadius + enemy.WorldHitRadius;
            Vector3 toEnemy = enemy.WorldCenter - prevPos;
            float proj = Mathf.Clamp(Vector3.Dot(toEnemy, _travelDirection), 0f, step);
            Vector3 closest = prevPos + _travelDirection * proj;

            if ((enemy.WorldCenter - closest).sqrMagnitude <= contactR * contactR)
                enemy.ExplodeFromRedImpact(closest);
        }
    }

    private void ApplyRepulsion(float dt)
    {
        Vector3 center = transform.position;
        float rSq = _repulsionRadius * _repulsionRadius;

        // 1. Push alive Ko-Guys in single-player, or push local player if this is an opponent's Red
        if (!MultiplayerCombatEvents.IsMultiplayerActive)
        {
            var enemies = KoGuyController.ActiveEnemies;
            for (int i = 0; i < enemies.Count; i++)
            {
                KoGuyController enemy = enemies[i];
                if (enemy == null || !enemy.IsAlive)
                    continue;

                Vector3 delta = enemy.WorldCenter - center;
                float distSq = delta.sqrMagnitude;
                if (distSq > rSq || distSq < 1e-6f)
                    continue;

                float dist = Mathf.Sqrt(distSq);
                float falloff = 1f - (dist / _repulsionRadius);
                Vector3 dir = delta / dist;
                Vector3 accel = (dir + Vector3.up * 0.25f).normalized * (_repulsionAcceleration * (0.35f + 0.65f * falloff));
                enemy.ApplyExternalAcceleration(accel, dt);
            }
        }
        else if (_isRemoteReplica && PlayerLocomotion.Active != null)
        {
            PlayerLocomotion localMove = PlayerLocomotion.Active;
            Vector3 delta = localMove.WorldCenter - center;
            float distSq = delta.sqrMagnitude;
            if (distSq <= rSq && distSq >= 1e-6f)
            {
                float dist = Mathf.Sqrt(distSq);
                float falloff = 1f - (dist / _repulsionRadius);
                Vector3 dir = delta / dist;
                Vector3 accel = dir * (_repulsionAcceleration * (0.35f + 0.65f * falloff));
                localMove.ApplyExternalAcceleration(accel, dt);
            }
        }

        // 2. Push building debris chunks away radially
        var chunks = HeavySlicedChunk.ActiveChunks;
        for (int i = 0; i < chunks.Count; i++)
        {
            HeavySlicedChunk chunk = chunks[i];
            if (chunk == null)
                continue;

            Vector3 delta = chunk.WorldCenter - center;
            float distSq = delta.sqrMagnitude;
            if (distSq > rSq || distSq < 1e-6f)
                continue;

            float dist = Mathf.Sqrt(distSq);
            float falloff = 1f - (dist / _repulsionRadius);
            Vector3 dir = delta / dist;
            Vector3 accel = (dir + Vector3.up * 0.30f).normalized * (_repulsionAcceleration * (0.35f + 0.65f * falloff));
            chunk.ApplyExternalAcceleration(accel, dt);
        }
    }

    private void CheckStaticObjectHoleCarving(Vector3 prevPos, float step)
    {
        // A. Physics SphereCast catches buildings, walls, lamp posts, street lights, and props with colliders
        int hitCount = Physics.SphereCastNonAlloc(prevPos, _holeRadius, _travelDirection, _hitBuffer, step, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < hitCount; i++)
        {
            Collider col = _hitBuffer[i].collider;
            if (col == null)
                continue;

            TryCarveObject(col.gameObject, prevPos);
        }

        // B. Also check registered ShibuyaSliceableBuildings directly in case a building's collider was modified
        var buildings = ShibuyaSliceableBuilding.ActiveBuildings;
        for (int i = buildings.Count - 1; i >= 0; i--)
        {
            ShibuyaSliceableBuilding bldg = buildings[i];
            if (bldg == null)
                continue;

            Bounds b = bldg.WorldBounds;
            Vector3 toCenter = b.center - prevPos;
            float extAlong = Mathf.Abs(_travelDirection.x) * b.extents.x
                           + Mathf.Abs(_travelDirection.y) * b.extents.y
                           + Mathf.Abs(_travelDirection.z) * b.extents.z;

            float along = Vector3.Dot(toCenter, _travelDirection);
            if (along < -extAlong - _holeRadius || along > step + extAlong + _holeRadius)
                continue;

            Vector3 closest = prevPos + _travelDirection * Mathf.Clamp(along, 0f, step);
            Vector3 clampedOnBounds = b.ClosestPoint(closest);
            if ((clampedOnBounds - closest).sqrMagnitude <= _holeRadius * _holeRadius)
                TryCarveObject(bldg.gameObject, prevPos);
        }
    }

    private void TryCarveObject(GameObject target, Vector3 rayOrigin)
    {
        if (target == null)
            return;

        GameObject id = target; // track the object itself (GetInstanceID is removed in Unity 6.5)
        if (_carvedMeshIds.Contains(id))
            return;

        // Never carve players, enemies, or debris chunks (Red pushes debris, carves static objects)
        if (target.GetComponentInParent<PlayerBodyTrackingDriver>() != null ||
            target.GetComponentInParent<KoGuyController>() != null ||
            target.GetComponent<HeavySlicedChunk>() != null ||
            target.GetComponent<KoGuyDebrisPiece>() != null)
        {
            return;
        }

        MeshFilter mf = target.GetComponent<MeshFilter>();
        if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable)
            return;

        _carvedMeshIds.Add(id);

        MeshHoleCarver.CarveResult carved = MeshHoleCarver.CarveTunnel(
            mf.sharedMesh,
            target.transform,
            rayOrigin,
            _travelDirection,
            _holeRadius);

        if (!carved.WasModified)
            return;

        string targetPath = ShibuyaSliceableBuilding.ComputeHierarchyPath(target.transform);
        MultiplayerCombatEvents.RaiseLocalRedCarvedStaticObject(targetPath, rayOrigin, _travelDirection, _holeRadius);

        if (carved.WasCompletelyVaporized)
        {
            Destroy(target);
            return;
        }

        mf.sharedMesh = carved.CarvedMesh;
    }

    /// <summary>
    /// Deterministically replays a remote opponent's Red hole carve on the matching static object.
    /// </summary>
    public static void ApplyRemoteHoleCarve(string targetHierarchyPath, Vector3 rayOrigin, Vector3 rayDir, float holeRadius)
    {
        if (string.IsNullOrEmpty(targetHierarchyPath))
            return;

        GameObject target = GameObject.Find(targetHierarchyPath);
        if (target == null)
        {
            ShibuyaSliceableBuilding bldg = ShibuyaSliceableBuilding.FindByStableId(targetHierarchyPath);
            if (bldg != null) target = bldg.gameObject;
        }
        if (target == null)
            return;

        MeshFilter mf = target.GetComponent<MeshFilter>();
        if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable)
            return;

        MeshHoleCarver.CarveResult carved = MeshHoleCarver.CarveTunnel(mf.sharedMesh, target.transform, rayOrigin, rayDir, holeRadius);
        if (!carved.WasModified)
            return;

        if (carved.WasCompletelyVaporized)
        {
            Destroy(target);
            return;
        }

        mf.sharedMesh = carved.CarvedMesh;
    }
}
