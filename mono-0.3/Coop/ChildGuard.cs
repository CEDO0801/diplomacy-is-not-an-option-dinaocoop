using System;
using HarmonyLib;
using Unity.Collections;
using Unity.Entities;
using Unity.Transforms;

namespace DinaoCoop
{
    /// <summary>
    /// Guest crash of 2026-11-29 (dump: Unity's LocalToParentSystem.UpdateHierarchy): a Child buffer named an entity that
    /// was gone, its index already used by an entity without LocalToParent; the job reads past its archetype and the
    /// game dies. The parent was a symbol above the town hall. This runs right before that job and removes
    /// dead entries (and says in the log whose they were).
    /// </summary>
    [DisableAutoCreation, UpdateInGroup(typeof(TransformSystemGroup))]
    [UpdateAfter(typeof(ParentSystem)), UpdateBefore(typeof(LocalToParentSystem))]
    public class ChildGuardSystem : SystemBase
    {
        private EntityQuery _all;
        private int _logged, _frames, _order, _skipped;
        private double _ms;

        protected override void OnCreate()
        {
            _all = GetEntityQuery(ComponentType.ReadWrite<Child>());
        }

        protected override void OnUpdate()
        {
            if (!Features.On("childguard")) return;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                // a dead child can only appear when entities with LocalToParent were created, destroyed or changed
                int order = EntityManager.GetComponentOrderVersion<LocalToParent>() ^ EntityManager.GetComponentOrderVersion<Child>() * 397;
                if (order == _order && ++_skipped < 30) { if (++_frames >= 3600) { Plugin.Write($"child guard: {_ms / _frames:F3} ms/frame"); _frames = 0; _ms = 0; } return; }
                _order = order; _skipped = 0;
                Check(_all, 0, 1); // every parent, every frame: a slice would come too late
                _ms += sw.Elapsed.TotalMilliseconds;
                if (++_frames >= 3600) { Plugin.Write($"child guard: {_ms / _frames:F3} ms/frame"); _frames = 0; _ms = 0; }
            }
            catch (Exception ex) { Guard.Report("ChildGuard", ex); }
        }

        private void Check(EntityQuery q, int part, int parts)
        {
            var em = EntityManager;
            q.CompleteDependency();
            using (var chunks = q.CreateArchetypeChunkArray(Allocator.Temp))
            {
                var type = GetBufferTypeHandle<Child>(false);
                var linked = GetComponentDataFromEntity<LocalToParent>(true); // false for a dead entity too
                var ents = GetEntityTypeHandle();
                for (int c = part; c < chunks.Length; c += parts)
                {
                    var acc = chunks[c].GetBufferAccessor(type);
                    for (int i = 0; i < acc.Length; i++)
                    {
                        var buf = acc[i];
                        for (int k = buf.Length - 1; k >= 0; k--)
                        {
                            var ch = buf[k].Value;
                            if (linked.HasComponent(ch)) continue;
                            buf.RemoveAt(k);
                            if (_logged++ < 40)
                            {
                                var p = chunks[c].GetNativeArray(ents)[i];
                                Plugin.Write($"child guard: removed dead child {ch} (exists {em.Exists(ch)}) of {p} [{Names(em, p)}]");
                            }
                        }
                    }
                }
            }
        }

        private static string Names(EntityManager em, Entity e)
        {
            var s = new System.Text.StringBuilder();
            if (em.HasComponent<Components.RawComponents.ObjectId>(e)) s.Append("obj ").Append(em.GetComponentData<Components.RawComponents.ObjectId>(e).value).Append(' ');
            using (var t = em.GetComponentTypes(e, Allocator.Temp))
                foreach (var c in t) { var n = c.GetManagedType()?.Name; if (n != null && n != "LocalToWorld" && n != "Child" && s.Length < 200) s.Append(n).Append(','); }
            return s.ToString();
        }
    }

    /// <summary>Guest: hovering some towers threw in the game's UI state update (its places entity is not on the guest),
    /// 313 times in the playtest of 2026-11-29; the rest of that frame's UI update was skipped. The tower info is
    /// skipped instead.</summary>
    [HarmonyPatch(typeof(Systems.GameStateSystems.GameStateUpdateHandler), "UpdateRayState")]
    internal static class RayStateGuardPatch
    {
        private static int _logged;

        private static Exception Finalizer(Exception __exception)
        {
            if (__exception == null || Plugin.Role != Role.Guest) return __exception;
            if (_logged++ < 3) Plugin.Write($"ray state skipped: {__exception.GetType().Name} {__exception.StackTrace?.Split('\n')[0]}");
            return null;
        }
    }
}
