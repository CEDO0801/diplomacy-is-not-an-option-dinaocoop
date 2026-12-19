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
    public class ChildGuardSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        // 0.4.0: runs every 10th frame in a Driver slot. LocalToParent is gone in Entities 1.x; a live child carries
        // Parent. Dead entries are removed with Ecs.BufRemoveAt (shrink only, header cross-checked). If that helper
        // ever throws, the repair switches itself off and the guard only logs (as before).
        private Ecs.Query _all;
        private int _logged, _frames, _tick;
        private static bool _noRepair;
        private double _ms;

        protected override void OnUpdate()
        {
            if (!Features.On("childguard")) return;
            try
            {
                if (++_tick % 10 != 0) return;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var em = EntityManager;
                if (_all == null) _all = new Ecs.Query(Ecs.RO<Child>());
                foreach (var p in _all.Entities(em))
                {
                    var kids = Ecs.Buf<Child>(em, p);
                    for (int i = kids.Length - 1; i >= 0; i--)
                    {
                        var ch = kids[i].Value;
                        // 0.4.0 (m6ac crash "Child entity not in parent"): a destroyed child that still carries PreviousParent
                        // (cleanup component) is Unity's own pending work: ParentSystem removes it from this buffer itself
                        // and aborts if the entry is already gone. Only entries of entities that no longer exist are removed.
                        if (Ecs.Exists(em, ch) && (Ecs.Has<Parent>(em, ch) || Ecs.Has<PreviousParent>(em, ch))) continue;
                        bool removed = false;
                        if (!_noRepair)
                        {
                            try { Ecs.BufRemoveAt<Child>(em, p, i); removed = true; }
                            catch (Exception ex) { _noRepair = true; Plugin.Write("child guard: repair off, log only: " + ex.Message); }
                        }
                        if (_logged++ < 40)
                            Plugin.Write($"child guard: dead child {ch.Index}:{ch.Version} (exists {Ecs.Exists(em, ch)}) of {p.Index}:{p.Version} [{Names(em, p)}] ({(removed ? "removed" : "not removed")})");
                    }
                }
                _ms += sw.Elapsed.TotalMilliseconds;
                if (++_frames >= 360) { Plugin.Write($"child guard: {_ms / _frames:F3} ms/check"); _frames = 0; _ms = 0; }
            }
            catch (Exception ex) { Guard.Report("ChildGuard", ex); }
        }

        private static string Names(EntityManager em, Entity e)
        {
            var s = new System.Text.StringBuilder();
            if (Ecs.Has<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, e)) s.Append("obj ").Append(Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, e).value).Append(' ');
            foreach (var ti in Ecs.Types(em, e))
            {
                var n = Ecs.Name(ti); int dot = n.LastIndexOf('.'); if (dot >= 0) n = n.Substring(dot + 1);
                if (n != "LocalToWorld" && n != "Child" && s.Length < 200) s.Append(n).Append(',');
            }
            return s.ToString();
        }
    }

    /// <summary>Guest: hovering some towers threw in the game's UI state update (its places entity is not on the guest),
    /// 313 times in the playtest of 2026-11-29; the rest of that frame's UI update was skipped. The tower info is
    /// skipped instead.</summary>
    [HarmonyPatch(typeof(Il2CppSystems.GameStateSystems.GameStateUpdateHandler), "UpdateRayState")]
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
