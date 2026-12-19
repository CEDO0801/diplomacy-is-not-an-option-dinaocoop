using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Components.RawComponents;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace DinaoCoop
{
    /// <summary>
    /// Pure effects the host's game spawns from systems that are off on the guest: spell effects (summon light,
    /// meteorite, explosion, final targets...) and the green mist over corpses (corpseSmellPrefab). Playtest 2026-11-29
    /// #8, #16: the guest saw none of them. The host reports new, moved and gone effect entities ten times a second,
    /// the guest shows the same prefab.
    /// </summary>
    internal static class VfxMirror
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static HashSet<int> _ids;
        private static World _world;
        private static EntityQuery _q;
        private static float _next;
        private static int _logged;
        private static readonly Dictionary<Entity, float3> _sent = new Dictionary<Entity, float3>();
        private class Copy { public Entity E; public float3 Target, Vel; public float At; public double HostAt; public bool Moves, Own; }
        private static readonly Dictionary<string, Copy> _shown = new Dictionary<string, Copy>();
        private static EntityQuery _pick, _fly;
        private static readonly Dictionary<Entity, float3> _flySent = new Dictionary<Entity, float3>();
        private class Flying { public Entity E; public float3 Pos; public quaternion Rot; public float At; }
        private static readonly Dictionary<string, Flying> _flying = new Dictionary<string, Flying>();
        private static readonly Dictionary<int, Entity> _prefabs = new Dictionary<int, Entity>();

        public static void Reset() { _flying.Clear(); _flySent.Clear(); _sent.Clear(); _shown.Clear(); _prefabs.Clear(); _ids = null; _world = null; while (Incoming.TryDequeue(out _)) { } }

        /// <summary>Object ids of the effect prefabs, from the game's settings (names, so a game update keeps working).</summary>
        private static HashSet<int> Ids()
        {
            if (_ids != null && _ids.Count > 0) return _ids;
            _ids = new HashSet<int>();
            var gs = Systems.GameStateSystems.GameState.Settings;
            object data = gs?.globalSettings == null ? null : (object)gs.globalSettings.data;
            if (data == null) return _ids;
            Add(data, new[] { "corpseSmellPrefab" });
            foreach (var f in data.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (f.Name.EndsWith("SpellData"))
                    Add(f.GetValue(data), new[] { "summonLight", "summonFinalTarget", "meteoriteFinalTarget", "meteorite", "meteoriteExplosion", "healFinalTarget",
                        "deathRayFinalTarget", "deathRayFlash", "deathRayTrace", "finalTarget", "spawnEffect" });
            Plugin.Write($"effect prefabs: {string.Join(",", _ids)}");
            return _ids;
        }

        private static void Add(object o, string[] names)
        {
            foreach (var f in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (f.FieldType == typeof(int) && names.Contains(f.Name)) { int v = (int)f.GetValue(o); if (v > 0) _ids.Add(v); }
        }

        public static void HostTick(EntityManager em)
        {
            if (!Features.On("vfx") || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.04f;
            var ids = Ids();
            if (ids.Count == 0) return;
            if (_world != em.World)
            {
                _world = em.World;
                _q = em.CreateEntityQuery(ComponentType.ReadOnly<ObjectId>(), ComponentType.ReadOnly<LocalToWorld>());
                _pick = em.CreateEntityQuery(ComponentType.ReadOnly<Components.PickableResource>(), ComponentType.ReadOnly<ObjectId>());
                _fly = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Exploded>(), ComponentType.ReadOnly<Components.Tree>(), ComponentType.ReadOnly<Translation>(), ComponentType.ReadOnly<Rotation>(), ComponentType.ReadOnly<LocalToWorld>() } });
                _sent.Clear(); _flySent.Clear();
            }
            // what lies on the ground to be picked up (soul crystals, dropped resources): the system that makes and takes
            // them is off on the guest (playtest 2026-11-30 #9.1: the guest saw none)
            var pick = new HashSet<Entity>();
            using (var pa = _pick.ToEntityArray(Allocator.Temp)) foreach (var e in pa) pick.Add(e);
            JArray add = null, move = null, gone = null;
            var now = new HashSet<Entity>();
            _q.CompleteDependency();
            using (var ents = _q.ToEntityArray(Allocator.Temp))
            using (var objs = _q.ToComponentDataArray<ObjectId>(Allocator.Temp))
            using (var ltw = _q.ToComponentDataArray<LocalToWorld>(Allocator.Temp))
                for (int i = 0; i < ents.Length; i++)
                {
                    var e = ents[i];
                    bool isPick = pick.Contains(e);
                    if (!isPick && !ids.Contains(objs[i].value)) continue;
                    if (AimView.Display.Contains(e)) continue;
                    var p = ltw[i].Position;
                    if (math.all(p == float3.zero)) continue; // not placed yet
                    now.Add(e);
                    if (!_sent.TryGetValue(e, out var old))
                    {
                        _sent[e] = p;
                        if (!isPick) HostMirrorSystem.SoonUntil = UnityEngine.Time.realtimeSinceStartup + 2f; // what the effect destroys shows up quickly too
                        var q = new quaternion(math.orthonormalize(new float3x3(ltw[i].Value))).value;
                        (add = add ?? new JArray()).Add(new JArray($"{e.Index}:{e.Version}", objs[i].value, R(p.x), R(p.y), R(p.z), R(q.x), R(q.y), R(q.z), R(q.w),
                            R(math.length(ltw[i].Value.c0.xyz)),
                            em.HasComponent<ShaderStartTime>(e) ? (JToken)em.GetComponentData<ShaderStartTime>(e).Value : JValue.CreateNull(),
                            GuestRay.IsMine(e) ? 1 : 0, isPick ? 1 : 0));
                    }
                    else if (!isPick && math.distancesq(old, p) > 0.0025f)
                    {
                        _sent[e] = p;
                        (move = move ?? new JArray()).Add(new JArray($"{e.Index}:{e.Version}", R(p.x), R(p.y), R(p.z)));
                    }
                }
            foreach (var e in _sent.Keys.Where(k => !now.Contains(k)).ToList()) { _sent.Remove(e); (gone = gone ?? new JArray()).Add($"{e.Index}:{e.Version}"); }
            JArray fly = null;
            using (var fe = _fly.ToEntityArray(Allocator.Temp))
                foreach (var e in fe)
                {
                    var tr = em.GetComponentData<Translation>(e).Value;
                    var rq = em.GetComponentData<Rotation>(e).Value.value;
                    if (_flySent.TryGetValue(e, out var was) && math.distancesq(was, tr) < 0.0001f) continue;
                    _flySent[e] = tr;
                    HostMirrorSystem.SoonUntil = UnityEngine.Time.realtimeSinceStartup + 1f;
                    (fly = fly ?? new JArray()).Add(new JArray($"{e.Index}:{e.Version}", R(tr.x), R(tr.y), R(tr.z), R(rq.x), R(rq.y), R(rq.z), R(rq.w)));
                    if (fly.Count > 150) break;
                }
            if (_flySent.Count > 2000) _flySent.Clear();
            if (add == null && move == null && gone == null && fly == null) return;
            var msg = new JObject { ["t"] = "vfx", ["s"] = Math.Round(UnityEngine.Time.realtimeSinceStartup, 4) };
            if (add != null) msg["a"] = add;
            if (move != null) msg["m"] = move;
            if (gone != null) msg["g"] = gone;
            if (fly != null) msg["f"] = fly;
            Plugin.Net.Send(Replay.Line(msg));
        }

        private static double R(float v) => Math.Round(v, 3);

        public static void GuestTick(EntityManager em)
        {
            while (Incoming.TryDequeue(out var msg))
            {
                try { Apply(em, msg); }
                catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"effect skipped: {ex.Message}"); }
            }
            try { Glide(em); }
            catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"effect glide: {ex.Message}"); }
        }

        /// <summary>Between the host's messages (25 a second) an effect goes on with its speed; the guest's own ray is under
        /// its own mouse (playtest 2026-11-30 #3: ray and meteor jumped).</summary>
        private static void Glide(EntityManager em)
        {
            float now = UnityEngine.Time.realtimeSinceStartup, dt = UnityEngine.Time.unscaledDeltaTime;
            bool paused = UnityEngine.Time.timeScale == 0;
            if (_flying.Count > 0)
                foreach (var k in _flying.Keys.ToList())
                {
                    var fl = _flying[k];
                    if (!em.Exists(fl.E) || em.HasComponent<Disabled>(fl.E) || now - fl.At > 10f) { _flying.Remove(k); continue; }
                    float w = 1f - math.exp(-dt * 22f);
                    var p0 = em.GetComponentData<Translation>(fl.E).Value;
                    em.SetComponentData(fl.E, new Translation { Value = math.lerp(p0, fl.Pos, w) });
                    em.SetComponentData(fl.E, new Rotation { Value = math.slerp(em.GetComponentData<Rotation>(fl.E).Value, fl.Rot, w) });
                }
            foreach (var c in _shown.Values)
            {
                if (!c.Moves || !em.Exists(c.E) || !em.HasComponent<Translation>(c.E)) continue;
                var t = em.GetComponentData<Translation>(c.E).Value;
                if (c.Own && SpellSync.MyRay && !SpellSync.MyRayFixed)
                {
                    var g = GroundOverridePatch.RealGround;
                    em.SetComponentData(c.E, new Translation { Value = math.lerp(t, new float3(g.x, t.y, g.y), 1f - math.exp(-dt * 40f)) });
                    continue;
                }
                var want = c.Target + (paused ? float3.zero : c.Vel * math.min(now - c.At, 0.12f));
                em.SetComponentData(c.E, new Translation { Value = math.distancesq(t, want) > 2500f ? want : math.lerp(t, want, 1f - math.exp(-dt * 30f)) });
            }
        }

        /// <summary>Guest stopped its ray: gone at once, not only when the host says so.</summary>
        public static void HideOwn(EntityManager em)
        {
            foreach (var k in _shown.Keys.ToList())
                if (_shown[k].Own) { if (em.Exists(_shown[k].E)) em.DestroyEntity(_shown[k].E); }
        }

        private static void Apply(EntityManager em, JObject msg)
        {
            double hostAt = (double?)msg["s"] ?? 0;
            if (msg["a"] is JArray add)
                foreach (JArray a in add)
                {
                    string id = (string)a[0];
                    int obj = (int)a[1];
                    if (_shown.ContainsKey(id)) continue;
                    if (_prefabs.Count == 0)
                        using (var arr = Snapshot.Prefabs.ToEntityArray(Allocator.Temp))
                            foreach (var pf in arr)
                            {
                                int o = em.GetComponentData<ObjectId>(pf).value;
                                if (!_prefabs.ContainsKey(o)) _prefabs[o] = pf;
                            }
                    var pos = new float3((float)a[2], (float)a[3], (float)a[4]);
                    bool own = a.Count > 11 && (int)a[11] == 1, isPick = a.Count > 12 && (int)a[12] == 1;
                    if (isPick)
                    {
                        // one from the save is already there
                        var mine = Own(em, obj, pos);
                        if (mine != Entity.Null) { _shown[id] = new Copy { E = mine }; continue; }
                    }
                    if (!_prefabs.TryGetValue(obj, out var prefab)) { if (_logged++ < 5) Plugin.Write($"effect {obj}: no prefab"); continue; }
                    var e = em.Instantiate(prefab);
                    AimView.DisplayOnly(em, e);
                    var rot = new quaternion((float)a[5], (float)a[6], (float)a[7], (float)a[8]);
                    if (em.HasComponent<Translation>(e)) em.SetComponentData(e, new Translation { Value = pos }); else em.AddComponentData(e, new Translation { Value = pos });
                    if (em.HasComponent<Rotation>(e)) em.SetComponentData(e, new Rotation { Value = rot });
                    AimView.SetScale(em, e, (float)a[9]);
                    if (em.HasComponent<LocalToWorld>(e)) em.SetComponentData(e, new LocalToWorld { Value = float4x4.TRS(pos, rot, (float)a[9]) });
                    // when the effect's shader animation began, in session time (the same on both): mist and explosions
                    if (a.Count > 10 && a[10].Type != JTokenType.Null)
                    {
                        var st = new ShaderStartTime { Value = (float)a[10] };
                        if (em.HasComponent<ShaderStartTime>(e)) em.SetComponentData(e, st); else em.AddComponentData(e, st);
                    }
                    _shown[id] = new Copy { E = e, Target = pos, At = UnityEngine.Time.realtimeSinceStartup, HostAt = hostAt, Own = own, Moves = own };
                    if (isPick && _pickLog++ < 8) Plugin.Write($"pickable {obj} shown at {pos.x:F1},{pos.z:F1}");
                }
            if (msg["m"] is JArray move)
                foreach (JArray m in move)
                    if (_shown.TryGetValue((string)m[0], out var c) && em.Exists(c.E) && em.HasComponent<Translation>(c.E))
                    {
                        var to = new float3((float)m[1], (float)m[2], (float)m[3]);
                        double step = hostAt - c.HostAt;
                        c.Vel = step > 0.005 && step < 0.5 ? (to - c.Target) / (float)step : float3.zero;
                        c.Target = to; c.HostAt = hostAt; c.At = UnityEngine.Time.realtimeSinceStartup; c.Moves = true;
                    }
            if (msg["f"] is JArray fly)
                foreach (JArray f in fly)
                {
                    string id = (string)f[0];
                    if (!_flying.TryGetValue(id, out var fl))
                    {
                        var e = Commands.InMapper != null ? Commands.InMapper(id) : Entity.Null;
                        if (e == Entity.Null || !Safe.Alive(em, e) || !em.HasComponent<Translation>(e) || !em.HasComponent<Rotation>(e)) continue;
                        if (em.HasComponent<Static>(e)) em.RemoveComponent<Static>(e); // as the game does: it moves now
                        _flying[id] = fl = new Flying { E = e };
                    }
                    fl.Pos = new float3((float)f[1], (float)f[2], (float)f[3]);
                    fl.Rot = new quaternion((float)f[4], (float)f[5], (float)f[6], (float)f[7]);
                    fl.At = UnityEngine.Time.realtimeSinceStartup;
                }
            if (msg["g"] is JArray gone)
                foreach (var g in gone)
                    if (_shown.TryGetValue((string)g, out var c)) { _shown.Remove((string)g); if (em.Exists(c.E)) em.DestroyEntity(c.E); }
        }

        private static int _pickLog;

        private static Entity Own(EntityManager em, int obj, float3 pos)
        {
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.PickableResource>(), ComponentType.ReadOnly<ObjectId>(), ComponentType.ReadOnly<Translation>());
            using (var arr = q.ToEntityArray(Allocator.Temp))
                foreach (var e in arr)
                    if (!AimView.Display.Contains(e) && em.GetComponentData<ObjectId>(e).value == obj && math.distancesq(em.GetComponentData<Translation>(e).Value.xz, pos.xz) < 0.25f) return e;
            return Entity.Null;
        }
    }

    /// <summary>
    /// Small pieces of host state the guest's UI needs: the construction queue (priority number, shown as -1, playtest
    /// 2026-11-29 #10) and which citizens are unemployed (no message for too few free workers, #2, #18: the guest's
    /// puppets all counted as free).
    /// </summary>
    internal static class HostState
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static float _next, _applyNext;
        private static string _last;
        private static JObject _state;
        private static int _logged;

        public static void Reset() { _last = null; _state = null; while (Incoming.TryDequeue(out _)) { } }

        public static void HostTick(EntityManager em)
        {
            if (!Features.On("hoststate") || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.5f;
            var msg = new JObject { ["t"] = "hs" };
            var qq = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.ConstructionQueueBuffer>());
            if (qq.CalculateEntityCount() == 1)
            {
                var list = new JArray();
                foreach (var x in em.GetBuffer<Components.SingletonComponents.ConstructionQueueBuffer>(qq.GetSingletonEntity()).ToNativeArray(Allocator.Temp))
                    list.Add(Commands.ToWire(x.constructionEntity));
                msg["q"] = list;
            }
            var un = new JArray();
            var uq = em.CreateEntityQuery(ComponentType.ReadOnly<Components.Citizen>(), ComponentType.ReadOnly<Components.Unemployed>());
            using (var arr = uq.ToEntityArray(Allocator.Temp)) foreach (var e in arr) un.Add(Commands.ToWire(e));
            msg["u"] = un;
            string line = Replay.Line(msg);
            if (line == _last) return;
            _last = line;
            Plugin.Net.Send(line);
        }

        public static void GuestTick(EntityManager em, Systems.GameStateSystems.GameStateArchetypesStorage ui)
        {
            while (Incoming.TryDequeue(out var m)) { _state = m; _applyNext = 0; }
            if (_state == null || Commands.InMapper == null || UnityEngine.Time.realtimeSinceStartup < _applyNext) return;
            _applyNext = UnityEngine.Time.realtimeSinceStartup + 1f; // again later: a new building may be mapped only now
            try
            {
                bool changed = false;
                if (_state["q"] is JArray q)
                {
                    var qq = em.CreateEntityQuery(ComponentType.ReadWrite<Components.SingletonComponents.ConstructionQueueBuffer>());
                    if (qq.CalculateEntityCount() == 1)
                    {
                        var want = new List<Entity>();
                        foreach (var id in q) { var e = Commands.InMapper((string)id); if (e != Entity.Null) want.Add(e); }
                        var buf = em.GetBuffer<Components.SingletonComponents.ConstructionQueueBuffer>(qq.GetSingletonEntity());
                        bool same = buf.Length == want.Count;
                        for (int i = 0; same && i < want.Count; i++) same = buf[i].constructionEntity == want[i];
                        if (!same)
                        {
                            buf.Clear();
                            foreach (var e in want) buf.Add(new Components.SingletonComponents.ConstructionQueueBuffer { constructionEntity = e });
                            changed = true;
                        }
                    }
                }
                if (_state["u"] is JArray u)
                {
                    var want = new HashSet<Entity>();
                    foreach (var id in u) { var e = Commands.InMapper((string)id); if (e != Entity.Null) want.Add(e); }
                    var cq = em.CreateEntityQuery(ComponentType.ReadOnly<Components.Citizen>());
                    using (var arr = cq.ToEntityArray(Allocator.Temp))
                        foreach (var e in arr)
                        {
                            bool has = em.HasComponent<Components.Unemployed>(e), w = want.Contains(e);
                            if (w && !has) { em.AddComponent<Components.Unemployed>(e); changed = true; }
                            else if (!w && has) { em.RemoveComponent<Components.Unemployed>(e); changed = true; }
                        }
                }
                if (changed)
                {
                    ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Buildings);
                    ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Workers);
                }
            }
            catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"host state skipped: {ex.Message}"); }
        }
    }
}
