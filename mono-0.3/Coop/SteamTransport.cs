using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Steamworks;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// Transport over Steam (SteamNetworkingMessages: P2P with Steam's relay, no port forwarding). Same frames as TCP
    /// ([type][payload]); frames larger than Steam's 512 KB message limit are split into parts and joined again.
    /// The host accepts the first player that opens a session; the guest knows the host's SteamID (-coopsteam).
    /// A keepalive every second detects a lost peer (no traffic for 6 s = disconnected). Must be pumped on the main
    /// thread (<see cref="Pump"/>) because Steam's callbacks run there.
    /// </summary>
    internal class SteamTransport : Transport
    {
        private const int Channel = 0, MaxPart = 400 * 1024;
        private const byte KeepAlive = (byte)'K';
        private readonly bool _isHost;
        private SteamNetworkingIdentity _peer;
        private bool _hasPeer;
        private float _lastReceive = -100f, _nextKeepAlive;
        private Callback<SteamNetworkingMessagesSessionRequest_t> _onRequest;
        private Callback<SteamNetworkingMessagesSessionFailed_t> _onFailed;
        private readonly IntPtr[] _msgs = new IntPtr[64];
        private uint _nextId;
        private readonly Dictionary<uint, (int total, byte type, List<byte[]> parts)> _partial = new Dictionary<uint, (int, byte, List<byte[]>)>();
        private bool _wasConnected;
        // parts waiting for room in Steam's reliable send buffer (sending a 2 MB save at once overflowed it)
        private readonly Queue<byte[]> _outbox = new Queue<byte[]>();
        private long _outboxBytes;
        private const int PendingLimit = 256 * 1024;

        public static SteamTransport Host() => new SteamTransport(true, 0);
        public static SteamTransport Join(ulong hostId) => new SteamTransport(false, hostId);

        private SteamTransport(bool isHost, ulong hostId)
        {
            _isHost = isHost;
            if (!isHost) { _peer.SetSteamID(new CSteamID(hostId)); _hasPeer = true; }
        }

        // keepalives travel on their own unreliable channel, so a backlog of reliable data does not look like a lost peer
        public override bool Connected => _hasPeer && Time.realtimeSinceStartup - _lastReceive < 20f;

        public override long QueuedBytes => _outboxBytes + PendingReliable();

        public override float SendRate
        {
            get
            {
                if (!_hasPeer) return 256 * 1024;
                SteamNetworkingMessages.GetSessionConnectionInfo(ref _peer, out _, out var status);
                return Math.Max(64 * 1024, status.m_nSendRateBytesPerSecond);
            }
        }

        private long PendingReliable()
        {
            if (!_hasPeer) return 0;
            SteamNetworkingMessages.GetSessionConnectionInfo(ref _peer, out _, out var status);
            return status.m_cbPendingReliable;
        }

        /// <summary>Main thread, every frame: callbacks, receive, keepalive.</summary>
        public void Pump()
        {
            if (_onRequest == null)
            {
                // bigger send buffer (default about 512 KB)
                SteamNetworkingUtils.SetConfigValue(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize,
                    ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global, IntPtr.Zero,
                    ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, Pin(4 * 1024 * 1024));
                // Steam sends at SendRateMin (default about 256 KB/s; it does not probe for more): a big fight fell
                // 30 s behind. -cooprate <KB/s> sets it; default 2 MB/s: a 2000-unit melee used 1.35 MB/s (11 Mbit/s upload).
                SteamNetworkingUtils.SetConfigValue(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin,
                    ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global, IntPtr.Zero,
                    ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, Pin(Plugin.RateKB * 1024));
                SteamNetworkingUtils.SetConfigValue(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax,
                    ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global, IntPtr.Zero,
                    ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, Pin(8 * 1024 * 1024));
                _onRequest = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnRequest);
                _onFailed = Callback<SteamNetworkingMessagesSessionFailed_t>.Create(OnFailed);
                Plugin.Write($"steam transport: I am {SteamUser.GetSteamID().m_SteamID} ({(_isHost ? "host" : "guest")})");
            }
            float now = Time.realtimeSinceStartup;
            if (_hasPeer && now >= _nextKeepAlive)
            {
                _nextKeepAlive = now + 1f;
                var ka = new byte[9];
                ka[0] = KeepAlive;
                var kh = GCHandle.Alloc(ka, GCHandleType.Pinned);
                try { SteamNetworkingMessages.SendMessageToUser(ref _peer, kh.AddrOfPinnedObject(), 9, Constants.k_nSteamNetworkingSend_UnreliableNoDelay, 1); }
                finally { kh.Free(); }
            }
            Flush();
            int n;
            while ((n = SteamNetworkingMessages.ReceiveMessagesOnChannel(1, _msgs, _msgs.Length)) > 0) // keepalives
                for (int i = 0; i < n; i++)
                {
                    var km = Marshal.PtrToStructure<SteamNetworkingMessage_t>(_msgs[i]);
                    var kfrom = km.m_identityPeer;
                    SteamNetworkingMessage_t.Release(_msgs[i]);
                    if (_isHost && !_hasPeer) { _peer = kfrom; _hasPeer = true; }
                    if (kfrom.GetSteamID() == _peer.GetSteamID()) _lastReceive = now;
                }
            while ((n = SteamNetworkingMessages.ReceiveMessagesOnChannel(FastChannel, _msgs, _msgs.Length)) > 0)
                for (int i = 0; i < n; i++)
                {
                    var m = Marshal.PtrToStructure<SteamNetworkingMessage_t>(_msgs[i]);
                    var data = new byte[m.m_cbSize];
                    Marshal.Copy(m.m_pData, data, 0, m.m_cbSize);
                    var from = m.m_identityPeer;
                    SteamNetworkingMessage_t.Release(_msgs[i]);
                    if (!_hasPeer || from.GetSteamID() != _peer.GetSteamID() || data.Length < 2) continue;
                    var payload = new byte[data.Length - 1];
                    Buffer.BlockCopy(data, 1, payload, 0, payload.Length);
                    Inbox.Enqueue((data[0], payload));
                }
            while ((n = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, _msgs, _msgs.Length)) > 0)
                for (int i = 0; i < n; i++)
                {
                    var m = Marshal.PtrToStructure<SteamNetworkingMessage_t>(_msgs[i]);
                    var data = new byte[m.m_cbSize];
                    Marshal.Copy(m.m_pData, data, 0, m.m_cbSize);
                    var from = m.m_identityPeer;
                    SteamNetworkingMessage_t.Release(_msgs[i]);
                    if (_isHost && !_hasPeer) { _peer = from; _hasPeer = true; }
                    if (from.GetSteamID() != _peer.GetSteamID()) continue; // only one guest
                    _lastReceive = now;
                    BytesReceived += data.Length;
                    Receive(data);
                }
            bool c = Connected;
            if (c && !_wasConnected) { Connection++; Plugin.Write($"steam transport: connected to {_peer.GetSteamID().m_SteamID}"); }
            if (!c && _wasConnected) Plugin.Write("steam transport: peer lost (nothing for 20 s)");
            _wasConnected = c;
        }

        private void OnRequest(SteamNetworkingMessagesSessionRequest_t r)
        {
            var who = r.m_identityRemote;
            if (_isHost && (!_hasPeer || who.GetSteamID() == _peer.GetSteamID() || !Connected))
            {
                SteamNetworkingMessages.AcceptSessionWithUser(ref who);
                _peer = who;
                _hasPeer = true;
                Plugin.Write($"steam transport: accepted session from {who.GetSteamID().m_SteamID}");
            }
            else if (!_isHost && who.GetSteamID() == _peer.GetSteamID()) SteamNetworkingMessages.AcceptSessionWithUser(ref who);
        }

        private void OnFailed(SteamNetworkingMessagesSessionFailed_t f) =>
            Plugin.Write($"steam transport: session failed ({f.m_info.m_eEndReason}) {f.m_info.m_szEndDebug}");

        // part header: [type][uint id][ushort part][ushort parts][payload part]
        private void Receive(byte[] d)
        {
            if (d.Length < 9) return;
            byte type = d[0];
            if (type == KeepAlive) return;
            uint id = BitConverter.ToUInt32(d, 1);
            int part = BitConverter.ToUInt16(d, 5), parts = BitConverter.ToUInt16(d, 7);
            var payload = new byte[d.Length - 9];
            Buffer.BlockCopy(d, 9, payload, 0, payload.Length);
            if (parts == 1) { Inbox.Enqueue((type, payload)); return; }
            if (!_partial.TryGetValue(id, out var p)) _partial[id] = p = (parts, type, new List<byte[]>());
            p.parts.Add(payload);
            if (p.parts.Count < p.total) return;
            _partial.Remove(id);
            int len = 0;
            foreach (var x in p.parts) len += x.Length;
            var all = new byte[len];
            int at = 0;
            foreach (var x in p.parts) { Buffer.BlockCopy(x, 0, all, at, x.Length); at += x.Length; }
            Inbox.Enqueue((p.type, all));
        }

        private const int FastChannel = 2;

        public override bool SendFast(string json)
        {
            if (!_hasPeer) return false;
            var body = Encoding.UTF8.GetBytes(json);
            Traffic.Add(Json, body, body.Length);
            var msg = new byte[1 + body.Length];
            msg[0] = Json;
            Buffer.BlockCopy(body, 0, msg, 1, body.Length);
            var h = GCHandle.Alloc(msg, GCHandleType.Pinned);
            try { return SteamNetworkingMessages.SendMessageToUser(ref _peer, h.AddrOfPinnedObject(), (uint)msg.Length, Constants.k_nSteamNetworkingSend_UnreliableNoDelay, FastChannel) == EResult.k_EResultOK; }
            finally { h.Free(); }
        }

        public override bool Send(byte type, byte[] payload, int length = -1)
        {
            if (!_hasPeer) return false;
            if (length < 0) length = payload.Length;
            Traffic.Add(type, payload, length);
            return SendRaw(type, payload, length);
        }

        private bool SendRaw(byte type, byte[] payload, int length)
        {
            uint id = _nextId++;
            int parts = Math.Max(1, (length + MaxPart - 1) / MaxPart);
            bool ok = true;
            for (int p = 0; p < parts; p++)
            {
                int off = p * MaxPart, len = Math.Min(MaxPart, length - off);
                var msg = new byte[9 + len];
                msg[0] = type;
                Buffer.BlockCopy(BitConverter.GetBytes(id), 0, msg, 1, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)p), 0, msg, 5, 2);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)parts), 0, msg, 7, 2);
                if (len > 0) Buffer.BlockCopy(payload, off, msg, 9, len);
                _outbox.Enqueue(msg);
                _outboxBytes += msg.Length;
            }
            Flush();
            return ok;
        }

        /// <summary>Hand queued parts to Steam while its reliable buffer has room; order is kept.</summary>
        private void Flush()
        {
            while (_outbox.Count > 0 && (PendingReliable() < PendingLimit || _outbox.Peek().Length < 64 * 1024 && PendingReliable() < 2 * PendingLimit))
            {
                var msg = _outbox.Peek();
                var h = GCHandle.Alloc(msg, GCHandleType.Pinned);
                EResult r;
                try
                {
                    r = SteamNetworkingMessages.SendMessageToUser(ref _peer, h.AddrOfPinnedObject(), (uint)msg.Length,
                        Constants.k_nSteamNetworkingSend_Reliable | Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession, Channel);
                }
                finally { h.Free(); }
                if (r == EResult.k_EResultLimitExceeded) return; // still full: try again next frame
                if (r != EResult.k_EResultOK) Plugin.Write($"steam send failed: {r} ({msg.Length} bytes), dropped");
                else BytesSent += msg.Length;
                _outbox.Dequeue();
                _outboxBytes -= msg.Length;
            }
        }

        private static IntPtr _pinned;
        private static IntPtr Pin(int value)
        {
            if (_pinned == IntPtr.Zero) _pinned = Marshal.AllocHGlobal(4);
            Marshal.WriteInt32(_pinned, value);
            return _pinned;
        }

        public override void Close()
        {
            if (_hasPeer) SteamNetworkingMessages.CloseSessionWithUser(ref _peer);
        }
    }

    /// <summary>Pumps the Steam transport on the main thread.</summary>
    internal class SteamPump : MonoBehaviour
    {
        private void Update()
        {
            try { (Plugin.Net as SteamTransport)?.Pump(); }
            catch (Exception ex) { Guard.Report("SteamPump", ex); }
        }
    }
}
