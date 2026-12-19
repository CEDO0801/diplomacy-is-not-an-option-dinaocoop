using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using HarmonyLib;
using DinaoCoop.Json;
using Unity.Collections;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>
    /// Building status icons (no builders, no food, storage full, homeless, disease...) and the alerts at the screen edge
    /// (people to bury, starving, under attack...) come from request entities: IndicatorRequest {Target, Type, Show}
    /// and UiIndicatorRequest. The game's indicator systems turn them into icons and destroy them. Most systems that
    /// make them are off on the guest, and the ones that still run there judge from the guest's own (puppet) citizens:
    /// the guest showed "no builders" on every new building and never lost it (playtest 2026-11-28).
    /// Host: every request is sent to the guest just before the indicator system consumes it. Guest: its own requests
    /// are dropped, the host's are created instead (entities mapped to the guest's).
    /// </summary>
    internal static class IndicatorSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static readonly HashSet<Entity> SentBuilding = new HashSet<Entity>(), SentUi = new HashSet<Entity>();
        private static int _logged;

        public static void Before(SystemBase system, bool ui)
        {
            if (Plugin.Role == Role.Off || Plugin.Net == null || !Plugin.Net.Connected) return;
            var em = system.EntityManager;
            // 0.4.0: cached raw queries (follow a new world by themselves), built on first use
            var q = ui ? (_uiRequests ??= new Ecs.Query(Ecs.RO<Components.RawComponents.UiIndicatorRequest>()))
                       : (_requests ??= new Ecs.Query(Ecs.RO<Components.IndicatorRequest>()));
            if (Plugin.Role == Role.Host)
            {
                if (!HostSnapshotSystem.GuestReady) return;
                var sent = ui ? SentUi : SentBuilding;
                var list = new JArray();
                var arr = q.Entities(em);
                var now = new HashSet<Entity>(arr);
                sent.RemoveWhere(e => !now.Contains(e));
                foreach (var e in arr)
                {
                    if (!sent.Add(e)) continue;
                    object data = ui ? (object)Ecs.Get<Components.RawComponents.UiIndicatorRequest>(em, e) : Ecs.Get<Components.IndicatorRequest>(em, e);
                    list.Add(Commands.WriteStruct(data, 0));
                }
                if (list.Count > 0) Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "ind", ["ui"] = ui, ["r"] = list }));
                return;
            }
            if (!GuestPuppetSystem.Active) return;
            // guest: drop its own requests (its systems judge from puppets), keep the host's (made in GuestTick)
            foreach (var e in q.Entities(em))
                if (!Ours.Remove(e)) Ecs.Destroy(em, e);
        }

        private static Ecs.Query _requests, _uiRequests, _shown;
        private static readonly HashSet<Entity> Ours = new HashSet<Entity>();

        /// <summary>Guest, every frame from GuestMirrorSystem: create the host's requests. The indicator systems only
        /// run when a request exists, so creating them in their prefix missed every frame without own requests
        /// (an alert the host had hidden stayed on the guest, playtest 2026-11-28 #16).</summary>
        public static void GuestTick(EntityManager em)
        {
            if (Ours.Count > 2000) Ours.RemoveWhere(e => !Ecs.Exists(em, e));
            float now = UnityEngine.Time.realtimeSinceStartup;
            while (Incoming.TryDequeue(out var msg))
            {
                bool ui = (bool)msg["ui"];
                foreach (var r in (JArray)msg["r"])
                {
                    // a hide cancels a show that still waits for the same target
                    if (!(bool)r[ui ? "show" : "Show"])
                    {
                        string tk = ui ? "target" : "Target", ty = ui ? "uiIndicatorType" : "Type";
                        Waiting.RemoveAll(w => w.Item1 == ui && (string)w.Item2[tk] == (string)r[tk] && (long)w.Item2[ty] == (long)r[ty]);
                    }
                    Waiting.Add((ui, r, now));
                }
            }
            // oldest first, so a show and a later hide of the same target keep their order
            for (int i = 0; i < Waiting.Count;)
            {
                var (ui, r, since) = Waiting[i];
                bool done = true;
                try { done = Apply(em, ui, r); }
                catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"indicator request skipped: {ex.Message}"); }
                bool hide = !(bool)r[ui ? "show" : "Show"];
                if (done || hide || now - since > 3f)
                {
                    if (!done && !hide && _logged++ < 20) Plugin.Write($"indicator request dropped, its target is not on the guest: {r.ToString(DinaoCoop.Json.Formatting.None)}");
                    Waiting.RemoveAt(i);
                }
                else i++;
            }
        }

        /// <summary>The host's symbols as a whole (which symbol over which object). Requests only tell changes: what the
        /// host showed before the guest joined never arrived (food / storage full above the town hall, playtest
        /// 2026-11-30 #12).</summary>
        public static volatile JObject HostSet;
        private static float _setNext, _cmpNext;
        private static string _lastSet;
        private static JObject _set;

        private static Dictionary<(Entity, int), bool> Shown(EntityManager em)
        {
            var r = new Dictionary<(Entity, int), bool>();
            _shown ??= new Ecs.Query(Ecs.RO<Components.Indicator>(), Ecs.RO<LinkedEntityGroup>());
            foreach (var e in _shown.Entities(em))
            {
                var t = Ecs.Get<Components.Indicator>(em, e).TrackableReference;
                if (t == Entity.Null || !Ecs.Exists(em, t)) continue;
                foreach (var part in Ecs.Buf<LinkedEntityGroup>(em, e))
                    if (part.Value != e && Ecs.Exists(em, part.Value) && Ecs.Has<Components.IndicatorViewType>(em, part.Value))
                        r[(t, (int)Ecs.Get<Components.IndicatorViewType>(em, part.Value).Value)] = true;
            }
            return r;
        }

        public static void HostSetTick(EntityManager em)
        {
            if (!Features.On("iset") || UnityEngine.Time.realtimeSinceStartup < _setNext) return;
            _setNext = UnityEngine.Time.realtimeSinceStartup + 1f;
            var list = new JArray();
            foreach (var k in Shown(em).Keys) list.Add(new JArray(Commands.ToWire(k.Item1), k.Item2));
            var msg = new JObject { ["t"] = "iset", ["i"] = list };
            string line = Replay.Line(msg);
            if (line == _lastSet && UnityEngine.Time.realtimeSinceStartup < _cmpNext) return;
            _lastSet = line;
            _cmpNext = UnityEngine.Time.realtimeSinceStartup + 5f; // again every 5 s, also for a guest that joined later
            Plugin.Net.Send(line);
        }

        private static float _since;

        /// <summary>Guest: make what the host shows and the guest does not, hide the rest (when it differs for 1.5 s).</summary>
        public static void GuestSet(EntityManager em)
        {
            if (HostSet != null) { _set = HostSet; HostSet = null; }
            if (_set == null || Commands.InMapper == null || UnityEngine.Time.realtimeSinceStartup < _setNext) return;
            _setNext = UnityEngine.Time.realtimeSinceStartup + 1f;
            var have = Shown(em);
            var want = new HashSet<(Entity, int)>();
            foreach (JArray x in (JArray)_set["i"])
            {
                var t = Commands.InMapper((string)x[0]);
                if (t != Entity.Null) want.Add((t, (int)x[1]));
            }
            var make = new List<Components.IndicatorRequest>();
            foreach (var w in want) if (!have.ContainsKey(w)) make.Add(new Components.IndicatorRequest { Target = w.Item1, Type = (Utility.EnumsStorage.IndicatorType)w.Item2, Show = true });
            foreach (var h in have.Keys) if (!want.Contains(h)) make.Add(new Components.IndicatorRequest { Target = h.Item1, Type = (Utility.EnumsStorage.IndicatorType)h.Item2, Show = false });
            if (make.Count == 0) { _since = 0; return; }
            if (_since == 0) { _since = UnityEngine.Time.realtimeSinceStartup; return; } // a change may still be on its way
            if (_logged2++ < 10) Plugin.Write($"symbols: {make.Count} differ from the host, corrected");
            foreach (var r in make) { var e = Ecs.Create(em, Ecs.RW<Components.IndicatorRequest>()); Ecs.Set(em, e, r); Ours.Add(e); }
            _since = 0;
        }

        private static int _logged2;

        private static readonly List<(bool, JToken, float)> Waiting = new List<(bool, JToken, float)>();

        public static void Reset() { Waiting.Clear(); Ours.Clear(); _set = null; _lastSet = null; _since = 0; while (Incoming.TryDequeue(out _)) { } }

        /// <summary>False = the target is not on the guest (yet). A UI request without its target must never be created:
        /// the game takes target Null as "indicator with a position" and adds to a list this indicator type does not
        /// have, so its Burst job writes to a null list (guest crash when the host got a gravediggers hut, 2026-11-29).</summary>
        private static bool Apply(EntityManager em, bool ui, JToken r)
        {
            if (ui)
            {
                var req = (Components.RawComponents.UiIndicatorRequest)Commands.ReadStruct(typeof(Components.RawComponents.UiIndicatorRequest), r, 0);
                var hostTarget = Commands.FromWire((string)r["target"]);
                if (hostTarget.Equals(Entity.Null) != req.target.Equals(Entity.Null)) return false;
                var e = Ecs.Create(em, Ecs.RW<Components.RawComponents.UiIndicatorRequest>());
                Ecs.Set(em, e, req);
                Ours.Add(e);
            }
            else
            {
                var req = (Components.IndicatorRequest)Commands.ReadStruct(typeof(Components.IndicatorRequest), r, 0);
                if (req.Target == Entity.Null) return false; // building not on the guest
                var e = Ecs.Create(em, Ecs.RW<Components.IndicatorRequest>());
                Ecs.Set(em, e, req);
                Ours.Add(e);
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(Il2CppSystems.IndicatorsSystems.IndicatorsSystem), "OnUpdateSimulation")]
    internal static class IndicatorsSystemPatch
    {
        private static void Prefix(Il2CppSystems.IndicatorsSystems.IndicatorsSystem __instance)
        {
            try { IndicatorSync.Before(__instance, false); }
            catch (Exception ex) { Guard.Report("IndicatorSync", ex); }
        }
    }

    [HarmonyPatch(typeof(Il2CppSystems.IndicatorsSystems.UIIndicatorsSystem), "OnUpdateSimulation")]
    internal static class UiIndicatorsSystemPatch
    {
        private static void Prefix(Il2CppSystems.IndicatorsSystems.UIIndicatorsSystem __instance)
        {
            try { IndicatorSync.Before(__instance, true); }
            catch (Exception ex) { Guard.Report("UiIndicatorSync", ex); }
        }
    }
}
