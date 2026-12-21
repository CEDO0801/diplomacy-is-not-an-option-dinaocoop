// 0.4.6 (worker "ctrl", playtest 2026-12-21). Own file: guest attack priority (item 4b) and the guest systems that must come
// back on when the same game process hosts or plays alone after being a guest (item 1).
using System;
using System.Collections.Generic;
using DinaoCoop.Json;
using Unity.Entities;

namespace DinaoCoop
{
    internal static class Ctrl046
    {
        /// <summary>Called once from Runner.RegisterHandlers.</summary>
        internal static void Register()
        {
            // before GuestCaptureSystem (100), which sends the guest's command away and destroys it
            Driver.On(Slot.AfterInput, 50, "PrioLocal", PrioLocal.GuestTick);
            // every world, every role: Off (solo) included, so not through Runner.Add
            Driver.On(Slot.InitFirst, 50, "SimGuard", SimGuard.Tick);
        }
    }

    /// <summary>
    /// Item 4b: the attack priority button ("nearest" / "strongest") sends UnitSwitchStateCommand with parameter 1 when every
    /// selected unit hunts the nearest enemy (SelectionCommonState.AllNearestFilter), else 0. The game reads that flag from
    /// UnitSearchFilterState.currentFilter of the selection. On the guest the fight systems are off (UnitDefendSwitchSystem
    /// is in FightGroup) and the component is not mirrored, so its puppets stayed on "nearest" forever: the guest always sent
    /// 1 (playtest 2026-12-21: param 1 x10, never 0) and could never switch back. The guest now sets the filter on its own
    /// puppets the way UnitDefendSwitchSystem does (selected units + units on selected towers) for its own command and for the
    /// host's; the host does the real work.
    /// </summary>
    internal static class PrioLocal
    {
        public static int Own, FromHost, Units; // test counters (TestApi046 "prio")
        private static Ecs.Query _cmd;
        private static Il2CppSystems.GameStateSystems.GameStateArchetypesStorage _ui;
        private static IntPtr _uiWorld;

        private static bool On => Plugin.Role == Role.Guest && GuestPuppetSystem.Active && Features.On("prilocal");

        internal static void GuestTick(World w)
        {
            if (!On || w == null || w.Pointer != Runner.GameWorld || Plugin.Net == null || !Plugin.Net.Connected) return;
            var em = w.EntityManager;
            _cmd ??= new Ecs.Query(Ecs.RO<Components.Commands.UnitCommands.UnitSwitchStateCommand>(), Ecs.RO<Components.Commands.CommandParameterData>());
            if (!_cmd.Any(em)) return;
            foreach (var c in _cmd.Entities(em))
            {
                int p = Ecs.Get<Components.Commands.CommandParameterData>(em, c).parameter;
                if (p != 0 && p != 1) continue; // Stop / Hold
                int n = Set(em, Commands.Selected.Entities(em), p);
                Own++;
                Plugin.Write($"guest attack priority {(p == 1 ? "strongest" : "nearest")} set on {n} own puppets");
            }
        }

        /// <summary>Guest, puppet mode: a command the host sends (src host). Called from GuestApplySystem.</summary>
        internal static void HostCommand(EntityManager em, JObject m)
        {
            if (!On || Commands.InMapper == null) return;
            var c = (JArray)m["c"];
            if (!Commands.Has(c, "UnitSwitchStateCommand")) return;
            int p = -1;
            foreach (JObject jc in c)
                if (((string)jc["n"])?.EndsWith(".CommandParameterData") == true) p = (int?)jc["f"]?["parameter"] ?? -1;
            if (p != 0 && p != 1) return;
            var sel = new List<Entity>();
            foreach (var id in (JArray)m["sel"]) { var e = Commands.InMapper((string)id); if (e != Entity.Null) sel.Add(e); }
            int n = Set(em, sel.ToArray(), p);
            FromHost++;
            Plugin.Write($"host attack priority {(p == 1 ? "strongest" : "nearest")} set on {n} puppets");
        }

        private static int Set(EntityManager em, Entity[] sel, int p)
        {
            var f = p == 1 ? Utility.EnumsStorage.UnitSearchFilter.DefendPriority : Utility.EnumsStorage.UnitSearchFilter.Defend;
            int n = 0;
            foreach (var e in sel)
            {
                if (!Safe.Alive(em, e)) continue;
                n += SetOne(em, e, f);
                // a selected tower: the units standing on it (UpdateSelectedTowerUnitsDefendFilterJob)
                if (!Ecs.Has<Components.TowerPlaceReference>(em, e)) continue;
                var place = Ecs.Get<Components.TowerPlaceReference>(em, e).Value;
                if (place == Entity.Null || !Ecs.Exists(em, place) || !Ecs.Has<Components.PlaceElement>(em, place)) continue;
                foreach (var pe in Ecs.Buf<Components.PlaceElement>(em, place))
                    if (pe.Unit != Entity.Null && Safe.Alive(em, pe.Unit)) n += SetOne(em, pe.Unit, f);
            }
            Units += n;
            if (_uiWorld != em.m_EntityDataAccess) { _ui = new Il2CppSystems.GameStateSystems.GameStateArchetypesStorage(em); _uiWorld = em.m_EntityDataAccess; }
            // what UpdateSelectedUnitDefendStateJob asks for: the selection panel reads the new filter
            _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings);
            _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Units);
            return n;
        }

        private static int SetOne(EntityManager em, Entity e, Utility.EnumsStorage.UnitSearchFilter f)
        {
            if (!Ecs.Has<Components.UnitSearchFilterState>(em, e)) return 0;
            var s = Ecs.Get<Components.UnitSearchFilterState>(em, e);
            s.currentFilter = f;
            Ecs.Set(em, e, s);
            return 1;
        }

        /// <summary>Test: the filter of one entity (-1: none).</summary>
        internal static int FilterOf(EntityManager em, Entity e) =>
            Safe.Alive(em, e) && Ecs.Has<Components.UnitSearchFilterState>(em, e) ? (int)Ecs.Get<Components.UnitSearchFilterState>(em, e).currentFilter : -1;
    }

    /// <summary>
    /// Item 1: puppet mode turns 33 game systems off (GuestPuppetSystem.Activate). The world lives on through the whole game
    /// process, so after being a guest the same process hosted (or played alone) with fights, paths, waves and training off.
    /// They come back on in the first running game frame whose role is not Guest. Not in Leave() or while a world is being
    /// unloaded (pair3 2026-12-13: systems running during a teardown aborted in Burst).
    /// </summary>
    internal static class SimGuard
    {
        private static readonly HashSet<string> _off = new HashSet<string>();
        private static IntPtr _world;
        public static int RestoreRuns, LastRestored, StaleDrops; // test counters (TestApi046 "sims")
        private static int _guestGen = int.MaxValue;
        public static int OffCount => _off.Count;

        /// <summary>GuestPuppetSystem.Activate: these systems were turned off in this world.</summary>
        internal static void Off(World w, IEnumerable<string> names)
        {
            if (w == null) return;
            if (_world != w.Pointer) _off.Clear();
            _world = w.Pointer;
            _guestGen = ReplaySession.LoadGen;
            foreach (var n in names) _off.Add(n);
        }

        internal static void Tick(World w)
        {
            if (_off.Count == 0 || w == null || w.Pointer != _world || !w.IsCreated) return;
            if (Plugin.Role == Role.Guest) { _guestGen = ReplaySession.LoadGen; return; }
            if (!Features.On("simrestore")) return;
            if (UI.LoadingProgressBar.inProgress || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "GameWorld") return;
            // run r2: "steamsim stop" (and a real disconnect) sets the role Off without Leave(), so Active stayed true and
            // blocked this for good. Puppet mode is stale once a game was loaded after the last guest frame.
            if (GuestPuppetSystem.Active)
            {
                if (ReplaySession.LoadGen <= _guestGen) return; // still the guest's puppet world: leave it frozen
                GuestPuppetSystem.Active = false;
                GuestPuppetSystem.ResetRequested = true;
                GuestMirrorSystem.ResetRequested = true;
                StaleDrops++;
                Plugin.Write("guest puppet mode was left on after the role changed: dropped");
            }
            int n = 0;
            foreach (var s in w.Systems)
            {
                if (s == null) continue;
                if (_off.Contains(s.GetIl2CppType().Name) && !s.Enabled) { s.Enabled = true; n++; }
            }
            Plugin.Write($"guest systems back on: {n} of {_off.Count} (role {Plugin.Role})");
            LastRestored = n;
            RestoreRuns++;
            _off.Clear();
        }

        /// <summary>Test: how many of the puppet-mode systems are off in this world right now.</summary>
        internal static int CountOff(World w, out int known)
        {
            known = GuestPuppetSystem.SimSystemNames.Length;
            int n = 0;
            foreach (var s in w.Systems)
                if (s != null && Array.IndexOf(GuestPuppetSystem.SimSystemNames, s.GetIl2CppType().Name) >= 0 && !s.Enabled) n++;
            return n;
        }
    }

    /// <summary>
    /// Item 3: what the mod itself adds to a guest command. The guest stamps its send time ("gt"), the host notes the frame
    /// the command arrived ("rf") and how many frames it waited until it ran ("hw"), the echo brings both back. echo - rtt is
    /// the host-side wait plus Steam's send delays. Test API "lat".
    /// </summary>
    internal static class Lat
    {
        public static int N, HostN;
        public static double EchoSum, EchoMax, RttSum, WaitSum;
        public static int WaitMax, HostWaitSum, HostWaitMax;

        internal static void Stamp(JObject msg) { msg["gt"] = Math.Round(UnityEngine.Time.realtimeSinceStartupAsDouble * 1000.0, 1); }

        internal static void Received(JObject msg) { if (Plugin.Role == Role.Host) msg["rf"] = UnityEngine.Time.frameCount; }

        /// <summary>Host: the guest commands it ran, newest last (test API "lat": which command a guest click became).</summary>
        public static readonly List<string> Ran = new List<string>();

        internal static void Applied(JObject msg)
        {
            try
            {
                if (msg["c"] is JArray c)
                {
                    string name = null; int p = int.MinValue;
                    foreach (JObject jc in c)
                    {
                        string n = (string)jc["n"];
                        if (n == null) continue;
                        if (n.EndsWith("Command")) name = n.Substring(n.LastIndexOf('.') + 1);
                        else if (n.EndsWith(".CommandParameterData")) p = (int?)jc["f"]?["parameter"] ?? p;
                    }
                    if (name != null) { Ran.Add(p == int.MinValue ? name : name + " " + p); if (Ran.Count > 40) Ran.RemoveAt(0); }
                }
            }
            catch (Exception) { }
            if (msg["rf"] == null) return;
            int w = UnityEngine.Time.frameCount - (int)msg["rf"];
            msg["hw"] = w;
            HostN++; HostWaitSum += w; if (w > HostWaitMax) HostWaitMax = w;
        }

        /// <summary>Guest: the host's echo of one of our commands.</summary>
        internal static void Echo(JObject m)
        {
            if ((string)m["src"] != "guest" || m["gt"] == null) return;
            double ms = UnityEngine.Time.realtimeSinceStartupAsDouble * 1000.0 - (double)m["gt"];
            if (ms < 0 || ms > 30000) return;
            N++; EchoSum += ms; if (ms > EchoMax) EchoMax = ms;
            double rtt = NetList.Rtt > 0 ? NetList.Rtt : 0;
            RttSum += rtt;
            int w = (int?)m["hw"] ?? 0;
            WaitSum += w; if (w > WaitMax) WaitMax = w;
        }

        internal static JObject Stats() => new JObject
        {
            ["n"] = N, ["echoAvg"] = N > 0 ? Math.Round(EchoSum / N, 1) : -1, ["echoMax"] = Math.Round(EchoMax, 1),
            ["rttAvg"] = N > 0 ? Math.Round(RttSum / N, 1) : -1, ["modAvg"] = N > 0 ? Math.Round((EchoSum - RttSum) / N, 1) : -1,
            ["waitFramesAvg"] = N > 0 ? Math.Round(WaitSum / N, 2) : -1, ["waitFramesMax"] = WaitMax,
            ["hostN"] = HostN, ["hostWaitAvg"] = HostN > 0 ? Math.Round((double)HostWaitSum / HostN, 2) : -1, ["hostWaitMax"] = HostWaitMax,
            ["noNagle"] = SteamTransport.NoNagleSent, ["ran"] = new JArray(Ran.ToArray()),
        };

        internal static void Reset() { Ran.Clear(); N = HostN = 0; EchoSum = EchoMax = RttSum = WaitSum = 0; WaitMax = HostWaitSum = HostWaitMax = 0; }
    }
}
