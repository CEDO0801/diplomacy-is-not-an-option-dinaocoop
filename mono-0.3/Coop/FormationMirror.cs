using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// The green formation circles while a player drags a move order with the right button (playtest 2026-11-28 #12).
    /// The game draws them with a pool of view entities (FormationViewPriority, ObjectId 297) that only the host's
    /// unit command system fills, also for the guest's drag (its move commands run on the host). The host sends the
    /// visible ones (10/s, fast channel) and the guest copies them onto its own pool, made from the same prefab.
    /// </summary>
    internal class FormationMirror : MonoBehaviour
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private World _world;
        private EntityQuery _views, _prefabs;
        private float _next;
        private bool _sentEmpty = true;
        private readonly List<Entity> _pool = new List<Entity>();
        private Entity _prefab;
        private int _logged, _dragUpdates, _dragLogs;
        private float _dragStart;
        private string _lastFv, _lastSent;
        private float _resendAt;
        private const int ViewObjectId = 297;

        private void Update()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report("FormationMirror", ex); }
        }

        private void Tick()
        {
            if (Plugin.Role == Role.Off || Plugin.Net == null || !Plugin.Net.Connected
                || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "GameWorld") { _world = null; return; }
            if (_world == null || !_world.IsCreated)
            {
                _world = null;
                foreach (var w in World.All)
                    if (w.IsCreated && w.GetExistingSystem<Systems.GameStateSystems.UIInputHandler>() != null) { _world = w; break; }
                if (_world == null) return;
                var em0 = _world.EntityManager;
                _views = em0.CreateEntityQuery(ComponentType.ReadOnly<Components.FormationViewPriority>(), ComponentType.ReadOnly<NonUniformScale>());
                _prefabs = em0.CreateEntityQuery(new EntityQueryDesc
                {
                    All = new[] { ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Prefab>() },
                    Options = EntityQueryOptions.IncludePrefab,
                });
                _pool.Clear();
                _prefab = Entity.Null;
            }
            var em = _world.EntityManager;
            if (!Features.On("formation")) return;
            if (Plugin.Role == Role.Host) HostTick(em);
            else GuestTick(em);
        }

        private static float R(float v) => (float)Math.Round(v, 2);

        private void HostTick(EntityManager em)
        {
            if (!HostSnapshotSystem.GuestReady || Time.realtimeSinceStartup < _next) return;
            // playtest 0.3.1 #25: at 10/s the guest's preview turned in steps while dragging. Now every frame in which
            // it changed (big formations at most 20/s); unchanged ones are not sent again
            bool fast = Features.On("fvfast");
            _next = Time.realtimeSinceStartup + (fast ? 0f : 0.1f);
            var list = new JArray();
            using (var arr = _views.ToEntityArray(Allocator.Temp))
                foreach (var e in arr)
                {
                    var s = em.GetComponentData<NonUniformScale>(e).Value;
                    if (s.x == 0 && s.z == 0) continue;
                    var p = em.GetComponentData<Translation>(e).Value;
                    var q = em.GetComponentData<Rotation>(e).Value.value;
                    var vp = em.GetComponentData<Components.FormationViewParameters>(e).Value;
                    var dp = em.GetComponentData<Components.FormationDrawParameters>(e).Value;
                    var mc = em.GetComponentData<Components.FormationViewMainColor>(e).Value;
                    var bc = em.GetComponentData<Components.FormationViewBackColor>(e).Value;
                    float al = em.GetComponentData<Components.FormationViewAlphaMul>(e).Value;
                    list.Add(new JArray(R(p.x), R(p.y), R(p.z), R(q.x), R(q.y), R(q.z), R(q.w), R(s.x), R(s.y), R(s.z),
                        R(vp.x), R(vp.y), R(vp.z), R(vp.w), R(dp.x), R(dp.y), R(dp.z), R(dp.w),
                        R(mc.x), R(mc.y), R(mc.z), R(mc.w), R(bc.x), R(bc.y), R(bc.z), R(bc.w), R(al)));
                    if (list.Count >= 150) break;
                }
            if (list.Count == 0 && _sentEmpty) return;
            _sentEmpty = list.Count == 0;
            var line = Replay.Line(new JObject { ["t"] = "fv", ["v"] = list });
            if (fast)
            {
                if (line == _lastSent && Time.realtimeSinceStartup < _resendAt) return; // resend a still one twice a second
                _lastSent = line;
                _resendAt = Time.realtimeSinceStartup + 0.5f;
                if (list.Count > 60) _next = Time.realtimeSinceStartup + 0.05f;
            }
            Plugin.Net.SendFast(line);
        }

        private void GuestTick(EntityManager em)
        {
            JObject latest = null;
            while (Incoming.TryDequeue(out var m)) latest = m;
            if (latest == null) return;
            // test aid: how often the preview changes during a drag
            int shown = ((JArray)latest["v"]).Count;
            string txt = latest["v"].ToString(Newtonsoft.Json.Formatting.None);
            bool changed = txt != _lastFv;
            _lastFv = txt;
            if (shown > 0) { if (changed && _dragUpdates++ == 0) _dragStart = Time.realtimeSinceStartup; }
            else if (_dragUpdates > 0)
            {
                float secs = Time.realtimeSinceStartup - _dragStart;
                if (_dragLogs++ < 30) Plugin.Write($"formation preview: {_dragUpdates} changes in {secs:F2} s ({(secs > 0 ? _dragUpdates / secs : 0):F0}/s)");
                _dragUpdates = 0;
            }
            if (_prefab == Entity.Null || !em.Exists(_prefab))
            {
                // the view prefab (ObjectId 297); the game adds the view components when it instantiates it
                using (var arr = _prefabs.ToEntityArray(Allocator.Temp))
                    foreach (var p in arr)
                        if (em.GetComponentData<Components.RawComponents.ObjectId>(p).value == ViewObjectId) { _prefab = p; break; }
                if (_prefab == Entity.Null) { if (_logged++ < 3) Plugin.Write("formation mirror: no view prefab on the guest"); return; }
            }
            var list = (JArray)latest["v"];
            _pool.RemoveAll(e => !em.Exists(e));
            while (_pool.Count < list.Count)
            {
                var n = em.Instantiate(_prefab);
                if (!em.HasComponent<NonUniformScale>(n)) em.AddComponentData(n, new NonUniformScale());
                if (!em.HasComponent<Components.FormationViewPriority>(n)) em.AddComponentData(n, new Components.FormationViewPriority());
                if (!em.HasComponent<Components.FormationViewParameters>(n)) em.AddComponentData(n, new Components.FormationViewParameters());
                if (!em.HasComponent<Components.FormationDrawParameters>(n)) em.AddComponentData(n, new Components.FormationDrawParameters());
                if (!em.HasComponent<Components.FormationViewMainColor>(n)) em.AddComponentData(n, new Components.FormationViewMainColor());
                if (!em.HasComponent<Components.FormationViewBackColor>(n)) em.AddComponentData(n, new Components.FormationViewBackColor());
                if (!em.HasComponent<Components.FormationViewAlphaMul>(n)) em.AddComponentData(n, new Components.FormationViewAlphaMul());
                _pool.Add(n);
            }
            for (int i = 0; i < _pool.Count; i++)
            {
                var e = _pool[i];
                if (i >= list.Count) { em.SetComponentData(e, new NonUniformScale { Value = float3.zero }); continue; }
                var v = (JArray)list[i];
                float F(int k) => (float)v[k];
                em.SetComponentData(e, new Translation { Value = new float3(F(0), F(1), F(2)) });
                em.SetComponentData(e, new Rotation { Value = new quaternion(F(3), F(4), F(5), F(6)) });
                em.SetComponentData(e, new NonUniformScale { Value = new float3(F(7), F(8), F(9)) });
                em.SetComponentData(e, new Components.FormationViewParameters { Value = new float4(F(10), F(11), F(12), F(13)) });
                em.SetComponentData(e, new Components.FormationDrawParameters { Value = new float4(F(14), F(15), F(16), F(17)) });
                em.SetComponentData(e, new Components.FormationViewMainColor { Value = new float4(F(18), F(19), F(20), F(21)) });
                em.SetComponentData(e, new Components.FormationViewBackColor { Value = new float4(F(22), F(23), F(24), F(25)) });
                em.SetComponentData(e, new Components.FormationViewAlphaMul { Value = F(26) });
            }
        }
    }
}
