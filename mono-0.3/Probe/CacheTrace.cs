using System; using System.Collections.Concurrent; using System.Reflection; using HarmonyLib;
namespace DinaoCoop.Probe
{
    /// <summary>Diagnosis for the campaign join crash in mission 7c (2026-12-02): with managed jobs
    /// (--burst-disable-compilation) SpaceCacheSystem.ProcessUnitJob.Add throws a NullReferenceException. This finalizer
    /// records which unit (entity, cache index, capacity) and swallows the exception so the game stays up for "comps".
    /// Read with the driver command "cachebad". Test copies only.</summary>
    [HarmonyPatch]
    internal static class CacheTrace
    {
        internal static readonly ConcurrentQueue<string> Bad = new ConcurrentQueue<string>();
        internal static int Count;
        static MethodBase TargetMethod() => AccessTools.Method(AccessTools.Inner(typeof(Systems.SpaceCacheSystem), "ProcessUnitJob"), "Add");
        static Exception Finalizer(Exception __exception, object[] __args)
        {
            if (__exception == null) return null;
            if (System.Threading.Interlocked.Increment(ref Count) <= 20)
            {
                string s = "";
                try
                {
                    var it = __args[0];
                    s = "entity " + Traverse.Create(it).Field("Entity").GetValue() + " radius " + Traverse.Create(it).Property("UnitRadius").GetValue();
                    for (int i = 1; i < __args.Length; i++) s += " | " + Describe(__args[i]);
                }
                catch (Exception e) { s += " (" + e.GetType().Name + ")"; }
                Bad.Enqueue(s);
            }
            return null;
        }
        static string Describe(object o)
        {
            if (o == null) return "null";
            var t = o.GetType(); if (t.IsPrimitive || t.Namespace == "Unity.Mathematics") return o.ToString();
            string s = t.Name + "{";
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) s += f.Name + "=" + f.GetValue(o) + " ";
            return s + "}";
        }
    }
}
