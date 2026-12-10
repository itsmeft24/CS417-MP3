using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace JJK.Networking
{
    public struct DiscoveredLanRoom
    {
        public string RoomId;
        public string RoomName;
        public string HostIp;
        public int HostTcpPort;
        public int HostUdpPort;
        public int PlayerCount;
        public PlayableCharacter HostCharacter;
        public long LastSeenUtcTicks;
    }

    /// <summary>
    /// Dependency-free UDP broadcast LAN room discovery.
    /// Hosts advertise their room (name, ports, playerCount, vessel); clients listen and display
    /// only active rooms with exactly 1 player.
    /// </summary>
    public class LanLobbyDiscovery : IDisposable
    {
        public const int DefaultDiscoveryPort = 47777;
        private static readonly byte[] Magic = { (byte)'J', (byte)'J', (byte)'K', (byte)'1' };
        private const double RoomTimeoutSeconds = 3.2;

        private readonly int _discoveryPort;
        private readonly object _lock = new object();
        private readonly Dictionary<string, DiscoveredLanRoom> _rooms = new Dictionary<string, DiscoveredLanRoom>();

        // Listener
        private UdpClient _listenClient;
        private Thread _listenThread;
        private volatile bool _listening;

        // Broadcaster
        private UdpClient _broadcastClient;
        private volatile bool _broadcasting;
        private string _localRoomId = string.Empty;
        private string _localRoomName = string.Empty;
        private int _localTcpPort;
        private int _localUdpPort;
        private int _localPlayerCount;
        private PlayableCharacter _localCharacter;
        private float _broadcastTimer;

        public bool IsBroadcasting => _broadcasting;
        public bool IsListening => _listening;

        public LanLobbyDiscovery(int discoveryPort = DefaultDiscoveryPort)
        {
            _discoveryPort = discoveryPort;
        }

        public void StartListening()
        {
            if (_listening)
                return;

            try
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.EnableBroadcast = true;
                socket.Bind(new IPEndPoint(IPAddress.Any, _discoveryPort));

                _listenClient = new UdpClient { Client = socket };
                _listening = true;
                _listenThread = new Thread(ListenLoop)
                {
                    IsBackground = true,
                    Name = "JJK_LanDiscovery_Listen"
                };
                _listenThread.Start();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LanLobbyDiscovery] Failed to start listener on UDP {_discoveryPort}: {ex.Message}");
                StopListening();
            }
        }

        public void StopListening()
        {
            _listening = false;
            try { _listenClient?.Close(); } catch { }
            _listenClient = null;
            _listenThread = null;
        }

        public void StartBroadcasting(string roomName, int tcpPort, int udpPort, PlayableCharacter character, int playerCount = 1)
        {
            StopBroadcasting();

            _localRoomId = Guid.NewGuid().ToString("N").Substring(0, 12);
            _localRoomName = string.IsNullOrWhiteSpace(roomName) ? "Shibuya Duel" : roomName.Trim();
            _localTcpPort = tcpPort;
            _localUdpPort = udpPort;
            _localCharacter = character;
            _localPlayerCount = playerCount;
            _broadcastTimer = 0f;

            try
            {
                _broadcastClient = new UdpClient();
                _broadcastClient.EnableBroadcast = true;
                _broadcasting = true;
                SendBroadcastNow();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LanLobbyDiscovery] Failed to start broadcaster: {ex.Message}");
                StopBroadcasting();
            }
        }

        public void UpdatePlayerCount(int playerCount)
        {
            _localPlayerCount = playerCount;
            if (_broadcasting)
                SendBroadcastNow();
        }

        public void StopBroadcasting()
        {
            _broadcasting = false;
            try { _broadcastClient?.Close(); } catch { }
            _broadcastClient = null;
        }

        /// <summary>Call once per frame from MonoBehaviour.Update().</summary>
        public void Tick(float deltaTime)
        {
            if (!_broadcasting)
                return;

            _broadcastTimer += deltaTime;
            if (_broadcastTimer >= 0.5f)
            {
                _broadcastTimer = 0f;
                SendBroadcastNow();
            }
        }

        /// <summary>
        /// Fills <paramref name="results"/> with active LAN rooms that have exactly 1 player.
        /// </summary>
        public void GetJoinableRooms(List<DiscoveredLanRoom> results)
        {
            results.Clear();
            long nowTicks = DateTime.UtcNow.Ticks;
            long timeoutTicks = TimeSpan.FromSeconds(RoomTimeoutSeconds).Ticks;

            lock (_lock)
            {
                List<string> expired = null;
                foreach (var kv in _rooms)
                {
                    if (nowTicks - kv.Value.LastSeenUtcTicks > timeoutTicks)
                    {
                        expired ??= new List<string>();
                        expired.Add(kv.Key);
                        continue;
                    }

                    // Strictly show only lobbies with one player (and hide our own hosted room)
                    if (kv.Value.PlayerCount == 1 && kv.Value.RoomId != _localRoomId)
                        results.Add(kv.Value);
                }

                if (expired != null)
                {
                    for (int i = 0; i < expired.Count; i++)
                        _rooms.Remove(expired[i]);
                }
            }

            results.Sort((a, b) => string.Compare(a.RoomName, b.RoomName, StringComparison.OrdinalIgnoreCase));
        }

        private void SendBroadcastNow()
        {
            if (_broadcastClient == null)
                return;

            byte[] packet = BuildBeaconPacket();
            try
            {
                _broadcastClient.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, _discoveryPort));
            }
            catch { }

            // Also send to subnet-directed broadcast addresses & loopback (helps on multi-NIC PCs & local testing)
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up)
                        continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;

                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null)
                            continue;

                        byte[] ipBytes = ua.Address.GetAddressBytes();
                        byte[] maskBytes = ua.IPv4Mask.GetAddressBytes();
                        byte[] bcastBytes = new byte[4];
                        for (int i = 0; i < 4; i++)
                            bcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);

                        var subnetBcast = new IPAddress(bcastBytes);
                        try
                        {
                            _broadcastClient.Send(packet, packet.Length, new IPEndPoint(subnetBcast, _discoveryPort));
                        }
                        catch { }
                    }
                }
            }
            catch { }

            try
            {
                _broadcastClient.Send(packet, packet.Length, new IPEndPoint(IPAddress.Loopback, _discoveryPort));
            }
            catch { }
        }

        private byte[] BuildBeaconPacket()
        {
            using (var ms = new MemoryStream(128))
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(Magic);
                w.Write(_localRoomId ?? string.Empty);
                w.Write(_localRoomName ?? string.Empty);
                w.Write(_localTcpPort);
                w.Write(_localUdpPort);
                w.Write((byte)Mathf.Clamp(_localPlayerCount, 0, 255));
                w.Write((byte)_localCharacter);
                w.Flush();
                return ms.ToArray();
            }
        }

        private void ListenLoop()
        {
            var remoteEp = new IPEndPoint(IPAddress.Any, 0);
            while (_listening && _listenClient != null)
            {
                try
                {
                    byte[] data = _listenClient.Receive(ref remoteEp);
                    if (data == null || data.Length < 12)
                        continue;

                    if (data[0] != Magic[0] || data[1] != Magic[1] || data[2] != Magic[2] || data[3] != Magic[3])
                        continue;

                    using (var ms = new MemoryStream(data, 4, data.Length - 4))
                    using (var r = new BinaryReader(ms, Encoding.UTF8))
                    {
                        string roomId = r.ReadString();
                        string roomName = r.ReadString();
                        int tcpPort = r.ReadInt32();
                        int udpPort = r.ReadInt32();
                        int playerCount = r.ReadByte();
                        var hostChar = (PlayableCharacter)r.ReadByte();

                        var room = new DiscoveredLanRoom
                        {
                            RoomId = roomId,
                            RoomName = roomName,
                            HostIp = remoteEp.Address.ToString(),
                            HostTcpPort = tcpPort,
                            HostUdpPort = udpPort,
                            PlayerCount = playerCount,
                            HostCharacter = hostChar,
                            LastSeenUtcTicks = DateTime.UtcNow.Ticks
                        };

                        lock (_lock)
                        {
                            if (playerCount == 1)
                                _rooms[roomId] = room;
                            else
                                _rooms.Remove(roomId);
                        }
                    }
                }
                catch (SocketException)
                {
                    if (!_listening) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    // Ignore malformed packets
                }
            }
        }

        public static string GetLocalIPv4Address()
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up)
                        continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;

                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                            return ua.Address.ToString();
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }

        public void Dispose()
        {
            StopBroadcasting();
            StopListening();
        }
    }
}
