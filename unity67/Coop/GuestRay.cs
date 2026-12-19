using System;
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
        private static IntPtr _world; // world pointer (0.4.0), not the wrapper object

        public static bool Active => _ray != Entity.Null;
        public static bool IsMine(Entity e) => e != Entity.Null && (e == _ray || e == _trace);

        private static void Hook(EntityManager em)
        {
            var wp = em.World.Pointer;
            if (_world == wp) return;
            _world = wp;
            _ray = _trace = Entity.Null;
        }

        private static Components.Structs.DeathRaySpellData Data => Il2CppSystems.GameStateSystems.GameState.Settings.globalSettings.data.deathRaySpellData;

        public static void Start(EntityManager em, Entity ray, float3 at, float time)
        {
            Hook(em);
            _ray = ray;
            _left = time;
            _toEffect = 0;
            _fixed = false;
            _trace = Entity.Null;
            if (Il2CppSystems.GameStateSystems.GameState.PrefabsMap.TryGetValue(Data.deathRayTrace, out var prefab))
            {
                _trace = Ecs.Instantiate(em, prefab);
                SetPos(em, _trace, at);
            }
            while (SpellSync.RayMessages.TryDequeue(out _)) { }
            Plugin.Write($"guest ray started: {_ray}, {_left:F1} s, trail {_trace}");
        }

        public static void HostTick(EntityManager em)
        {
            Hook(em);
            if (!Active) return;
            bool stop = !Ecs.Exists(em, _ray) || !Plugin.Net.Connected;
            while (SpellSync.RayMessages.TryDequeue(out var m))
            {
                if (m == "rayfix") _fixed = true;
                else if (m == "raystop") stop = true;
            }
            if (stop) { End(em); return; }
            float dt = Ecs.WorldTime(em.World).DeltaTime; // 0.4.0: the managed World.Time is wrong in 6.7
            var t = Ecs.Get<LocalTransform>(em, _ray);
            if (!_fixed && PartnerView.PartnerGround is UnityEngine.Vector2 g)
            {
                // 20 positions a second come in: glide between them, so the damage track has no jumps either
                var want = new float3(g.x, t.Position.y, g.y);
                t.Position = math.lerp(t.Position, want, 1f - math.exp(-UnityEngine.Time.unscaledDeltaTime * 22f));
                Ecs.Set(em, _ray, t);
            }
            if (Ecs.Exists(em, _trace)) SetPos(em, _trace, t.Position); // was the whole Translation: only the position
            if (dt <= 0) return; // paused
            _left -= dt;
            _toEffect -= dt;
            if (_toEffect <= 0)
            {
                _toEffect = Data.deathRayDamageDelay;
                var fx = Ecs.Create(em);
                Ecs.Add(em, fx, new SpellEffect { SpellType = Utility.EnumsStorage.SpellType.DeathRay, targetPosition = t.Position });
            }
            if (_left <= 0) End(em);
        }

        private static void End(EntityManager em)
        {
            if (Ecs.Exists(em, _ray))
            {
                var t = Ecs.Get<LocalTransform>(em, _ray);
                if (Il2CppSystems.GameStateSystems.GameState.PrefabsMap.TryGetValue(Data.deathRayFinalTarget, out var prefab))
                    SetPos(em, Ecs.Instantiate(em, prefab), t.Position);
                Ecs.Destroy(em, _ray);
            }
            if (Ecs.Exists(em, _trace) && !Ecs.Has<DelayedDestroy>(em, _trace))
            {
                Ecs.Add(em, _trace, new SetDeathRayAudioEventTask { parameter = 1f });
                Ecs.Add(em, _trace, new DelayedDestroy { timeLeft = 3f });
            }
            _ray = _trace = Entity.Null;
            if (Plugin.Net.Connected) Plugin.Net.Send("{\"t\":\"rayend\"}");
            Plugin.Write("guest ray ended");
        }

        /// <summary>Position only, read-modify-write of LocalTransform (rotation and prefab scale stay); added if missing.</summary>
        internal static void SetPos(EntityManager em, Entity e, float3 p)
        {
            if (!Ecs.Has<LocalTransform>(em, e)) { Ecs.Add(em, e, new LocalTransform { Position = p, Rotation = quaternion.identity, Scale = 1f }); return; }
            var lt = Ecs.Get<LocalTransform>(em, e);
            lt.Position = p;
            Ecs.Set(em, e, lt);
        }
    }
}
