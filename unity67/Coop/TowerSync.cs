using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Components;
using Components.RawComponents;
using DinaoCoop.Json;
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
    internal static unsafe class TowerSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static float _next, _applyNext;
        private static string _last;
        private static readonly HashSet<Entity> _wasFull = new HashSet<Entity>();
        private static readonly HashSet<Entity> _up = new HashSet<Entity>();
        private static JObject _state;
        private static bool _open;
        private static int _logged;
        private static bool _resizeErr;

        // ---- waves: raw write into GameState.WavesConfig.waves ----
        // 0.4.0 (waves3): WaveNative is not blittable in the interop (Il2CppSystem.ValueType, AutoLayout). Reading through the
        // NativeArray indexer is right, but `arr[i] = v` wrote garbage (waveId 0, nextSpawnTime -2.5e29). Now the
        // WaveDynamicData inside the game's own buffer is written in place; offsets from the IL2CPP class info.
        private static int _wLayout; // 0 unchecked, 1 ok, -1 implausible (logged once)
        private static int _wWavesOff, _wBufOff, _wLenOff, _wElem, _wDynOff, _wIdOff;
        private static int _wLogged;

        /// <summary>Writes nextSpawnTime and spawnsCount (optionally countIncrease, healthIncrease) of wave number `index`
        /// in GameState.WavesConfig.waves straight into the game's buffer (WaveDynamicData offsets 0, 4, 8, 12).
        /// False when the layout is implausible (logged once) or the index is out of range.</summary>
        public static bool WriteWave(int index, float nextSpawnTime, int spawnsCount, float countIncrease = float.NaN, int healthIncrease = int.MinValue)
        {
            try
            {
                var cfg = Il2CppSystems.GameStateSystems.GameState.WavesConfig; // a boxed copy; its NativeArray shares the game's buffer
                if (cfg == null || !cfg.IsCreated) return false;
                if (_wLayout == 0) WaveLayout(cfg);
                if (_wLayout < 0) return false;
                byte* c = (byte*)Il2CppInterop.Runtime.IL2CPP.il2cpp_object_unbox(cfg.Pointer);
                byte* buf = *(byte**)(c + _wWavesOff + _wBufOff);
                int len = *(int*)(c + _wWavesOff + _wLenOff);
                if (buf == null || (uint)index >= (uint)len)
                {
                    if (_wLogged++ < 5) Plugin.Write($"waves: write to wave {index} skipped (buffer {(buf == null ? "null" : "ok")}, length {len})");
                    return false;
                }
                byte* d = buf + (long)index * _wElem + _wDynOff;
                *(float*)d = nextSpawnTime;
                *(int*)(d + 4) = spawnsCount;
                if (!float.IsNaN(countIncrease)) *(float*)(d + 8) = countIncrease;
                if (healthIncrease != int.MinValue) *(int*)(d + 12) = healthIncrease;
                return true;
            }
            catch (Exception ex)
            {
                if (_wLogged++ < 5) Plugin.Write($"waves: raw write failed: {ex.Message}");
                return false;
            }
        }

        private static void WaveLayout(Il2CppSystems.WavesConfigNative cfg)
        {
            _wLayout = -1;
            int hdr = 2 * IntPtr.Size;
            uint al = 0;
            var cfgCls = Il2CppInterop.Runtime.Il2CppClassPointerStore<Il2CppSystems.WavesConfigNative>.NativeClassPtr;
            var waveCls = Il2CppInterop.Runtime.Il2CppClassPointerStore<Il2CppSystems.WaveNative>.NativeClassPtr;
            var dynCls = Il2CppInterop.Runtime.Il2CppClassPointerStore<Il2CppSystems.WaveDynamicData>.NativeClassPtr;
            var wf = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(cfgCls, "waves");
            var df = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(waveCls, "waveDynamicData");
            var idf = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(waveCls, "waveId");
            if (wf == IntPtr.Zero || df == IntPtr.Zero || idf == IntPtr.Zero) { Plugin.Write("waves: raw layout: field waves/waveDynamicData/waveId missing, raw write off"); return; }
            var naCls = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_from_type(Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_type(wf));
            var bf = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(naCls, "m_Buffer");
            var lf = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(naCls, "m_Length");
            if (bf == IntPtr.Zero || lf == IntPtr.Zero) { Plugin.Write("waves: raw layout: NativeArray.m_Buffer/m_Length missing, raw write off"); return; }
            int wavesOff = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(wf) - hdr;
            int bOff = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(bf) - hdr;
            int lOff = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(lf) - hdr;
            int dynOff = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(df) - hdr;
            int idOff = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(idf) - hdr;
            int cfgSize = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(cfgCls, ref al);
            int naSize = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(naCls, ref al);
            int elem = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(waveCls, ref al);
            int dynSize = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(dynCls, ref al);
            string lay = $"waves {wavesOff}+{naSize} in config {cfgSize}, m_Buffer {bOff}, m_Length {lOff}, WaveNative {elem} bytes, waveDynamicData {dynOff}+{dynSize}, waveId {idOff}";
            if (wavesOff < 0 || wavesOff + naSize > cfgSize || bOff < 0 || bOff + IntPtr.Size > naSize || lOff < 0 || lOff + 4 > naSize
                || elem <= 0 || dynSize != 24 || dynOff < 0 || dynOff + dynSize > elem || idOff < 0 || idOff + 4 > elem)
            { Plugin.Write($"waves: raw layout implausible ({lay}), raw write off"); return; }
            // cross-check against the indexer (reading through it is right): waveId and spawnsCount of the first waves
            byte* c = (byte*)Il2CppInterop.Runtime.IL2CPP.il2cpp_object_unbox(cfg.Pointer);
            byte* buf = *(byte**)(c + wavesOff + bOff);
            int len = *(int*)(c + wavesOff + lOff);
            var arr = cfg.waves;
            if (buf == null || len != arr.Length) { Plugin.Write($"waves: raw layout: buffer {(buf == null ? "null" : "ok")}, length {len} vs indexer {arr.Length}, raw write off ({lay})"); return; }
            for (int i = 0; i < len && i < 64; i++)
            {
                var v = arr[i];
                byte* e = buf + (long)i * elem;
                int rid = *(int*)(e + idOff), rsp = *(int*)(e + dynOff + 4);
                if (rid != v.waveId || rsp != v.waveDynamicData.spawnsCount)
                { Plugin.Write($"waves: raw layout: wave {i} raw {rid}/{rsp} vs indexer {v.waveId}/{v.waveDynamicData.spawnsCount}, raw write off ({lay})"); return; }
            }
            _wWavesOff = wavesOff; _wBufOff = bOff; _wLenOff = lOff; _wElem = elem; _wDynOff = dynOff; _wIdOff = idOff;
            _wLayout = 1;
            Plugin.Write($"waves: raw layout ok, {len} waves checked against the indexer ({lay})");
        }
        private static Ecs.Query _towers;

        public static void Reset() { _last = null; _state = null; _wasFull.Clear(); _up.Clear(); while (Incoming.TryDequeue(out _)) { } }

        public static void HostTick(EntityManager em)
        {
            if (!Features.On("towers") || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.25f;
            var list = new JArray();
            // TowerPlace is not blittable in the interop (blob reference): by name
            _towers ??= new Ecs.Query(Ecs.RO<TowerPlaceReference>(), Ecs.RO(Mirror.TiOf<TowerPlace>()));
            foreach (var tower in _towers.Entities(em))
                {
                    var place = Ecs.Get<TowerPlaceReference>(em, tower).Value;
                    if (!Ecs.Exists(em, place) || !Ecs.Has<PlaceElementsMetadata>(em, place) || !Ecs.Has<PlaceElement>(em, place)) continue;
                    var meta = Ecs.Get<PlaceElementsMetadata>(em, place);
                    if (meta.UnitOnTowerCount == 0 && !_wasFull.Contains(tower)) continue;
                    if (meta.UnitOnTowerCount == 0 && _wasFull.Count > 200) _wasFull.Remove(tower); else _wasFull.Add(tower);
                    var els = new JArray();
                    foreach (var b in Ecs.Buf<PlaceElement>(em, place))
                        {
                            var u = b.Unit;
                            int holder = -1, idx = 0;
                            if (u != Entity.Null && Ecs.Exists(em, u) && Ecs.Has<UnitOnTower>(em, u))
                            {
                                var on = Ecs.Get<UnitOnTower>(em, u);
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

        public static void GuestTick(EntityManager em, Il2CppSystems.GameStateSystems.GameStateArchetypesStorage ui)
        {
            while (Incoming.TryDequeue(out var m)) { _state = m; _open = true; _applyNext = 0; }
            if (_state == null || Commands.InMapper == null || UnityEngine.Time.realtimeSinceStartup < _applyNext) return;
            _applyNext = UnityEngine.Time.realtimeSinceStartup + (_open ? 0.3f : 2f); // again: a tower or soldier may be mapped only now
            try
            {
                bool changed = Apply(em, out bool complete);
                _open = !complete;
                if (!changed) return;
                ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.TowerPlacementUpdate);
                ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Selection);
                ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings);
                ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Units);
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
                if (tower == Entity.Null || !Safe.Alive(em, tower) || !Mirror.HasT<TowerPlace>(em, tower)) { complete = false; continue; }
                if (!Ecs.Has<TowerPlaceReference>(em, tower))
                    Utility.TowerPlacesUtility.InitializePlaceReference(em, tower, Ecs.Has<SectionBuildingM>(em, tower));
                var place = Ecs.Get<TowerPlaceReference>(em, tower).Value;
                if (!Ecs.Exists(em, place) || !Ecs.Has<PlaceElementsMetadata>(em, place) || !Ecs.Has<PlaceElement>(em, place)) { complete = false; continue; }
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
                var meta = Ecs.Get<PlaceElementsMetadata>(em, place);
                var size = (Utility.EnumsStorage.UnitTowerSize)(int)t[1];
                if (meta.UnitOnTowerCount != count || meta.UnitTowerSize != size)
                {
                    meta.UnitOnTowerCount = count; meta.UnitTowerSize = size;
                    Ecs.Set(em, place, meta);
                    changed = true;
                }
                var buf = Ecs.Buf<PlaceElement>(em, place);
                bool same = buf.Length == want.Count;
                for (int i = 0; same && i < want.Count; i++)
                    same = buf[i].Unit.m_RawData == want[i].Unit.m_RawData && buf[i].Place.x == want[i].Place.x && buf[i].Place.y == want[i].Place.y && buf[i].Place.z == want[i].Place.z;
                if (!same)
                {
                    // length to the host's with Ecs.BufResize, then the pointer fetched anew (the buffer can move) and written.
                    // The helper throws on a buffer header mismatch: logged once, this tower left as it is
                    try
                    {
                        if (buf.Length != want.Count) Ecs.BufResize(em, place, Ecs.Ti<PlaceElement>(), want.Count);
                        if (want.Count > 0) { var p = Ecs.BufPtr<PlaceElement>(em, place); for (int i = 0; i < want.Count; i++) p[i] = want[i]; }
                        changed = true;
                    }
                    catch (Exception ex)
                    {
                        if (!_resizeErr) { _resizeErr = true; Plugin.Write($"towers: place buffer {buf.Length} -> {want.Count} failed (logged once): {ex.Message}"); }
                        complete = false;
                    }
                }
            }
            foreach (var kv in up)
            {
                if (!Ecs.Has<UnitOnTower>(em, kv.Key))
                {
                    Ecs.Add(em, kv.Key, kv.Value);
                    Deselect(em, kv.Key);
                    if (_logged++ < 12) Plugin.Write($"soldier {kv.Key} stands on a tower");
                    changed = true;
                }
                else
                {
                    var now = Ecs.Get<UnitOnTower>(em, kv.Key);
                    if (now.PlacesHolder != kv.Value.PlacesHolder || now.PositionIndex != kv.Value.PositionIndex) { Ecs.Set(em, kv.Key, kv.Value); changed = true; }
                }
                _up.Add(kv.Key);
            }
            foreach (var u in _up.Where(u => !up.ContainsKey(u)).ToList())
            {
                _up.Remove(u);
                if (Ecs.Exists(em, u) && Ecs.Has<UnitOnTower>(em, u)) { Ecs.Remove<UnitOnTower>(em, u); changed = true; }
            }
            return changed;
        }

        private static void Deselect(EntityManager em, Entity u)
        {
            if (!Ecs.Has<Selected>(em, u)) return;
            Ecs.Remove<Selected>(em, u);
            if (!Mirror.HasT<Selectable>(em, u)) return; // not blittable in the interop: field read raw
            var ring = Mirror.Field<Selectable, Entity>(em, u, "selectionEntity");
            if (Ecs.Exists(em, ring) && Ecs.Has<SelectableState>(em, ring)) Ecs.Set(em, ring, new SelectableState());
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
            var cfg = Il2CppSystems.GameStateSystems.GameState.WavesConfig;
            if (!cfg.IsCreated || !cfg.waves.IsCreated) return;
            var list = new JArray();
            foreach (var w in cfg.waves)
                list.Add(new JArray(w.waveId, N(w.waveDynamicData.nextSpawnTime), w.waveDynamicData.spawnsCount, N(w.waveDynamicData.countIncrease), w.waveDynamicData.healthIncrease));
            var act = new JArray();
            if (Il2CppSystems.GameStateSystems.GameState.ActiveWavesId != null)
                foreach (var kv in Il2CppSystems.GameStateSystems.GameState.ActiveWavesId) act.Add(new JArray(kv.Key, kv.Value));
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
                var cfg = Il2CppSystems.GameStateSystems.GameState.WavesConfig;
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
                        // 0.4.0: no `arr[i] = v` (WaveNative is not blittable, the write broke the entry): raw write in place
                        if (TowerSync.WriteWave(i, d.nextSpawnTime, d.spawnsCount, d.countIncrease, d.healthIncrease)) changed = true;
                        break;
                    }
                var act = Il2CppSystems.GameStateSystems.GameState.ActiveWavesId;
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
        private static Ecs.Query _events;

        public static void Before(SystemBase system)
        {
            if (!Features.On("waveind") || Plugin.Role == Role.Off || Plugin.Net == null || !Plugin.Net.Connected) return;
            var em = system.EntityManager;
            if (Plugin.Role == Role.Host)
            {
                if (!HostSnapshotSystem.GuestReady) return;
                _events ??= new Ecs.Query(Ecs.RO<WaveIndicatorEvent>());
                var evs = _events.Entities(em);
                if (evs.Length == 0) return;
                float now = UnityEngine.Time.realtimeSinceStartup;
                var list = new JArray();
                foreach (var evE in evs)
                    {
                        var ev = Ecs.Get<WaveIndicatorEvent>(em, evE);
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
                    var e = Ecs.Create(em, Ecs.RW<WaveIndicatorEvent>());
                    Ecs.Set(em, e, ev);
                    if (_logged++ < 6) Plugin.Write($"wave indicator from the host: wave {ev.WaveId}/{ev.WaveComponentId} {ev.State} at {ev.WorldCenterOfMass}");
                }
        }

        public static void Reset() { LastMove.Clear(); while (Incoming.TryDequeue(out _)) { } }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.GameStateSystems.UIBridge), "OnUpdateSimulation")]
    internal static class UiBridgeWavePatch
    {
        private static void Prefix(Il2CppSystems.GameStateSystems.UIBridge __instance)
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
    [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.MissionEventsSystems.EventTriggersSystem), "PullTrigger")]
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
            // 0.4.0: GetExistingSystem<T> returns a SystemHandle now; the managed system by type. In the interop the
            // private field _triggerCounts is a property (Il2Cpp Dictionary<EventTrigger,int>), PullTrigger(EventTrigger, bool)
            var sys = w?.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.MissionEventsSystems.EventTriggersSystem>())
                ?.TryCast<Il2CppSystems.MissionEventsSystems.EventTriggersSystem>();
            if (sys == null) return;
            var counts = sys._triggerCounts;
            if (counts == null) return;
            while (Incoming.TryDequeue(out var m))
                try
                {
                    string k = (string)m["k"];
                    var trig = new ScriptableObjectDefinitions.EventTrigger();
                    bool found = false;
                    foreach (var kv in counts)
                        if (Key(kv.Key) == k) { trig = kv.Key; found = true; break; }
                    if (!found) { if (_logged++ < 12) Plugin.Write($"wave trigger from the host not registered here: {k}"); continue; }
                    var a = m["a"];
                    sys.PullTrigger(trig, a != null && a.Type == JTokenType.Boolean && (bool)a);
                    if (_logged++ < 12) Plugin.Write($"wave trigger from the host pulled: {k} {m["a"]}");
                }
                catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"wave trigger skipped: {(ex.InnerException ?? ex).Message}"); }
        }
    }
}
