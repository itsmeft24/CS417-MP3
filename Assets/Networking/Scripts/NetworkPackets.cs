using System;
using System.IO;
using UnityEngine;

namespace JJK.Networking
{
    public enum NetworkMessageType : byte
    {
        PoseSnapshot = 1,
        TechniqueEvent = 2,
        DamageEvent = 3,
        DomainCastEvent = 4,
        AttackSpawnEvent = 5,
        BuildingSliceEvent = 6,
        BuildingHoleEvent = 7,
        PlayerHitEvent = 8,
        DomainEndedEvent = 9,
        PlayerDiedEvent = 10,
        ClockSyncPing = 11,
        ClockSyncPong = 12,
        MatchStartSchedule = 13,
        UdpEndpointHello = 14,
        MatchRematchVote = 15,
        MatchQuitToLobby = 16,
        DomainSpawnEvent = 17
    }

    public enum RemoteTechniqueKind : byte
    {
        None = 0,
        Dismantle = 1,
        Cleave = 2,
        Blue = 3,
        Red = 4,
        MalevolentShrine = 5,
        UnlimitedVoid = 6
    }

    /// <summary>
    /// Canonical list of synchronized upper-body & finger bone names shared across Byking character rigs
    /// (Sukuna SK_CP_020_10 and Satoru SK_CP_050_00).
    /// </summary>
    public static class SyncedBoneLayout
    {
        public static readonly string[] BoneNames =
        {
            // Shoulders, Arms, Elbows, Wrists (8)
            "L_collar", "L_arm", "L_elbow", "L_hand",
            "R_collar", "R_arm", "R_elbow", "R_hand",

            // Left fingers (15)
            "L_thumbfinger_A", "L_thumbfinger_B", "L_thumbfinger_C",
            "L_indexfinger_A", "L_indexfinger_B", "L_indexfinger_C",
            "L_middlefinger_A", "L_middlefinger_B", "L_middlefinger_C",
            "L_ringfinger_A", "L_ringfinger_B", "L_ringfinger_C",
            "L_littlefinger_A", "L_littlefinger_B", "L_littlefinger_C",

            // Right fingers (15)
            "R_thumbfinger_A", "R_thumbfinger_B", "R_thumbfinger_C",
            "R_indexfinger_A", "R_indexfinger_B", "R_indexfinger_C",
            "R_middlefinger_A", "R_middlefinger_B", "R_middlefinger_C",
            "R_ringfinger_A", "R_ringfinger_B", "R_ringfinger_C",
            "R_littlefinger_A", "R_littlefinger_B", "R_littlefinger_C"
        };

        public const int BoneCount = 38;
    }

    /// <summary>
    /// Unreliable high-frequency state packet synchronizing a player's world position, HMD yaw,
    /// locomotion state (Idle vs Walk), and exact shoulder/elbow/wrist/finger local rotations.
    /// </summary>
    public struct PlayerPoseSnapshot
    {
        public PlayableCharacter Character;
        public Vector3 RootPosition;
        public float HeadYawDegrees;
        public bool IsWalking;
        public Quaternion[] UpperBodyRotations; // Length == SyncedBoneLayout.BoneCount

        public static PlayerPoseSnapshot CreateAllocated()
        {
            var s = new PlayerPoseSnapshot
            {
                UpperBodyRotations = new Quaternion[SyncedBoneLayout.BoneCount]
            };
            for (int i = 0; i < s.UpperBodyRotations.Length; i++)
                s.UpperBodyRotations[i] = Quaternion.identity;
            return s;
        }

        public void Write(BinaryWriter w)
        {
            w.Write((byte)NetworkMessageType.PoseSnapshot);
            w.Write((byte)Character);
            WriteVector3(w, RootPosition);
            w.Write(HeadYawDegrees);
            w.Write(IsWalking);

            int count = UpperBodyRotations != null ? Math.Min(UpperBodyRotations.Length, SyncedBoneLayout.BoneCount) : 0;
            w.Write((byte)count);
            for (int i = 0; i < count; i++)
            {
                Quaternion q = UpperBodyRotations[i];
                w.Write(q.x);
                w.Write(q.y);
                w.Write(q.z);
                w.Write(q.w);
            }
        }

        public void ReadBody(BinaryReader r)
        {
            Character = (PlayableCharacter)r.ReadByte();
            RootPosition = ReadVector3(r);
            HeadYawDegrees = r.ReadSingle();
            IsWalking = r.ReadBoolean();

            int count = r.ReadByte();
            if (UpperBodyRotations == null || UpperBodyRotations.Length != SyncedBoneLayout.BoneCount)
                UpperBodyRotations = new Quaternion[SyncedBoneLayout.BoneCount];

            for (int i = 0; i < count; i++)
            {
                Quaternion q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                if (i < UpperBodyRotations.Length)
                    UpperBodyRotations[i] = q;
            }
        }

        internal static void WriteVector3(BinaryWriter w, Vector3 v)
        {
            w.Write(v.x);
            w.Write(v.y);
            w.Write(v.z);
        }

        internal static Vector3 ReadVector3(BinaryReader r)
        {
            return new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        }
    }

    /// <summary>
    /// Reliable low-frequency gameplay event packet (technique facial trigger, damage taken,
    /// domain cast/ended, player hit, player died).
    /// </summary>
    public struct PlayerCombatEvent
    {
        public NetworkMessageType Type;
        public PlayableCharacter Character;
        public RemoteTechniqueKind Technique;
        public float Value;

        public void Write(BinaryWriter w)
        {
            w.Write((byte)Type);
            w.Write((byte)Character);
            w.Write((byte)Technique);
            w.Write(Value);
        }

        public void ReadBody(NetworkMessageType type, BinaryReader r)
        {
            Type = type;
            Character = (PlayableCharacter)r.ReadByte();
            Technique = (RemoteTechniqueKind)r.ReadByte();
            Value = r.ReadSingle();
        }
    }

    /// <summary>
    /// Reliable attacker-authoritative attack launch packet so the opponent sees Dismantle, Cleave,
    /// Blue, and Red projectiles immediately and experiences Blue/Red attractive & repulsive fields.
    /// </summary>
    public struct AttackSpawnEvent
    {
        public PlayableCharacter Caster;
        public RemoteTechniqueKind Technique;
        public Vector3 SpawnPosition;
        public Vector3 TravelDirection;
        public Vector3 SlashAxis;

        public void Write(BinaryWriter w)
        {
            w.Write((byte)NetworkMessageType.AttackSpawnEvent);
            w.Write((byte)Caster);
            w.Write((byte)Technique);
            PlayerPoseSnapshot.WriteVector3(w, SpawnPosition);
            PlayerPoseSnapshot.WriteVector3(w, TravelDirection);
            PlayerPoseSnapshot.WriteVector3(w, SlashAxis);
        }

        public void ReadBody(BinaryReader r)
        {
            Caster = (PlayableCharacter)r.ReadByte();
            Technique = (RemoteTechniqueKind)r.ReadByte();
            SpawnPosition = PlayerPoseSnapshot.ReadVector3(r);
            TravelDirection = PlayerPoseSnapshot.ReadVector3(r);
            SlashAxis = PlayerPoseSnapshot.ReadVector3(r);
        }
    }

    /// <summary>
    /// Reliable attacker-authoritative building slice event (single Dismantle or multi-plane Cleave grid).
    /// Carries an explicit DeterministicSeed so both machines resolve identical heavy debris trajectories.
    /// </summary>
    public struct BuildingSliceEvent
    {
        public string BuildingStableId;
        public int SlashId;
        public int DeterministicSeed;
        public Vector3[] CutPoints;
        public Vector3[] CutNormals;

        public void Write(BinaryWriter w)
        {
            w.Write((byte)NetworkMessageType.BuildingSliceEvent);
            w.Write(BuildingStableId ?? string.Empty);
            w.Write(SlashId);
            w.Write(DeterministicSeed);

            int count = CutPoints != null && CutNormals != null ? Math.Min(CutPoints.Length, CutNormals.Length) : 0;
            w.Write((byte)count);
            for (int i = 0; i < count; i++)
            {
                PlayerPoseSnapshot.WriteVector3(w, CutPoints[i]);
                PlayerPoseSnapshot.WriteVector3(w, CutNormals[i]);
            }
        }

        public void ReadBody(BinaryReader r)
        {
            BuildingStableId = r.ReadString();
            SlashId = r.ReadInt32();
            DeterministicSeed = r.ReadInt32();

            int count = r.ReadByte();
            CutPoints = new Vector3[count];
            CutNormals = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                CutPoints[i] = PlayerPoseSnapshot.ReadVector3(r);
                CutNormals[i] = PlayerPoseSnapshot.ReadVector3(r);
            }
        }
    }

    /// <summary>
    /// Reliable attacker-authoritative Red hole-carving event.
    /// MeshHoleCarver is 100% deterministic from (TargetPath, RayOrigin, RayDirection, HoleRadius).
    /// </summary>
    public struct BuildingHoleEvent
    {
        public string TargetHierarchyPath;
        public Vector3 RayOrigin;
        public Vector3 RayDirection;
        public float HoleRadius;

        public void Write(BinaryWriter w)
        {
            w.Write((byte)NetworkMessageType.BuildingHoleEvent);
            w.Write(TargetHierarchyPath ?? string.Empty);
            PlayerPoseSnapshot.WriteVector3(w, RayOrigin);
            PlayerPoseSnapshot.WriteVector3(w, RayDirection);
            w.Write(HoleRadius);
        }

        public void ReadBody(BinaryReader r)
        {
            TargetHierarchyPath = r.ReadString();
            RayOrigin = PlayerPoseSnapshot.ReadVector3(r);
            RayDirection = PlayerPoseSnapshot.ReadVector3(r);
            HoleRadius = r.ReadSingle();
        }
    }

    /// <summary>NTP-style clock sync ping sent by client to host.</summary>
    public struct ClockSyncPingPacket
    {
        public byte SampleIndex;
        public long ClientSendUtcTicks;

        public void Write(BinaryWriter w)
        {
            w.Write((byte)NetworkMessageType.ClockSyncPing);
            w.Write(SampleIndex);
            w.Write(ClientSendUtcTicks);
        }

        public void ReadBody(BinaryReader r)
        {
            SampleIndex = r.ReadByte();
            ClientSendUtcTicks = r.ReadInt64();
        }
    }

    /// <summary>NTP-style clock sync pong returned by host to client.</summary>
    public struct ClockSyncPongPacket
    {
        public byte SampleIndex;
        public long ClientSendUtcTicks;
        public long HostUtcTicks;

        public void Write(BinaryWriter w)
        {
            w.Write((byte)NetworkMessageType.ClockSyncPong);
            w.Write(SampleIndex);
            w.Write(ClientSendUtcTicks);
            w.Write(HostUtcTicks);
        }

        public void ReadBody(BinaryReader r)
        {
            SampleIndex = r.ReadByte();
            ClientSendUtcTicks = r.ReadInt64();
            HostUtcTicks = r.ReadInt64();
        }
    }

    /// <summary>
    /// Sent once both peers synchronize clocks: carries the agreed host UTC timestamp
    /// when the 5-second countdown begins and its duration.
    /// </summary>
    public struct MatchStartSchedulePacket
    {
        public long CountdownStartHostUtcTicks;
        public float CountdownDurationSeconds;

        public void Write(BinaryWriter w)
        {
            w.Write((byte)NetworkMessageType.MatchStartSchedule);
            w.Write(CountdownStartHostUtcTicks);
            w.Write(CountdownDurationSeconds);
        }

        public void ReadBody(BinaryReader r)
        {
            CountdownStartHostUtcTicks = r.ReadInt64();
            CountdownDurationSeconds = r.ReadSingle();
        }
    }

    /// <summary>
    /// Reliable Domain Expansion world spawn packet so the opponent sees Malevolent Shrine
    /// or Unlimited Void at the exact world position & orientation.
    /// </summary>
    public struct DomainSpawnPacket
    {
        public PlayableCharacter Caster;
        public Vector3 RootPosition;
        public Quaternion RootRotation;

        public void Write(BinaryWriter w)
        {
            w.Write((byte)NetworkMessageType.DomainSpawnEvent);
            w.Write((byte)Caster);
            PlayerPoseSnapshot.WriteVector3(w, RootPosition);
            w.Write(RootRotation.x);
            w.Write(RootRotation.y);
            w.Write(RootRotation.z);
            w.Write(RootRotation.w);
        }

        public void ReadBody(BinaryReader r)
        {
            Caster = (PlayableCharacter)r.ReadByte();
            RootPosition = PlayerPoseSnapshot.ReadVector3(r);
            RootRotation = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        }
    }
}
