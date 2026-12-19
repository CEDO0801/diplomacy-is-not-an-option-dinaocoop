using System;
using System.Collections.Generic;
using System.Reflection;
using DinaoCoop.Json;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace DinaoCoop
{
    /// <summary>
    /// The other player's spell circle (playtest 2026-11-30 #6). Each side sends the kind and place of its own aiming
    /// circle with its cursor; the other side shows the same prefab without its game components.
    /// </summary>
    internal static class AimView
    {
        public static JArray Remote;
        public static float RemoteAt;
        // 0.4.0: the world is told apart by EntityManager.m_EntityDataAccess (like Ecs.Query): two interop wrappers
        // of the same World are different objects, so `==` on them never matched and everything reset every frame
        private static IntPtr _access;
        private static Ecs.Query _own, _prefabs;
        private static Entity _shown;
        private static int _shownType;
        private static readonly Dictionary<int, int> Ids = new Dictionary<int, int>();
        private static readonly Dictionary<int, Entity> Prefab = new Dictionary<int, Entity>();
        private static int _logged;
        /// <summary>Copies made by the mod (circles, effects): never matched by the mirror.</summary>
        public static readonly HashSet<Entity> Display = new HashSet<Entity>();

        /// <summary>Takes the game's own meaning from a shown copy: with a second SpellTarget in the world the game finds
        /// no single one any more, and the player's own circle hung invisible and could not be put away.</summary>
        public static void DisplayOnly(EntityManager em, Entity e)
        {
            if (Display.Count > 2000) Display.RemoveWhere(x => !Ecs.Exists(em, x));
            Display.Add(e);
            Strip<Components.SpellTarget>(em, e);
            Strip<Components.Meteorite>(em, e);
            Strip<Components.RawComponents.DeathRay>(em, e);
            Strip<Components.RawComponents.SpellEffect>(em, e);
        }

        // TiOf: only Has/Remove, no data read, so no size check needed
        private static void Strip<T>(EntityManager em, Entity e)
        {
            var ti = Ecs.TiOf<T>();
            if (Ecs.Has(em, e, ti)) Ecs.Remove(em, e, ti);
        }

        /// <summary>0.4.0: Scale and NonUniformScale are gone, the size is the one float LocalTransform.Scale (the game
        /// sets it when it makes a circle, radius / 13). Read, change, write: the other fields stay.</summary>
        public static void SetScale(EntityManager em, Entity e, float s)
        {
            if (s <= 0 || float.IsNaN(s)) return;
            if (!Ecs.Has<LocalTransform>(em, e)) return;
            var lt = Ecs.Get<LocalTransform>(em, e);
            lt.Scale = s;
            Ecs.Set(em, e, lt);
        }

        private static void Hook(EntityManager em)
        {
            if (_access == em.m_EntityDataAccess) return;
            _access = em.m_EntityDataAccess;
            _own ??= new Ecs.Query(Ecs.RO<Components.SpellTarget>(), Ecs.RO<LocalToWorld>());
            // no IncludePrefab option any more: Prefab is named in the query, so prefabs match (Entities rule, not checked in game)
            _prefabs ??= new Ecs.Query(Ecs.RO<Door407.DOTS.Core.Runtime.Components.ObjectId>(), Ecs.RO<Prefab>());
            _shown = Entity.Null;
            Prefab.Clear();
            Ids.Clear();
        }

        /// <summary>[type, x, z, scale] of this player's own circle, or null.</summary>
        public static JArray Own(EntityManager em)
        {
            Hook(em);
            if (Replay.GroundOverride != null || !Features.On("aim")) return null; // the host is casting for the guest right now
            var e = _own.Single(em);
            if (e == Entity.Null) return null;
            var ltw = Ecs.Get<LocalToWorld>(em, e);
            return new JArray((int)Ecs.Get<Components.SpellTarget>(em, e).spellType, Math.Round(ltw.Position.x, 2), Math.Round(ltw.Position.z, 2),
                Math.Round(math.length(ltw.Value.c0.xyz), 3));
        }

        private static int ObjectOf(int type)
        {
            if (Ids.Count == 0)
            {
                var gs = Il2CppSystems.GameStateSystems.GameState.Settings;
                var data = gs?.globalSettings?.data;
                if (data == null) return 0;
                // 0.4.0: typed instead of reflection. In the interop the members are properties or fields (GetField
                // found none of the properties) and the ids are ObjectId structs (.value), no longer int.
                void Add(Utility.EnumsStorage.SpellType t, Func<int> id)
                {
                    try { Ids[(int)t] = id(); }
                    catch (Exception ex) { Plugin.Write($"spell circle id {t}: {ex.Message}"); }
                }
                Add(Utility.EnumsStorage.SpellType.Meteorite, () => data.meteoriteSpellData.meteoriteTarget.value);
                Add(Utility.EnumsStorage.SpellType.Heal, () => data.healSpellData.healTarget.value);
                Add(Utility.EnumsStorage.SpellType.DeathRay, () => data.deathRaySpellData.deathRayTarget.value);
                Add(Utility.EnumsStorage.SpellType.UndeadResurrection, () => data.undeadResurrectionSpellData.target.value);
                Add(Utility.EnumsStorage.SpellType.Summon, () => Il2CppSystems.GameStateSystems.GameState.CurrentSummonSpellData.summonTarget.value);
                Plugin.Write("spell circles: " + string.Join(", ", System.Linq.Enumerable.Select(Ids, k => $"{k.Key}={k.Value}")));
            }
            return Ids.TryGetValue(type, out var id) ? id : 0;
        }

        public static void Tick(EntityManager em)
        {
            if (!Features.On("aim")) return;
            try
            {
                Hook(em);
                var a = Remote;
                bool want = a != null && UnityEngine.Time.realtimeSinceStartup - RemoteAt < 2f;
                int type = want ? (int)a[0] : 0;
                if (_shown != Entity.Null && (!Ecs.Exists(em, _shown) || type != _shownType))
                {
                    if (Ecs.Exists(em, _shown)) Ecs.Destroy(em, _shown);
                    _shown = Entity.Null;
                }
                if (!want) return;
                var pos = new float3((float)a[1], 0, (float)a[2]);
                if (_shown == Entity.Null)
                {
                    int obj = ObjectOf(type);
                    if (obj == 0) return;
                    if (Prefab.Count == 0)
                        foreach (var p in _prefabs.Entities(em))
                        {
                            int o = Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, p).value;
                            if (!Prefab.ContainsKey(o)) Prefab[o] = p;
                        }
                    if (!Prefab.TryGetValue(obj, out var prefab)) return;
                    _shown = Ecs.Instantiate(em, prefab);
                    DisplayOnly(em, _shown);
                    _shownType = type;
                    SetScale(em, _shown, (float)a[3]);
                    if (Ecs.Has<LocalTransform>(em, _shown))
                    {
                        // read, change, write: Rotation and Scale (just set) stay
                        var lt0 = Ecs.Get<LocalTransform>(em, _shown);
                        lt0.Position = pos;
                        Ecs.Set(em, _shown, lt0);
                    }
                    return;
                }
                if (!Ecs.Has<LocalTransform>(em, _shown)) return;
                var lt = Ecs.Get<LocalTransform>(em, _shown);
                lt.Position = math.lerp(lt.Position, pos, 1f - math.exp(-UnityEngine.Time.unscaledDeltaTime * 18f));
                float s = (float)a[3];
                if (s > 0 && !float.IsNaN(s)) lt.Scale = s; // same as SetScale, in the same write
                Ecs.Set(em, _shown, lt);
            }
            catch (Exception ex) { if (_logged++ < 3) Plugin.Write($"spell circle: {ex.Message}"); }
        }
    }
}
