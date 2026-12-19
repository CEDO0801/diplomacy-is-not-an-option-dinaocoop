using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Components;
using Components.RawComponents;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace DinaoCoop
{
    /// <summary>
    /// Soldiers on towers and on the castle (playtest 2026-12-01 #13: the guest's "move out" button did nothing and the
    /// soldiers up there could still be selected). The systems that put them up are off on the guest; the host sends who
    /// stands on which place, the guest sets the game's own data: PlaceElement buffer and PlaceElementsMetadata on the
    /// building's place entity, UnitOnTower on the soldiers.
    /// </summary>
    internal static class TowerSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static float _next, _applyNext;
        private static string _last;
        private static readonly HashSet<Entity> _wasFull = new HashSet<Entity>();
        private static readonly HashSet<Entity> _up = new HashSet<Entity>();
        private static JObject _state;
        private static bool _open;
        private static int _logged;

        public static void Reset() { _last = null; _state = null; _wasFull.Clear(); _up.Clear(); while (Incoming.TryDequeue(out _)) { } }

        public static void HostTick(EntityManager em)
        {
            if (!Features.On("towers") || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.25f;
            var list = new JArray();
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<TowerPlaceReference>(), ComponentType.ReadOnly<TowerPlace>());
            using (var arr = q.ToEntityArray(Allocator.Temp))
                foreach (var tower in arr)
                {
                    var place = em.GetComponentData<TowerPlaceReference>(tower).Value;
                    if (!em.Exists(place) || !em.HasComponent<PlaceElementsMetadata>(place) || !em.HasComponent<PlaceElement>(place)) continue;
                    var meta = em.GetComponentData<PlaceElementsMetadata>(place);
                    if (meta.UnitOnTowerCount == 0 && !_wasFull.Contains(tower)) continue;
                    if (meta.UnitOnTowerCount == 0 && _wasFull.Count > 200) _wasFull.Remove(tower); else _wasFull.Add(tower);
                    var els = new JArray();
                    using (var buf = em.GetBuffer<PlaceElement>(place).ToNativeArray(Allocator.Temp))
                        foreach (var b in buf)
                        {
                            var u = b.Unit;
                            int holder = -1, idx = 0;
                            if (u != Entity.Null && em.Exists(u) && em.HasComponent<UnitOnTower>(u))
                            {
                                var on = em.GetComponentData<UnitOnTower>(u);
                                holder = on.PlacesHolder == tower ? 0 : on.PlacesHolder == place ? 1 : -1;
                                idx = on.PositionIndex;
                            }
                            els.Add(new JArray(u == Entity.Null ? "" : Commands.ToWire(u), R(b.Place.x), R(b.Place.y), R(b.Place.z), holder, idx));
                        }
                    list.Add(new JArray(Commands.ToWire(tower), (int)meta.UnitTowerSize, meta.UnitOnTowerCount, els));
                }
            var msg = new JObject { ["t"] = "tw", ["l"] = list };
            string line = Replay.Line(msg);
            if (line == _last) return;
            _last = line;
            Plugin.Net.Send(line);
        }

        private static double R(float v) => Math.Round(v, 3);

        public static void GuestTick(EntityManager em, Systems.GameStateSystems.GameStateArchetypesStorage ui)
        {
            while (Incoming.TryDequeue(out var m)) { _state = m; _open = true; _applyNext = 0; }
            if (_state == null || Commands.InMapper == null || UnityEngine.Time.realtimeSinceStartup < _applyNext) return;
            _applyNext = UnityEngine.Time.realtimeSinceStartup + (_open ? 0.3f : 2f); // again: a tower or soldier may be mapped only now
            try
            {
                bool changed = Apply(em, out bool complete);
                _open = !complete;
                if (!changed) return;
                ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.TowerPlacementUpdate);
                ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Selection);
                ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Buildings);
                ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Units);
            }
            catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"towers skipped: {ex}"); }
        }

        private static bool Apply(EntityManager em, out bool complete)
        {
            bool changed = false;
            complete = true;
            var up = new Dictionary<Entity, UnitOnTower>();
            foreach (JArray t in (JArray)_state["l"])
            {
                var tower = Commands.InMapper((string)t[0]);
                if (tower == Entity.Null || !Safe.Alive(em, tower) || !em.HasComponent<TowerPlace>(tower)) { complete = false; continue; }
                if (!em.HasComponent<TowerPlaceReference>(tower))
                    Utility.TowerPlacesUtility.InitializePlaceReference(em, tower, em.HasComponent<SectionBuilding>(tower));
                var place = em.GetComponentData<TowerPlaceReference>(tower).Value;
                if (!em.Exists(place) || !em.HasComponent<PlaceElementsMetadata>(place) || !em.HasComponent<PlaceElement>(place)) { complete = false; continue; }
                var want = new List<PlaceElement>();
                int count = 0;
                foreach (JArray e in (JArray)t[3])
                {
                    var el = new PlaceElement { Place = new float3((float)e[1], (float)e[2], (float)e[3]) };
                    string id = (string)e[0];
                    if (id.Length > 0)
                    {
                        var u = Commands.InMapper(id);
                        if (u != Entity.Null && Safe.Alive(em, u) && (int)e[4] >= 0)
                        {
                            el.Unit = u;
                            count++;
                            up[u] = new UnitOnTower { PlacesHolder = (int)e[4] == 0 ? tower : place, PositionIndex = (int)e[5] };
                        }
                        else complete = false;
                    }
                    want.Add(el);
                }
                var meta = em.GetComponentData<PlaceElementsMetadata>(place);
                var size = (Utility.EnumsStorage.UnitTowerSize)(int)t[1];
                if (meta.UnitOnTowerCount != count || meta.UnitTowerSize != size)
                {
                    meta.UnitOnTowerCount = count; meta.UnitTowerSize = size;
                    em.SetComponentData(place, meta);
                    changed = true;
                }
                var buf = em.GetBuffer<PlaceElement>(place);
                bool same = buf.Length == want.Count;
                for (int i = 0; same && i < want.Count; i++) same = buf[i].Unit == want[i].Unit && math.all(buf[i].Place == want[i].Place);
                if (!same) { buf.Clear(); foreach (var w in want) buf.Add(w); changed = true; }
            }
            foreach (var kv in up)
            {
                if (!em.HasComponent<UnitOnTower>(kv.Key))
                {
                    em.AddComponentData(kv.Key, kv.Value);
                    Deselect(em, kv.Key);
                    if (_logged++ < 12) Plugin.Write($"soldier {kv.Key} stands on a tower");
                    changed = true;
                }
                else
                {
                    var now = em.GetComponentData<UnitOnTower>(kv.Key);
                    if (now.PlacesHolder != kv.Value.PlacesHolder || now.PositionIndex != kv.Value.PositionIndex) { em.SetComponentData(kv.Key, kv.Value); changed = true; }
                }
                _up.Add(kv.Key);
            }
            foreach (var u in _up.Where(u => !up.ContainsKey(u)).ToList())
            {
                _up.Remove(u);
                if (em.Exists(u) && em.HasComponent<UnitOnTower>(u)) { em.RemoveComponent<UnitOnTower>(u); changed = true; }
            }
            return changed;
        }

        private static void Deselect(EntityManager em, Entity u)
        {
            if (!em.HasComponent<Selected>(u)) return;
            em.RemoveComponent<Selected>(u);
            if (!em.HasComponent<Selectable>(u)) return;
            var ring = em.GetComponentData<Selectable>(u).selectionEntity;
            if (em.Exists(ring) && em.HasComponent<SelectableState>(ring)) em.SetComponentData(ring, default(SelectableState));
        }
    }

    /// <summary>
    /// When the next wave comes (playtest 2026-12-01 #9: after a wave the guest showed "night 5", the host "night 9"): the
    /// wave systems are off on the guest, its wave table stayed as loaded. The host sends the running numbers of each wave.
    /// </summary>
    internal static class WaveSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static float _next;
        private static string _last;
        private static int _logged;

        public static void Reset() { _last = null; while (Incoming.TryDequeue(out _)) { } }

        private static JToken N(float v) => float.IsNaN(v) || float.IsInfinity(v) ? JValue.CreateNull() : (JToken)v;

        public static void HostTick()
        {
            if (!Features.On("waves") || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.5f;
            var cfg = Systems.GameStateSystems.GameState.WavesConfig;
            if (!cfg.IsCreated || !cfg.waves.IsCreated) return;
            var list = new JArray();
            foreach (var w in cfg.waves)
                list.Add(new JArray(w.waveId, N(w.waveDynamicData.nextSpawnTime), w.waveDynamicData.spawnsCount, N(w.waveDynamicData.countIncrease), w.waveDynamicData.healthIncrease));
            var act = new JArray();
            if (Systems.GameStateSystems.GameState.ActiveWavesId != null)
                foreach (var kv in Systems.GameStateSystems.GameState.ActiveWavesId) act.Add(new JArray(kv.Key, kv.Value));
            string line = Replay.Line(new JObject { ["t"] = "waves", ["w"] = list, ["a"] = act });
            if (line == _last) return;
            _last = line;
            Plugin.Net.Send(line);
        }

        public static void GuestTick()
        {
            JObject m = null;
            while (Incoming.TryDequeue(out var x)) m = x;
            if (m == null) return;
            try
            {
                var cfg = Systems.GameStateSystems.GameState.WavesConfig;
                if (!cfg.IsCreated || !cfg.waves.IsCreated) return;
                var arr = cfg.waves;
                var list = (JArray)m["w"];
                bool changed = false;
                foreach (JArray w in list)
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var v = arr[i];
                        if (v.waveId != (int)w[0]) continue;
                        float next = w[1].Type == JTokenType.Null ? float.NaN : (float)w[1];
                        var d = v.waveDynamicData;
                        if (d.spawnsCount == (int)w[2] && (d.nextSpawnTime == next || float.IsNaN(next) && float.IsNaN(d.nextSpawnTime))) break;
                        if (!float.IsNaN(next) || float.IsNaN(d.nextSpawnTime)) d.nextSpawnTime = next;
                        d.spawnsCount = (int)w[2];
                        if (w[3].Type != JTokenType.Null) d.countIncrease = (float)w[3];
                        d.healthIncrease = (int)w[4];
                        v.waveDynamicData = d;
                        arr[i] = v;
                        changed = true;
                        break;
                    }
                var act = Systems.GameStateSystems.GameState.ActiveWavesId;
                if (act != null && m["a"] is JArray a)
                {
                    var want = a.ToDictionary(x => (int)x[0], x => (int)x[1]);
                    if (act.Count != want.Count || want.Any(kv => !act.TryGetValue(kv.Key, out int c) || c != kv.Value))
                    {
                        act.Clear();
                        foreach (var kv in want) act[kv.Key] = kv.Value;
                        changed = true;
                    }
                }
                if (!changed) return;
                HarmonyLib.AccessTools.Method(typeof(UI.New.UIViewManager), "UpdateWaveState").Invoke(null, null);
                if (_logged++ < 12) { string s = "waves from the host: " + Replay.Line(m); Plugin.Write(s.Length > 260 ? s.Substring(0, 260) : s); }
            }
            catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"waves skipped: {ex}"); }
        }
    }

    /// <summary>
    /// The wave on the minimap (playtest 0.2.9 #2: not shown on the guest). The wave systems make WaveIndicatorEvent
    /// entities (show / move / hide); the UI bridge draws them and destroys them. Those systems are off on the guest.
    /// Host: every event is sent just before its UI bridge consumes it (moves at most 4 per second per wave part).
    /// Guest: the host's events are created just before its own UI bridge runs.
    /// </summary>
    internal static class WaveIndicatorSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static readonly Dictionary<(int, int), float> LastMove = new Dictionary<(int, int), float>();
        private static int _logged;

        public static void Before(SystemBase system)
        {
            if (!Features.On("waveind") || Plugin.Role == Role.Off || Plugin.Net == null || !Plugin.Net.Connected) return;
            var em = system.EntityManager;
            if (Plugin.Role == Role.Host)
            {
                if (!HostSnapshotSystem.GuestReady) return;
                var q = em.CreateEntityQuery(ComponentType.ReadOnly<WaveIndicatorEvent>());
                if (q.IsEmpty) return;
                float now = UnityEngine.Time.realtimeSinceStartup;
                var list = new JArray();
                using (var arr = q.ToComponentDataArray<WaveIndicatorEvent>(Allocator.Temp))
                    foreach (var ev in arr)
                    {
                        var k = (ev.WaveId, ev.WaveComponentId);
                        if (ev.State == ScriptableObjectDefinitions.WaveIndicatorState.Update)
                        {
                            if (LastMove.TryGetValue(k, out var t) && now - t < 0.25f) continue;
                            LastMove[k] = now;
                        }
                        else LastMove.Remove(k);
                        list.Add(new JArray(ev.WaveId, ev.WaveComponentId, Math.Round(ev.WorldCenterOfMass.x, 2), Math.Round(ev.WorldCenterOfMass.y, 2), (int)ev.State));
                    }
                if (list.Count > 0) Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "wind", ["e"] = list }));
                return;
            }
            if (!GuestPuppetSystem.Active) return;
            while (Incoming.TryDequeue(out var m))
                foreach (JArray x in (JArray)m["e"])
                {
                    var ev = new WaveIndicatorEvent
                    {
                        WaveId = (int)x[0], WaveComponentId = (int)x[1], WorldCenterOfMass = new float2((float)x[2], (float)x[3]),
                        State = (ScriptableObjectDefinitions.WaveIndicatorState)(byte)(int)x[4],
                    };
                    var e = em.CreateEntity(ComponentType.ReadWrite<WaveIndicatorEvent>());
                    em.SetComponentData(e, ev);
                    if (_logged++ < 6) Plugin.Write($"wave indicator from the host: wave {ev.WaveId}/{ev.WaveComponentId} {ev.State} at {ev.WorldCenterOfMass}");
                }
        }

        public static void Reset() { LastMove.Clear(); while (Incoming.TryDequeue(out _)) { } }
    }

    [HarmonyLib.HarmonyPatch(typeof(Systems.GameStateSystems.UIBridge), "OnUpdateSimulation")]
    internal static class UiBridgeWavePatch
    {
        private static void Prefix(Systems.GameStateSystems.UIBridge __instance)
        {
            try { WaveIndicatorSync.Before(__instance); }
            catch (Exception ex) { Guard.Report("WaveIndicatorSync", ex); }
        }
    }
}

namespace DinaoCoop
{
    /// <summary>
    /// Campaign messages after a wave (inventory 2026-12-02, 1a: WaveDestroy messages and quests only on the host). The
    /// game pulls WaveDestroy triggers in EventTriggersSystem.CheckWaveDestroyTriggers from WaveHolder entities; those are
    /// made and updated by the wave systems, which are off on the guest, so the guest has none (probe 2026-12-03).
    /// Host: every WaveDestroy PullTrigger is sent. Guest: the same trigger (same fields, from its own registered list)
    /// is pulled on its own EventTriggersSystem, which then shows the message / counts the quest like the host.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(Systems.MissionEventsSystems.EventTriggersSystem), "PullTrigger")]
    internal static class WaveTriggerSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static int _logged;

        private static string Key(ScriptableObjectDefinitions.EventTrigger t) => $"{t.type}/{t.time}/{t.value}/{t.objectCount}/{t.objectTagSetId}";

        private static void Prefix(object[] __args)
        {
            try
            {
                if (Plugin.Role != Role.Host || !Features.On("wavetrig") || !(Plugin.Net?.Connected ?? false)) return;
                if (!(__args[0] is ScriptableObjectDefinitions.EventTrigger t) || t.type.ToString() != "WaveDestroy") return;
                var a1 = __args.Length > 1 && __args[1] != null ? JToken.FromObject(__args[1]) : JValue.CreateNull();
                Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "wtrig", ["k"] = Key(t), ["a"] = a1 }));
                if (_logged++ < 12) Plugin.Write($"wave trigger sent: {Key(t)} {a1}");
            }
            catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"wave trigger send failed: {ex.Message}"); }
        }

        public static void GuestTick(World w)
        {
            if (Incoming.IsEmpty) return;
            var sys = w?.GetExistingSystem<Systems.MissionEventsSystems.EventTriggersSystem>();
            if (sys == null) return;
            var type = typeof(Systems.MissionEventsSystems.EventTriggersSystem);
            var pull = HarmonyLib.AccessTools.Method(type, "PullTrigger");
            var counts = (System.Collections.IDictionary)HarmonyLib.AccessTools.Field(type, "_triggerCounts").GetValue(sys);
            while (Incoming.TryDequeue(out var m))
                try
                {
                    string k = (string)m["k"];
                    object trig = null;
                    foreach (var key in counts.Keys)
                        if (Key((ScriptableObjectDefinitions.EventTrigger)key) == k) { trig = key; break; }
                    if (trig == null) { if (_logged++ < 12) Plugin.Write($"wave trigger from the host not registered here: {k}"); continue; }
                    var ps = pull.GetParameters();
                    var args = new object[ps.Length];
                    args[0] = trig;
                    if (ps.Length > 1) args[1] = m["a"] == null || m["a"].Type == JTokenType.Null ? (ps[1].ParameterType.IsValueType ? Activator.CreateInstance(ps[1].ParameterType) : null) : m["a"].ToObject(ps[1].ParameterType);
                    pull.Invoke(sys, args);
                    if (_logged++ < 12) Plugin.Write($"wave trigger from the host pulled: {k} {m["a"]}");
                }
                catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"wave trigger skipped: {(ex.InnerException ?? ex).Message}"); }
        }
    }
}
