using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace JJK.Networking
{
    /// <summary>
    /// End-to-end 1v1 LAN Lobby & Match Start Coordinator.
    /// Automatically initializes when the scene reloads from touching RaceExitDoor:
    ///  - Destroys KoGuySpawner so no Ko-Guys exist in multiplayer.
    ///  - Opens MultiplayerLobbyMenu (Create Room with VR keyboard + Join 1-player LAN rooms).
    ///  - Wires LanNetworkTransport into LocalMultiplayerSessionScaffold.
    ///  - Synchronizes host/client clocks via NTP-style pings and schedules the synchronized
    ///    fade-to-black + 5-second countdown + Anchor teleport + "FIGHT!" reveal.
    /// </summary>
    [DisallowMultipleComponent]
    public class MultiplayerLobbyManager : MonoBehaviour
    {
        public static MultiplayerLobbyManager Instance { get; private set; }

        private const int ClockSyncSampleCount = 5;
        private const float ClockSyncPingIntervalSeconds = 0.045f;
        private const float ClockSyncFallbackTimeoutSeconds = 0.85f;
        private const float CountdownLeadInSeconds = 1.05f;
        private const float CountdownDurationSeconds = 5.0f;

        private LanLobbyDiscovery _discovery;
        private LanNetworkTransport _transport;
        private LocalMultiplayerSessionScaffold _session;
        private MultiplayerLobbyMenu _menu;
        private MultiplayerMatchIntroController _intro;

        private readonly List<DiscoveredLanRoom> _roomBuffer = new List<DiscoveredLanRoom>(16);
        private float _roomRefreshTimer;

        // Clock sync state
        private bool _syncingClocks;
        private bool _matchScheduled;
        private int _pingsSent;
        private float _pingTimer;
        private float _syncElapsed;
        private long _bestRttTicks = long.MaxValue;
        private long _estimatedClockOffsetTicks; // hostUtc ≈ localUtc + _estimatedClockOffsetTicks

        private static bool _sceneHookRegistered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSceneHook()
        {
            if (_sceneHookRegistered)
            {
                SceneManager.sceneLoaded -= HandleSceneLoaded;
                _sceneHookRegistered = false;
            }
            Instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterSceneHook()
        {
            if (_sceneHookRegistered)
                return;
            _sceneHookRegistered = true;
            SceneManager.sceneLoaded += HandleSceneLoaded;
        }

        private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!MultiplayerModeState.PendingLobbyReload)
                return;

            MultiplayerModeState.PendingLobbyReload = false;
            MultiplayerModeState.IsNetplaySessionActive = true;

            // Kill KoGuySpawner immediately on reload so no Ko-Guys can ever spawn
            KoGuySpawner.StopSpawningAndClear();
            foreach (KoGuySpawner spawner in FindObjectsByType<KoGuySpawner>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (spawner != null)
                {
                    spawner.gameObject.SetActive(false);
                    Destroy(spawner.gameObject);
                }
            }

            if (Instance != null)
                return;

            var go = new GameObject("MultiplayerLobbyManager");
            go.AddComponent<MultiplayerLobbyManager>();
        }

        private void Awake()
        {
            Instance = this;

            _session = FindAnyObjectByType<LocalMultiplayerSessionScaffold>();
            if (_session == null)
                _session = gameObject.AddComponent<LocalMultiplayerSessionScaffold>();
            _session.enableLocalLoopbackMirror = false;

            _menu = GetComponent<MultiplayerLobbyMenu>() ?? gameObject.AddComponent<MultiplayerLobbyMenu>();
            _intro = GetComponent<MultiplayerMatchIntroController>() ?? gameObject.AddComponent<MultiplayerMatchIntroController>();

            _discovery = new LanLobbyDiscovery();
        }

        private void OnEnable()
        {
            if (_menu != null)
            {
                _menu.OnCreateRoomRequested += HandleCreateRoomRequested;
                _menu.OnJoinRoomRequested += HandleJoinRoomRequested;
                _menu.OnDirectJoinIpRequested += HandleDirectJoinIpRequested;
                _menu.OnCancelHostRequested += HandleCancelHostRequested;
            }
            if (_session != null)
                _session.OnControlPacketReceived += HandleControlPacketReceived;
        }

        private void OnDisable()
        {
            if (_menu != null)
            {
                _menu.OnCreateRoomRequested -= HandleCreateRoomRequested;
                _menu.OnJoinRoomRequested -= HandleJoinRoomRequested;
                _menu.OnDirectJoinIpRequested -= HandleDirectJoinIpRequested;
                _menu.OnCancelHostRequested -= HandleCancelHostRequested;
            }
            if (_session != null)
                _session.OnControlPacketReceived -= HandleControlPacketReceived;
        }

        private void Start()
        {
            // Keep player frozen while choosing/hosting a room
            MultiplayerCombatEvents.IsMatchCountdownFrozen = true;
            _discovery.StartListening();
            _menu.Open();
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            CleanupTransport();
            _discovery?.Dispose();
            _discovery = null;
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            _discovery?.Tick(dt);

            if (_menu != null && MultiplayerLobbyMenu.IsOpen)
            {
                _roomRefreshTimer += dt;
                if (_roomRefreshTimer >= 0.35f)
                {
                    _roomRefreshTimer = 0f;
                    _discovery.GetJoinableRooms(_roomBuffer);
                    _menu.SetDiscoveredRooms(_roomBuffer);
                }
            }

            if (_syncingClocks && !_matchScheduled && _transport != null && _transport.IsConnected)
            {
                _syncElapsed += dt;
                if (!MultiplayerModeState.IsHost && _pingsSent < ClockSyncSampleCount)
                {
                    _pingTimer += dt;
                    if (_pingTimer >= ClockSyncPingIntervalSeconds)
                    {
                        _pingTimer = 0f;
                        SendClockSyncPing((byte)_pingsSent);
                        _pingsSent++;
                    }
                }

                // Safety fallback: if host hasn't scheduled after timeout, schedule immediately
                if (MultiplayerModeState.IsHost && _syncElapsed >= ClockSyncFallbackTimeoutSeconds)
                {
                    HostScheduleMatchStart();
                }
            }
        }

        // ------------------------------------------------------------------ Lobby Actions

        private void HandleCreateRoomRequested(string roomName)
        {
            CleanupTransport();

            _transport = new LanNetworkTransport();
            if (!_transport.StartHost())
            {
                _menu.ShowBrowseWithStatus("Failed to host room on LAN. Please try again.");
                CleanupTransport();
                return;
            }

            MultiplayerModeState.IsHost = true;
            MultiplayerModeState.CurrentRoomName = roomName;

            _transport.OnPeerConnected += HandlePeerConnected;
            _transport.OnPeerDisconnected += HandlePeerDisconnected;
            _session.AttachTransport(_transport);

            _discovery.StartBroadcasting(
                roomName,
                _transport.LocalTcpPort,
                _transport.LocalUdpPort,
                GameSettings.Character,
                playerCount: 1);

            _menu.ShowWaitingForOpponent(roomName);
        }

        private void HandleCancelHostRequested()
        {
            _discovery.StopBroadcasting();
            CleanupTransport();
            MultiplayerModeState.IsHost = false;
            MultiplayerModeState.CurrentRoomName = string.Empty;
            _menu.ShowBrowseWithStatus("Room closed.");
        }

        private void HandleJoinRoomRequested(DiscoveredLanRoom room)
        {
            CleanupTransport();

            _transport = new LanNetworkTransport();
            MultiplayerModeState.IsHost = false;
            MultiplayerModeState.CurrentRoomName = room.RoomName;

            _transport.OnPeerConnected += HandlePeerConnected;
            _transport.OnPeerDisconnected += HandlePeerDisconnected;
            _session.AttachTransport(_transport);

            _menu.ShowConnecting($"Connecting to \"{room.RoomName}\" ({room.HostIp})...");

            if (!_transport.ConnectToHost(room.HostIp, room.HostTcpPort, room.HostUdpPort))
            {
                CleanupTransport();
                _menu.ShowBrowseWithStatus($"Could not connect to \"{room.RoomName}\".");
            }
        }

        private void HandleDirectJoinIpRequested(string hostIp)
        {
            HandleJoinRoomRequested(new DiscoveredLanRoom
            {
                RoomName = hostIp,
                HostIp = hostIp,
                HostTcpPort = LanNetworkTransport.DefaultTcpPort,
                HostUdpPort = LanNetworkTransport.DefaultUdpPort,
                PlayerCount = 1
            });
        }

        // ------------------------------------------------------------------ Connection & Clock Sync

        private void HandlePeerConnected()
        {
            if (MultiplayerModeState.IsHost)
            {
                // Mark room as 2/2 and stop broadcasting so it disappears from everyone else's join list
                _discovery.UpdatePlayerCount(2);
                _discovery.StopBroadcasting();
            }

            _syncingClocks = true;
            _matchScheduled = false;
            _pingsSent = 0;
            _pingTimer = ClockSyncPingIntervalSeconds;
            _syncElapsed = 0f;
            _bestRttTicks = long.MaxValue;
            _estimatedClockOffsetTicks = 0;

            _menu.ShowConnecting("Opponent joined! Synchronizing clocks...");
        }

        private void HandlePeerDisconnected()
        {
            _syncingClocks = false;
            _matchScheduled = false;

            if (_menu != null && !MultiplayerLobbyMenu.IsOpen)
            {
                // If disconnected mid-match, nothing drastic — keep session clean
                return;
            }

            CleanupTransport();
            _menu?.ShowBrowseWithStatus("Connection lost. Returned to lobby.");
        }

        private void HandleControlPacketReceived(NetworkMessageType msgType, BinaryReader reader)
        {
            switch (msgType)
            {
                case NetworkMessageType.ClockSyncPing:
                {
                    var ping = new ClockSyncPingPacket();
                    ping.ReadBody(reader);
                    if (MultiplayerModeState.IsHost)
                    {
                        SendClockSyncPong(ping.SampleIndex, ping.ClientSendUtcTicks);
                        // Once the final sample arrives, both sides have synced — schedule start!
                        if (ping.SampleIndex >= ClockSyncSampleCount - 1 && !_matchScheduled)
                            HostScheduleMatchStart();
                    }
                    break;
                }

                case NetworkMessageType.ClockSyncPong:
                {
                    var pong = new ClockSyncPongPacket();
                    pong.ReadBody(reader);
                    if (!MultiplayerModeState.IsHost)
                    {
                        long receiveUtc = DateTime.UtcNow.Ticks;
                        long rtt = Math.Max(0L, receiveUtc - pong.ClientSendUtcTicks);
                        if (rtt < _bestRttTicks)
                        {
                            _bestRttTicks = rtt;
                            long midpointLocalUtc = pong.ClientSendUtcTicks + (rtt / 2L);
                            _estimatedClockOffsetTicks = pong.HostUtcTicks - midpointLocalUtc;
                        }
                    }
                    break;
                }

                case NetworkMessageType.MatchStartSchedule:
                {
                    var sched = new MatchStartSchedulePacket();
                    sched.ReadBody(reader);
                    if (!_matchScheduled)
                    {
                        _matchScheduled = true;
                        _syncingClocks = false;
                        _menu.Close();
                        _intro.BeginMatchIntro(
                            isHost: false,
                            sched.CountdownStartHostUtcTicks,
                            sched.CountdownDurationSeconds,
                            _estimatedClockOffsetTicks);
                    }
                    break;
                }
            }
        }

        private void HostScheduleMatchStart()
        {
            if (_matchScheduled || _transport == null || !_transport.IsConnected)
                return;

            _matchScheduled = true;
            _syncingClocks = false;

            long countdownStartHostUtc = DateTime.UtcNow.Ticks + TimeSpan.FromSeconds(CountdownLeadInSeconds).Ticks;
            var sched = new MatchStartSchedulePacket
            {
                CountdownStartHostUtcTicks = countdownStartHostUtc,
                CountdownDurationSeconds = CountdownDurationSeconds
            };

            SendReliablePacket(w => sched.Write(w));

            _menu.Close();
            _intro.BeginMatchIntro(
                isHost: true,
                countdownStartHostUtc,
                CountdownDurationSeconds,
                clockOffsetTicks: 0L);
        }

        private void SendClockSyncPing(byte sampleIndex)
        {
            var ping = new ClockSyncPingPacket
            {
                SampleIndex = sampleIndex,
                ClientSendUtcTicks = DateTime.UtcNow.Ticks
            };
            SendReliablePacket(w => ping.Write(w));
        }

        private void SendClockSyncPong(byte sampleIndex, long clientSendUtcTicks)
        {
            var pong = new ClockSyncPongPacket
            {
                SampleIndex = sampleIndex,
                ClientSendUtcTicks = clientSendUtcTicks,
                HostUtcTicks = DateTime.UtcNow.Ticks
            };
            SendReliablePacket(w => pong.Write(w));
        }

        private void SendReliablePacket(Action<BinaryWriter> writeAction)
        {
            if (_transport == null || !_transport.IsConnected)
                return;

            using (var ms = new MemoryStream(64))
            using (var w = new BinaryWriter(ms))
            {
                writeAction(w);
                w.Flush();
                _transport.Send(ms.ToArray(), reliable: true);
            }
        }

        private void CleanupTransport()
        {
            if (_transport != null)
            {
                _transport.OnPeerConnected -= HandlePeerConnected;
                _transport.OnPeerDisconnected -= HandlePeerDisconnected;
            }
            if (_session != null)
                _session.DetachTransport();
            if (_transport != null)
            {
                _transport.Dispose();
                _transport = null;
            }
        }
    }
}
