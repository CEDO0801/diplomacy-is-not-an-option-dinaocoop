using System;
using System.Linq;
using Components;
using Components.RawComponents;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace DinaoCoop
{
    /// <summary>
    /// Host: the guest's rally point is written straight into its barracks, as the game's own job does it (nearest free
    /// place). Replaying the command needed the guest's selection for a moment and the flag flashed up on the host
    /// (playtest 2026-11-30 #7). Only barracks the host has not selected itself: with those its flag should move.
    /// </summary>
    internal static class GuestFlag
    {
        private static int _logged;

        public static bool Set(EntityManager em, JObject msg)
        {
            try
            {
                var cs = (JArray)msg["c"];
                if (!Features.On("guestflag") || !Commands.Has(cs, "UnitTrainerFlagSetCommand")) return false;
                var pd = cs.FirstOrDefault(c => ((string)c["n"]).EndsWith("CommandGroundPositionData"));
                if (pd == null) return false;
                object data = Commands.ReadStruct(typeof(Components.Commands.CommandGroundPositionData), pd["f"], 0);
                var pf = typeof(Components.Commands.CommandGroundPositionData).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).FirstOrDefault(f => f.FieldType == typeof(float2));
                if (pf == null) return false;
                var pos = (float2)pf.GetValue(data);
                var targets = ((JArray)msg["sel"]).Select(id => Commands.FromWire((string)id)).Where(e => e != Entity.Null && Safe.Alive(em, e) && em.HasComponent<UnitTrainer>(e)).ToList();
                if (targets.Count == 0 || targets.Any(e => em.HasComponent<Selected>(e))) return false;
                var map = CellSync.Map(em);
                if (map == null) return false;
                var m = map.Value;
                m.GetFirstFreePosition(pos, out var free, -1, 0);
                if (math.any(math.isnan(free)) || math.distance(free, pos) > 60f) return false;
                foreach (var e in targets)
                {
                    var t = em.GetComponentData<UnitTrainer>(e);
                    t.FlagPoint = free;
                    em.SetComponentData(e, t);
                }
                HostMirrorSystem.SoonUntil = UnityEngine.Time.realtimeSinceStartup + 0.6f;
                if (_logged++ < 20) Plugin.Write($"guest rally point set on {targets.Count} building(s): {free}");
                return true;
            }
            catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"guest rally point: {ex.Message}"); return false; }
        }
    }
}
