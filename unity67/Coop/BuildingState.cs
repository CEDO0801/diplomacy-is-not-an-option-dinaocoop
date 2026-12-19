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
            if (Ecs.Has<InUpgrade>(em, e)) f |= Upgrade;
            if (Ecs.Has<ConstructionOnPause>(em, e)) f |= Pause;
            if (Ecs.Has<AutoRepair>(em, e)) f |= Auto;
            if (Ecs.Has<InRepair>(em, e)) f |= Repair;
            if (Ecs.Has<StoneRestriction>(em, e)) f |= Stone;
            if (Ecs.Has<WoodRestriction>(em, e)) f |= Wood;
            if (Ecs.Has<IronRestriction>(em, e)) f |= Iron;
            if (Ecs.Has<WorkLinkEnabled>(em, e)) f |= LinkOn;
            var link = default(WorkTargetLink);
            if (Ecs.Has<WorkTargetLink>(em, e)) { f |= HasLink; link = Ecs.Get<WorkTargetLink>(em, e); }
            if (Ecs.Has<OpenCloseGateProcess>(em, e))
            {
                f |= GateRun;
                if (Ecs.Get<OpenCloseGateProcess>(em, e).toOpen) f |= GateToOpen;
            }
            int limit = 0, radius = 0, radiusMax = 0;
            // WorkersEmployment / UnitTrainer are not blittable in the interop (blob reference): fields read raw
            if (Mirror.HasT<WorkersEmployment>(em, e)) { f |= HasLimit; limit = Mirror.Field<WorkersEmployment, int>(em, e, "currentLimit"); }
            if (Ecs.Has<WorkRadius>(em, e)) { f |= HasRadius; var wr = Ecs.Get<WorkRadius>(em, e); radius = wr.Value; radiusMax = wr.MaxValue; }
            var flag = float2.zero;
            if (Mirror.HasT<UnitTrainer>(em, e)) { f |= HasFlag; flag = Mirror.Field<UnitTrainer, float2>(em, e, "FlagPoint"); }
            if (Ecs.Has<SelfProducer>(em, e)) { f |= HasSelf; if (Ecs.Get<SelfProducer>(em, e).paused) f |= SelfPaused; }
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(f); w.Write(limit); w.Write(radius); w.Write(radiusMax); w.Write(flag.x); w.Write(flag.y);
            w.Write(link.Value.Index); w.Write(link.Value.Version); w.Write(link.Point.x); w.Write(link.Point.y);
            // a farm field names its farm (guest crash 2026-11-30: demolishing a farm built during the session)
            var farm = Ecs.Has<Components.FarmField>(em, e) ? Ecs.Get<Components.FarmField>(em, e).farm : Entity.Null;
            w.Write(farm.Index); w.Write(farm.Version);
            return ms.ToArray();
        }

        /// <summary>Guest. Returns true when something changed (a selected building's panel needs a refresh).</summary>
        public static bool Write(EntityManager em, Entity e, byte[] data, Func<int, int, Entity> resolve)
        {
            if (!Ecs.Exists(em, e) || data.Length < 38) return false;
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
                if (!Ecs.Has<WorkTargetLink>(em, e)) { Ecs.Add(em, e, v); ch = true; }
                else if (!Ecs.Get<WorkTargetLink>(em, e).Equals(v)) { Ecs.Set(em, e, v); ch = true; }
            }
            else if (Ecs.Has<WorkTargetLink>(em, e)) { Ecs.Remove<WorkTargetLink>(em, e); ch = true; }
            if ((f & HasLimit) != 0 && Mirror.HasT<WorkersEmployment>(em, e))
            {
                if (Mirror.Field<WorkersEmployment, int>(em, e, "currentLimit") != limit) { Mirror.SetField<WorkersEmployment, int>(em, e, "currentLimit", limit); ch = true; }
            }
            if ((f & HasRadius) != 0 && Ecs.Has<WorkRadius>(em, e))
            {
                var v = Ecs.Get<WorkRadius>(em, e);
                if (v.Value != radius || v.MaxValue != radiusMax) { v.Value = radius; v.MaxValue = radiusMax; Ecs.Set(em, e, v); ch = true; }
            }
            if ((f & HasFlag) != 0 && Mirror.HasT<UnitTrainer>(em, e))
            {
                var cur = Mirror.Field<UnitTrainer, float2>(em, e, "FlagPoint");
                bool same = cur.x == flag.x && cur.y == flag.y || IsNaN(cur) && IsNaN(flag);
                if (!same) { Mirror.SetField<UnitTrainer, float2>(em, e, "FlagPoint", flag); ch = true; MoveFlag(em, e, flag); }
            }
            if ((f & HasSelf) != 0 && Ecs.Has<SelfProducer>(em, e))
            {
                var v = Ecs.Get<SelfProducer>(em, e);
                bool p = (f & SelfPaused) != 0;
                if (v.paused != p) { v.paused = p; Ecs.Set(em, e, v); ch = true; }
            }
            // a gate starts to move: the guest's own gate system plays it and sets GateState at the end
            if ((f & GateRun) != 0 && !Ecs.Has<OpenCloseGateProcess>(em, e) && Ecs.Has<GateState>(em, e)
                && Ecs.Get<GateState>(em, e).opened != ((f & GateToOpen) != 0))
            {
                Ecs.Add(em, e, new OpenCloseGateProcess { toOpen = (f & GateToOpen) != 0, needAnimationChange = true });
                ch = true;
            }
            return ch;
        }

        /// <summary>The visible flag of a selected trainer, moved like the game does it (UnitTrainerFlagSystem.SetFlag).</summary>
        private static void MoveFlag(EntityManager em, Entity e, float2 point)
        {
            if (IsNaN(point) || !Ecs.Has<Selected>(em, e) || !Ecs.Has<LinkedEntityGroup>(em, e)) return;
            // 0.4.0: SetFlag(flagEntity, globalPosition, LocalTransform parentTransform, LocalTransform flagTransform, ecb),
            // signature from the interop (ildump); before (entity, point, Rotation, Translation, ecb)
            if (!Ecs.Has<Unity.Transforms.LocalTransform>(em, e)) return;
            if (_setFlag == null) _setFlag = HarmonyLib.AccessTools.Method(typeof(Il2CppSystems.UnitTrainerFlagSystem), "SetFlag");
            var parent = Ecs.Get<Unity.Transforms.LocalTransform>(em, e);
            var ecb = new EntityCommandBuffer(Unity.Collections.Allocator.Temp);
            foreach (var part in Ecs.Buf<LinkedEntityGroup>(em, e))
                if (Ecs.Exists(em, part.Value) && Ecs.Has<UnitTrainerFlag>(em, part.Value) && Ecs.Has<Unity.Transforms.LocalTransform>(em, part.Value))
                    _setFlag.Invoke(null, new object[] { part.Value, point, parent, Ecs.Get<Unity.Transforms.LocalTransform>(em, part.Value), ecb });
            ecb.Playback(em);
            ecb.Dispose();
        }

        private static bool IsNaN(float2 v) => float.IsNaN(v.x) || float.IsNaN(v.y);

        private static System.Reflection.MethodInfo _setFlag;

        private static bool Tag<T>(EntityManager em, Entity e, bool want) where T : unmanaged
        {
            bool has = Ecs.Has<T>(em, e);
            if (want == has) return false;
            if (want) Ecs.Add<T>(em, e); else Ecs.Remove<T>(em, e);
            return true;
        }
    }
}
