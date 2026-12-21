using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Steamworks;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// Transport over Steam (SteamNetworkingMessages: P2P with Steam's relay, no port forwarding). Same frames as TCP
    /// ([type][payload]); frames larger than Steam's 512 KB message limit are split into parts and joined again.
    /// The host accepts the first player that opens a session; the guest knows the host's SteamID (-coopsteam).
    /// A keepalive every second detects a lost peer (no traffic for 20 s = disconnected). Must be pumped on the main
    /// thread (<see cref="Pump"/>) because Steam's callbacks run there.
    /// z14x (REVIEW-STEAM S2/S5): keepalives restart a broken session, a failed session to the peer is closed, and the
    /// part header carries a session number so parts of an old session never join a new message.
    /// </summary>
    internal class SteamTransport : Transport
    {
        private const int Channel = 0, MaxPart = 400 * 1024;
        private const byte KeepAlive = (byte)'K';
        /// <summary>Test frame type (sim only): counted, never put into the inbox.</summary>
        internal const byte TestType = (byte)'T';
        // z14x S5: part header [type][uint session][uint id][ushort part][ushort parts] (was 9 bytes without session).
        // Both players need the same build: an old 9-byte header is read as garbage and dropped by the part checks.
        private const int Header = 13;
        private readonly bool _isHost;
        private SteamNetworkingIdentity _peer;
        private ulong _peerId;
        private bool _hasPeer;
        private float _lastReceive = -100f, _nextKeepAlive;
        // 0.4.0: raw callbacks (SteamJoin.cs RawCallback): Callback<T> with an interop delegate crashed the game (run rw2)
        private RawCallback _onRequest, _onFailed;
        private bool _started;
        // z14z N1: setup retries (waits for Steam, again after a failure)
        private float _nextStart;
        private string _waitReason, _failReason;
        internal int StartFailures;
        internal bool Started => _started;
        // z14z A (REVIEW-Z14X): ReceiveMessagesOnChannel takes an Il2CppStructArray<IntPtr>. Passing an IntPtr[]
        // made a one-way copy (op_Implicit): Steam filled the copy, the managed array stayed 0. One il2cpp array, read back.
        private const int MaxMsgs = 64;
        private static Il2CppStructArray<IntPtr> _recvBuf;
        private static Il2CppStructArray<IntPtr> RecvBuf => _recvBuf ??= new Il2CppStructArray<IntPtr>(MaxMsgs);
        /// <summary>Messages Steam reported but whose pointer read back as 0 (bug A); never above 0 on a good build.</summary>
        internal static int EmptyPointers;
        private static bool _loggedEmpty;
        private uint _nextId;
        private readonly Dictionary<uint, (int total, byte type, List<byte[]> parts)> _partial = new Dictionary<uint, (int, byte, List<byte[]>)>();
        private bool _wasConnected;
        // parts waiting for room in Steam's reliable send buffer (sending a 2 MB save at once overflowed it)
        private readonly Queue<byte[]> _outbox = new Queue<byte[]>();
        private long _outboxBytes;
        private const int PendingLimit = 256 * 1024;
        // z14x S5: my session number (new per transport and per new peer on the host), the peer's current one, and the
        // peer's earlier ones (their late parts are dropped)
        private uint _session, _peerSession;
        private readonly HashSet<uint> _oldSessions = new HashSet<uint>();
        // z14x S2: last keepalive send result; logged only when it changes
        private EResult _kaResult = EResult.k_EResultOK;

        // ---- z14x test hooks (sim works only with DINAO_COOP_TESTMODE=1; a player build never has it on)
        private static bool _sim;
        /// <summary>Test: no Steam API call at all (test copies run without Steam); sends are recorded, not sent.</summary>
        internal static bool Sim { get => _sim && Plugin.TestMode; set => _sim = value && Plugin.TestMode; }
        /// <summary>Test: result every simulated send returns.</summary>
        internal static EResult SimSendResult = EResult.k_EResultOK;
        /// <summary>Test: keep parts in the outbox (Steam buffer full).</summary>
        internal static bool SimHold;
        internal int SimCloses, PeerFailures, KeepAliveLogs, KeepAlives, Assembled, LastAssembledLen, PartsDropped, OutboxCleared;
        internal int LastKeepAliveFlags = -1;
        internal string LastFailure = "";
        /// <summary>Test: the next n setups throw (N1 retry).</summary>
        internal static int SimFailStarts;
        /// <summary>Test: the layout self test reports MISMATCH (8.3).</summary>
        internal static bool TestLayoutFail;
        /// <summary>z14z N2: protocol number of the peer from its keepalive (-1 none yet, 0 a build before z14z).</summary>
        internal int PeerProtocol = -1;
        internal bool ProtocolMismatch => PeerProtocol >= 0 && PeerProtocol != Protocol;
        private bool _loggedDrop, _sessionFailedLost;
        internal uint Session => _session;
        internal uint PeerSession => _peerSession;
        internal int PartialCount => _partial.Count;
        internal int OutboxCount => _outbox.Count;
        internal ulong PeerId => _hasPeer ? _peerId : 0;
        internal bool IsHost => _isHost;

        public static SteamTransport Host() => new SteamTransport(true, 0);
        public static SteamTransport Join(ulong hostId) => new SteamTransport(false, hostId);

        private SteamTransport(bool isHost, ulong hostId)
        {
            _isHost = isHost;
            _session = NewSession();
            if (!isHost) { if (!Sim) _peer.SetSteamID(new CSteamID(hostId)); _peerId = hostId; _hasPeer = true; }
        }

        private static readonly System.Random Rng = new System.Random();
        private static uint NewSession()
        {
            uint s;
            lock (Rng) do s = (uint)Rng.Next(1, int.MaxValue) ^ ((uint)Rng.Next(0, 2) << 31); while (s == 0);
            return s;
        }

        // keepalives travel on their own unreliable channel, so a backlog of reliable data does not look like a lost peer
        public override bool Connected => _hasPeer && Time.realtimeSinceStartup - _lastReceive < 20f;

        public override long QueuedBytes => _outboxBytes + PendingReliable();

        // z14z B (REVIEW-Z14X): never the interop wrapper SteamNetworkingMessages.GetSessionConnectionInfo (it hands
        // two 8-byte locals to a native call that writes about 816 bytes: stack overwrite). SteamNative calls the flat C
        // function with right-sized buffers. Without it: pending 0 (Flush then relies on k_EResultLimitExceeded) and the
        // configured minimum rate.
        public override float SendRate
        {
            get
            {
                if (!_hasPeer || Sim) return 256 * 1024;
                if (SteamNative.SessionStatus(ref _peer, out _, out int rate, out _) && rate > 0) return Math.Max(64 * 1024, rate);
                return Math.Max(64 * 1024, Plugin.RateKB * 1024);
            }
        }

        private long PendingReliable()
        {
            if (!_hasPeer || Sim || !_started) return 0;
            return SteamNative.SessionStatus(ref _peer, out _, out _, out long pending) ? pending : 0;
        }

        /// <summary>z14x S3: the native layouts the transport reads with Marshal (x64 Steamworks pack 8). Logged at the
        /// start of every Steam session; a mismatch means the raw reads (identity, message, callbacks) are wrong.</summary>
        internal static string SelfTest(out bool layoutOk)
        {
            bool ok = true;
            var sb = new StringBuilder("steam layout:");
            void Check(string what, Func<int> get, int want, bool critical)
            {
                try
                {
                    int got = get();
                    bool same = got == want;
                    if (!same && critical) ok = false;
                    sb.Append($" {what}={got}{(same ? "" : $" (want {want}{(critical ? ", MISMATCH" : ", info")})")}");
                }
                catch (Exception e) { if (critical) ok = false; sb.Append($" {what}=error({e.GetType().Name}: {e.Message})"); }
            }
            Check("SizeOf(SteamNetworkingIdentity)", () => Marshal.SizeOf<SteamNetworkingIdentity>(), 136, true);
            // 216 with m_idxLane (SDK 1.53+), 208 without; the transport reads only m_pData, m_cbSize and m_identityPeer
            Check("SizeOf(SteamNetworkingMessage_t)", () => Marshal.SizeOf<SteamNetworkingMessage_t>(), 216, false);
            Check("OffsetOf(m_pData)", () => (int)Marshal.OffsetOf<SteamNetworkingMessage_t>("m_pData"), 0, true);
            Check("OffsetOf(m_cbSize)", () => (int)Marshal.OffsetOf<SteamNetworkingMessage_t>("m_cbSize"), 8, true);
            Check("OffsetOf(m_identityPeer)", () => (int)Marshal.OffsetOf<SteamNetworkingMessage_t>("m_identityPeer"), 16, true);
            if (TestLayoutFail && Plugin.TestMode) Check("test(layoutfail)", () => 0, 1, true);
            sb.Append(ok ? " -> layout ok" : " -> LAYOUT MISMATCH (raw Steam reads would be wrong)");
            layoutOk = ok;
            return sb.ToString();
        }

        /// <summary>z14z N1 (REVIEW-Z14X): the setup (send buffer, rates, the two raw callbacks) counts as done only
        /// when it ran through. Before, _started was set first: one exception (Steam not ready yet on a command-line
        /// start) left the host without the session request callback for good. Waits for Steam like SteamJoin does,
        /// retries every 2 s after a failure, each reason logged once.</summary>
        private bool TryStart(float now)
        {
            if (now < _nextStart) return false;
            if (!Sim)
            {
                string wait;
                try { wait = !SteamAPI.IsSteamRunning() ? "Steam is not running" : !CallbackDispatcher.IsInitialized ? "Steam callbacks not ready" : null; }
                catch (Exception e) { wait = "Steam API: " + e.GetType().Name; }
                if (wait != null)
                {
                    if (wait != _waitReason) { _waitReason = wait; Plugin.Write($"steam transport: waiting ({wait})"); }
                    _nextStart = now + 0.5f;
                    return false;
                }
            }
            try
            {
                if (Sim)
                {
                    if (SimFailStarts > 0) { SimFailStarts--; throw new InvalidOperationException("test: setup failure"); }
                    Plugin.Write($"steam transport: SIM (test, no Steam API) ({(_isHost ? "host" : "guest")}), session {_session:x8}");
                }
                else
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
                    // z15a: the game's dispatcher never delivered our raw callbacks (sdiag 2026-12-17): session request and
                    // failure come through Steam's function-pointer callbacks (SteamFp, pumped in Pump); raw only as fallback
                    if (!SteamFp.Install())
                    {
                        _onRequest = RawCallback.Add(SteamNetworkingMessagesSessionRequest_t.k_iCallback, "session request",
                            p => OnRequest(ReadIdentity(p)));
                        // SessionFailed_t is non-blittable in the interop: 0.4.1 reads end reason and debug text from the raw
                        // callback data like 0.3.10 logged them (f.m_info.m_eEndReason, m_szEndDebug)
                        _onFailed = RawCallback.Add(SteamNetworkingMessagesSessionFailed_t.k_iCallback, "session failed", OnFailed);
                    }
                    Plugin.Write($"steam transport: I am {SteamUser.GetSteamID().m_SteamID} ({(_isHost ? "host" : "guest")}), session {_session:x8}");
                }
                _started = true;
                if (StartFailures > 0) Plugin.Write($"steam transport: setup ok after {StartFailures} failed tries");
                return true;
            }
            catch (Exception e)
            {
                StartFailures++;
                try { RawCallback.Remove(_onRequest); RawCallback.Remove(_onFailed); } catch (Exception) { }
                _onRequest = _onFailed = null;
                string why = e.GetType().Name + ": " + e.Message;
                if (why != _failReason) { _failReason = why; Plugin.Write($"steam transport: setup failed ({why}), trying again every 2 s"); }
                _nextStart = now + 2f;
                return false;
            }
        }

        /// <summary>Main thread, every frame: callbacks, receive, keepalive.</summary>
        public void Pump()
        {
            if (!_started)
            {
                if (!TryStart(Time.realtimeSinceStartup)) return;
                // a command-line start may come before Steam was up in StartCoop: the loopback test runs now (once)
                if (!Sim && SteamNative.LoopbackOnce() == SteamNative.Verdict.Broken)
                {
                    Plugin.BlockSteam("loopback test broken", true);
                    return;
                }
            }
            if (!Sim) SteamFp.Tick(this);
            float now = Time.realtimeSinceStartup;
            if (_hasPeer && now >= _nextKeepAlive)
            {
                _nextKeepAlive = now + 1f;
                SendKeepAlive();
            }
            Flush();
            if (!Sim)
            {
                int n;
                while ((n = RecvChannel(1)) > 0) // keepalives
                    for (int i = 0; i < n; i++)
                    {
                        if (!Take(i, out var kd, out var kfrom)) continue;
                        if (_isHost && !_hasPeer) SetPeer(kfrom);
                        if (kfrom.GetSteamID() == _peer.GetSteamID()) { _lastReceive = now; OnKeepAlive(KeepAliveProtocol(kd)); }
                    }
                while ((n = RecvChannel(FastChannel)) > 0)
                    for (int i = 0; i < n; i++)
                    {
                        if (!Take(i, out var data, out var from)) continue;
                        if (!_hasPeer || from.GetSteamID() != _peer.GetSteamID() || data.Length < 2) continue;
                        var payload = new byte[data.Length - 1];
                        Buffer.BlockCopy(data, 1, payload, 0, payload.Length);
                        Inbox.Enqueue((data[0], payload));
                    }
                while ((n = RecvChannel(Channel)) > 0)
                    for (int i = 0; i < n; i++)
                    {
                        if (!Take(i, out var data, out var from)) continue;
                        if (_isHost && !_hasPeer) SetPeer(from);
                        if (from.GetSteamID() != _peer.GetSteamID()) continue; // only one guest
                        _lastReceive = now;
                        BytesReceived += data.Length;
                        Receive(data);
                    }
            }
            bool c = Connected;
            // (no part reset here: parts of a message may arrive in the same frame as the first keepalive)
            if (c && !_wasConnected) { Connection++; Plugin.Write($"steam transport: connected to {_peerId}"); }
            if (!c && _wasConnected)
            {
                Plugin.Write(_sessionFailedLost ? "steam transport: peer lost (session failed)" : "steam transport: peer lost (nothing for 20 s)");
                PeerProtocol = -1;
            }
            _sessionFailedLost = false;
            _wasConnected = c;
        }

        private void SetPeer(SteamNetworkingIdentity who)
        {
            if (_barred.Count > 0 && _barred.Contains(who.GetSteamID().m_SteamID)) return; // 0.4.5: removed by the host
            _peer = who;
            _peerId = Sim ? _peerId : who.GetSteamID().m_SteamID;
            _hasPeer = true;
        }

        internal static int RecvChannel(int channel) => SteamNetworkingMessages.ReceiveMessagesOnChannel(channel, RecvBuf, MaxMsgs);
        internal static int RecvConnection(HSteamNetConnection c) => SteamNetworkingSockets.ReceiveMessagesOnConnection(c, RecvBuf, MaxMsgs);

        /// <summary>z14z A: message i of the last receive call, read from the il2cpp array Steam filled; the slot is
        /// cleared and the message released. False (counted, logged once) when Steam's pointer is 0.</summary>
        internal static bool Take(int i, out byte[] data, out SteamNetworkingIdentity from)
        {
            var buf = RecvBuf;
            IntPtr p = buf[i];
            buf[i] = IntPtr.Zero;
            data = null;
            from = default;
            if (p == IntPtr.Zero)
            {
                EmptyPointers++;
                if (!_loggedEmpty) { _loggedEmpty = true; Plugin.Write("steam transport: received a message without pointer (receive array not filled); counted from now on"); }
                return false;
            }
            try
            {
                var m = Marshal.PtrToStructure<SteamNetworkingMessage_t>(p);
                int len = m.m_cbSize;
                data = new byte[Math.Max(0, len)];
                if (len > 0) Marshal.Copy(m.m_pData, data, 0, len);
                from = m.m_identityPeer;
            }
            finally { SteamNetworkingMessage_t.Release(p); }
            return true;
        }

        // ---- z14z N2: protocol number in the keepalive (the 8 free bytes): [K][0xC0][protocol][0 x 6]
        internal const byte ProtoMarker = 0xC0;
        /// <summary>Wire protocol of this build. 2 = 13-byte part header with session (z14x) + this keepalive.</summary>
        internal const byte Protocol = 2;

        internal static byte[] KeepAliveBytes()
        {
            var ka = new byte[9];
            ka[0] = KeepAlive;
            ka[1] = ProtoMarker;
            ka[2] = Protocol;
            return ka;
        }

        /// <summary>-1: not a keepalive; 0: a keepalive of a build before z14z (all zero); else the peer's protocol.</summary>
        internal static int KeepAliveProtocol(byte[] d) =>
            d == null || d.Length < 1 || d[0] != KeepAlive ? -1 : d.Length >= 3 && d[1] == ProtoMarker ? d[2] : 0;

        private void OnKeepAlive(int proto)
        {
            if (proto < 0 || proto == PeerProtocol) return;
            PeerProtocol = proto;
            if (proto != Protocol)
                Plugin.Write($"steam transport: the other player runs another co-op build (protocol {proto}, mine {Protocol}); both need exactly the same package");
            else Plugin.Write($"steam transport: the other player runs the same protocol ({proto})");
        }

        /// <summary>z14z N2: a dropped reliable part; the first one per transport is logged with its header.</summary>
        private void Dropped(string why, uint session, uint id, int part, int parts)
        {
            PartsDropped++;
            if (_loggedDrop) return;
            _loggedDrop = true;
            Plugin.Write($"steam transport: reliable part dropped ({why}; session {session:x8}, message {id}, part {part}/{parts}, peer protocol {PeerProtocol}); further drops are counted only");
        }

        /// <summary>z14x S2: AutoRestartBrokenSession: a session Steam marked as broken (after a SessionFailed) is opened
        /// again by the next keepalive instead of failing every send. The result is logged once per change.</summary>
        private void SendKeepAlive()
        {
            int flags = Constants.k_nSteamNetworkingSend_UnreliableNoDelay | Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;
            LastKeepAliveFlags = flags;
            KeepAlives++;
            EResult r;
            if (Sim) r = SimSendResult;
            else
            {
                var ka = KeepAliveBytes();
                var kh = GCHandle.Alloc(ka, GCHandleType.Pinned);
                try { r = SteamNetworkingMessages.SendMessageToUser(ref _peer, kh.AddrOfPinnedObject(), (uint)ka.Length, flags, 1); }
                finally { kh.Free(); }
            }
            if (r != _kaResult)
            {
                Plugin.Write(r == EResult.k_EResultOK ? $"steam keepalive: OK again (was {_kaResult})" : $"steam keepalive: {r} (logged once until it changes)");
                KeepAliveLogs++;
                _kaResult = r;
            }
        }

        /// <summary>SessionRequest_t is m_identityRemote (SteamNetworkingIdentity, blittable, 136 bytes) at offset 0.</summary>
        internal static SteamNetworkingIdentity ReadIdentity(IntPtr p) => Marshal.PtrToStructure<SteamNetworkingIdentity>(p);

        /// <summary>z14x S2: SessionFailed for my peer: close the dead session, so the next send (keepalive or part, both
        /// with AutoRestartBrokenSession) opens a fresh one; the join page shows "Host nicht erreichbar" (CoopMenu).
        /// z14z U: and the link counts as lost (see below).</summary>
        private void OnFailed(IntPtr p)
        {
            string info = FailInfo(p);
            Plugin.Write("steam transport: session failed " + info);
            if (p == IntPtr.Zero || !_hasPeer) return;
            ulong who;
            try { who = Marshal.ReadInt32(p, 0) == 16 ? (ulong)Marshal.ReadInt64(p, 8) : 0; }
            catch { return; }
            if (who == 0 || who != _peerId) return;
            PeerFailures++;
            LastFailure = info;
            if (Sim) SimCloses++;
            else SteamNetworkingMessages.CloseSessionWithUser(ref _peer);
            // z14z U (REVIEW-Z14X): Steam may have lost reliable data of the dead session ("it is in general not
            // possible to know which"). The link counts as lost now: Connected turns false, the reconnect then brings a
            // new "ready"/"join" (keyframe, save); queued and half parts of the dead session go, my parts get a new number.
            bool wasConnected = Connected;
            _lastReceive = -100f;
            _sessionFailedLost = wasConnected;
            int drop = _outbox.Count, half = _partial.Count;
            _outbox.Clear();
            _outboxBytes = 0;
            _partial.Clear();
            if (drop > 0) OutboxCleared++;
            // the peer keeps its session number (only its link broke): adopt whatever it sends next
            _peerSession = 0;
            _session = NewSession();
            Plugin.Write($"steam transport: closed the failed session to {who} (failure {PeerFailures}); the next send restarts it: link counts as lost, {drop} queued parts and {half} half messages dropped, new session {_session:x8}");
        }

        /// <summary>SteamNetworkingMessagesSessionFailed_t = { SteamNetConnectionInfo_t m_info } (Steamworks pack 8):
        /// identity 0..135 (type, size, SteamID at 8), state at 176, end reason at 180, end debug char[128] at 184,
        /// description char[128] at 312.</summary>
        internal static string FailInfo(IntPtr p)
        {
            if (p == IntPtr.Zero) return "(Steam callback 1252, no data)";
            try
            {
                int idType = Marshal.ReadInt32(p, 0);
                ulong who = idType == 16 ? (ulong)Marshal.ReadInt64(p, 8) : 0;
                int state = Marshal.ReadInt32(p, 176), reason = Marshal.ReadInt32(p, 180);
                // M35 (REVIEW-0.4.1 #9): read at most the declared field width (char[128] each), cut at the first NUL;
                // PtrToStringAnsi searched for the NUL first and could run past the field on unterminated data
                string dbg = FixedText(p, 184, 128), desc = FixedText(p, 312, 128);
                return $"({(ESteamNetConnectionEnd)reason}) {dbg} [state {(ESteamNetworkingConnectionState)state}, peer {who}, {desc}]";
            }
            catch (Exception e) { return "(Steam callback 1252, unreadable: " + e.Message + ")"; }
        }

        /// <summary>A fixed-size native char[width] field at p+offset: never reads beyond width bytes, stops at the first
        /// NUL (Steam text is UTF-8; ASCII reads the same as before).</summary>
        internal static string FixedText(IntPtr p, int offset, int width)
        {
            var b = new byte[width];
            Marshal.Copy(p + offset, b, 0, width);
            int n = Array.IndexOf(b, (byte)0);
            return System.Text.Encoding.UTF8.GetString(b, 0, n < 0 ? width : n);
        }

        private void OnRequest(SteamNetworkingIdentity who) => OnRequest(who, Sim ? 0 : who.GetSteamID().m_SteamID);

        /// <summary>z15a: a session request from SteamFp (function pointer or the host's friend poll).</summary>
        internal void FpRequest(SteamNetworkingIdentity who, string via)
        {
            ulong id = who.GetSteamID().m_SteamID;
            bool had = _hasPeer && _peerId == id && Connected;
            OnRequest(who, id);
            if (!had && (_isHost ? _hasPeer && _peerId == id : id == _peerId)) Plugin.Write($"steam transport: {via} from {id}");
        }

        /// <summary>z15a: a session failure from SteamFp (data copied into a native buffer, same layout as the raw one).</summary>
        internal void FpFailed(IntPtr p) => OnFailed(p);

        private void OnRequest(SteamNetworkingIdentity who, ulong whoId)
        {
            if (_isHost && _barred.Contains(whoId))
            {
                if (_barredLogs++ < 5) Plugin.Write("steam transport: session request of the removed guest ignored");
                return;
            }
            if (_isHost && (!_hasPeer || whoId == _peerId || !Connected))
            {
                bool fresh = !_hasPeer || whoId != _peerId || !Connected;
                if (!Sim) SteamNetworkingMessages.AcceptSessionWithUser(ref who);
                if (fresh)
                {
                    // z14x S5: a new guest (or the old one after a lost link) starts clean: no half message from before,
                    // no queued parts meant for the earlier session, and a new session number for my parts
                    int drop = _outbox.Count;
                    _partial.Clear();
                    _outbox.Clear();
                    _outboxBytes = 0;
                    // not into _oldSessions: the same guest after a lost link keeps its session number; whatever it
                    // sends first is adopted (a restarted guest has a new number anyway)
                    _peerSession = 0;
                    _session = NewSession();
                    if (drop > 0) OutboxCleared++;
                    Plugin.Write($"steam transport: new session {_session:x8} for {whoId} ({drop} queued parts of the old session dropped)");
                }
                _peer = who;
                _peerId = whoId;
                _hasPeer = true;
                Plugin.Write($"steam transport: accepted session from {whoId}");
            }
            else if (!_isHost && whoId == _peerId) { if (!Sim) SteamNetworkingMessages.AcceptSessionWithUser(ref who); }
        }

        // part header: [type][uint session][uint id][ushort part][ushort parts][payload part]
        private void Receive(byte[] d)
        {
            if (d.Length < Header) return;
            byte type = d[0];
            if (type == KeepAlive) return;
            uint session = BitConverter.ToUInt32(d, 1);
            uint id = BitConverter.ToUInt32(d, 5);
            int part = BitConverter.ToUInt16(d, 9), parts = BitConverter.ToUInt16(d, 11);
            if (session == 0 || parts == 0 || part >= parts || _oldSessions.Contains(session))
            {
                Dropped(session == 0 || parts == 0 || part >= parts ? "header not readable (other build?)" : "old session", session, id, part, parts);
                return;
            }
            if (session != _peerSession)
            {
                // the peer started a new session (restarted game, or the host took us as a new guest): its half
                // messages and my parts queued for its old session are worthless
                if (_peerSession != 0)
                {
                    _oldSessions.Add(_peerSession);
                    int drop = _outbox.Count;
                    _outbox.Clear();
                    _outboxBytes = 0;
                    if (drop > 0) OutboxCleared++;
                    Plugin.Write($"steam transport: peer session {_peerSession:x8} -> {session:x8}, {_partial.Count} half messages and {drop} queued parts dropped");
                }
                _partial.Clear();
                _peerSession = session;
            }
            var payload = new byte[d.Length - Header];
            Buffer.BlockCopy(d, Header, payload, 0, payload.Length);
            if (parts == 1) { Deliver(type, payload, false); return; }
            if (!_partial.TryGetValue(id, out var p))
            {
                if (part != 0) { Dropped("message start missing", session, id, part, parts); return; } // its start belonged to a dropped session
                _partial[id] = p = (parts, type, new List<byte[]>());
            }
            if (part != p.parts.Count || parts != p.total) { _partial.Remove(id); Dropped("part out of order", session, id, part, parts); return; }
            p.parts.Add(payload);
            if (p.parts.Count < p.total) return;
            _partial.Remove(id);
            int len = 0;
            foreach (var x in p.parts) len += x.Length;
            var all = new byte[len];
            int at = 0;
            foreach (var x in p.parts) { Buffer.BlockCopy(x, 0, all, at, x.Length); at += x.Length; }
            Deliver(p.type, all, true);
        }

        private void Deliver(byte type, byte[] data, bool joined)
        {
            if (joined) { Assembled++; LastAssembledLen = data.Length; }
            if (Sim && type == TestType) return;
            Inbox.Enqueue((type, data));
        }

        private const int FastChannel = 2;

        public override bool SendFast(string json)
        {
            if (!_hasPeer) return false;
            var body = Encoding.UTF8.GetBytes(json);
            Traffic.Add(Json, body, body.Length);
            if (Sim) return SimSendResult == EResult.k_EResultOK;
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
                var msg = new byte[Header + len];
                msg[0] = type;
                Buffer.BlockCopy(BitConverter.GetBytes(_session), 0, msg, 1, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(id), 0, msg, 5, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)p), 0, msg, 9, 2);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)parts), 0, msg, 11, 2);
                if (len > 0) Buffer.BlockCopy(payload, off, msg, Header, len);
                _outbox.Enqueue(msg);
                _outboxBytes += msg.Length;
            }
            Flush();
            return ok;
        }

        internal static int NoNagleSent;

        /// <summary>Hand queued parts to Steam while its reliable buffer has room; order is kept.</summary>
        private void Flush()
        {
            if (Sim && SimHold) return;
            while (_outbox.Count > 0 && (PendingReliable() < PendingLimit || _outbox.Peek().Length < 64 * 1024 && PendingReliable() < 2 * PendingLimit))
            {
                var msg = _outbox.Peek();
                EResult r;
                if (Sim) r = SimSendResult;
                else
                {
                    var h = GCHandle.Alloc(msg, GCHandleType.Pinned);
                    try
                    {
                        // 0.4.6 item 3: small JSON messages (commands, builds, their echoes) go out at once, not after Steam's
                        // Nagle wait; big mirror frames keep it
                        int flags = Constants.k_nSteamNetworkingSend_Reliable | Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;
                        if (msg.Length <= 1200 && msg[0] == Json && Features.On("nonagle")) { flags |= Constants.k_nSteamNetworkingSend_NoNagle; NoNagleSent++; }
                        r = SteamNetworkingMessages.SendMessageToUser(ref _peer, h.AddrOfPinnedObject(), (uint)msg.Length, flags, Channel);
                    }
                    finally { h.Free(); }
                }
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

        // 0.4.5 W1: guests the host removed; kept for this transport (= until hosting stops)
        private readonly HashSet<ulong> _barred = new HashSet<ulong>();
        private int _barredLogs;
        internal int BarredCount => _barred.Count;

        public override void Kick()
        {
            if (!_isHost || !_hasPeer) return;
            _barred.Add(_peerId);
            if (Sim) SimCloses++;
            else SteamNetworkingMessages.CloseSessionWithUser(ref _peer);
            _hasPeer = false;
            _lastReceive = -100f;
            _outbox.Clear();
            _outboxBytes = 0;
            _partial.Clear();
            PeerProtocol = -1;
            Plugin.Write("steam transport: guest removed, its session closed and barred until hosting stops");
        }

        public override void Close()
        {
            RawCallback.Remove(_onRequest); RawCallback.Remove(_onFailed); _onRequest = _onFailed = null;
            if (_hasPeer)
            {
                if (Sim) SimCloses++;
                else SteamNetworkingMessages.CloseSessionWithUser(ref _peer);
                Plugin.Write($"steam transport: session to {_peerId} closed{(Sim ? " (sim)" : "")}");
            }
            _hasPeer = false;
            _outbox.Clear();
            _outboxBytes = 0;
            _partial.Clear();
            PeerProtocol = -1;
        }

        // ---- z14x test entry points (TestApiSteam; sim only)

        /// <summary>Test: a SessionFailed_t (callback 1252) for the given SteamID, through the same handler Steam calls.</summary>
        internal void FakeFailed(ulong who, int reason = 5003)
        {
            var d = new byte[440];
            BitConverter.GetBytes(16).CopyTo(d, 0);
            BitConverter.GetBytes(8).CopyTo(d, 4);
            BitConverter.GetBytes(who).CopyTo(d, 8);
            BitConverter.GetBytes(5).CopyTo(d, 176); // ProblemDetectedLocally
            BitConverter.GetBytes(reason).CopyTo(d, 180);
            var dbg = Encoding.ASCII.GetBytes("test: fake session failed");
            Array.Copy(dbg, 0, d, 184, dbg.Length);
            IntPtr p = Marshal.AllocHGlobal(d.Length);
            try { Marshal.Copy(d, 0, p, d.Length); OnFailed(p); }
            finally { Marshal.FreeHGlobal(p); }
        }

        /// <summary>Test (sim): a session request from a SteamID (no identity struct is built: sim compares ids only).</summary>
        internal void FakeRequest(ulong who)
        {
            if (!Sim) return;
            OnRequest(_peer, who);
        }

        /// <summary>Test (sim): one channel-0 message with the given header and len payload bytes, as if received.</summary>
        internal void FakePart(byte type, uint session, uint id, int part, int parts, int len)
        {
            if (!Sim) return;
            var d = new byte[Header + Math.Max(0, len)];
            d[0] = type;
            BitConverter.GetBytes(session).CopyTo(d, 1);
            BitConverter.GetBytes(id).CopyTo(d, 5);
            BitConverter.GetBytes((ushort)part).CopyTo(d, 9);
            BitConverter.GetBytes((ushort)parts).CopyTo(d, 11);
            _lastReceive = Time.realtimeSinceStartup;
            Receive(d);
        }

        /// <summary>Test (sim): the peer answers (a keepalive arrived now).</summary>
        internal void FakeAlive() { if (Sim && _hasPeer) _lastReceive = Time.realtimeSinceStartup; }

        /// <summary>Test (sim): a keepalive with these bytes arrived from the peer (N2 protocol check).</summary>
        internal void FakeKeepAlive(byte[] d)
        {
            if (!Sim || !_hasPeer) return;
            _lastReceive = Time.realtimeSinceStartup;
            OnKeepAlive(KeepAliveProtocol(d));
        }
    }

    /// <summary>Pumps the Steam transport on the main thread.</summary>
    internal class SteamPump : MonoBehaviour
    {
        public SteamPump(IntPtr p) : base(p) { }
        private void Update()
        {
            try { (Plugin.Net as SteamTransport)?.Pump(); }
            catch (Exception ex) { Guard.Report("SteamPump", ex); }
        }
    }
}
