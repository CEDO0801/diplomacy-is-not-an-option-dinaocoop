using System;
using System.Runtime.InteropServices;
using System.Text;
using DinaoCoop.Json;
using Steamworks;

namespace DinaoCoop
{
    /// <summary>
    /// z14z (REVIEW-Z14X B): the native Steam status calls with buffers of the right size. The interop wrapper
    /// SteamNetworkingMessages.GetSessionConnectionInfo passes two 8-byte locals for SteamNetConnectionInfo_t (about 696
    /// bytes) and SteamNetConnectionRealTimeStatus_t (120 bytes), so the native call overwrote the stack. Here the flat
    /// C functions from steam_api64.dll are called directly with zeroed buffers that are far bigger than needed.
    /// SteamNetConnectionRealTimeStatus_t (x64, pack 8): m_eState @0, m_nPing @4, m_nSendRateBytesPerSecond @32,
    /// m_cbPendingUnreliable @36, m_cbPendingReliable @40, m_cbSentUnackedReliable @44 (checked against a real
    /// connection by <see cref="Loopback"/>: state Connected, send rate above 0).
    ///
    /// Also the loopback self test (REVIEW-Z14X A): a local socket pair (no network, no second player) carries a
    /// keepalive, a small and a 70 KB message; they are read back through the same Il2CppStructArray receive path
    /// (<see cref="SteamTransport.Take"/>) the transport uses. Broken = co-op over Steam would not work on this PC.
    /// </summary>
    internal static unsafe class SteamNative
    {
        internal enum Verdict { NotRun, Ok, Broken, Skipped }

        [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);

        private static bool _resolved, _available;
        private static string _why = "not resolved";
        private static delegate* unmanaged[Cdecl]<IntPtr> _messages, _sockets;
        private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, int> _sessionInfo;
        private static delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr, int, IntPtr, int> _connStatus;
        private static IntPtr _identity, _info, _status;
        private const int IdentityBytes = 256, InfoBytes = 1024, StatusBytes = 512;
        private static bool _loggedStatus, _loggedLayout;

        /// <summary>Last result of <see cref="SessionStatus"/> (for the test API): state, send rate, pending.</summary>
        internal static string State = "not called";
        internal static int Calls, LayoutErrors;

        internal static bool Available { get { Resolve(); return _available; } }
        internal static string Why { get { Resolve(); return _why; } }

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            try
            {
                IntPtr m = GetModuleHandleW("steam_api64.dll");
                if (m == IntPtr.Zero) { _why = "steam_api64.dll not loaded"; return; }
                IntPtr a = GetProcAddress(m, "SteamAPI_SteamNetworkingMessages_SteamAPI_v002");
                IntPtr b = GetProcAddress(m, "SteamAPI_ISteamNetworkingMessages_GetSessionConnectionInfo");
                IntPtr c = GetProcAddress(m, "SteamAPI_SteamNetworkingSockets_SteamAPI_v012");
                IntPtr d = GetProcAddress(m, "SteamAPI_ISteamNetworkingSockets_GetConnectionRealTimeStatus");
                if (a == IntPtr.Zero || b == IntPtr.Zero) { _why = "GetSessionConnectionInfo export missing"; return; }
                _messages = (delegate* unmanaged[Cdecl]<IntPtr>)a;
                _sessionInfo = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, int>)b;
                if (c != IntPtr.Zero && d != IntPtr.Zero)
                {
                    _sockets = (delegate* unmanaged[Cdecl]<IntPtr>)c;
                    _connStatus = (delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr, int, IntPtr, int>)d;
                }
                _identity = Marshal.AllocHGlobal(IdentityBytes);
                _info = Marshal.AllocHGlobal(InfoBytes);
                _status = Marshal.AllocHGlobal(StatusBytes);
                _available = true;
                _why = "ok";
            }
            catch (Exception e) { _why = e.GetType().Name + ": " + e.Message; }
        }

        private static void Zero(IntPtr p, int n) { for (int i = 0; i < n; i += 8) Marshal.WriteInt64(p, i, 0); }

        /// <summary>State, send rate and pending reliable bytes of the session to a peer (main thread only: shared
        /// buffers). False when the native call is unavailable or its answer does not look like the expected layout.</summary>
        internal static bool SessionStatus(ref SteamNetworkingIdentity peer, out int state, out int sendRate, out long pending)
        {
            state = 0; sendRate = 0; pending = 0;
            Resolve();
            if (!_available) return false;
            IntPtr self = _messages();
            if (self == IntPtr.Zero) { State = "no ISteamNetworkingMessages"; return false; }
            Zero(_identity, IdentityBytes); Zero(_info, InfoBytes); Zero(_status, StatusBytes);
            Marshal.StructureToPtr(peer, _identity, false);
            Calls++;
            state = _sessionInfo(self, _identity, _info, _status);
            return ReadStatus(state, "session", out sendRate, out pending);
        }

        /// <summary>Same for a connection handle (loopback test).</summary>
        internal static bool ConnectionStatus(uint conn, out int state, out int sendRate, out long pending)
        {
            state = 0; sendRate = 0; pending = 0;
            Resolve();
            if (!_available || _connStatus == null) return false;
            IntPtr self = _sockets();
            if (self == IntPtr.Zero) return false;
            Zero(_status, StatusBytes);
            int r = _connStatus(self, conn, _status, 0, IntPtr.Zero);
            if (r != (int)EResult.k_EResultOK) { State = $"connection status: {(EResult)r}"; return false; }
            state = Marshal.ReadInt32(_status, 0);
            return ReadStatus(state, "connection", out sendRate, out pending);
        }

        private static bool ReadStatus(int state, string what, out int sendRate, out long pending)
        {
            int stState = Marshal.ReadInt32(_status, 0);
            sendRate = Marshal.ReadInt32(_status, 32);
            pending = Marshal.ReadInt32(_status, 40);
            int unacked = Marshal.ReadInt32(_status, 44);
            State = $"{what} {(ESteamNetworkingConnectionState)state}, send rate {sendRate} B/s, pending reliable {pending}, unacked {unacked}";
            // no session: Steam leaves the status untouched (all 0)
            bool plausible = state == 0
                || stState == state && sendRate >= 0 && sendRate < 1_000_000_000 && pending >= 0 && pending < 1_000_000_000
                   && (state != (int)ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected || sendRate > 0);
            if (!plausible)
            {
                LayoutErrors++;
                if (!_loggedLayout) { _loggedLayout = true; Plugin.Write($"steam status: native layout differs (state {state}, struct state {stState}; {State}); queue size not used"); }
                sendRate = 0; pending = 0;
                return false;
            }
            if (!_loggedStatus && state != 0) { _loggedStatus = true; Plugin.Write("steam status: " + State + " (native call, logged once)"); }
            return true;
        }

        // ---- loopback self test

        internal static Verdict LastVerdict = Verdict.NotRun;
        internal static string LastLine = "";
        internal static JObject LastDetail = new JObject();
        private static bool _ranOnce;

        /// <summary>Once per process when Steam is up: runs <see cref="Loopback"/> and logs it. Returns the verdict.</summary>
        internal static Verdict LoopbackOnce()
        {
            if (_ranOnce) return LastVerdict;
            bool ready;
            // z15a: IsSteamRunning is already true before the game's SteamAPI.Init (the client runs): the check at
            // StartCoop then ran into "Steamworks is not initialized -> skipped" and never ran again (sr2, B log)
            try { ready = SteamAPI.IsSteamRunning() && CallbackDispatcher.IsInitialized; } catch (Exception) { ready = false; }
            if (!ready) return LastVerdict;
            _ranOnce = true;
            Loopback(out _);
            return LastVerdict;
        }

        /// <summary>The receive path through Steam on one PC: a socket pair inside this process.</summary>
        internal static Verdict Loopback(out JObject detail)
        {
            detail = new JObject();
            var sb = new StringBuilder("steam loopback:");
            Verdict v = Verdict.Skipped;
            HSteamNetConnection c1 = default, c2 = default;
            bool pair = false;
            try
            {
                if (!SteamAPI.IsSteamRunning()) { sb.Append(" skipped (Steam not running)"); return Finish(Verdict.Skipped, sb, detail); }
                // identity layout used by the raw callback reads (OnFailed, ReadIdentity): type 16 @0, size 8 @4, id @8
                var probe = new SteamNetworkingIdentity();
                probe.SetSteamID64(76561197960287930UL);
                IntPtr ip = Marshal.AllocHGlobal(IdentityBytes);
                bool idOk;
                try
                {
                    Zero(ip, IdentityBytes);
                    Marshal.StructureToPtr(probe, ip, false);
                    idOk = Marshal.ReadInt32(ip, 0) == 16 && Marshal.ReadInt64(ip, 8) == 76561197960287930L;
                    detail["identityType"] = Marshal.ReadInt32(ip, 0);
                }
                finally { Marshal.FreeHGlobal(ip); }
                sb.Append(idOk ? " identity ok," : " IDENTITY LAYOUT WRONG,");
                detail["identityOk"] = idOk;
                if (!idOk) v = Verdict.Broken;

                var id1 = new SteamNetworkingIdentity();
                var id2 = new SteamNetworkingIdentity();
                id1.SetLocalHost();
                id2.SetLocalHost();
                pair = SteamNetworkingSockets.CreateSocketPair(out c1, out c2, false, ref id1, ref id2);
                detail["pair"] = pair;
                if (!pair) { sb.Append(" no socket pair (networking not ready)"); return Finish(v == Verdict.Broken ? v : Verdict.Skipped, sb, detail); }

                var small = Pattern(113, 7);
                var big = Pattern(70000, 3);
                var sent = new[] { SteamTransport.KeepAliveBytes(), small, big };
                foreach (var m in sent)
                {
                    var h = GCHandle.Alloc(m, GCHandleType.Pinned);
                    EResult r;
                    try { r = SteamNetworkingSockets.SendMessageToConnection(c1, h.AddrOfPinnedObject(), (uint)m.Length, Constants.k_nSteamNetworkingSend_Reliable, out _); }
                    finally { h.Free(); }
                    if (r != EResult.k_EResultOK) { sb.Append($" send {m.Length} bytes: {r}"); detail["sendError"] = r.ToString(); return Finish(Verdict.Skipped, sb, detail); }
                }

                // optional: the status layout on a real connection (state Connected, send rate above 0)
                if (ConnectionStatus(c1.m_HSteamNetConnection, out int st, out int rate, out long pend))
                {
                    detail["statusState"] = st; detail["statusRate"] = rate; detail["statusPending"] = pend;
                    bool stOk = st == (int)ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected && rate > 0;
                    sb.Append(stOk ? $" status ok (rate {rate})," : $" status odd ({State}),");
                    detail["statusOk"] = stOk;
                }
                else { sb.Append($" status n/a ({State}),"); detail["statusOk"] = false; detail["statusNote"] = State; }

                var got = new System.Collections.Generic.List<byte[]>();
                int empty0 = SteamTransport.EmptyPointers;
                bool localhost = true;
                var until = DateTime.UtcNow.AddSeconds(1.5);
                while (got.Count < sent.Length && DateTime.UtcNow < until)
                {
                    int n = SteamTransport.RecvConnection(c2);
                    for (int i = 0; i < n; i++)
                        if (SteamTransport.Take(i, out var data, out var from)) { got.Add(data); localhost &= from.IsLocalHost(); }
                    if (n <= 0) System.Threading.Thread.Sleep(5);
                }
                int empty = SteamTransport.EmptyPointers - empty0;
                detail["received"] = got.Count; detail["emptyPointers"] = empty; detail["fromLocalHost"] = localhost;
                bool same = got.Count == sent.Length;
                for (int i = 0; same && i < sent.Length; i++) same = Same(sent[i], got[i]);
                int proto = got.Count > 0 ? SteamTransport.KeepAliveProtocol(got[0]) : -1;
                detail["bytesOk"] = same; detail["protocol"] = proto;
                sb.Append($" {got.Count}/{sent.Length} back, {empty} empty pointers, bytes {(same ? "same" : "DIFFER")}, keepalive protocol {proto}");
                if (empty > 0 || got.Count > 0 && !same || got.Count == sent.Length && proto != SteamTransport.Protocol) v = Verdict.Broken;
                else if (got.Count == 0) { sb.Append(" (nothing arrived)"); if (v != Verdict.Broken) v = Verdict.Skipped; }
                else if (v != Verdict.Broken) v = same ? Verdict.Ok : Verdict.Broken;
                return Finish(v, sb, detail);
            }
            catch (Exception e)
            {
                sb.Append($" error {e.GetType().Name}: {e.Message}");
                detail["error"] = e.GetType().Name + ": " + e.Message;
                // an exception inside the receive path is exactly what A looked like
                return Finish(SteamTransport.EmptyPointers > 0 ? Verdict.Broken : Verdict.Skipped, sb, detail);
            }
            finally
            {
                if (pair)
                {
                    try { SteamNetworkingSockets.CloseConnection(c1, 0, "loopback test done", false); } catch (Exception) { }
                    try { SteamNetworkingSockets.CloseConnection(c2, 0, "loopback test done", false); } catch (Exception) { }
                }
            }
        }

        private static Verdict Finish(Verdict v, StringBuilder sb, JObject detail)
        {
            sb.Append(v == Verdict.Ok ? " -> ok" : v == Verdict.Broken ? " -> BROKEN (Steam co-op blocked)" : " -> skipped");
            LastVerdict = v;
            LastLine = sb.ToString();
            detail["verdict"] = v.ToString();
            detail["line"] = LastLine;
            LastDetail = detail;
            Plugin.Write(LastLine);
            return v;
        }

        private static byte[] Pattern(int n, int seed)
        {
            var b = new byte[n];
            for (int i = 0; i < n; i++) b[i] = (byte)(i * 31 + seed);
            return b;
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }

}
