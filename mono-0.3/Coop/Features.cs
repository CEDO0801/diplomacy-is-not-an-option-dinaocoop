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
            e.Index >= 0 && e.Index < em.EntityCapacity && em.Exists(e);
    }

    internal static class Features
    {
        private static readonly string[] Off = (Environment.GetEnvironmentVariable("DINAO_COOP_OFF") ?? "")
            .Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        public static bool On(string name) => !Off.Contains(name);
        public static string OffList => string.Join(",", Off);
    }
}
