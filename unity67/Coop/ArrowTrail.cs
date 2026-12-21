using System;
using Components.RawComponents;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.6: the line behind a flying arrow on the guest (owner playtest 2026-12-21: the arc was right, the line was
    /// missing).
    ///
    /// The game draws the line in TrailsDrawSystem from each projectile's ProjectileFlyData: its CURRENT velocity, its
    /// position, where and when it was shot, gravity. On the host ProjectileTrackSystem lowers velocity.y by gravity
    /// every step. That system is off on the guest (the host decides hits), and the guest gets the fly data once, so
    /// its velocity stayed the one from the shot: pointing up for the whole flight (measured in run before1: host
    /// v.y 27 -> -31, guest 27 -> 27), and the line was drawn from a wrong direction.
    ///
    /// The guest now sets velocity.y just before the trail system reads it, from the arc itself: with the time flown
    /// tau = horizontal distance from the shot / horizontal speed (both never change in flight),
    /// y(tau) = y0 + v0 tau + g tau^2 / 2 gives v(tau) = (y - y0) / tau + g tau / 2. That needs no clock and does not
    /// depend on how late the fly data arrived. Feature: trailfix.
    /// </summary>
    internal static unsafe class ArrowTrail
    {
        private static Ecs.Query _q;
        internal static int Fixed, Frames;

        internal static void Before(SystemBase system)
        {
            if (Plugin.Role != Role.Guest || !GuestPuppetSystem.Active || !Features.On("trailfix")) return;
            var em = system.EntityManager;
            _q ??= new Ecs.Query(Ecs.RW(Ecs.Ti<ProjectileFlyData>()), Ecs.RO(Ecs.Ti<LocalTransform>()));
            if (_q.Count(em) == 0) return;
            Frames++;
            foreach (var e in _q.Entities(em))
            {
                var fly = Ecs.Get<ProjectileFlyData>(em, e);
                float speed = math.length(fly.velocity.xz);
                if (!(speed > 0.5f)) continue; // falls straight down (or no data): nothing to derive
                var pos = Ecs.Get<LocalTransform>(em, e).Position;
                float tau = math.length(pos.xz - fly.spawnPosition.xz) / speed;
                if (!(tau > 0.02f) || tau > 60f) continue;
                float vy = (pos.y - fly.spawnPosition.y) / tau + 0.5f * fly.gravity * tau;
                if (float.IsNaN(vy) || float.IsInfinity(vy) || Math.Abs(vy - fly.velocity.y) < 0.01f) continue;
                Ecs.Ptr<ProjectileFlyData>(em, e)->velocity.y = vy;
                Fixed++;
            }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.DrawSystems.TrailsDrawSystem), "OnUpdateSimulation")]
    internal static class ArrowTrailPatch
    {
        private static void Prefix(Il2CppSystems.DrawSystems.TrailsDrawSystem __instance)
        {
            try { ArrowTrail.Before(__instance); }
            catch (Exception ex) { Guard.Report("ArrowTrail", ex); }
        }
    }
}
