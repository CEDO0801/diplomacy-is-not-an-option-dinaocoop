using System;
using System.Collections.Generic;
using System.Linq;
using Components;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>
    /// Guest: which fields belong to which farm. The host's game links them while placing (FarmField on the field, a
    /// FarmFieldElement buffer on the farm); a farm the guest spawned from its prefab had neither, and the game's
    /// BuildingDestroyJob reads the buffer of every farm: the guest crashed whenever such a farm was demolished
    /// (3 dumps, playtest 2026-11-30; a farm from a save was fine).
    /// </summary>
    internal static class FarmLinks
    {
        private static readonly Dictionary<Entity, long> Wanted = new Dictionary<Entity, long>();
        private static int _logged;

        public static void Reset() => Wanted.Clear();

        public static void Want(Entity field, long hostFarm) => Wanted[field] = hostFarm;

        /// <summary>A farm needs its (maybe still empty) list of fields as soon as it exists.</summary>
        public static void Prepare(EntityManager em, Entity e)
        {
            if (em.HasComponent<Farm>(e) && !em.HasComponent<FarmFieldElement>(e)) em.AddBuffer<FarmFieldElement>(e);
        }

        public static void Tick(EntityManager em, Func<long, Entity> resolve)
        {
            if (Wanted.Count == 0) return;
            foreach (var kv in Wanted.ToArray())
            {
                if (!em.Exists(kv.Key)) { Wanted.Remove(kv.Key); continue; }
                var farm = resolve(kv.Value);
                if (farm == Entity.Null || !em.Exists(farm)) continue; // its farm comes with a later record
                Wanted.Remove(kv.Key);
                if (!em.HasComponent<FarmField>(kv.Key)) em.AddComponentData(kv.Key, new FarmField { farm = farm });
                else if (em.GetComponentData<FarmField>(kv.Key).farm != farm) em.SetComponentData(kv.Key, new FarmField { farm = farm });
                if (!em.HasComponent<FarmFieldElement>(farm)) em.AddBuffer<FarmFieldElement>(farm);
                var buf = em.GetBuffer<FarmFieldElement>(farm);
                bool has = false;
                for (int i = 0; i < buf.Length; i++) if (buf[i].farmField == kv.Key) has = true;
                if (!has) buf.Add(new FarmFieldElement { farmField = kv.Key });
                if (_logged++ < 12) Plugin.Write($"farm field {kv.Key} belongs to farm {farm} ({em.GetBuffer<FarmFieldElement>(farm).Length} fields)");
            }
        }

        /// <summary>Before the game demolishes a farm: no dead fields in its list.</summary>
        public static void Prune(EntityManager em, Entity farm)
        {
            Prepare(em, farm);
            if (!em.HasComponent<FarmFieldElement>(farm)) return;
            var buf = em.GetBuffer<FarmFieldElement>(farm);
            for (int i = buf.Length - 1; i >= 0; i--) if (!em.Exists(buf[i].farmField)) buf.RemoveAt(i);
        }
    }
}
