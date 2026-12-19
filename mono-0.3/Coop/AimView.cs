using System;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;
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
        private static World _world;
        private static EntityQuery _own, _prefabs;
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
            if (Display.Count > 2000) Display.RemoveWhere(x => !em.Exists(x));
            Display.Add(e);
            Strip<Components.SpellTarget>(em, e);
            Strip<Components.Meteorite>(em, e);
            Strip<Components.RawComponents.DeathRay>(em, e);
            Strip<Components.RawComponents.SpellEffect>(em, e);
        }

        private static void Strip<T>(EntityManager em, Entity e) where T : struct, IComponentData
        {
            if (em.HasComponent<T>(e)) em.RemoveComponent<T>(e);
        }

        public static void SetScale(EntityManager em, Entity e, float s)
        {
            if (s <= 0 || float.IsNaN(s)) return;
            if (em.HasComponent<Scale>(e)) em.SetComponentData(e, new Scale { Value = s });
            else if (em.HasComponent<NonUniformScale>(e)) em.SetComponentData(e, new NonUniformScale { Value = s });
            // the game ADDS Scale when it makes a circle (radius / 13); a copy without it kept the model's own size
            else if (math.abs(s - 1f) > 0.01f) em.AddComponentData(e, new Scale { Value = s });
        }

        private static void Hook(EntityManager em)
        {
            if (_world == em.World) return;
            _world = em.World;
            _own = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SpellTarget>(), ComponentType.ReadOnly<LocalToWorld>());
            _prefabs = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Prefab>() },
                Options = EntityQueryOptions.IncludePrefab,
            });
            _shown = Entity.Null;
            Prefab.Clear();
            Ids.Clear();
        }

        /// <summary>[type, x, z, scale] of this player's own circle, or null.</summary>
        public static JArray Own(EntityManager em)
        {
            Hook(em);
            if (Replay.GroundOverride != null || !Features.On("aim")) return null; // the host is casting for the guest right now
            if (_own.CalculateEntityCount() != 1) return null;
            var e = _own.GetSingletonEntity();
            var ltw = em.GetComponentData<LocalToWorld>(e);
            return new JArray((int)em.GetComponentData<Components.SpellTarget>(e).spellType, Math.Round(ltw.Position.x, 2), Math.Round(ltw.Position.z, 2),
                Math.Round(math.length(ltw.Value.c0.xyz), 3));
        }

        private static int ObjectOf(int type)
        {
            if (Ids.Count == 0)
            {
                var gs = Systems.GameStateSystems.GameState.Settings;
                object data = gs?.globalSettings == null ? null : (object)gs.globalSettings.data;
                if (data == null) return 0;
                void Add(int t, string structField, string idField)
                {
                    var f = data.GetType().GetField(structField, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    var v = f?.GetValue(data);
                    var g = v?.GetType().GetField(idField, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (g != null) Ids[t] = (int)g.GetValue(v);
                }
                Add((int)Utility.EnumsStorage.SpellType.Meteorite, "meteoriteSpellData", "meteoriteTarget");
                Add((int)Utility.EnumsStorage.SpellType.Heal, "healSpellData", "healTarget");
                Add((int)Utility.EnumsStorage.SpellType.DeathRay, "deathRaySpellData", "deathRayTarget");
                Add((int)Utility.EnumsStorage.SpellType.UndeadResurrection, "undeadResurrectionSpellData", "target");
                Ids[(int)Utility.EnumsStorage.SpellType.Summon] = Systems.GameStateSystems.GameState.CurrentSummonSpellData.summonTarget;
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
                if (_shown != Entity.Null && (!em.Exists(_shown) || type != _shownType))
                {
                    if (em.Exists(_shown)) em.DestroyEntity(_shown);
                    _shown = Entity.Null;
                }
                if (!want) return;
                var pos = new float3((float)a[1], 0, (float)a[2]);
                if (_shown == Entity.Null)
                {
                    int obj = ObjectOf(type);
                    if (obj == 0) return;
                    if (Prefab.Count == 0)
                        using (var arr = _prefabs.ToEntityArray(Allocator.Temp))
                            foreach (var p in arr)
                            {
                                int o = em.GetComponentData<Components.RawComponents.ObjectId>(p).value;
                                if (!Prefab.ContainsKey(o)) Prefab[o] = p;
                            }
                    if (!Prefab.TryGetValue(obj, out var prefab)) return;
                    _shown = em.Instantiate(prefab);
                    DisplayOnly(em, _shown);
                    _shownType = type;
                    SetScale(em, _shown, (float)a[3]);
                    if (em.HasComponent<Translation>(_shown)) em.SetComponentData(_shown, new Translation { Value = pos });
                    return;
                }
                if (!em.HasComponent<Translation>(_shown)) return;
                var t = em.GetComponentData<Translation>(_shown).Value;
                em.SetComponentData(_shown, new Translation { Value = math.lerp(t, pos, 1f - math.exp(-UnityEngine.Time.unscaledDeltaTime * 18f)) });
                SetScale(em, _shown, (float)a[3]);
            }
            catch (Exception ex) { if (_logged++ < 3) Plugin.Write($"spell circle: {ex.Message}"); }
        }
    }
}
