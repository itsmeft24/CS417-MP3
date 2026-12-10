using System;
using System.Collections.Generic;
using UnityEngine;

namespace JJK.Networking
{
    /// <summary>
    /// Transport-agnostic interface for 1v1 LAN networking.
    /// Swap in a UDP/LAN socket, LiteNetLib, Mirror, or Netcode transport later without changing avatar/gameplay code.
    /// </summary>
    public interface INetworkTransport
    {
        bool IsConnected { get; }
        event Action<byte[]> OnDataReceived;
        event Action OnPeerConnected;
        event Action OnPeerDisconnected;
        void Send(byte[] payload, bool reliable = false);
        void Poll();
    }

    /// <summary>
    /// Dependency-free in-process loopback transport for testing the remote avatar animation & pose sync
    /// locally before hooking up a real LAN transport. Supports optional simulated latency.
    /// </summary>
    public class LoopbackNetworkTransport : INetworkTransport
    {
        private struct QueuedPacket
        {
            public float DeliverAtTime;
            public byte[] Data;
        }

        private readonly Queue<QueuedPacket> _queue = new Queue<QueuedPacket>(64);
        private float _simulatedLatencySeconds;

        public bool IsConnected { get; private set; }
        public event Action<byte[]> OnDataReceived;
        public event Action OnPeerConnected;
        public event Action OnPeerDisconnected;

        public LoopbackNetworkTransport(float simulatedLatencyMs = 0f)
        {
            _simulatedLatencySeconds = Mathf.Max(0f, simulatedLatencyMs * 0.001f);
        }

        public void Connect()
        {
            if (IsConnected) return;
            IsConnected = true;
            OnPeerConnected?.Invoke();
        }

        public void Disconnect()
        {
            if (!IsConnected) return;
            IsConnected = false;
            _queue.Clear();
            OnPeerDisconnected?.Invoke();
        }

        public void Send(byte[] payload, bool reliable = false)
        {
            if (!IsConnected || payload == null || payload.Length == 0)
                return;

            byte[] copy = new byte[payload.Length];
            Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);

            if (_simulatedLatencySeconds <= 0.0001f)
            {
                OnDataReceived?.Invoke(copy);
                return;
            }

            _queue.Enqueue(new QueuedPacket
            {
                DeliverAtTime = Time.unscaledTime + _simulatedLatencySeconds,
                Data = copy
            });
        }

        public void Poll()
        {
            if (!IsConnected || _queue.Count == 0)
                return;

            float now = Time.unscaledTime;
            while (_queue.Count > 0 && _queue.Peek().DeliverAtTime <= now)
            {
                var pkt = _queue.Dequeue();
                OnDataReceived?.Invoke(pkt.Data);
            }
        }
    }
}
