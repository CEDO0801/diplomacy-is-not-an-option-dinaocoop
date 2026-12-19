// Driver.cs (0.4.0 port, owner: port chat). Replaces the 12 own SystemBase classes of 0.3.x (an injected SystemBase crashes
// under IL2CPP, PORT-LOG runs 20/22). Every former system becomes a static method registered in a slot; the slot runs inside
// an existing game system or group update, so ECS calls are allowed there (system context, spike run 18/21).
// Shared file: helpers do not edit it. A helper file registers its handlers in its own static Register() method,
// which the port chat calls from Plugin.Load.
using System;
using System.Collections.Generic;
using HarmonyLib;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>Where a handler runs. Mapping from the old [UpdateInGroup]/[UpdateAfter]/[UpdateBefore] attributes:</summary>
    public enum Slot
    {
        /// <summary>InitializationSystemGroup, OrderFirst (old GuestInitCommandSystem, HostInitCommandSystem).</summary>
        InitFirst,
        /// <summary>InitializationSystemGroup, OrderLast (old ActionSnapshotSystem).</summary>
        InitLast,
        /// <summary>SimulationSystemGroup, after UIInputHandler and before UIBridge (old GuestCapture/GuestApply/HostApply).</summary>
        AfterInput,
        /// <summary>SimulationSystemGroup, before TransformSystemGroup (old GuestPuppetSystem, GuestMirrorSystem).</summary>
        BeforeTransforms,
        /// <summary>TransformSystemGroup start (old ChildGuardSystem: after ParentSystem, before the local-to-world pass).</summary>
        TransformsFirst,
        /// <summary>SimulationSystemGroup, OrderLast (old HostSnapshot, HostMirror, HostJoin, RestoreSelection).</summary>
        SimLast,
    }

    public static class Driver
    {
        sealed class Handler { public Slot Slot; public int Order; public string Name; public Action<World> Fn; public int Errors; public long Calls; }

        static readonly List<Handler>[] _slots = new List<Handler>[Enum.GetValues(typeof(Slot)).Length];
        static readonly Dictionary<IntPtr, int> _groupKind = new(); // group system pointer -> 0 other, 1 init, 2 sim, 3 transforms
        public static int Frames;

        /// <summary>Register a per-frame handler. Lower order runs first; same order runs in registration order.
        /// The handler gets the world whose group is updating (check w == World.DefaultGameObjectInjectionWorld if needed).</summary>
        public static void On(Slot slot, int order, string name, Action<World> fn)
        {
            var l = _slots[(int)slot] ??= new List<Handler>();
            l.Add(new Handler { Slot = slot, Order = order, Name = name, Fn = fn });
            l.Sort((a, b) => a.Order.CompareTo(b.Order)); // List.Sort is not stable; keep orders unique per slot
        }

        static void Run(Slot slot, World w)
        {
            var l = _slots[(int)slot];
            if (l == null) return;
            for (int i = 0; i < l.Count; i++)
            {
                var h = l[i];
                h.Calls++;
                Watchdog.Where = h.Name;
                try { h.Fn(w); }
                catch (Exception e)
                {
                    // never let an exception reach native code (crash); log the first 5 per handler
                    if (h.Errors++ < 5) Plugin.Log.LogError($"driver {slot}/{h.Name}: {e}");
                }
                Watchdog.Where = null;
            }
        }

        public static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(ComponentSystemGroup), "OnUpdate"),
                    new HarmonyMethod(typeof(Driver), nameof(GroupPrefix)), new HarmonyMethod(typeof(Driver), nameof(GroupPostfix)));
            h.Patch(AccessTools.Method(typeof(Il2CppSystems.GameStateSystems.UIInputHandler), "OnUpdateSimulation"),
                    new HarmonyMethod(typeof(Driver), nameof(InputPrefix)), new HarmonyMethod(typeof(Driver), nameof(InputPostfix)));
        }

        static int Kind(ComponentSystemGroup g)
        {
            var p = g.Pointer;
            if (_groupKind.TryGetValue(p, out int k)) return k;
            string n = g.GetIl2CppType().FullName;
            k = n == "Unity.Entities.InitializationSystemGroup" ? 1 : n == "Unity.Entities.SimulationSystemGroup" ? 2
              : n == "Unity.Transforms.TransformSystemGroup" ? 3 : 0;
            _groupKind[p] = k;
            return k;
        }

        static void GroupPrefix(ComponentSystemGroup __instance)
        {
            try
            {
                switch (Kind(__instance))
                {
                    case 1: Frames++; Run(Slot.InitFirst, __instance.World); break;
                    case 3: Run(Slot.BeforeTransforms, __instance.World); Run(Slot.TransformsFirst, __instance.World); break;
                }
            }
            catch (Exception e) { Plugin.Log.LogError("driver group prefix: " + e); }
        }

        static void GroupPostfix(ComponentSystemGroup __instance)
        {
            try
            {
                switch (Kind(__instance))
                {
                    case 1: Run(Slot.InitLast, __instance.World); break;
                    case 2: Run(Slot.SimLast, __instance.World); break;
                }
            }
            catch (Exception e) { Plugin.Log.LogError("driver group postfix: " + e); }
        }

        /// <summary>Test hook: runs right before UIInputHandler reads input (TestApi "act" adds player actions here).</summary>
        public static Action<Il2CppSystems.GameStateSystems.UIInputHandler> BeforeInput;

        static void InputPrefix(Il2CppSystems.GameStateSystems.UIInputHandler __instance)
        {
            try { BeforeInput?.Invoke(__instance); }
            catch (Exception e) { Plugin.Log.LogError("driver input prefix: " + e); }
            // H2: the replay state belongs to one world; a new world drops it before anything touches a component
            try { if (Plugin.Role != Role.Off) { ReplaySession.Check(__instance.World); Replay.RestoreBeforeInput(__instance.World.EntityManager); } }
            catch (Exception e) { Guard.Report("RestoreBeforeInput", e); }
        }

        static void InputPostfix(Il2CppSystems.GameStateSystems.UIInputHandler __instance)
        {
            try { Run(Slot.AfterInput, __instance.World); }
            catch (Exception e) { Plugin.Log.LogError("driver input postfix: " + e); }
        }

        /// <summary>Register a former SystemBase class (now a plain CoopSystem) in a slot. OnCreate runs once per world, on the
        /// first update in system context; OnUpdate runs every frame while Enabled.</summary>
        public static T Add<T>(Slot slot, int order, T sys) where T : CoopSystem
        {
            On(slot, order, typeof(T).Name, w => sys.Tick(w));
            return sys;
        }

        /// <summary>One line per handler: calls and errors (for logs and bot checks).</summary>
        public static string Stats()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var l in _slots)
                if (l != null) foreach (var h in l) sb.Append($"{h.Slot}/{h.Name} calls={h.Calls} err={h.Errors}; ");
            return sb.ToString();
        }
    }

    /// <summary>Stand-in for SystemBase so the old system bodies port with few changes. NOT an ECS system: no
    /// queries, no GetSingleton, no Entities.ForEach. Use Ecs.* with the EntityManager below.</summary>
    public abstract class CoopSystem
    {
        protected World World { get; private set; }
        protected EntityManager EntityManager;
        public bool Enabled = true;
        World _created;

        internal void Tick(World w)
        {
            if (w == null || !w.IsCreated) return;
            World = w;
            EntityManager = w.EntityManager;
            if (_created == null || _created.Pointer != w.Pointer || !_created.IsCreated)
            {
                if (_created != null) OnDestroy();
                _created = w;
                OnCreate();
            }
            if (Enabled) OnUpdate();
        }

        /// <summary>World elapsed seconds (native get_Time, the managed Time property is not usable here).</summary>
        protected double ElapsedTime => Ecs.WorldTime(World).ElapsedTime;
        protected float DeltaTime => Ecs.WorldTime(World).DeltaTime;

        protected virtual void OnCreate() { }
        protected virtual void OnDestroy() { }
        protected abstract void OnUpdate();
    }

    /// <summary>0.4.0 test aid (pair4: the guest froze after the keyframe, process alive, no log). A background thread
    /// notices when Runner.Update stops beating and writes which Driver handler was running (null: game code or a patch)
    /// to BepInEx/dinao_watchdog.log. No Unity calls on that thread.</summary>
    internal static class Watchdog
    {
        public static volatile string Where;
        public static volatile string Phase;
        static int _beat;
        static System.Threading.Thread _t;

        public static void Beat() => System.Threading.Interlocked.Increment(ref _beat);

        public static void Start(string dir)
        {
            if (_t != null) return;
            string path = System.IO.Path.Combine(dir, "dinao_watchdog.log");
            _t = new System.Threading.Thread(() =>
            {
                int last = -1; var since = DateTime.UtcNow; int reported = 0;
                void W(string l) { try { System.IO.File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {l}\n"); } catch { } }
                W("watchdog on");
                while (true)
                {
                    System.Threading.Thread.Sleep(500);
                    int b = System.Threading.Volatile.Read(ref _beat);
                    if (b != last)
                    {
                        if (reported > 0) W($"main thread resumed after {(DateTime.UtcNow - since).TotalSeconds:F1} s");
                        last = b; since = DateTime.UtcNow; reported = 0;
                        continue;
                    }
                    if (b == 0) continue; // not started yet
                    double s = (DateTime.UtcNow - since).TotalSeconds;
                    if (reported < 4 && s >= new[] { 3.0, 10.0, 30.0, 90.0 }[reported])
                    {
                        reported++;
                        W($"main thread stuck {s:F1} s (beat {b}): driver handler '{Where ?? "-"}', phase '{Phase ?? "-"}', driver frames {Driver.Frames}");
                    }
                }
            }) { IsBackground = true, Name = "dinao-watchdog" };
            _t.Start();
        }
    }
}
