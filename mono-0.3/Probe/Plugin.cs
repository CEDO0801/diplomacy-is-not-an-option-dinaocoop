using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Unity.Entities;
using UnityEngine;

namespace DinaoCoop.Probe
{
    /// <summary>
    /// Research probe for the test copy only: keeps the window on the test monitor, dumps the game's ECS
    /// worlds and system tree, and logs every command entity the game creates and when it disappears.
    /// </summary>
    [BepInPlugin(Guid, "DINAO Coop Probe", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "coop.dinao.probe";
        internal static ManualLogSource Log;
        internal static StreamWriter File;

        internal static ConfigEntry<bool> ForceWindow;
        internal static ConfigEntry<bool> MuteAudio;
        internal static ConfigEntry<int> WindowX, WindowY, WindowWidth, WindowHeight;
        internal static ConfigEntry<int> MonitorLeft, MonitorTop, MonitorWidth, MonitorHeight;

        private void Awake()
        {
            Log = Logger;
            ForceWindow = Config.Bind("Window", "ForceWindow", true, "Keep the game in a window on the test monitor.");
            WindowX = Config.Bind("Window", "X", -2560 + 160, "Window left (virtual desktop pixels).");
            WindowY = Config.Bind("Window", "Y", 120, "Window top.");
            WindowWidth = Config.Bind("Window", "Width", 1280, "Client width.");
            WindowHeight = Config.Bind("Window", "Height", 720, "Client height.");
            MonitorLeft = Config.Bind("Window", "MonitorLeft", -2560, "Test monitor bounds: left.");
            MonitorTop = Config.Bind("Window", "MonitorTop", 0, "Test monitor bounds: top.");
            MonitorWidth = Config.Bind("Window", "MonitorWidth", 2560, "Test monitor bounds: width.");
            MonitorHeight = Config.Bind("Window", "MonitorHeight", 1440, "Test monitor bounds: height.");

            MuteAudio = Config.Bind("Audio", "Mute", true, "Test copies only: mute all game sound (FMOD master and Unity audio).");
            Driver.Port = Config.Bind("Driver", "Port", 47811, "Local control port for the test bot (127.0.0.1 only).").Value;
            string path = Path.Combine(Paths.BepInExRootPath, "dinao_probe.log");
            File = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
            Write($"probe start {DateTime.Now:yyyy-MM-dd HH:mm:ss}, unity {Application.unityVersion}, product '{Application.productName}', data '{Application.persistentDataPath}'");

            var go = new GameObject("DinaoCoopProbeRunner") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<ProbeRunner>();
            go.AddComponent<Driver>();
            try { new HarmonyLib.Harmony(Guid).PatchAll(typeof(Plugin).Assembly); }
            catch (Exception e) { Write($"harmony failed: {e}"); }
        }

        internal static void Write(string line)
        {
            string stamped = $"[{Time.frameCount,7} {Time.realtimeSinceStartup,8:F2}] {line}";
            try { File?.WriteLine(stamped); } catch { }
            Log?.LogInfo(line);
        }
    }

    /// <summary>Test copies only: silence FMOD (the game's sound engine) and Unity audio.</summary>
    internal static class AudioMute
    {
        public static void Apply(ref bool logged)
        {
            AudioListener.volume = 0f;
            try
            {
                // do not create FMOD ourselves: wait until the game has initialised it
                if (!FMODUnity.RuntimeManager.IsInitialized) return;
                FMODUnity.RuntimeManager.MuteAllEvents(true);
                var r = FMODUnity.RuntimeManager.CoreSystem.getMasterChannelGroup(out FMOD.ChannelGroup master);
                if (r == FMOD.RESULT.OK) master.setMute(true);
                if (!logged) { Plugin.Write($"audio muted (fmod master {r})"); logged = true; }
            }
            catch (Exception e)
            {
                if (!logged) Plugin.Write($"audio mute: fmod not ready yet ({e.GetType().Name})");
            }
        }
    }

    internal class ProbeRunner : MonoBehaviour
    {
        private World _hooked;
        private float _nextWindowCheck;
        private float _nextWorldReport;
        private int _windowFixes;
        private float _nextMute;
        private bool _muteLogged;

        private void Update()
        {
            if (Plugin.MuteAudio.Value && Time.realtimeSinceStartup >= _nextMute)
            {
                _nextMute = Time.realtimeSinceStartup + 0.5f;
                AudioMute.Apply(ref _muteLogged);
            }

            if (Plugin.ForceWindow.Value && Time.realtimeSinceStartup >= _nextWindowCheck)
            {
                _nextWindowCheck = Time.realtimeSinceStartup + 1f;
                try { WindowKeeper.Enforce(ref _windowFixes); }
                catch (Exception e) { Plugin.Write($"window check failed: {e.Message}"); }
            }

            try { Hook(); }
            catch (Exception e)
            {
                Plugin.Write($"hook failed: {e}");
                _hooked = null;
                enabled = false;
            }
        }

        private void Hook()
        {
            if (_hooked != null && _hooked.IsCreated) return;
            _hooked = null;

            foreach (var world in World.All)
            {
                if (!world.IsCreated) continue;
                var input = world.GetExistingSystem<Systems.GameStateSystems.UIInputHandler>();
                if (input == null) continue;

                Plugin.Write($"worlds: {WorldNames()}");
                Plugin.Write($"hooking world '{world.Name}'");
                DumpTree(world);
                CommandTracker.Init(world.EntityManager);

                var sim = world.GetExistingSystem<SimulationSystemGroup>();
                var init = world.GetExistingSystem<InitializationSystemGroup>();
                var pres = world.GetExistingSystem<PresentationSystemGroup>();
                var inputGroup = FindParent(world, input) ?? sim;
                Plugin.Write($"UIInputHandler is in '{inputGroup.GetType().FullName}'");

                Add(world, init, typeof(ProbeInitLast));
                Add(world, init, typeof(TimeCommandSystem));
                Add(world, sim, typeof(ProbeSimFirst));
                Add(world, inputGroup, typeof(ProbeAfterInput));
                Add(world, sim, typeof(ProbeSimLast));
                Add(world, pres, typeof(ProbePresLast));
                _hooked = world;
                return;
            }

            if (Time.realtimeSinceStartup >= _nextWorldReport)
            {
                _nextWorldReport = Time.realtimeSinceStartup + 10f;
                Plugin.Write($"waiting for game world; worlds: [{WorldNames()}]");
            }
        }

        private static string WorldNames()
        {
            var names = new List<string>();
            foreach (var w in World.All) names.Add($"'{w.Name}'");
            return string.Join(", ", names);
        }

        private static List<ComponentSystemBase> SystemsOf(World world)
        {
            var list = new List<ComponentSystemBase>();
            foreach (var s in world.Systems) list.Add(s);
            return list;
        }

        private static void Add(World world, ComponentSystemGroup group, Type probeType)
        {
            if (group == null) { Plugin.Write($"no group for {probeType.Name}"); return; }
            var sys = world.GetOrCreateSystem(probeType);
            group.AddSystemToUpdateList(sys);
            group.SortSystems();
            Plugin.Write($"added {probeType.Name} to {group.GetType().Name}");
        }

        private static ComponentSystemGroup FindParent(World world, ComponentSystemBase target)
        {
            foreach (var s in SystemsOf(world))
                if (s is ComponentSystemGroup g && Children(g).Contains(target))
                    return g;
            return null;
        }

        private static void DumpTree(World world)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"system tree of world '{world.Name}' ({world.Systems.Count} systems):");
            var roots = new ComponentSystemBase[]
            {
                world.GetExistingSystem<InitializationSystemGroup>(),
                world.GetExistingSystem<SimulationSystemGroup>(),
                world.GetExistingSystem<PresentationSystemGroup>(),
            };
            var visited = new HashSet<ComponentSystemBase>();
            foreach (var r in roots) if (r != null) DumpNode(sb, r, 1, visited);
            var orphans = SystemsOf(world).Where(s => !visited.Contains(s)).Select(s => s.GetType().FullName).ToList();
            sb.AppendLine($"  systems not in the three root groups: {orphans.Count}");
            foreach (var o in orphans) sb.AppendLine("    " + o);
            Plugin.Write(sb.ToString());
        }

        private static List<ComponentSystemBase> Children(ComponentSystemGroup g)
        {
            var list = new List<ComponentSystemBase>();
            var src = g.Systems;
            for (int i = 0; i < src.Count; i++) list.Add(src[i]);
            return list;
        }

        private static void DumpNode(StringBuilder sb, ComponentSystemBase s, int depth, HashSet<ComponentSystemBase> visited)
        {
            visited.Add(s);
            sb.Append(' ', depth * 2).Append(s.GetType().FullName);
            if (!s.Enabled) sb.Append(" [disabled]");
            sb.AppendLine();
            if (s is ComponentSystemGroup g)
                foreach (var c in Children(g)) DumpNode(sb, c, depth + 1, visited);
        }
    }

    /// <summary>Finds all command components and reports each command entity's life.</summary>
    internal static class CommandTracker
    {
        private class Info
        {
            public string FirstProbe, LastProbe, Components, Data;
            public int FirstFrame, LastFrame;
        }

        private static readonly Dictionary<Entity, Info> Tracked = new Dictionary<Entity, Info>();
        private static readonly Dictionary<string, int> Counts = new Dictionary<string, int>();
        private static EntityQuery _commands, _selected;
        private static float _nextSummary;
        private static int _detailedThisSecond;
        private static float _second;
        private static bool _ready;

        public static void Init(EntityManager em)
        {
            var types = new List<ComponentType>();
            var asm = typeof(Systems.GameStateSystems.UIInputHandler).Assembly;
            foreach (var t in asm.GetTypes())
            {
                if (!t.IsValueType || t.Namespace == null || !t.Namespace.StartsWith("Components.Commands")) continue;
                if (!typeof(IComponentData).IsAssignableFrom(t) && !typeof(IBufferElementData).IsAssignableFrom(t)) continue;
                try { types.Add(ComponentType.ReadOnly(t)); }
                catch (Exception e) { Plugin.Write($"skip {t.FullName}: {e.Message}"); }
            }
            Plugin.Write($"command component types in query: {types.Count}");
            _commands = em.CreateEntityQuery(new EntityQueryDesc
            {
                Any = types.ToArray(),
                Options = EntityQueryOptions.IncludeDisabled | EntityQueryOptions.IncludePrefab,
            });
            _selected = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.Selected>());
            _ready = true;
        }

        public static void Observe(EntityManager em, string probe)
        {
            if (!_ready) return;
            int frame = Time.frameCount;
            using (var arr = _commands.ToEntityArray(Unity.Collections.Allocator.Temp))
            {
                var present = new HashSet<Entity>();
                foreach (var e in arr)
                {
                    present.Add(e);
                    if (Tracked.TryGetValue(e, out var info))
                    {
                        info.LastProbe = probe;
                        info.LastFrame = frame;
                        continue;
                    }
                    info = new Info { FirstProbe = probe, LastProbe = probe, FirstFrame = frame, LastFrame = frame };
                    info.Components = Describe(em, e, out info.Data);
                    Tracked[e] = info;
                    Count(info.Components);
                    if (Detailed(info.Components))
                        Plugin.Write($"NEW {e} at {probe}: [{info.Components}] {info.Data} selected={_selected.CalculateEntityCount()}");
                }

                List<Entity> gone = null;
                foreach (var kv in Tracked)
                    if (!present.Contains(kv.Key)) (gone ??= new List<Entity>()).Add(kv.Key);
                if (gone != null)
                    foreach (var e in gone)
                    {
                        var info = Tracked[e];
                        if (Detailed(info.Components))
                            Plugin.Write($"GONE {e} before {probe} (frame {frame}); lived {info.FirstProbe}@{info.FirstFrame} .. {info.LastProbe}@{info.LastFrame}: [{info.Components}]");
                        Tracked.Remove(e);
                    }
            }

            if (Time.realtimeSinceStartup >= _nextSummary)
            {
                _nextSummary = Time.realtimeSinceStartup + 15f;
                if (Counts.Count > 0)
                    Plugin.Write("command counts so far: " + string.Join("; ", Counts.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}")));
                Plugin.Write($"tracked now: {Tracked.Count}, selected: {_selected.CalculateEntityCount()}");
            }
        }

        private static bool Detailed(string comps)
        {
            if (Time.realtimeSinceStartup >= _second) { _second = Time.realtimeSinceStartup + 1f; _detailedThisSecond = 0; }
            if (comps.StartsWith("Camera") || comps.Contains("CameraUpdateData")) return false;
            return ++_detailedThisSecond <= 40;
        }

        private static void Count(string comps)
        {
            Counts.TryGetValue(comps, out int n);
            Counts[comps] = n + 1;
        }

        private static string Describe(EntityManager em, Entity e, out string data)
        {
            var parts = new List<string>();
            var dataParts = new List<string>();
            using (var types = em.GetComponentTypes(e, Unity.Collections.Allocator.Temp))
            {
                foreach (var ct in types)
                {
                    var t = ct.GetManagedType();
                    parts.Add(t == null ? $"#{ct.TypeIndex}" : Short(t));
                }
            }
            try
            {
                if (em.HasComponent<Components.Commands.CommandGroundPositionData>(e))
                    dataParts.Add($"pos={em.GetComponentData<Components.Commands.CommandGroundPositionData>(e).value}");
                if (em.HasComponent<Components.Commands.CommandTargetData>(e))
                    dataParts.Add($"target={em.GetComponentData<Components.Commands.CommandTargetData>(e).value}");
                if (em.HasComponent<Components.Commands.CommandParameterData>(e))
                    dataParts.Add($"param={em.GetComponentData<Components.Commands.CommandParameterData>(e).parameter}");
            }
            catch (Exception ex) { dataParts.Add("data error " + ex.Message); }
            parts.Sort(StringComparer.Ordinal);
            data = string.Join(" ", dataParts);
            return string.Join(",", parts);
        }

        private static string Short(Type t)
        {
            string n = t.FullName ?? t.Name;
            const string p = "Components.Commands.";
            return n.StartsWith(p) ? n.Substring(p.Length) : t.Name;
        }
    }

    public abstract class ProbeBase : SystemBase
    {
        protected abstract string ProbeName { get; }
        protected override void OnUpdate() => CommandTracker.Observe(EntityManager, ProbeName);
    }

    [DisableAutoCreation, UpdateInGroup(typeof(InitializationSystemGroup), OrderLast = true)]
    public class ProbeInitLast : ProbeBase { protected override string ProbeName => "InitLast"; }

    /// <summary>
    /// Test driver: creates the TimeControlCommand at the START of the initialization phase, right before the game's
    /// time system reads it. Made in the simulation phase it was sometimes destroyed in the same frame before being
    /// read (system order is not stable), seen 2026-11-25 with 10k units.
    /// </summary>
    [DisableAutoCreation, UpdateInGroup(typeof(InitializationSystemGroup), OrderFirst = true)]
    public class TimeCommandSystem : SystemBase
    {
        /// <summary>Generic command for the driver: (command type, parameter or null, ground position or null).</summary>
        public static readonly System.Collections.Concurrent.ConcurrentQueue<(Type type, int? param, Unity.Mathematics.float2? pos)> Pending =
            new System.Collections.Concurrent.ConcurrentQueue<(Type, int?, Unity.Mathematics.float2?)>();

        /// <summary>Like Pending, but made right after the game's UI input handler, where the real UI makes building
        /// commands (made in the init phase, a building command is used up before the co-op capture sees it).</summary>
        public static readonly System.Collections.Concurrent.ConcurrentQueue<(Type type, int? param, Unity.Mathematics.float2? pos)> LatePending =
            new System.Collections.Concurrent.ConcurrentQueue<(Type, int?, Unity.Mathematics.float2?)>();

        public static Entity NextTarget;

        public static void Make(EntityManager em, (Type type, int? param, Unity.Mathematics.float2? pos) c, string phase)
        {
            var types = new List<ComponentType> { ComponentType.ReadWrite<Components.Commands.CommandDataTag>(), ComponentType.ReadWrite(c.type) };
            if (c.param.HasValue) types.Add(ComponentType.ReadWrite<Components.Commands.CommandParameterData>());
            if (c.pos.HasValue) types.Add(ComponentType.ReadWrite<Components.Commands.CommandGroundPositionData>());
            var ce = em.CreateEntity(types.ToArray());
            if (c.param.HasValue) em.SetComponentData(ce, Components.Commands.CommandParameterData.Get(c.param.Value));
            if (c.pos.HasValue) em.SetComponentData(ce, Components.Commands.CommandGroundPositionData.Get(c.pos.Value));
            if (NextTarget != Entity.Null) { em.AddComponentData(ce, new Components.Commands.CommandTargetData { value = NextTarget }); NextTarget = Entity.Null; }
            Plugin.Write($"driver: {c.type.Name} param {c.param} pos {c.pos} as {ce} ({phase})");
        }

        protected override void OnUpdate()
        {
            while (Pending.TryDequeue(out var c)) Make(EntityManager, c, "init phase");
            int v = ProbeAfterInput.PendingTimeCommand;
            if (v < 0) return;
            ProbeAfterInput.PendingTimeCommand = -1;
            var e = EntityManager.CreateEntity(ComponentType.ReadWrite<Components.Commands.CommandDataTag>(),
                ComponentType.ReadWrite<Components.Commands.CommandParameterData>(),
                ComponentType.ReadWrite<Components.Commands.TimeControlCommand>());
            EntityManager.SetComponentData(e, Components.Commands.CommandParameterData.Get(v));
            Plugin.Write($"driver: TimeControlCommand({v}) as {e} (init phase)");
        }
    }

    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup), OrderFirst = true)]
    public class ProbeSimFirst : ProbeBase { protected override string ProbeName => "SimFirst"; }

    [DisableAutoCreation, UpdateAfter(typeof(Systems.GameStateSystems.UIInputHandler))]
    /// <summary>
    /// Test only: the host remembers every unit's position for the last ~2 s of session time, so a guest position
    /// can be compared with the host position at EXACTLY the guest's session time (interpolated between frames).
    /// </summary>
    public static class History
    {
        public static bool On;
        public struct Rec { public float X, Z, Hp; public int Obj; public string Cat; }
        public class Frame { public float T; public Dictionary<Entity, Rec> Map = new Dictionary<Entity, Rec>(); }
        public static readonly List<Frame> Frames = new List<Frame>();

        /// <summary>Session time at the end of the last frame: the time the current Translation values belong to.
        /// (The driver answers in MonoBehaviour.Update, after the clock moved on but before this frame's simulation.)</summary>
        public static float PositionsTime = -1f;

        public static void Record(EntityManager em)
        {
            var stq = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.CurrentSessionTimeSingleton>());
            if (stq.CalculateEntityCount() == 1) PositionsTime = stq.GetSingleton<Components.SingletonComponents.CurrentSessionTimeSingleton>().elapsedTime;
            if (!On) return;
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<Unity.Transforms.Translation>(), ComponentType.ReadOnly<Components.RawComponents.ObjectId>());
            var sq = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.CurrentSessionTimeSingleton>());
            if (sq.CalculateEntityCount() != 1) return;
            float t = sq.GetSingleton<Components.SingletonComponents.CurrentSessionTimeSingleton>().elapsedTime;
            if (Frames.Count > 0 && Frames[Frames.Count - 1].T == t) return; // paused: nothing new
            var f = new Frame { T = t };
            using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                foreach (var e in arr)
                {
                    string cat = Driver.Category(em, e);
                    if (cat == null) continue;
                    var p = em.GetComponentData<Unity.Transforms.Translation>(e).Value;
                    float hp = em.HasComponent<Components.Health>(e) ? em.GetComponentData<Components.Health>(e).currentHealth : -1f;
                    f.Map[e] = new Rec { X = p.x, Z = p.z, Hp = hp, Obj = em.GetComponentData<Components.RawComponents.ObjectId>(e).value, Cat = cat };
                }
            Frames.Add(f);
            while (Frames.Count > 2 && Frames[Frames.Count - 1].T - Frames[0].T > 2.5f) Frames.RemoveAt(0);
        }
    }

    public class ProbeAfterInput : ProbeBase
    {
        public static int PendingTimeCommand = -1;
        protected override string ProbeName => "AfterInput";

        protected override void OnUpdate()
        {
            while (TimeCommandSystem.LatePending.TryDequeue(out var c)) TimeCommandSystem.Make(EntityManager, c, "after input");
            if (false && PendingTimeCommand >= 0)
            {
                var e = EntityManager.CreateEntity(ComponentType.ReadWrite<Components.Commands.CommandDataTag>(),
                    ComponentType.ReadWrite<Components.Commands.CommandParameterData>(),
                    ComponentType.ReadWrite<Components.Commands.TimeControlCommand>());
                EntityManager.SetComponentData(e, Components.Commands.CommandParameterData.Get(PendingTimeCommand));
                Plugin.Write($"driver: TimeControlCommand({PendingTimeCommand}) as {e}");
                PendingTimeCommand = -1;
            }
            base.OnUpdate();
        }
    }

    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup), OrderLast = true)]
    public class ProbeSimLast : ProbeBase { protected override string ProbeName => "SimLast"; }

    [DisableAutoCreation, UpdateInGroup(typeof(PresentationSystemGroup), OrderLast = true)]
    public class ProbePresLast : ProbeBase
    {
        protected override string ProbeName => "PresLast";
        protected override void OnUpdate()
        {
            History.Record(EntityManager);
            base.OnUpdate();
        }
    }

    /// <summary>Keeps this process's window windowed and on the test monitor.</summary>
    internal static class WindowKeeper
    {
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

        private static IntPtr _hwnd;

        public static void Enforce(ref int fixes)
        {
            if (Screen.fullScreenMode != FullScreenMode.Windowed || Screen.width != Plugin.WindowWidth.Value || Screen.height != Plugin.WindowHeight.Value)
            {
                Plugin.Write($"window was {Screen.fullScreenMode} {Screen.width}x{Screen.height}; setting windowed {Plugin.WindowWidth.Value}x{Plugin.WindowHeight.Value}");
                Screen.SetResolution(Plugin.WindowWidth.Value, Plugin.WindowHeight.Value, FullScreenMode.Windowed);
                return; // move on the next check, after the mode change
            }

            if (_hwnd == IntPtr.Zero) _hwnd = FindOwnWindow();
            if (_hwnd == IntPtr.Zero || !GetWindowRect(_hwnd, out var r)) return;

            int left = Plugin.MonitorLeft.Value, top = Plugin.MonitorTop.Value;
            int right = left + Plugin.MonitorWidth.Value, bottom = top + Plugin.MonitorHeight.Value;
            const int tol = 16;
            bool inside = r.Left >= left - tol && r.Right <= right + tol && r.Top >= top - tol && r.Bottom <= bottom + tol;
            if (inside) return;
            if (fixes++ < 50) Plugin.Write($"moving window from {r.Left},{r.Top} to {Plugin.WindowX.Value},{Plugin.WindowY.Value}");
            SetWindowPos(_hwnd, IntPtr.Zero, Plugin.WindowX.Value, Plugin.WindowY.Value, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        private static IntPtr FindOwnWindow()
        {
            uint me = (uint)Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != me || !IsWindowVisible(h)) return true;
                var sb = new StringBuilder(64);
                GetClassName(h, sb, sb.Capacity);
                if (sb.ToString() != "UnityWndClass") return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }
    }
}
