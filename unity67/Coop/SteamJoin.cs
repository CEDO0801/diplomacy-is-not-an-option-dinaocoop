// SteamJoin.cs (0.4.0, owner: port chat)
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.Injection;
using Steamworks;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.0: Steam callbacks without Steamworks.NET's Callback&lt;T&gt;. Under IL2CPP, Callback&lt;T&gt; needs an
    /// Il2CppInterop delegate with the struct T as a value parameter: for non-blittable T (GameRichPresenceJoinRequested_t,
    /// SessionFailed_t) Create throws, and calling the blittable one (Callback&lt;GameLobbyJoinRequested_t&gt;, run rw2,
    /// 2026-12-13) killed the game without a log line. RawCallback is an injected subclass of Steamworks.Callback: the
    /// dispatcher (CallbackDispatcher.RunFrame) calls OnRunCallback(IntPtr) with the raw struct pointer, and the handler
    /// reads what it needs from it. It is put into CallbackDispatcher.m_registeredCallbacks by hand.
    /// </summary>
    internal class RawCallback : Callback
    {
        public RawCallback(IntPtr p) : base(p) { }
        public RawCallback() : base(ClassInjector.DerivedConstructorPointer<RawCallback>()) { ClassInjector.DerivedConstructorBody(this); }

        internal Action<IntPtr> Handler;
        internal string Name = "";

        public override void OnRunCallback(IntPtr pvParam)
        {
            try { Handler?.Invoke(pvParam); }
            catch (Exception ex) { Guard.Report("steam callback " + Name, ex); }
        }

        public override void SetUnregistered() { }
        public override bool IsGameServer => false;
        public override Il2CppSystem.Type GetCallbackType() => null;

        private static bool _injected;
        private static readonly List<RawCallback> Keep = new();

        /// <summary>Register a handler for Steam callback id (k_iCallback). Main thread, after the dispatcher is up.</summary>
        public static RawCallback Add(int id, string name, Action<IntPtr> handler)
        {
            if (!_injected) { ClassInjector.RegisterTypeInIl2Cpp<RawCallback>(); _injected = true; }
            var cb = new RawCallback { Handler = handler, Name = name };
            Keep.Add(cb);
            var reg = CallbackDispatcher.m_registeredCallbacks;
            if (!reg.ContainsKey(id)) reg.Add(id, new Il2CppSystem.Collections.Generic.List<Callback>());
            reg[id].Add(cb);
            return cb;
        }

        public static void Remove(RawCallback cb)
        {
            if (cb == null) return;
            cb.Handler = null;
            Keep.Remove(cb);
            try
            {
                var reg = CallbackDispatcher.m_registeredCallbacks;
                foreach (var id in new[] { SteamNetworkingMessagesSessionRequest_t.k_iCallback, SteamNetworkingMessagesSessionFailed_t.k_iCallback, GameRichPresenceJoinRequested_t.k_iCallback })
                    if (reg.ContainsKey(id)) reg[id].Remove(cb);
            }
            catch (Exception ex) { Plugin.Write("steam callback remove: " + ex.Message); }
        }

        /// <summary>Test: run every callback registered for an id with the given bytes, the way the dispatcher does.</summary>
        public static int Fake(int id, byte[] data)
        {
            var reg = CallbackDispatcher.m_registeredCallbacks;
            if (!reg.ContainsKey(id)) return 0;
            IntPtr p = Marshal.AllocHGlobal(data.Length);
            try
            {
                Marshal.Copy(data, 0, p, data.Length);
                var l = reg[id];
                int n = 0;
                for (int i = 0; i < l.Count; i++) { l[i].OnRunCallback(p); n++; }
                return n;
            }
            finally { Marshal.FreeHGlobal(p); }
        }
    }

    /// <summary>
    /// Steam "Join game" / an accepted invite while the game already runs (GameRichPresenceJoinRequested_t, id 337:
    /// CSteamID m_steamIDFriend at 0, char[256] m_rgchConnect at 8). The host's rich presence "connect" is
    /// "+coopjoin &lt;host id&gt;"; the connect string goes to CoopMenu.JoinRequest (the friend id when it is empty).
    /// </summary>
    internal static class SteamJoin
    {
        private static bool _tried;
        public static bool Installed { get; private set; }
        /// <summary>Test: log the request, no join.</summary>
        public static bool DryRun;
        public static ulong LastFriend;
        public static string LastConnect = "";

        /// <summary>Main thread, every frame until tried once (after Steam and its dispatcher are up).</summary>
        public static void Tick()
        {
            SteamPeek.Drain();
            if (_tried || !Features.On("steamjoin")) return;
            try { if (!SteamAPI.IsSteamRunning() || !CallbackDispatcher.IsInitialized) return; }
            catch { return; }
            _tried = true;
            // z15c: the raw entry never gets a callback in the 6.7 build (sdiag3); the GetNextCallback peek does.
            if (SteamPeek.Install()) { Installed = true; Plugin.Write("steam: listening for join requests (peek 337)"); return; }
            try
            {
                RawCallback.Add(GameRichPresenceJoinRequested_t.k_iCallback, "join request", OnJoin);
                Installed = true;
                Plugin.Write($"steam: listening for join requests (raw callback {GameRichPresenceJoinRequested_t.k_iCallback})");
            }
            catch (Exception ex) { Plugin.Write("steam: join-request hook off: " + (ex.InnerException ?? ex).Message); }
        }

        /// <summary>z15c: a 337 copied by SteamPeek (main thread).</summary>
        internal static void FromPeek(IntPtr p) => OnJoin(p);

        private static void OnJoin(IntPtr p)
        {
            ulong id = (ulong)Marshal.ReadInt64(p, 0);
            var b = new byte[256];
            Marshal.Copy(p + 8, b, 0, 256);
            int n = Array.IndexOf(b, (byte)0); if (n < 0) n = 256;
            string connect = System.Text.Encoding.UTF8.GetString(b, 0, n);
            LastFriend = id; LastConnect = connect;
            Plugin.Write($"steam: join request from {id}: '{connect}'{(DryRun ? " (test, no join)" : "")}");
            if (DryRun) return;
            if (connect.IndexOf(CoopMenu.ConnectPrefix.Trim(), StringComparison.OrdinalIgnoreCase) < 0) connect = CoopMenu.ConnectPrefix + id;
            CoopMenu.JoinRequest(connect);
        }

        public static int Fake(ulong friend, string connect)
        {
            if (SteamPeek.Installed) { SteamPeek.FakeJoin(friend, connect); SteamPeek.Drain(); return 1; } // drain now so DryRun still holds
            var d = new byte[8 + 256];
            BitConverter.GetBytes(friend).CopyTo(d, 0);
            var s = System.Text.Encoding.UTF8.GetBytes(connect);
            Array.Copy(s, 0, d, 8, Math.Min(s.Length, 255));
            return RawCallback.Fake(GameRichPresenceJoinRequested_t.k_iCallback, d);
        }
    }
}
