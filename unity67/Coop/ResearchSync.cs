using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using DinaoCoop.Json;
using Unity.Collections;
using Unity.Entities;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;

namespace DinaoCoop
{
    /// <summary>
    /// Research (playtest 2026-11-28 #4: a research the guest started only showed on the host). The research state is
    /// not in components but in the managed ResearchContainerSingleton (native containers): current research id,
    /// progress (0..1), speed, completed researches and buildings. The host sends it twice a second when it changed;
    /// the guest copies id, progress and speed. A research the host completed is completed on the guest by its own
    /// research job (current = that id, progress = 1), so unlocks and effects run there as in the single player game.
    /// </summary>
    internal static unsafe class ResearchSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        // 0.4.0: ResearchContainerSingleton is an unmanaged component now; its Container (native containers) is read
        // raw at its field offset and boxed into the interop wrapper (the copy shares the native memory)
        private static Ecs.Query _q;
        private static int _containerOff = -1;
        private static uint _align;
        private static string _lastSent;
        private static float _next;
        private static int _logged;

        private static Utility.NativeContainers.ResearchContainer Container(EntityManager em)
        {
            var ti = Ecs.TiOf<Components.SharedContainerSingletons.ResearchContainerSingleton>();
            _q ??= new Ecs.Query(Ecs.RO(ti));
            var e = _q.Single(em);
            if (e.m_RawData == 0) return null;
            if (_containerOff < 0) _containerOff = Mirror.FieldOffset<Components.SharedContainerSingletons.ResearchContainerSingleton>("Container");
            var cls = Il2CppInterop.Runtime.Il2CppClassPointerStore<Utility.NativeContainers.ResearchContainer>.NativeClassPtr;
            if (_containerOff + (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(cls, ref _align) > Ecs.Size(ti))
                throw new Exception($"ResearchContainer at {_containerOff} outside ResearchContainerSingleton ({Ecs.Size(ti)})");
            var p = (byte*)Ecs.PtrRO(em, e, ti) + _containerOff;
            return new Utility.NativeContainers.ResearchContainer(Il2CppInterop.Runtime.IL2CPP.il2cpp_value_box(cls, (IntPtr)p));
        }

        private static List<int> Items(NativeParallelHashSet<int> set)
        {
            var arr = set.ToNativeArray(Allocator.Temp);
            var list = new List<int>(arr.Length);
            for (int i = 0; i < arr.Length; i++) list.Add(arr[i]);
            arr.Dispose();
            list.Sort();
            return list;
        }

        private static List<int> Items(NativeParallelHashSet<ObjectId> set)
        {
            var arr = set.ToNativeArray(Allocator.Temp);
            var list = new List<int>(arr.Length);
            for (int i = 0; i < arr.Length; i++) list.Add(arr[i].value);
            arr.Dispose();
            list.Sort();
            return list;
        }

        public static void HostTick(EntityManager em)
        {
            if (UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.5f;
            Ecs.CompleteAllJobs(em);
            var c = Container(em);
            if (c == null) return;
            var msg = new JObject
            {
                ["t"] = "research",
                ["cur"] = c.CurrentResearchId.Value,
                ["prog"] = Math.Round(c.ResearchProgress.Value, 3),
                ["speed"] = Math.Round(c.ResearchSpeed.Value, 4),
                ["done"] = new JArray(Items(c.CompleteResearches)),
                ["bld"] = new JArray(Items(c.CompleteBuildings)),
            };
            string line = Replay.Line(msg);
            if (line == _lastSent) return;
            _lastSent = line;
            Plugin.Net.Send(line);
        }

        public static void Reset() { _lastSent = null; }

        /// <summary>Guest, every frame. Returns true when it changed something (the research UI needs a refresh).</summary>
        public static bool GuestTick(EntityManager em)
        {
            JObject latest = null;
            while (Incoming.TryDequeue(out var m)) latest = m;
            if (latest != null) _pending = latest;
            if (_pending == null) return false;
            Ecs.CompleteAllJobs(em);
            var c = Container(em);
            if (c == null) return false;
            var done = Items(c.CompleteResearches);
            // a research the host has completed and the guest not: let the guest's research job complete it now
            foreach (var id in _pending["done"].Select(x => (int)x))
                if (!done.Contains(id))
                {
                    SetRef(c.CurrentResearchId, id);
                    SetRef(c.ResearchProgress, 1f);
                    if (_logged++ < 20) Plugin.Write($"research {id} completed by the host: completing it here");
                    return true; // one per frame, the job runs in between
                }
            var bld = c.CompleteBuildings;
            var haveB = Items(bld);
            foreach (var id in _pending["bld"].Select(x => (int)x)) if (!haveB.Contains(id)) bld.Add(new ObjectId { value = id });
            SetRef(c.CurrentResearchId, (int)_pending["cur"]);
            SetRef(c.ResearchProgress, (float)_pending["prog"]);
            SetRef(c.ResearchSpeed, (float)_pending["speed"]);
            _pending = null;
            return true;
        }

        private static JObject _pending;

        // the getter hands out a copy of the NativeReference; its Value writes into the shared native memory
        private static void SetRef(NativeReference<int> r, int v) { r.Value = v; }
        private static void SetRef(NativeReference<float> r, float v) { r.Value = v; }
    }

    /// <summary>
    /// Playtest 0.3.7 #24: the research window pauses the game for both players, whoever opens it. The game pauses
    /// in SessionTimeUpdateSystem.ProcessTimeTask (task ToggleWindow) when its own UIState says a window is open and
    /// goes back to the last speed when none is. The guest reports its window; on the host that report counts as an
    /// open research window in that check, and while any research window is open no speed key or button (the host's
    /// or the guest's) runs the game on.
    /// </summary>
    internal static class ResearchWindowSync
    {
        public static bool GuestOpen;      // host: the guest's research window is open
        public static bool ToggleNeeded;   // host: make a ToggleWindow time task in the init phase
        private static bool _sent;
        private static float _resend, _lastMsg;
        private static int _blocked;

        private static bool On => Features.On("rwin");
        private static float Now => UnityEngine.Time.realtimeSinceStartup;
        private static bool OwnOpen => Il2CppSystems.GameStateSystems.GameState.UIState.researchWindowOpened;

        // 0.4.0: UIState is a static property (struct): copy, change, assign back
        private static void SetResearchWindow(bool open)
        {
            var ui = Il2CppSystems.GameStateSystems.GameState.UIState;
            ui.researchWindowOpened = open;
            Il2CppSystems.GameStateSystems.GameState.UIState = ui;
        }

        /// <summary>Guest, every frame in a game: report the window on change and every 2 s.</summary>
        public static void GuestTick()
        {
            if (!On || Plugin.Net == null || !Plugin.Net.Connected) return;
            bool open = OwnOpen;
            if (open == _sent && Now < _resend) return;
            if (open != _sent) Plugin.Write($"research window {(open ? "opened" : "closed")}: telling the host");
            _sent = open; _resend = Now + 2f;
            Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "rwin", ["o"] = open }));
        }

        /// <summary>Host: the guest's report (main thread).</summary>
        public static void Received(JObject m)
        {
            _lastMsg = Now;
            bool o = (bool)m["o"];
            if (o == GuestOpen) return;
            GuestOpen = o; ToggleNeeded = true;
            Plugin.Write($"guest research window {(o ? "open: pausing" : "closed")}");
        }

        /// <summary>Host: a forwarded guest time command that is ToggleWindow (parameter 1).</summary>
        public static bool IsGuestToggleWindow(JObject msg)
        {
            if (!On || !(msg["c"] is JArray c)) return false;
            foreach (var t in c)
            {
                var n = (string)t["n"];
                if (n == null || !n.EndsWith("CommandParameterData")) continue;
                var p = t["f"]?["parameter"];
                return p != null && (int)(float)p == (int)Utility.EnumsStorage.TimeScaleTaskType.ToggleWindow;
            }
            return false;
        }

        /// <summary>Host, init phase: a guest window that went silent (disconnect) counts as closed.</summary>
        public static void HostTick()
        {
            if (GuestOpen && (Now - _lastMsg > 6f || Plugin.Net == null || !Plugin.Net.Connected))
            {
                GuestOpen = false; ToggleNeeded = true;
                Plugin.Write("guest research window: no report, counted as closed");
            }
        }

        [HarmonyPatch(typeof(Il2CppSystems.SessionTimeUpdateSystem), "ProcessTimeTask")]
        private static class TimeTaskPatch
        {
            private static bool Prefix(Utility.EnumsStorage.TimeScaleTaskType __1, out bool __state)
            {
                __state = false;
                if (Plugin.Role != Role.Host || !On || !(GuestOpen || OwnOpen)) return true;
                if ((byte)__1 >= 2) // a speed task (pause, speeds, increase, decrease, toggle pause)
                {
                    if (_blocked++ < 20) Plugin.Write($"time task {__1} ignored: a research window is open");
                    return false;
                }
                if (GuestOpen && !OwnOpen) { SetResearchWindow(true); __state = true; }
                return true;
            }

            private static void Postfix(bool __state)
            {
                if (__state) SetResearchWindow(false);
            }
        }
    }
}
