// SteamFp.cs (z15a, 2026-12-17, port chat): Steam session callbacks without Steamworks.NET's dispatcher.
// Diagnosis sdiag (PORT-LOG 2026-12-17): in the 6.7 build the game pumps SteamAPI.RunCallbacks itself, but no callback
// put into CallbackDispatcher.m_registeredCallbacks by hand (RawCallback) ever arrived (relay status, persona, connection
// status, session request/failed: all 0). The host never saw a guest's session request: the real Steam join failed (sr2).
// Steam's own function-pointer callbacks (ISteamNetworkingUtils SetGlobalCallback_MessagesSessionRequest/Failed) are
// called by ISteamNetworkingSockets::RunCallbacks, which this class calls every frame; the diag run got 17 SessionFailed
// this way. Second path on the host: while it has no guest it polls AcceptSessionWithUser for its friends every 2 s
// (true only when that friend has a session request pending). The raw callbacks stay the fallback when the exports miss.
using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Steamworks;
using UnityEngine;

namespace DinaoCoop
{
    internal static unsafe class SteamFp
    {
        /// <summary>SteamNetworkingIdentity (SessionRequest_t) and SteamNetConnectionInfo_t (SessionFailed_t) sizes.</summary>
        private const int IdentitySize = 136, FailedSize = 696;
        private static readonly ConcurrentQueue<byte[]> Requests = new(), Failures = new();
        private static readonly ConcurrentQueue<string> Errors = new();
        private static delegate* unmanaged[Cdecl]<IntPtr> _sockets;
        private static delegate* unmanaged[Cdecl]<IntPtr, void> _runCallbacks;
        private static bool _tried;
        private static float _nextPoll;
        private static IntPtr _failBuf;
        public static bool Installed { get; private set; }
        public static int RequestsSeen, FailuresSeen, PollAccepts, FriendsPolled;
        public static string Via = "";

        [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);

        /// <summary>Once per process, main thread, Steam up. False: exports missing (then the raw callbacks are used).</summary>
        public static bool Install()
        {
            if (_tried) return Installed;
            _tried = true;
            try
            {
                IntPtr m = GetModuleHandleW("steam_api64.dll");
                IntPtr u = GetProcAddress(m, "SteamAPI_SteamNetworkingUtils_SteamAPI_v004");
                IntPtr sq = GetProcAddress(m, "SteamAPI_ISteamNetworkingUtils_SetGlobalCallback_MessagesSessionRequest");
                IntPtr sf = GetProcAddress(m, "SteamAPI_ISteamNetworkingUtils_SetGlobalCallback_MessagesSessionFailed");
                IntPtr so = GetProcAddress(m, "SteamAPI_SteamNetworkingSockets_SteamAPI_v012");
                IntPtr rc = GetProcAddress(m, "SteamAPI_ISteamNetworkingSockets_RunCallbacks");
                if (m == IntPtr.Zero || u == IntPtr.Zero || sq == IntPtr.Zero || sf == IntPtr.Zero || so == IntPtr.Zero || rc == IntPtr.Zero)
                {
                    Plugin.Write("steam fp: steam_api64 exports missing, session callbacks stay on the raw path");
                    return false;
                }
                _sockets = (delegate* unmanaged[Cdecl]<IntPtr>)so;
                _runCallbacks = (delegate* unmanaged[Cdecl]<IntPtr, void>)rc;
                IntPtr utils = ((delegate* unmanaged[Cdecl]<IntPtr>)u)();
                delegate* unmanaged[Cdecl]<IntPtr, void> fr = &OnRequestNative, ff = &OnFailedNative;
                var set = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte>)sq;
                byte a = set(utils, (IntPtr)fr);
                set = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte>)sf;
                byte b = set(utils, (IntPtr)ff);
                Installed = a != 0 && b != 0;
                try { SteamNetworkingUtils.InitRelayNetworkAccess(); } catch (Exception) { }
                Plugin.Write($"steam fp: session callbacks via Steam function pointers: request {a != 0}, failed {b != 0}{(Installed ? "" : " -> raw path")}");
                return Installed;
            }
            catch (Exception e)
            {
                Plugin.Write("steam fp: setup failed (" + e.GetType().Name + ": " + e.Message + "), raw path");
                return Installed = false;
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void OnRequestNative(IntPtr p)
        {
            try { var b = new byte[IdentitySize]; Marshal.Copy(p, b, 0, IdentitySize); Requests.Enqueue(b); }
            catch (Exception e) { Errors.Enqueue("request: " + e.Message); }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void OnFailedNative(IntPtr p)
        {
            try { var b = new byte[FailedSize]; Marshal.Copy(p, b, 0, FailedSize); Failures.Enqueue(b); }
            catch (Exception e) { Errors.Enqueue("failed: " + e.Message); }
        }

        /// <summary>Every frame from SteamTransport.Pump (main thread, real Steam only).</summary>
        public static void Tick(SteamTransport t)
        {
            if (!Installed) return;
            try { IntPtr s = _sockets(); if (s != IntPtr.Zero) _runCallbacks(s); }
            catch (Exception e) { Errors.Enqueue("RunCallbacks: " + e.Message); }
            while (Errors.TryDequeue(out var err)) Plugin.Write("steam fp: " + err);
            while (Requests.TryDequeue(out var r))
            {
                RequestsSeen++;
                fixed (byte* p = r) t.FpRequest(Marshal.PtrToStructure<SteamNetworkingIdentity>((IntPtr)p), "session request (function pointer)");
            }
            while (Failures.TryDequeue(out var f))
            {
                FailuresSeen++;
                if (_failBuf == IntPtr.Zero) _failBuf = Marshal.AllocHGlobal(FailedSize);
                Marshal.Copy(f, 0, _failBuf, FailedSize);
                t.FpFailed(_failBuf);
            }
            float now = Time.realtimeSinceStartup;
            if (t.IsHost && t.PeerId == 0 && now >= _nextPoll)
            {
                _nextPoll = now + 2f;
                PollFriends(t);
            }
        }

        /// <summary>Host without a guest: AcceptSessionWithUser is true only for a friend whose session request waits.</summary>
        private static void PollFriends(SteamTransport t)
        {
            try
            {
                int n = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
                FriendsPolled = n;
                for (int i = 0; i < n; i++)
                {
                    var ident = new SteamNetworkingIdentity();
                    ident.SetSteamID(SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate));
                    if (!SteamNetworkingMessages.AcceptSessionWithUser(ref ident)) continue;
                    PollAccepts++;
                    t.FpRequest(ident, "pending session found by friend poll");
                    return;
                }
            }
            catch (Exception e) { Errors.Enqueue("friend poll: " + e.Message); }
        }
    }
}
