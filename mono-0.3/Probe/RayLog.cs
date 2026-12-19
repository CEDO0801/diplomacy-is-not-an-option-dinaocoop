using System; using System.IO; using System.Reflection; using HarmonyLib; using Unity.Collections; using Unity.Entities; using Unity.Mathematics; using Unity.Transforms;
namespace DinaoCoop.Probe
{
    /// <summary>Crash hunt: before the game's ray cache job runs, log every obstacle it will add and the size class it
    /// will use (must be 0..15; size 0 or less gives 32 = out of bounds). Env DINAO_RAYLOG=1.</summary>
    /// <summary>With --burst-disable-compilation jobs run managed: log every add into the ray cache.</summary>
    [HarmonyPatch]
    internal static class RayAddLog
    {
        static bool Prepare() => Environment.GetEnvironmentVariable("DINAO_RAYLOG") != null;
        static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Utility.NativeContainers.UniformContainers.NativeUniformMultiBoundLayout").GetNestedType("UpdateParallelBuffer", BindingFlags.Public | BindingFlags.NonPublic), "Add");
        static StreamWriter _w;
        static void Prefix(int itemIndex, int capacity, float4 worldBound)
        {
            lock (typeof(RayAddLog))
            {
                if (_w == null) _w = new StreamWriter(Path.Combine(BepInEx.Paths.BepInExRootPath, "rayadd.txt"), false) { AutoFlush = true };
                _w.WriteLine($"add index {itemIndex} cap {capacity} bound {worldBound} thread {System.Threading.Thread.CurrentThread.ManagedThreadId}");
            }
        }
    }

    [HarmonyPatch]
    internal static class RayLog
    {
        static bool Prepare() => Environment.GetEnvironmentVariable("DINAO_RAYLOG") != null;
        static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Systems.SpaceCacheSystem"), "HandleRayObstacles");
        static StreamWriter _w; static World _world; static EntityQuery _q, _all, _bad; static World _badWorld; static object _single; static FieldInfo _cap; static int _lastCount = -1, _frame;
        static void Log(string s)
        {
            if (_w == null) _w = new StreamWriter(Path.Combine(BepInEx.Paths.BepInExRootPath, "raylog.txt"), false) { AutoFlush = true };
            _w.WriteLine(UnityEngine.Time.frameCount + " " + s);
        }
        static void Prefix(SystemBase __instance)
        {
            try
            {
                var em = __instance.EntityManager;
                if (_world != __instance.World)
                {
                    _world = __instance.World;
                    _q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.CollisionObstacleBase>(), ComponentType.Exclude<Components.SystemStateComponents.RayObstacleCacheState>());
                    _all = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SystemStateComponents.RayObstacleCacheState>());
                }
                if (Environment.GetEnvironmentVariable("DINAO_RAYLOG") == "2") { if (_bad == default || _badWorld != _world)
                {
                    _badWorld = _world;
                    var names = new[] { "Components.IsInside", "Unity.Entities.Disabled", "Components.RawComponents.InternalDisable", "Components.RawComponents.Dead", "Components.RawComponents.GhostCitizen", "Components.RawComponents.InTraining", "Components.RawComponents.DelayedDestroy", "Components.RawComponents.BuildingDestroyRequest", "Components.RawComponents.UnitOnTower", "Components.RawComponents.WaveUnitDisabled", "Components.RawComponents.CurrentBuildingForConstruction", "Components.RawComponents.CurrentFarmFieldForConstruction", "Components.RawComponents.ForceCacheUpdate" };
                    var anyT = new System.Collections.Generic.List<ComponentType>();
                    foreach (var n in names) { var ty = AccessTools.TypeByName(n); if (ty != null) anyT.Add(ComponentType.ReadOnly(ty)); else Log("no type " + n); }
                    _bad = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Components.SystemStateComponents.RayObstacleCacheState>() }, Any = anyT.ToArray(), Options = EntityQueryOptions.IncludeDisabled },
                        new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Components.SystemStateComponents.RayObstacleCacheState>() }, None = new[] { ComponentType.ReadOnly<Translation>() }, Options = EntityQueryOptions.IncludeDisabled });
                }
                using (var arr = _bad.ToEntityArray(Allocator.Temp))
                    foreach (var e in arr) Log($"BAD {e.Index}:{e.Version} {string.Join(",", Names(em, e))} | {State(em)}"); }
                int add = _q.CalculateEntityCount(), have = _all.CalculateEntityCount();
                if (add == 0 && have == _lastCount) return;
                _lastCount = have;
                Log($"have {have} add {add} " + State(em));
                using (var arr = _q.ToEntityArray(Allocator.Temp))
                    foreach (var e in arr)
                    {
                        string s = $"  {e.Index}:{e.Version}";
                        try
                        {
                            var d = em.GetComponentData<Components.CollisionObstacleBase>(e).value;
                            s += " blob " + d.IsCreated;
                            var data = d.Value; s += $" {data.width}x{data.length}h{data.height}";
                            if (em.HasComponent<Translation>(e)) s += " t " + em.GetComponentData<Translation>(e).Value; else s += " noT";
                            if (em.HasComponent<Rotation>(e)) s += " r " + em.GetComponentData<Rotation>(e).Value.value; else s += " noR";
                            if (em.HasComponent<Parent>(e))
                            {
                                var p = em.GetComponentData<Parent>(e).Value; s += $" parent {p.Index}:{p.Version} exists {em.Exists(p)}";
                                if (em.Exists(p) && em.HasComponent<Translation>(p)) s += " pt " + em.GetComponentData<Translation>(p).Value;
                                if (em.Exists(p) && em.HasComponent<Rotation>(p)) s += " pr " + em.GetComponentData<Rotation>(p).Value.value;
                            }
                        }
                        catch (Exception ex) { s += " !" + ex.Message; }
                        Log(s + " | " + string.Join(",", Names(em, e)));
                    }
            }
            catch (Exception ex) { Log("ERR " + ex); }
        }
        const BindingFlags BF = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static object F(object o, string n) => o.GetType().GetField(n, BF).GetValue(o);
        static object P(object o, string n) => o.GetType().GetProperty(n, BF).GetValue(o);
        static object R(object block, int i) => block.GetType().GetMethod("Read", BF, null, new[] { typeof(int) }, null).Invoke(block, new object[] { i });
        static string State(EntityManager em)
        {
            try
            {
                em.CompleteAllJobs();
                var t = AccessTools.TypeByName("Components.SharedContainerSingletons.RayObstacleCacheSingleton");
                var q = em.CreateEntityQuery(ComponentType.ReadOnly(t));
                var get = System.Linq.Enumerable.First(typeof(EntityManagerManagedComponentExtensions).GetMethods(), m => m.Name == "GetComponentData" && m.IsGenericMethodDefinition).MakeGenericMethod(t);
                var single = get.Invoke(null, new object[] { em, q.GetSingletonEntity() });
                var c = F(single, "Container");
                var cache = F(c, "Cache"); var list = F(cache, "_indexedList"); var prov = F(list, "_itemIndexes"); var stack = F(prov, "_indexStack");
                int max = (int)P(prov, "MaxIndex"), free = (int)P(stack, "Count"), cap = (int)P(stack, "Capacity");
                var pool = F(F(c, "MultiBoundLayout"), "_itemToUniformMap"); var marks = F(pool, "_markups"); int len = (int)P(marks, "Length");
                string s = $"singlecap {F(single, "capacity")} max {max} free {free} stackcap {cap} markups {len} removeStack {P(F(cache, "_removeStack"), "Count")}";
                int next = max;
                if (free > 0 && free <= cap)
                {
                    var blk = F(stack, "_unsafeBlock"); var l = new System.Text.StringBuilder();
                    for (int i = free - 1; i >= 0 && i > free - 12; i--) l.Append(R(blk, i)).Append(' ');
                    next = (int)R(blk, free - 1); s += " freeTop " + l;
                }
                if (next >= 0 && next < len) { var m = R(marks, next); s += $" next {next} page {P(F(m, "Page"), "IsCreated")} size {F(m, "SizeId")}"; } else s += $" next {next} OUT";
                return s;
            }
            catch (Exception ex) { return "STATE " + ex.Message + (ex.InnerException?.Message); }
        }
        static System.Collections.Generic.List<string> Names(EntityManager em, Entity e)
        {
            var l = new System.Collections.Generic.List<string>();
            using (var t = em.GetComponentTypes(e, Allocator.Temp)) foreach (var c in t) l.Add(c.GetManagedType()?.Name ?? "?");
            return l;
        }
    }
}
