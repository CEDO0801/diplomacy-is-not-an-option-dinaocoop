using System;
using System.Linq;

namespace DinaoCoop
{
    /// <summary>Test switch: environment variable DINAO_COOP_OFF="helper,destroy,..." turns single 0.2.2 features off
    /// (bisecting a guest crash). Players never set it.</summary>
    /// <summary>EntityManager.Exists reads its tables without a bounds check: an entity number that came over the wire
    /// (the host had more entities than this game's table) read foreign memory, and the building was never shown
    /// ("blueprints missing on the guest", found 2026-11-30).</summary>
    internal static class Safe
    {
        public static bool Alive(Unity.Entities.EntityManager em, Unity.Entities.Entity e) =>
            e.Index >= 0 && e.Index < Cap && Ecs.Exists(em, e);

        // 0.4.0: EntityManager.EntityCapacity is gone; entities live in one global store (EntityComponentStore.s_entityStore)
        // sized for k_MaximumEntitiesPerWorld. Whether Exists is safe for every index below it: not checked in game.
        private static long _cap = -1;
        private static long Cap
        {
            get
            {
                if (_cap < 0)
                {
                    try { _cap = Unity.Entities.EntityComponentStore.k_MaximumEntitiesPerWorld; }
                    catch (Exception ex) { _cap = 1L << 27; Plugin.Write($"Safe: k_MaximumEntitiesPerWorld not readable ({ex.Message}), using {_cap}"); }
                    if (_cap <= 0 || _cap > int.MaxValue) _cap = 1L << 27;
                }
                return _cap;
            }
        }
    }

    internal static class Features
    {
        private static readonly System.Collections.Generic.HashSet<string> Off = new System.Collections.Generic.HashSet<string>(
            (Environment.GetEnvironmentVariable("DINAO_COOP_OFF") ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries));
        public static bool On(string name) => !Off.Contains(name);
        public static string OffList => string.Join(",", Off);
        /// <summary>test only (TestApi "feature name on|off"): mutation checks switch one feature at run time</summary>
        internal static void Set(string name, bool on) { if (on) Off.Remove(name); else Off.Add(name); }
    }
}
