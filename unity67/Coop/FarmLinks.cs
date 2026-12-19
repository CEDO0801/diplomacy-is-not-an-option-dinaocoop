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
        private static bool _bufErrLogged;

        // the Ecs buffer helpers throw on a buffer header mismatch instead of writing somewhere wrong: logged once
        private static void BufError(string where, Exception ex)
        {
            if (_bufErrLogged) return;
            _bufErrLogged = true;
            Plugin.Write($"farm links: buffer {where} failed (logged once): {ex.Message}");
        }

        public static void Reset() => Wanted.Clear();

        public static void Want(Entity field, long hostFarm) => Wanted[field] = hostFarm;

        /// <summary>A farm needs its (maybe still empty) list of fields as soon as it exists.</summary>
        public static void Prepare(EntityManager em, Entity e)
        {
            // 0.4.0: Ecs.* instead of the generic EntityManager calls (not reliable under IL2CPP)
            if (!Ecs.Has(em, e, Ecs.TiOf<Farm>())) return;
            try { Ecs.EnsureBuf<FarmFieldElement>(em, e); }
            catch (Exception ex) { BufError("ensure", ex); }
        }

        public static void Tick(EntityManager em, Func<long, Entity> resolve)
        {
            if (Wanted.Count == 0) return;
            foreach (var kv in Wanted.ToArray())
            {
                if (!Ecs.Exists(em, kv.Key)) { Wanted.Remove(kv.Key); continue; }
                var farm = resolve(kv.Value);
                if (farm.m_RawData == 0 || !Ecs.Exists(em, farm)) continue; // its farm comes with a later record
                Wanted.Remove(kv.Key);
                if (!Ecs.Has<FarmField>(em, kv.Key)) Ecs.Add(em, kv.Key, new FarmField { farm = farm });
                else if (Ecs.Get<FarmField>(em, kv.Key).farm.m_RawData != farm.m_RawData) Ecs.Set(em, kv.Key, new FarmField { farm = farm });
                try
                {
                    Ecs.EnsureBuf<FarmFieldElement>(em, farm);
                    var buf = Ecs.Buf<FarmFieldElement>(em, farm); // copy, only read
                    bool has = false;
                    for (int i = 0; i < buf.Length; i++) if (buf[i].farmField.m_RawData == kv.Key.m_RawData) has = true;
                    if (!has) Ecs.BufAdd(em, farm, new FarmFieldElement { farmField = kv.Key });
                }
                catch (Exception ex) { BufError("add", ex); continue; }
                if (_logged++ < 12) Plugin.Write($"farm field {kv.Key.m_RawData:X} belongs to farm {farm.m_RawData:X} ({Ecs.BufLen<FarmFieldElement>(em, farm)} fields)");
            }
        }

        /// <summary>Before the game demolishes a farm: no dead fields in its list.</summary>
        public static void Prune(EntityManager em, Entity farm)
        {
            Prepare(em, farm);
            if (!Ecs.Has<FarmFieldElement>(em, farm)) return;
            try
            {
                var buf = Ecs.Buf<FarmFieldElement>(em, farm); // copy; removed from the back, so the indexes stay right
                for (int i = buf.Length - 1; i >= 0; i--) if (!Ecs.Exists(em, buf[i].farmField)) Ecs.BufRemoveAt<FarmFieldElement>(em, farm, i);
            }
            catch (Exception ex) { BufError("prune", ex); }
        }
    }
}
