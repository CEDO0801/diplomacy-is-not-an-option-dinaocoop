using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Components.RawComponents;
using DinaoCoop.Json;
using Unity.Entities;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;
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
        private static IntPtr _world;
        // 0.4.0: Ecs queries, made on first use (they follow the world themselves)
        private static Ecs.Query _q, _pick, _fly, _prefabQ, _ownQ;
        private static float _next;
        private static int _logged;
        private static readonly Dictionary<Entity, float3> _sent = new Dictionary<Entity, float3>();
        private class Copy { public Entity E; public float3 Target, Vel; public float At; public double HostAt; public bool Moves, Own; }
        private static readonly Dictionary<string, Copy> _shown = new Dictionary<string, Copy>();
        private static readonly Dictionary<Entity, float3> _flySent = new Dictionary<Entity, float3>();
        private class Flying { public Entity E; public float3 Pos; public quaternion Rot; public float At; }
        private static readonly Dictionary<string, Flying> _flying = new Dictionary<string, Flying>();
        private static readonly Dictionary<int, Entity> _prefabs = new Dictionary<int, Entity>();

        public static void Reset() { _flying.Clear(); _flySent.Clear(); _sent.Clear(); _shown.Clear(); _prefabs.Clear(); _ids = null; _idsPartial = false; _healWorldSet = false; _world = IntPtr.Zero; _idsLog = 0; _tickErr.Clear(); /* Z2: log again per session */ while (Incoming.TryDequeue(out _)) { } }

        private static bool _idsPartial;
        private static float _idsRetryAt;
        private static int _idsLog;

        /// <summary>Object ids of the effect prefabs, from the game's settings (names, so a game update keeps working).
        /// M35 (REVIEW-0.4.1 #5): a set that stopped half way (settings unreadable during a scene change) is used but read
        /// again every 5 s until it is complete, instead of being kept for good.</summary>
        private static HashSet<int> Ids()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (_ids != null && ((_ids.Count > 0 && !_idsPartial) || now < _idsRetryAt)) return _ids;
            var gs = Il2CppSystems.GameStateSystems.GameState.Settings;
            if (gs?.globalSettings?.data == null) { _ids ??= new HashSet<int>(); return _ids; }
            var set = new HashSet<int>();
            bool partial = false;
            // 0.4.0: GameWorldSettings is an interop class (members are properties, GetFields finds nothing) and the ids
            // are ObjectId: read typed. Meteorite data has properties, the other spell data are blittable fields.
            try
            {
            var d = gs.globalSettings.data;
            Id(set, d.corpseSmellPrefab);
            var me = d.meteoriteSpellData; Id(set, me.meteoriteFinalTarget); Id(set, me.meteorite); Id(set, me.meteoriteExplosion);
            var he = d.healSpellData; Id(set, he.healFinalTarget);
            foreach (var su in new[] { d.summonSpellData, d.undeadSummonSpellData }) { Id(set, su.summonLight); Id(set, su.summonFinalTarget); }
            var dr = d.deathRaySpellData; Id(set, dr.deathRayFinalTarget); Id(set, dr.deathRayFlash); Id(set, dr.deathRayTrace);
            var ur = d.undeadResurrectionSpellData; Id(set, ur.finalTarget); Id(set, ur.spawnEffect);
            }
            catch (Exception ex) { partial = true; if (_idsLog < 3) Plugin.Write($"effect prefabs: settings unreadable ({ex.Message}), read again in 5 s"); }
            if (partial && _ids != null) set.UnionWith(_ids); // keep what an earlier partial read found
            bool wasPartial = _idsPartial;
            _ids = set; _idsPartial = partial; _idsRetryAt = now + (partial ? 5f : 1f); // complete and non-empty: never read again
            if (_idsLog < 3 || (wasPartial && !partial)) { _idsLog++; Plugin.Write($"effect prefabs: {string.Join(",", _ids)}{(partial ? " (partial)" : "")}"); }
            return _ids;
        }

        private static void Id(HashSet<int> set, ObjectId id) { if (id.value > 0) set.Add(id.value); }

        // M35 (REVIEW-0.4.1 #5): the heal marker id, read once per real world (World.SequenceNumber) from checked settings.
        // Missing data: 0 (only the heal special case is skipped) and read again 2 s later.
        private static int _healId;
        private static ulong _healWorld;
        private static bool _healWorldSet, _healLogged;
        private static float _healRetryAt;

        internal static int HealId(EntityManager em)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            ulong seq = 0;
            try { var w = em.World; if (w != null) seq = w.SequenceNumber; } catch (Exception) { }
            if (!_healWorldSet || seq != _healWorld) { _healWorld = seq; _healWorldSet = true; _healId = 0; _healRetryAt = 0f; }
            if (_healId > 0 || now < _healRetryAt) return _healId;
            _healRetryAt = now + 2f;
            try
            {
                var data = Il2CppSystems.GameStateSystems.GameState.Settings?.globalSettings?.data;
                if (data != null)
                {
                    int v = data.healSpellData.healFinalTarget.value;
                    if (v > 0) { _healId = v; Plugin.Write($"effect prefabs: heal marker {v} (world {seq})"); }
                }
            }
            catch (Exception ex)
            {
                if (!_healLogged) { _healLogged = true; Plugin.Write($"effect prefabs: heal marker id unreadable, heal fix skipped until readable ({ex.Message})"); }
            }
            return _healId;
        }

        private static readonly HashSet<string> _tickErr = new HashSet<string>();

        /// <summary>M35: an exception in the effect mirror must not end the caller's tick (HostMirror: economy, research,
        /// buildings follow). Logged once per exception type.</summary>
        public static void HostTick(EntityManager em)
        {
            try { HostTickCore(em); }
            catch (Exception ex)
            {
                if (_tickErr.Add("host " + ex.GetType().Name))
                    Plugin.Write($"effects (host): tick skipped, the mirror goes on ({ex.GetType().Name}: {ex.Message}); this kind is not logged again");
            }
        }

        private static void HostTickCore(EntityManager em)
        {
            if (!Features.On("vfx") || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.04f;
            var ids = Ids();
            if (ids.Count == 0) return;
            // #125 (ANALYSE-125-heal): the unparented heal marker can carry a stale LocalToWorld for one tick; send its live transform
            int healId = HealId(em);
            _q ??= new Ecs.Query(Ecs.RO<ObjectId>(), Ecs.RO<LocalToWorld>());
            _pick ??= new Ecs.Query(Ecs.RO(Mirror.TiOf<Components.PickableResource>()), Ecs.RO<ObjectId>());
            _fly ??= new Ecs.Query(Ecs.RO<Exploded>(), Ecs.RO<Components.Tree>(), Ecs.RO<LocalTransform>(), Ecs.RO<LocalToWorld>());
            // world pointer, not the World wrapper (a new wrapper per call is not ==)
            var wp = em.World.Pointer;
            if (_world != wp) { _world = wp; _sent.Clear(); _flySent.Clear(); }
            // what lies on the ground to be picked up (soul crystals, dropped resources): the system that makes and takes
            // them is off on the guest (playtest 2026-11-30 #9.1: the guest saw none)
            var pick = new HashSet<Entity>();
            foreach (var e in _pick.Entities(em)) pick.Add(e);
            JArray add = null, move = null, gone = null;
            var now = new HashSet<Entity>();
            // 0.4.0: was _q.CompleteDependency(); Ecs has only the all-jobs variant (LocalToWorld is written by jobs)
            Ecs.CompleteAllJobs(em);
            var ents = _q.Entities(em);
                for (int i = 0; i < ents.Length; i++)
                {
                    var e = ents[i];
                    bool isPick = pick.Contains(e);
                    int obj = Ecs.Get<ObjectId>(em, e).value;
                    if (!isPick && !ids.Contains(obj)) continue;
                    if (AimView.Display.Contains(e)) continue;
                    var ltw = Ecs.Get<LocalToWorld>(em, e);
                    if (healId > 0 && obj == healId && !isPick && !Ecs.Has<Parent>(em, e)
                        && Ecs.TryGet<LocalTransform>(em, e, out var hlt))
                        ltw.Value = float4x4.TRS(hlt.Position, hlt.Rotation, hlt.Scale);
                    var p = ltw.Position;
                    if (p.x == 0 && p.y == 0 && p.z == 0) continue; // not placed yet
                    now.Add(e);
                    if (!_sent.TryGetValue(e, out var old))
                    {
                        _sent[e] = p;
                        if (!isPick) HostMirrorSystem.SoonUntil = UnityEngine.Time.realtimeSinceStartup + 2f; // what the effect destroys shows up quickly too
                        var q = new quaternion(math.orthonormalize(new float3x3(ltw.Value))).value;
                        (add = add ?? new JArray()).Add(new JArray($"{e.Index}:{e.Version}", obj, R(p.x), R(p.y), R(p.z), R(q.x), R(q.y), R(q.z), R(q.w),
                            R(math.length(ltw.Value.c0.xyz)),
                            Ecs.Has<ShaderStartTime>(em, e) ? (JToken)Ecs.Get<ShaderStartTime>(em, e).Value : JValue.CreateNull(),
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
                foreach (var e in _fly.Entities(em))
                {
                    var flt = Ecs.Get<LocalTransform>(em, e);
                    var tr = flt.Position;
                    var rq = flt.Rotation.value;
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
                    if (!Ecs.Exists(em, fl.E) || Ecs.Has<Disabled>(em, fl.E) || now - fl.At > 10f) { _flying.Remove(k); continue; }
                    float w = 1f - math.exp(-dt * 22f);
                    if (!Ecs.Has<LocalTransform>(em, fl.E)) { _flying.Remove(k); continue; }
                    var lt = Ecs.Get<LocalTransform>(em, fl.E); // read-modify-write, scale stays
                    lt.Position = math.lerp(lt.Position, fl.Pos, w);
                    lt.Rotation = math.slerp(lt.Rotation, fl.Rot, w);
                    Ecs.Set(em, fl.E, lt);
                }
            foreach (var c in _shown.Values)
            {
                if (!c.Moves || !Ecs.Exists(em, c.E) || !Ecs.Has<LocalTransform>(em, c.E)) continue;
                var lt = Ecs.Get<LocalTransform>(em, c.E);
                var t = lt.Position;
                if (c.Own && SpellSync.MyRay && !SpellSync.MyRayFixed)
                {
                    var g = GroundOverridePatch.RealGround;
                    lt.Position = math.lerp(t, new float3(g.x, t.y, g.y), 1f - math.exp(-dt * 40f));
                    Ecs.Set(em, c.E, lt);
                    continue;
                }
                var want = c.Target + (paused ? float3.zero : c.Vel * math.min(now - c.At, 0.12f));
                lt.Position = math.distancesq(t, want) > 2500f ? want : math.lerp(t, want, 1f - math.exp(-dt * 30f));
                Ecs.Set(em, c.E, lt);
            }
        }

        /// <summary>Guest stopped its ray: gone at once, not only when the host says so.</summary>
        public static void HideOwn(EntityManager em)
        {
            foreach (var k in _shown.Keys.ToList())
                if (_shown[k].Own) { if (Ecs.Exists(em, _shown[k].E)) Ecs.Destroy(em, _shown[k].E); }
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
                    {
                        // own query instead of Snapshot.Prefabs (same types; Prefab named, so no IncludePrefab needed)
                        _prefabQ ??= new Ecs.Query(Ecs.RO<ObjectId>(), Ecs.RO<Prefab>());
                        foreach (var pf in _prefabQ.Entities(em))
                        {
                            int o = Ecs.Get<ObjectId>(em, pf).value;
                            if (!_prefabs.ContainsKey(o)) _prefabs[o] = pf;
                        }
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
                    var e = Ecs.Instantiate(em, prefab);
                    AimView.DisplayOnly(em, e);
                    var rot = new quaternion((float)a[5], (float)a[6], (float)a[7], (float)a[8]);
                    // 0.4.0: one LocalTransform, read-modify-write (prefab scale stays unless the host sent one);
                    // the scale was AimView.SetScale (Scale/NonUniformScale, both gone)
                    float sc = (float)a[9];
                    if (Ecs.Has<LocalTransform>(em, e))
                    {
                        var lt = Ecs.Get<LocalTransform>(em, e);
                        lt.Position = pos; lt.Rotation = rot;
                        if (sc > 0 && !float.IsNaN(sc)) lt.Scale = sc;
                        Ecs.Set(em, e, lt);
                    }
                    else Ecs.Add(em, e, new LocalTransform { Position = pos, Rotation = rot, Scale = sc > 0 && !float.IsNaN(sc) ? sc : 1f });
                    if (Ecs.Has<LocalToWorld>(em, e)) Ecs.Set(em, e, new LocalToWorld { Value = float4x4.TRS(pos, rot, (float)a[9]) });
                    // when the effect's shader animation began, in session time (the same on both): mist and explosions
                    if (a.Count > 10 && a[10].Type != JTokenType.Null)
                    {
                        var st = new ShaderStartTime { Value = (float)a[10] };
                        if (Ecs.Has<ShaderStartTime>(em, e)) Ecs.Set(em, e, st); else Ecs.Add(em, e, st);
                    }
                    _shown[id] = new Copy { E = e, Target = pos, At = UnityEngine.Time.realtimeSinceStartup, HostAt = hostAt, Own = own, Moves = own };
                    if (isPick && _pickLog++ < 8) Plugin.Write($"pickable {obj} shown at {pos.x:F1},{pos.z:F1}");
                }
            int healId = msg["m"] is JArray ? HealId(em) : 0; // M35: checked, once per world (0 = heal fix skipped for now)
            if (msg["m"] is JArray move)
                foreach (JArray m in move)
                    if (_shown.TryGetValue((string)m[0], out var c) && Ecs.Exists(em, c.E) && Ecs.Has<LocalTransform>(em, c.E))
                    {
                        var to = new float3((float)m[1], (float)m[2], (float)m[3]);
                        // #125: a corrected heal marker is set exactly, a position fix is not a flight path (meteor/beam keep moving)
                        if (healId > 0 && Ecs.TryGet<ObjectId>(em, c.E, out var effectId) && effectId.value == healId)
                        {
                            c.Target = to; c.Vel = float3.zero; c.Moves = false; c.HostAt = hostAt;
                            c.At = UnityEngine.Time.realtimeSinceStartup;
                            GuestRay.SetPos(em, c.E, to);
                            continue;
                        }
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
                        if (e == Entity.Null || !Safe.Alive(em, e) || !Ecs.Has<LocalTransform>(em, e)) continue;
                        if (Ecs.Has<Static>(em, e)) Ecs.Remove<Static>(em, e); // as the game does: it moves now
                        _flying[id] = fl = new Flying { E = e };
                    }
                    fl.Pos = new float3((float)f[1], (float)f[2], (float)f[3]);
                    fl.Rot = new quaternion((float)f[4], (float)f[5], (float)f[6], (float)f[7]);
                    fl.At = UnityEngine.Time.realtimeSinceStartup;
                }
            if (msg["g"] is JArray gone)
                foreach (var g in gone)
                    if (_shown.TryGetValue((string)g, out var c)) { _shown.Remove((string)g); if (Ecs.Exists(em, c.E)) Ecs.Destroy(em, c.E); }
        }

        private static int _pickLog;

        private static Entity Own(EntityManager em, int obj, float3 pos)
        {
            _ownQ ??= new Ecs.Query(Ecs.RO(Mirror.TiOf<Components.PickableResource>()), Ecs.RO<ObjectId>(), Ecs.RO<LocalTransform>());
            foreach (var e in _ownQ.Entities(em))
                if (!AimView.Display.Contains(e) && Ecs.Get<ObjectId>(em, e).value == obj && math.distancesq(Ecs.Get<LocalTransform>(em, e).Position.xz, pos.xz) < 0.25f) return e;
            return Entity.Null;
        }
    }

    /// <summary>
    /// Small pieces of host state the guest's UI needs: the construction queue (priority number, shown as -1, playtest
    /// 2026-11-29 #10) and which citizens are unemployed (no message for too few free workers, #2, #18: the guest's
    /// puppets all counted as free).
    /// </summary>
    internal static unsafe class HostState
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static float _next, _applyNext;
        private static string _last;
        private static JObject _state;
        private static int _logged;
        private static bool _resizeErr;
        private static Ecs.Query _queueQ, _unemployedQ, _citizenQ;

        public static void Reset() { _last = null; _state = null; while (Incoming.TryDequeue(out _)) { } }

        public static void HostTick(EntityManager em)
        {
            if (!Features.On("hoststate") || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.5f;
            var msg = new JObject { ["t"] = "hs" };
            _queueQ ??= new Ecs.Query(Ecs.RO<Components.SingletonComponents.ConstructionQueueBuffer>());
            _unemployedQ ??= new Ecs.Query(Ecs.RO<Components.Citizen>(), Ecs.RO<Components.Unemployed>());
            var qe = _queueQ.Single(em);
            if (qe.m_RawData != 0)
            {
                var list = new JArray();
                foreach (var x in Ecs.Buf<Components.SingletonComponents.ConstructionQueueBuffer>(em, qe))
                    list.Add(Commands.ToWire(x.constructionEntity));
                msg["q"] = list;
            }
            var un = new JArray();
            foreach (var e in _unemployedQ.Entities(em)) un.Add(Commands.ToWire(e));
            msg["u"] = un;
            string line = Replay.Line(msg);
            if (line == _last) return;
            _last = line;
            Plugin.Net.Send(line);
        }

        public static void GuestTick(EntityManager em, Il2CppSystems.GameStateSystems.GameStateArchetypesStorage ui)
        {
            while (Incoming.TryDequeue(out var m)) { _state = m; _applyNext = 0; }
            if (_state == null || Commands.InMapper == null || UnityEngine.Time.realtimeSinceStartup < _applyNext) return;
            _applyNext = UnityEngine.Time.realtimeSinceStartup + 1f; // again later: a new building may be mapped only now
            try
            {
                bool changed = false;
                if (_state["q"] is JArray q)
                {
                    _queueQ ??= new Ecs.Query(Ecs.RO<Components.SingletonComponents.ConstructionQueueBuffer>());
                    var qe = _queueQ.Single(em);
                    if (qe.m_RawData != 0)
                    {
                        var want = new List<Entity>();
                        foreach (var id in q) { var e = Commands.InMapper((string)id); if (e != Entity.Null) want.Add(e); }
                        var buf = Ecs.Buf<Components.SingletonComponents.ConstructionQueueBuffer>(em, qe);
                        bool same = buf.Length == want.Count;
                        for (int i = 0; same && i < want.Count; i++) same = buf[i].constructionEntity.m_RawData == want[i].m_RawData;
                        if (!same)
                        {
                            // length to the host's with Ecs.BufResize, then the pointer fetched anew (the buffer can move)
                            // and written. The helper throws on a buffer header mismatch: logged once, queue left as it is
                            try
                            {
                                if (buf.Length != want.Count) Ecs.BufResize(em, qe, Ecs.Ti<Components.SingletonComponents.ConstructionQueueBuffer>(), want.Count);
                                if (want.Count > 0)
                                {
                                    var p = Ecs.BufPtr<Components.SingletonComponents.ConstructionQueueBuffer>(em, qe);
                                    for (int i = 0; i < want.Count; i++) p[i] = new Components.SingletonComponents.ConstructionQueueBuffer { constructionEntity = want[i] };
                                }
                                changed = true;
                            }
                            catch (Exception ex)
                            {
                                if (!_resizeErr) { _resizeErr = true; Plugin.Write($"host state: construction queue {buf.Length} -> {want.Count} failed (logged once): {ex.Message}"); }
                            }
                        }
                    }
                }
                if (_state["u"] is JArray u)
                {
                    var want = new HashSet<Entity>();
                    foreach (var id in u) { var e = Commands.InMapper((string)id); if (e != Entity.Null) want.Add(e); }
                    _citizenQ ??= new Ecs.Query(Ecs.RO<Components.Citizen>());
                    foreach (var e in _citizenQ.Entities(em))
                        {
                            bool has = Ecs.Has<Components.Unemployed>(em, e), w = want.Contains(e);
                            if (w && !has) { Ecs.Add<Components.Unemployed>(em, e); changed = true; }
                            else if (!w && has) { Ecs.Remove<Components.Unemployed>(em, e); changed = true; }
                        }
                }
                if (changed)
                {
                    ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings);
                    ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Workers);
                }
            }
            catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"host state skipped: {ex.Message}"); }
        }
    }
}
