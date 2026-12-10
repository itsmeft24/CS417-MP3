using System;
using UnityEngine;

namespace JJK.Networking
{
    /// <summary>
    /// Decoupled static event bus bridging gameplay projectiles/launchers with the networking scaffold
    /// so single-player code never hard-depends on an active multiplayer session.
    /// </summary>
    public static class MultiplayerCombatEvents
    {
        public const float AttackDamageAmount = 5f; // Matches 1 Ko-Guy bullet
        public const float CleaveDamageAmount = 2.5f;

        /// <summary>True when a 1v1 multiplayer session is active (Ko-Guys are disabled during multiplayer).</summary>
        public static bool IsMultiplayerActive;

        /// <summary>True whenever either player's Domain Expansion is active (blocks the other player from casting theirs).</summary>
        public static bool IsAnyDomainActive;

        /// <summary>True during the pre-match blackout & 5-second countdown so neither player moves or attacks early.</summary>
        public static bool IsMatchCountdownFrozen;

        /// <summary>True when the local player is stunned inside the opponent's Unlimited Void Domain Expansion.</summary>
        public static bool IsStunnedByUnlimitedVoid;

        /// <summary>True whenever local movement, punching, and techniques must be frozen.</summary>
        public static bool IsInputFrozen => IsMatchCountdownFrozen || IsStunnedByUnlimitedVoid;

        /// <summary>Fired by the local attacker when one of their attacks hits the remote opponent: (technique, damage).</summary>
        public static event Action<RemoteTechniqueKind, float> OnLocalAttackHitRemotePlayer;

        /// <summary>Fired when the local player launches an attack so the remote peer can spawn a visual/force replica.</summary>
        public static event Action<RemoteTechniqueKind, Vector3, Vector3, Vector3> OnLocalAttackSpawned;

        /// <summary>Fired when local Red carves a hole in a static object: (hierarchyPath, rayOrigin, rayDir, holeRadius).</summary>
        public static event Action<string, Vector3, Vector3, float> OnLocalRedCarvedStaticObject;

        /// <summary>Fired when a local Domain Expansion starts.</summary>
        public static event Action OnLocalDomainStarted;

        /// <summary>Fired when a local Domain Expansion spawns its world prefab: (character, rootPos, rootRot).</summary>
        public static event Action<PlayableCharacter, Vector3, Quaternion> OnLocalDomainSpawned;

        /// <summary>Fired when a local Domain Expansion finishes/dispels.</summary>
        public static event Action OnLocalDomainEnded;

        /// <summary>Fired when the local player's health reaches 0 during a PvP match.</summary>
        public static event Action OnLocalPlayerDied;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            IsMultiplayerActive = false;
            IsAnyDomainActive = false;
            IsMatchCountdownFrozen = false;
            IsStunnedByUnlimitedVoid = false;
            OnLocalAttackHitRemotePlayer = null;
            OnLocalAttackSpawned = null;
            OnLocalRedCarvedStaticObject = null;
            OnLocalDomainStarted = null;
            OnLocalDomainSpawned = null;
            OnLocalDomainEnded = null;
            OnLocalPlayerDied = null;
        }

        public static void RaiseLocalAttackHitRemotePlayer(RemoteTechniqueKind technique, float damage = AttackDamageAmount)
            => OnLocalAttackHitRemotePlayer?.Invoke(technique, damage);

        public static void RaiseLocalAttackSpawned(RemoteTechniqueKind technique, Vector3 spawnPos, Vector3 travelDir, Vector3 slashAxis)
            => OnLocalAttackSpawned?.Invoke(technique, spawnPos, travelDir, slashAxis);

        public static void RaiseLocalRedCarvedStaticObject(string hierarchyPath, Vector3 rayOrigin, Vector3 rayDir, float holeRadius)
            => OnLocalRedCarvedStaticObject?.Invoke(hierarchyPath, rayOrigin, rayDir, holeRadius);

        public static void RaiseLocalDomainStarted()
            => OnLocalDomainStarted?.Invoke();

        public static void RaiseLocalDomainSpawned(PlayableCharacter character, Vector3 rootPos, Quaternion rootRot)
            => OnLocalDomainSpawned?.Invoke(character, rootPos, rootRot);

        public static void RaiseLocalDomainEnded()
            => OnLocalDomainEnded?.Invoke();

        public static void RaiseLocalPlayerDied()
            => OnLocalPlayerDied?.Invoke();
    }
}
