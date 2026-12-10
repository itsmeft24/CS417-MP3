using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

namespace JJK.Networking
{
    /// <summary>
    /// Dependency-free 1v1 LAN transport implementing INetworkTransport over pure System.Net.Sockets:
    ///  - TCP (NoDelay) for guaranteed-delivery reliable packets (attacks, building cuts/holes, hits, domains, clock sync)
    ///  - UDP for low-latency unreliable high-frequency pose snapshots (falls back to TCP until UDP handshake completes)
    /// </summary>
    public class LanNetworkTransport : INetworkTransport, IDisposable
    {
        public const int DefaultTcpPort = 47778;
        public const int DefaultUdpPort = 47779;

        private const int MaxPacketBytes = 65536;
        private const int MaxUdpPayloadBytes = 1280;

        private TcpListener _tcpListener;
        private TcpClient _tcpClient;
        private NetworkStream _tcpStream;
        private readonly object _tcpWriteLock = new object();

        private UdpClient _udpClient;
        private IPEndPoint _remoteUdpEndpoint;

        private Thread _acceptThread;
        private Thread _tcpReadThread;
        private Thread _udpReadThread;

        private readonly ConcurrentQueue<byte[]> _incomingQueue = new ConcurrentQueue<byte[]>();
        private volatile bool _running;
        private volatile bool _isConnected;
        private volatile bool _pendingConnectEvent;
        private volatile bool _pendingDisconnectEvent;

        public bool IsHost { get; private set; }
        public int LocalTcpPort { get; private set; }
        public int LocalUdpPort { get; private set; }
        public bool IsConnected => _isConnected;

        public event Action<byte[]> OnDataReceived;
        public event Action OnPeerConnected;
        public event Action OnPeerDisconnected;

        /// <summary>Starts listening for a single incoming 1v1 peer on LAN.</summary>
        public bool StartHost(int preferredTcpPort = DefaultTcpPort, int preferredUdpPort = DefaultUdpPort)
        {
            Disconnect();
            IsHost = true;

            try
            {
                try
                {
                    _tcpListener = new TcpListener(IPAddress.Any, preferredTcpPort);
                    _tcpListener.Start(1);
                }
                catch
                {
                    _tcpListener = new TcpListener(IPAddress.Any, 0);
                    _tcpListener.Start(1);
                }
                LocalTcpPort = ((IPEndPoint)_tcpListener.LocalEndpoint).Port;

                try
                {
                    _udpClient = new UdpClient(preferredUdpPort);
                }
                catch
                {
                    _udpClient = new UdpClient(0);
                }
                LocalUdpPort = ((IPEndPoint)_udpClient.Client.LocalEndPoint).Port;

                _running = true;

                _acceptThread = new Thread(HostAcceptLoop)
                {
                    IsBackground = true,
                    Name = "JJK_LanTransport_Accept"
                };
                _acceptThread.Start();

                _udpReadThread = new Thread(UdpReadLoop)
                {
                    IsBackground = true,
                    Name = "JJK_LanTransport_UdpRead"
                };
                _udpReadThread.Start();

                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LanNetworkTransport] StartHost failed: {ex.Message}");
                Disconnect();
                return false;
            }
        }

        /// <summary>Connects as a client to a discovered host room.</summary>
        public bool ConnectToHost(string hostIp, int hostTcpPort, int hostUdpPort)
        {
            Disconnect();
            IsHost = false;

            try
            {
                IPAddress ip = IPAddress.Parse(hostIp);
                _remoteUdpEndpoint = new IPEndPoint(ip, hostUdpPort);

                _udpClient = new UdpClient(0);
                LocalUdpPort = ((IPEndPoint)_udpClient.Client.LocalEndPoint).Port;

                _tcpClient = new TcpClient { NoDelay = true };
                _running = true;

                var connectThread = new Thread(() =>
                {
                    try
                    {
                        _tcpClient.Connect(ip, hostTcpPort);
                        if (!_running)
                            return;

                        _tcpStream = _tcpClient.GetStream();
                        _isConnected = true;
                        _pendingConnectEvent = true;

                        // Send UDP endpoint hello so the host learns our UDP IP:Port
                        SendUdpHello();

                        _tcpReadThread = new Thread(TcpReadLoop)
                        {
                            IsBackground = true,
                            Name = "JJK_LanTransport_TcpRead"
                        };
                        _tcpReadThread.Start();

                        _udpReadThread = new Thread(UdpReadLoop)
                        {
                            IsBackground = true,
                            Name = "JJK_LanTransport_UdpRead"
                        };
                        _udpReadThread.Start();
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[LanNetworkTransport] ConnectToHost failed: {ex.Message}");
                        TriggerDisconnect();
                    }
                })
                {
                    IsBackground = true,
                    Name = "JJK_LanTransport_Connect"
                };
                connectThread.Start();

                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LanNetworkTransport] ConnectToHost setup failed: {ex.Message}");
                Disconnect();
                return false;
            }
        }

        public void Send(byte[] payload, bool reliable = false)
        {
            if (!_isConnected || payload == null || payload.Length == 0)
                return;

            if (!reliable && _udpClient != null && _remoteUdpEndpoint != null && payload.Length <= MaxUdpPayloadBytes)
            {
                try
                {
                    _udpClient.Send(payload, payload.Length, _remoteUdpEndpoint);
                    return;
                }
                catch
                {
                    // Fall through to TCP if UDP send fails
                }
            }

            SendTcpFramed(payload);
        }

        public void Poll()
        {
            if (_pendingConnectEvent)
            {
                _pendingConnectEvent = false;
                OnPeerConnected?.Invoke();
            }

            while (_incomingQueue.TryDequeue(out byte[] packet))
            {
                OnDataReceived?.Invoke(packet);
            }

            if (_pendingDisconnectEvent)
            {
                _pendingDisconnectEvent = false;
                OnPeerDisconnected?.Invoke();
            }
        }

        public void Disconnect()
        {
            _running = false;
            bool wasConnected = _isConnected;
            _isConnected = false;

            try { _tcpListener?.Stop(); } catch { }
            try { _tcpStream?.Close(); } catch { }
            try { _tcpClient?.Close(); } catch { }
            try { _udpClient?.Close(); } catch { }

            _tcpListener = null;
            _tcpStream = null;
            _tcpClient = null;
            _udpClient = null;
            _remoteUdpEndpoint = null;

            while (_incomingQueue.TryDequeue(out _)) { }

            if (wasConnected)
                _pendingDisconnectEvent = true;
        }

        public void Dispose()
        {
            Disconnect();
        }

        private void SendUdpHello()
        {
            if (_udpClient == null || _remoteUdpEndpoint == null)
                return;
            try
            {
                byte[] hello = { (byte)NetworkMessageType.UdpEndpointHello };
                for (int i = 0; i < 3; i++)
                    _udpClient.Send(hello, hello.Length, _remoteUdpEndpoint);
            }
            catch { }
        }

        private void SendTcpFramed(byte[] payload)
        {
            NetworkStream stream = _tcpStream;
            if (stream == null || !_isConnected)
                return;

            try
            {
                int len = payload.Length;
                byte[] header = new byte[4];
                header[0] = (byte)(len & 0xFF);
                header[1] = (byte)((len >> 8) & 0xFF);
                header[2] = (byte)((len >> 16) & 0xFF);
                header[3] = (byte)((len >> 24) & 0xFF);

                lock (_tcpWriteLock)
                {
                    stream.Write(header, 0, 4);
                    stream.Write(payload, 0, len);
                }
            }
            catch
            {
                TriggerDisconnect();
            }
        }

        private void HostAcceptLoop()
        {
            try
            {
                TcpClient client = _tcpListener.AcceptTcpClient();
                if (!_running)
                {
                    client.Close();
                    return;
                }

                client.NoDelay = true;
                _tcpClient = client;
                _tcpStream = client.GetStream();
                _isConnected = true;
                _pendingConnectEvent = true;

                // Stop accepting further connections (1v1 match)
                try { _tcpListener?.Stop(); } catch { }

                _tcpReadThread = new Thread(TcpReadLoop)
                {
                    IsBackground = true,
                    Name = "JJK_LanTransport_TcpRead"
                };
                _tcpReadThread.Start();
            }
            catch
            {
                if (_running)
                    TriggerDisconnect();
            }
        }

        private void TcpReadLoop()
        {
            byte[] lenBuf = new byte[4];
            NetworkStream stream = _tcpStream;

            while (_running && _isConnected && stream != null)
            {
                try
                {
                    if (!ReadExact(stream, lenBuf, 4))
                    {
                        TriggerDisconnect();
                        return;
                    }

                    int len = lenBuf[0] | (lenBuf[1] << 8) | (lenBuf[2] << 16) | (lenBuf[3] << 24);
                    if (len <= 0 || len > MaxPacketBytes)
                    {
                        TriggerDisconnect();
                        return;
                    }

                    byte[] payload = new byte[len];
                    if (!ReadExact(stream, payload, len))
                    {
                        TriggerDisconnect();
                        return;
                    }

                    _incomingQueue.Enqueue(payload);
                }
                catch
                {
                    TriggerDisconnect();
                    return;
                }
            }
        }

        private void UdpReadLoop()
        {
            var ep = new IPEndPoint(IPAddress.Any, 0);
            while (_running && _udpClient != null)
            {
                try
                {
                    byte[] data = _udpClient.Receive(ref ep);
                    if (data == null || data.Length == 0)
                        continue;

                    if (IsHost && _remoteUdpEndpoint == null)
                        _remoteUdpEndpoint = new IPEndPoint(ep.Address, ep.Port);

                    if (data[0] == (byte)NetworkMessageType.UdpEndpointHello)
                        continue;

                    _incomingQueue.Enqueue(data);
                }
                catch (SocketException)
                {
                    if (!_running) return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch { }
            }
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                    return false;
                offset += read;
            }
            return true;
        }

        private void TriggerDisconnect()
        {
            bool wasConnected = _isConnected;
            _isConnected = false;
            if (wasConnected)
                _pendingDisconnectEvent = true;
        }
    }
}
