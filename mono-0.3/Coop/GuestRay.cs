using System.Collections.Generic;
using Components.RawComponents;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace DinaoCoop
{
    /// <summary>
    /// Host: the guest's astral ray, started by GuestCast. It has no DeathRay component: the game knows only one, tied to the
    /// host's mouse and spell choice. Damage, trail and end are done here exactly like the game's own jobs (SpellTargetSystem.ProcessDeathRay). So both players
    /// can use the ray at the same time, and the guest's right click ends it at once (playtest 2026-11-30 #3, #4).
    /// </summary>
    internal static class GuestRay
    {
        private static Entity _ray, _trace;
        private static float _left, _toEffect;
        private static bool _fixed;
        private static World _world;

        public static bool Active => _ray != Entity.Null;
        public static bool IsMine(Entity e) => e != Entity.Null && (e == _ray || e == _trace);

        private static void Hook(EntityManager em)
        {
            if (_world == em.World) return;
            _world = em.World;
            _ray = _trace = Entity.Null;
        }

        private static Components.Structs.DeathRaySpellData Data => Systems.GameStateSystems.GameState.Settings.globalSettings.data.deathRaySpellData;

        public static void Start(EntityManager em, Entity ray, float3 at, float time)
        {
            Hook(em);
            _ray = ray;
            _left = time;
            _toEffect = 0;
            _fixed = false;
            _trace = Entity.Null;
            if (Systems.GameStateSystems.GameState.PrefabsMap.TryGetValue(Data.deathRayTrace, out var prefab))
            {
                _trace = em.Instantiate(prefab);
                em.SetComponentData(_trace, new Translation { Value = at });
            }
            while (SpellSync.RayMessages.TryDequeue(out _)) { }
            Plugin.Write($"guest ray started: {_ray}, {_left:F1} s, trail {_trace}");
        }

        public static void HostTick(EntityManager em)
        {
            Hook(em);
            if (!Active) return;
            bool stop = !em.Exists(_ray) || !Plugin.Net.Connected;
            while (SpellSync.RayMessages.TryDequeue(out var m))
            {
                if (m == "rayfix") _fixed = true;
                else if (m == "raystop") stop = true;
            }
            if (stop) { End(em); return; }
            float dt = em.World.Time.DeltaTime;
            var t = em.GetComponentData<Translation>(_ray);
            if (!_fixed && PartnerView.PartnerGround is UnityEngine.Vector2 g)
            {
                // 20 positions a second come in: glide between them, so the damage track has no jumps either
                var want = new float3(g.x, t.Value.y, g.y);
                t.Value = math.lerp(t.Value, want, 1f - math.exp(-UnityEngine.Time.unscaledDeltaTime * 22f));
                em.SetComponentData(_ray, t);
            }
            if (em.Exists(_trace)) em.SetComponentData(_trace, t);
            if (dt <= 0) return; // paused
            _left -= dt;
            _toEffect -= dt;
            if (_toEffect <= 0)
            {
                _toEffect = Data.deathRayDamageDelay;
                var fx = em.CreateEntity();
                em.AddComponentData(fx, new SpellEffect { SpellType = Utility.EnumsStorage.SpellType.DeathRay, targetPosition = t.Value });
            }
            if (_left <= 0) End(em);
        }

        private static void End(EntityManager em)
        {
            if (em.Exists(_ray))
            {
                var t = em.GetComponentData<Translation>(_ray);
                if (Systems.GameStateSystems.GameState.PrefabsMap.TryGetValue(Data.deathRayFinalTarget, out var prefab))
                    em.SetComponentData(em.Instantiate(prefab), t);
                em.DestroyEntity(_ray);
            }
            if (em.Exists(_trace) && !em.HasComponent<DelayedDestroy>(_trace))
            {
                em.AddComponentData(_trace, new SetDeathRayAudioEventTask { parameter = 1f });
                em.AddComponentData(_trace, new DelayedDestroy { timeLeft = 3f });
            }
            _ray = _trace = Entity.Null;
            if (Plugin.Net.Connected) Plugin.Net.Send("{\"t\":\"rayend\"}");
            Plugin.Write("guest ray ended");
        }
    }
}
