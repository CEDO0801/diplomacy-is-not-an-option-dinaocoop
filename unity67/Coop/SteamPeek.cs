// SteamPeek.cs (z15c, 2026-12-18, port chat): Steam callbacks seen at the source.
// sdiag3 (PORT-LOG 2026-12-17): no Steam callback ever reached a RawCallback entry in CallbackDispatcher.m_registeredCallbacks
// (not even 304/336 from the friends probe), so the overlay "Join game" (GameRichPresenceJoinRequested_t, 337) cannot arrive
// that way. Steamworks.NET's dispatcher pulls every callback with SteamAPI_ManualDispatch_GetNextCallback. This class puts
// an observer in the dispatcher's cached P/Invoke slot and only PEEKS: it calls the original, copies the payload of the ids it wants and returns
// the same result, so the game still gets every callback. It also keeps an id histogram (logged every 60 s while it changes).
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

namespace DinaoCoop
{
    internal static class SteamPeek
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate byte GetNextFn(int pipe, IntPtr msg);

        private static GetNextFn _orig, _hook;
        private const string Export = "SteamAPI_ManualDispatch_GetNextCallback";
        private static bool _tried;
        public static bool Installed { get; private set; }
        public static long Calls, Callbacks;
        public static readonly ConcurrentDictionary<int, int> Ids = new();
        private static readonly ConcurrentQueue<byte[]> Joins = new();
        private static readonly ConcurrentQueue<string> Errors = new();
        private static float _nextLog;
        private static long _lastLogged = -1;

        [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);

        /// <summary>Once per process, main thread, Steam up.</summary>
        public static unsafe bool Install()
        {
            if (_tried) return Installed;
            _tried = true;
            try
            {
                IntPtr m = GetModuleHandleW("steam_api64.dll");
                IntPtr f = m == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(m, Export);
                if (f == IntPtr.Zero) { Plugin.Write("steam peek: export SteamAPI_ManualDispatch_GetNextCallback missing, off"); return false; }
                var slot = DispatcherSlot();
                if (slot == IntPtr.Zero) { Plugin.Write("steam peek: unknown dispatcher layout, off"); return false; }
                _orig = Marshal.GetDelegateForFunctionPointer<GetNextFn>(f);
                _hook = Hook;
                var observer = Marshal.GetFunctionPointerForDelegate(_hook);
                // The first RunFrame normally has not happened yet. Only replace null (unresolved)
                // or this exact export. Publish the observer after both delegates are rooted.
                ref var target = ref *(IntPtr*)slot;
                var expected = Volatile.Read(ref target);
                if ((expected != IntPtr.Zero && expected != f) ||
                    Interlocked.CompareExchange(ref target, observer, expected) != expected)
                {
                    Plugin.Write("steam peek: dispatcher slot already in use, off");
                    return false;
                }
                Installed = true;
                Plugin.Write($"steam peek: GetNextCallback hooked {Installed} (join request 337 read here, game keeps every callback)");
                return Installed;
            }
            catch (Exception e)
            {
                Plugin.Write("steam peek: hook failed (" + e.GetType().Name + ": " + e.Message + ")");
                return Installed = false;
            }
        }

        // Steam 27491647, Windows x64. In g1 Dobby's near allocation for steam_api64 failed,
        // then dobby+2b62 wrote through null in Prepare. Do not patch the export. RunFrame
        // inlines the P/Invoke and reads a single aligned pointer in GameAssembly's .data.
        // Fail closed on a different image, name or load/store pair (recheck on game updates).
        private static IntPtr DispatcherSlot()
        {
            var ga = GetModuleHandleW("GameAssembly.dll");
            if (ga == IntPtr.Zero || IntPtr.Size != 8) return IntPtr.Zero;
            var pe = ga + Marshal.ReadInt32(ga, 0x3c);
            if (Marshal.ReadInt32(pe, 8) != 0x6b248adb || Marshal.ReadInt32(pe, 0x50) != 0x63d9000)
                return IntPtr.Zero;
            const int slot = 0x5b1ffd8, name = 0x4a654b0;
            bool Ref(int at, int opcode, int dest) =>
                (Marshal.ReadInt32(ga, at) & 0xffffff) == opcode && at + 7 + Marshal.ReadInt32(ga, at + 3) == dest;
            if (!Ref(0x56d6dc, 0x2d8d4c, name) || !Ref(0x56d71e, 0x058b48, slot) || !Ref(0x56d787, 0x058948, slot) ||
                Marshal.PtrToStringAnsi(ga + name, Export.Length) != Export) return IntPtr.Zero;
            return ga + slot;
        }

        // CallbackMsg_t (x64): int m_hSteamUser @0, int m_iCallback @4, byte* m_pubParam @8, int m_cubParam @16
        private static byte Hook(int pipe, IntPtr msg)
        {
            byte r = _orig(pipe, msg);
            try
            {
                Calls++;
                if (r == 0 || msg == IntPtr.Zero) return r;
                Callbacks++;
                int id = Marshal.ReadInt32(msg, 4);
                Ids.AddOrUpdate(id, 1, (_, n) => n + 1);
                if (id == 337)
                {
                    IntPtr p = Marshal.ReadIntPtr(msg, 8);
                    int n = Marshal.ReadInt32(msg, 16);
                    if (p != IntPtr.Zero && n >= 8 + 256) { var b = new byte[8 + 256]; Marshal.Copy(p, b, 0, b.Length); Joins.Enqueue(b); }
                    else Errors.Enqueue($"337 with size {n}");
                }
            }
            catch (Exception e) { Errors.Enqueue(e.Message); }
            return r;
        }

        /// <summary>Main thread, every frame: hands join requests to SteamJoin, logs errors and the id histogram.</summary>
        public static void Drain()
        {
            if (!Installed) return;
            while (Errors.TryDequeue(out var e)) Plugin.Write("steam peek: " + e);
            while (Joins.TryDequeue(out var b))
            {
                IntPtr p = Marshal.AllocHGlobal(b.Length);
                try { Marshal.Copy(b, 0, p, b.Length); SteamJoin.FromPeek(p); }
                finally { Marshal.FreeHGlobal(p); }
            }
            float now = Time.realtimeSinceStartup;
            if (now < _nextLog) return;
            _nextLog = now + 60f;
            if (Callbacks == _lastLogged) return;
            _lastLogged = Callbacks;
            Plugin.Write($"steam peek: calls {Calls}, callbacks {Callbacks}, ids " +
                string.Join(" ", Ids.OrderByDescending(kv => kv.Value).Take(20).Select(kv => $"{kv.Key}:{kv.Value}")));
        }

        /// <summary>Test: run a fake 337 through the same path as a peeked one.</summary>
        public static void FakeJoin(ulong friend, string connect)
        {
            var d = new byte[8 + 256];
            BitConverter.GetBytes(friend).CopyTo(d, 0);
            var s = System.Text.Encoding.UTF8.GetBytes(connect);
            Array.Copy(s, 0, d, 8, Math.Min(s.Length, 255));
            Joins.Enqueue(d);
        }
    }
}
