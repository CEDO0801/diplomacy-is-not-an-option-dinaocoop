using System;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using Components.RawComponents;

namespace DinaoCoop
{
    /// <summary>
    /// Playtest 0.3.0 #26: enemies placed in a campaign map start with HideUnitInFog = 1 (hidden). The game's MoveSystem
    /// sets it to 0 when the unit stands in seen land, but on the guest the units are moved by the host's stream, not by
    /// MoveSystem, so the guest's copies stayed hidden for good: attacked and on the minimap, but not drawn. The guest
    /// does the same check itself (MoveJob.ProcessHideInFog) with its own fog map: hidden while the unit's cell and its
    /// 8 neighbours are all unseen (fog 0), or it is off the map.
    /// </summary>
    internal static class FogHide
    {
        private static float _next;
        private static Ecs.Query _q;

        public static void GuestTick(EntityManager em)
        {
            if (!Features.On("foghide") || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.2f;
            var fog = Il2CppSystems.FogOfWarCalculationSystem.FogMapDynamic;
            if (!fog.IsCreated || fog.Length == 0) return;
            var m = CellSync.Map(em);
            if (m == null) return;
            var map = m;
            _q ??= new Ecs.Query(Ecs.RW<HideUnitInFog>(), Ecs.RO<LocalTransform>()); // follows the world itself
            Ecs.CompleteAllJobs(em);
                foreach (var e in _q.Entities(em))
                {
                    float2 p = Ecs.Get<LocalTransform>(em, e).Position.xz;
                    int i = map.GetPlayableMapRealCellIndex(p);
                    bool hidden = true;
                    if (i >= 0 && i < fog.Length)
                    {
                        hidden = fog[i] == 0;
                        for (int k = 0; hidden && k < 8; k++)
                        {
                            int n = map.GetPlayableMapRealCellIndex(p + (float2)Utility.AdditionalConstants.GetByIndex(k) * map.CellSize);
                            if (n >= 0 && n < fog.Length) hidden = fog[n] == 0;
                        }
                    }
                    var h = Ecs.Get<HideUnitInFog>(em, e);
                    float v = hidden ? 1f : 0f;
                    if (h.Value != v) { h.Value = v; Ecs.Set(em, e, h); }
                }
        }
    }
}
