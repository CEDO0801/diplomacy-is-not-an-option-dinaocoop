using System;
using System.IO;
using Components;
using Components.RawComponents;
using Unity.Entities;
using Unity.Mathematics;

namespace DinaoCoop
{
    /// <summary>
    /// What a player can set on a building, as one mirror record (type index -5): upgrade running, construction paused,
    /// auto repair, resource restrictions, worker limit, work radius, rally point, work link, gate opening. The guest's
    /// commands worked on the host, but its own panel never changed (playtest 2026-11-29 #3, #14, #15, #17, #18).
    /// Components with blob references (WorkersEmployment, UnitTrainer) are changed field by field, never copied raw.
    /// </summary>
    internal static class BuildingStateRecord
    {
        public const int TypeIndex = -5;
        private const ushort Upgrade = 1, Pause = 2, Auto = 4, Repair = 8, Stone = 16, Wood = 32, Iron = 64, LinkOn = 128, HasLink = 256,
            GateRun = 512, GateToOpen = 1024, HasLimit = 2048, HasFlag = 4096, HasRadius = 8192, SelfPaused = 16384, HasSelf = 32768;

        public static byte[] Read(EntityManager em, Entity e)
        {
            ushort f = 0;
            if (em.HasComponent<InUpgrade>(e)) f |= Upgrade;
            if (em.HasComponent<ConstructionOnPause>(e)) f |= Pause;
            if (em.HasComponent<AutoRepair>(e)) f |= Auto;
            if (em.HasComponent<InRepair>(e)) f |= Repair;
            if (em.HasComponent<StoneRestriction>(e)) f |= Stone;
            if (em.HasComponent<WoodRestriction>(e)) f |= Wood;
            if (em.HasComponent<IronRestriction>(e)) f |= Iron;
            if (em.HasComponent<WorkLinkEnabled>(e)) f |= LinkOn;
            var link = default(WorkTargetLink);
            if (em.HasComponent<WorkTargetLink>(e)) { f |= HasLink; link = em.GetComponentData<WorkTargetLink>(e); }
            if (em.HasComponent<OpenCloseGateProcess>(e))
            {
                f |= GateRun;
                if (em.GetComponentData<OpenCloseGateProcess>(e).toOpen) f |= GateToOpen;
            }
            int limit = 0, radius = 0, radiusMax = 0;
            if (em.HasComponent<WorkersEmployment>(e)) { f |= HasLimit; limit = em.GetComponentData<WorkersEmployment>(e).currentLimit; }
            if (em.HasComponent<WorkRadius>(e)) { f |= HasRadius; var wr = em.GetComponentData<WorkRadius>(e); radius = wr.Value; radiusMax = wr.MaxValue; }
            var flag = float2.zero;
            if (em.HasComponent<UnitTrainer>(e)) { f |= HasFlag; flag = em.GetComponentData<UnitTrainer>(e).FlagPoint; }
            if (em.HasComponent<SelfProducer>(e)) { f |= HasSelf; if (em.GetComponentData<SelfProducer>(e).paused) f |= SelfPaused; }
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(f); w.Write(limit); w.Write(radius); w.Write(radiusMax); w.Write(flag.x); w.Write(flag.y);
            w.Write(link.Value.Index); w.Write(link.Value.Version); w.Write(link.Point.x); w.Write(link.Point.y);
            // a farm field names its farm (guest crash 2026-11-30: demolishing a farm built during the session)
            var farm = em.HasComponent<Components.FarmField>(e) ? em.GetComponentData<Components.FarmField>(e).farm : Entity.Null;
            w.Write(farm.Index); w.Write(farm.Version);
            return ms.ToArray();
        }

        /// <summary>Guest. Returns true when something changed (a selected building's panel needs a refresh).</summary>
        public static bool Write(EntityManager em, Entity e, byte[] data, Func<int, int, Entity> resolve)
        {
            if (!em.Exists(e) || data.Length < 38) return false;
            var r = new BinaryReader(new MemoryStream(data));
            ushort f = r.ReadUInt16();
            int limit = r.ReadInt32(), radius = r.ReadInt32(), radiusMax = r.ReadInt32();
            var flag = new float2(r.ReadSingle(), r.ReadSingle());
            int li = r.ReadInt32(), lv = r.ReadInt32();
            var point = new float2(r.ReadSingle(), r.ReadSingle());
            bool ch = false;
            if (data.Length >= 46) { int fi = r.ReadInt32(), fv = r.ReadInt32(); if (fi != 0 || fv != 0) FarmLinks.Want(e, ((long)fi << 32) | (uint)fv); }
            ch |= Tag<InUpgrade>(em, e, (f & Upgrade) != 0);
            ch |= Tag<ConstructionOnPause>(em, e, (f & Pause) != 0);
            ch |= Tag<AutoRepair>(em, e, (f & Auto) != 0);
            ch |= Tag<InRepair>(em, e, (f & Repair) != 0);
            ch |= Tag<StoneRestriction>(em, e, (f & Stone) != 0);
            ch |= Tag<WoodRestriction>(em, e, (f & Wood) != 0);
            ch |= Tag<IronRestriction>(em, e, (f & Iron) != 0);
            ch |= Tag<WorkLinkEnabled>(em, e, (f & LinkOn) != 0);
            if ((f & HasLink) != 0)
            {
                var v = new WorkTargetLink { Value = li == 0 && lv == 0 ? Entity.Null : resolve(li, lv), Point = point };
                if (!em.HasComponent<WorkTargetLink>(e)) { em.AddComponentData(e, v); ch = true; }
                else if (!em.GetComponentData<WorkTargetLink>(e).Equals(v)) { em.SetComponentData(e, v); ch = true; }
            }
            else if (em.HasComponent<WorkTargetLink>(e)) { em.RemoveComponent<WorkTargetLink>(e); ch = true; }
            if ((f & HasLimit) != 0 && em.HasComponent<WorkersEmployment>(e))
            {
                var v = em.GetComponentData<WorkersEmployment>(e);
                if (v.currentLimit != limit) { v.currentLimit = limit; em.SetComponentData(e, v); ch = true; }
            }
            if ((f & HasRadius) != 0 && em.HasComponent<WorkRadius>(e))
            {
                var v = em.GetComponentData<WorkRadius>(e);
                if (v.Value != radius || v.MaxValue != radiusMax) { v.Value = radius; v.MaxValue = radiusMax; em.SetComponentData(e, v); ch = true; }
            }
            if ((f & HasFlag) != 0 && em.HasComponent<UnitTrainer>(e))
            {
                var v = em.GetComponentData<UnitTrainer>(e);
                bool same = math.all(v.FlagPoint == flag) || math.any(math.isnan(v.FlagPoint)) && math.any(math.isnan(flag));
                if (!same) { v.FlagPoint = flag; em.SetComponentData(e, v); ch = true; MoveFlag(em, e, flag); }
            }
            if ((f & HasSelf) != 0 && em.HasComponent<SelfProducer>(e))
            {
                var v = em.GetComponentData<SelfProducer>(e);
                bool p = (f & SelfPaused) != 0;
                if (v.paused != p) { v.paused = p; em.SetComponentData(e, v); ch = true; }
            }
            // a gate starts to move: the guest's own gate system plays it and sets GateState at the end
            if ((f & GateRun) != 0 && !em.HasComponent<OpenCloseGateProcess>(e) && em.HasComponent<GateState>(e)
                && em.GetComponentData<GateState>(e).opened != ((f & GateToOpen) != 0))
            {
                em.AddComponentData(e, new OpenCloseGateProcess { toOpen = (f & GateToOpen) != 0, needAnimationChange = true });
                ch = true;
            }
            return ch;
        }

        /// <summary>The visible flag of a selected trainer, moved like the game does it (UnitTrainerFlagSystem.SetFlag).</summary>
        private static void MoveFlag(EntityManager em, Entity e, float2 point)
        {
            if (math.any(math.isnan(point)) || !em.HasComponent<Selected>(e) || !em.HasComponent<LinkedEntityGroup>(e)) return;
            if (!em.HasComponent<Unity.Transforms.Rotation>(e) || !em.HasComponent<Unity.Transforms.Translation>(e)) return;
            if (_setFlag == null) _setFlag = HarmonyLib.AccessTools.Method(typeof(Systems.UnitTrainerFlagSystem), "SetFlag");
            var rot = em.GetComponentData<Unity.Transforms.Rotation>(e);
            var pos = em.GetComponentData<Unity.Transforms.Translation>(e);
            using (var parts = em.GetBuffer<LinkedEntityGroup>(e).ToNativeArray(Unity.Collections.Allocator.Temp))
            {
                var ecb = new EntityCommandBuffer(Unity.Collections.Allocator.Temp);
                foreach (var part in parts)
                    if (em.Exists(part.Value) && em.HasComponent<UnitTrainerFlag>(part.Value))
                        _setFlag.Invoke(null, new object[] { part.Value, point, rot, pos, ecb });
                ecb.Playback(em);
                ecb.Dispose();
            }
        }

        private static System.Reflection.MethodInfo _setFlag;

        private static bool Tag<T>(EntityManager em, Entity e, bool want) where T : struct, IComponentData
        {
            bool has = em.HasComponent<T>(e);
            if (want == has) return false;
            if (want) em.AddComponent<T>(e); else em.RemoveComponent<T>(e);
            return true;
        }
    }
}
