using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Unity.Collections;
using Unity.Entities;

namespace DinaoCoop.Probe
{
    /// <summary>Test tool: which game components change on non-unit entities (buildings, storage, singletons)?</summary>
    internal static class Scanner
    {
        public static Dictionary<(Entity, int), ulong> Base = new Dictionary<(Entity, int), ulong>();

        private static bool IsUnit(EntityManager em, ArchetypeChunk chunk)
        {
            foreach (var t in new[] { typeof(Components.RawComponents.MoveHeading), typeof(Components.AnimalBase), typeof(Components.Enemy),
                                      typeof(Components.EnemyCitizen), typeof(Components.Citizen), typeof(Components.RawComponents.ProjectileFlyData),
                                      typeof(Components.RawComponents.ProjectileStuckData) })
                if (chunk.Has(em.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(t)))) return true;
            return false;
        }

        public static Dictionary<(Entity, int), ulong> Hash(EntityManager em)
        {
            var result = new Dictionary<(Entity, int), ulong>();
            var game = typeof(Systems.GameStateSystems.UIInputHandler).Assembly;
            em.CompleteAllJobs();
            using (var chunks = em.GetAllChunks(Allocator.Temp))
            {
                var entityType = em.GetEntityTypeHandle();
                foreach (var chunk in chunks)
                {
                    if (IsUnit(em, chunk)) continue;
                    var ents = chunk.GetNativeArray(entityType);
                    using (var types = chunk.Archetype.GetComponentTypes(Allocator.Temp))
                        foreach (var ct in types)
                        {
                            var mt = ct.GetManagedType();
                            if (mt == null || mt.Assembly != game || !mt.IsValueType || ct.IsBuffer || ct.IsSharedComponent) continue;
                            var info = TypeManager.GetTypeInfo(ct.TypeIndex);
                            if (info.IsZeroSized) continue;
                            int size = info.SizeInChunk;
                            var h = em.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(mt));
                            var bytes = chunk.GetDynamicComponentDataArrayReinterpret<byte>(h, size);
                            for (int i = 0; i < chunk.Count; i++)
                            {
                                ulong hash = 1469598103934665603UL;
                                for (int b = i * size, end = b + size; b < end; b++) hash = (hash ^ bytes[b]) * 1099511628211UL;
                                result[(ents[i], ct.TypeIndex)] = hash;
                            }
                        }
                }
            }
            return result;
        }

        public static string Diff(EntityManager em, Dictionary<(Entity, int), ulong> before, Dictionary<(Entity, int), ulong> after)
        {
            var changed = new Dictionary<int, (int n, Entity example)>();
            var added = new Dictionary<int, int>();
            var removed = new Dictionary<int, int>();
            foreach (var kv in after)
            {
                if (!before.TryGetValue(kv.Key, out var old)) { added.TryGetValue(kv.Key.Item2, out int c); added[kv.Key.Item2] = c + 1; continue; }
                if (old == kv.Value) continue;
                changed.TryGetValue(kv.Key.Item2, out var ch);
                changed[kv.Key.Item2] = (ch.n + 1, ch.n == 0 ? kv.Key.Item1 : ch.example);
            }
            foreach (var k in before.Keys) if (!after.ContainsKey(k)) { removed.TryGetValue(k.Item2, out int c); removed[k.Item2] = c + 1; }
            string Name(int ti) => TypeManager.GetType(ti)?.FullName?.Replace("Components.", "") ?? ti.ToString();
            var sb = new StringBuilder();
            foreach (var kv in changed.OrderByDescending(k => k.Value.n).Take(45))
            {
                var e = kv.Value.example;
                string obj = em.Exists(e) && em.HasComponent<Components.RawComponents.ObjectId>(e) ? em.GetComponentData<Components.RawComponents.ObjectId>(e).value.ToString() : "-";
                sb.Append($"{Name(kv.Key)} x{kv.Value.n} (e.g. {e.Index}:{e.Version} obj {obj}); ");
            }
            sb.Append(" | added: ").Append(string.Join(", ", added.OrderByDescending(k => k.Value).Take(15).Select(k => $"{Name(k.Key)} x{k.Value}")));
            sb.Append(" | removed: ").Append(string.Join(", ", removed.OrderByDescending(k => k.Value).Take(15).Select(k => $"{Name(k.Key)} x{k.Value}")));
            return sb.ToString();
        }
    }
}
