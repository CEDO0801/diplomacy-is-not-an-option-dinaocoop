using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>
    /// Visual-only game requests that only the host's simulation makes, replayed on the guest so its own (still
    /// running) visual systems draw the same thing. Same pattern as IndicatorSync (playtest 2026-11-28 #2):
    /// - ConstructionHelperRequest entities: scaffolding, the staked corner frame and construction dust of a site
    ///   (ConstructionHelpersTrackSystem; made by the host's construction system, which is off on the guest).
    /// - BuildingDestroyRequest on a building: the demolition (dust, the building sinking into the ground)
    ///   (BuildingsDestroyer). The guest's copy of the building gets the same request instead of just vanishing.
    /// Host: sends new requests just before the consuming system runs. Guest: drops its own, creates the host's.
    /// </summary>
    internal static class RequestSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static readonly Dictionary<string, HashSet<Entity>> Sent = new Dictionary<string, HashSet<Entity>>();
        private static int _logged, _sentLog, _calls;

        private class Kind
        {
            public Type Comp;
            public bool OnEntity; // a component on an existing entity (true) or a request entity of its own (false)
        }

        private static readonly Dictionary<string, Kind> Kinds = new Dictionary<string, Kind>
        {
            ["helper"] = new Kind { Comp = typeof(Components.RawComponents.ConstructionHelperRequest) },
            ["destroy"] = new Kind { Comp = typeof(Components.RawComponents.BuildingDestroyRequest), OnEntity = true },
        };

        public static void Before(SystemBase system, string kind)
        {
            if (Plugin.Role == Role.Off || Plugin.Net == null || !Plugin.Net.Connected) return;
            var k = Kinds[kind];
            if (_calls++ < 2) Plugin.Write($"request sync active: {kind} ({Plugin.Role})");
            var em = system.EntityManager;
            var q = em.CreateEntityQuery(ComponentType.ReadOnly(k.Comp));
            var get = typeof(EntityManager).GetMethod("GetComponentData", new[] { typeof(Entity) }).MakeGenericMethod(k.Comp);
            if (Plugin.Role != Role.Host) return;
            {
                if (!HostSnapshotSystem.GuestReady) return;
                if (!Sent.TryGetValue(kind, out var sent)) Sent[kind] = sent = new HashSet<Entity>();
                var list = new JArray();
                using (var arr = q.ToEntityArray(Allocator.Temp))
                {
                    var now = new HashSet<Entity>(arr.ToArray());
                    sent.RemoveWhere(e => !now.Contains(e));
                    foreach (var e in arr)
                    {
                        if (!sent.Add(e)) continue;
                        var item = new JObject { ["d"] = Commands.WriteStruct(get.Invoke(em, new object[] { e }), 0) };
                        if (k.OnEntity) item["e"] = Commands.OutId(e);
                        else
                        {
                            // the kind of helper is told by extra components on the request entity (Scaffold, Pillar, Dust)
                            var extra = new JObject();
                            using (var types = em.GetComponentTypes(e, Allocator.Temp))
                                foreach (var ct in types)
                                {
                                    var t = ct.GetManagedType();
                                    if (t == null || t == k.Comp || !typeof(IComponentData).IsAssignableFrom(t) || t.Namespace == null || !t.Namespace.StartsWith("Components")) continue;
                                    extra[t.FullName] = TypeManager.GetTypeInfo(ct.TypeIndex).IsZeroSized ? (JToken)JValue.CreateNull()
                                        : Commands.WriteStruct(typeof(EntityManager).GetMethod("GetComponentData", new[] { typeof(Entity) }).MakeGenericMethod(t).Invoke(em, new object[] { e }), 0);
                                }
                            item["x"] = extra;
                        }
                        list.Add(item);
                    }
                }
                if (list.Count > 0)
                {
                    Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "req", ["k"] = kind, ["r"] = list }));
                    if (_sentLog++ < 40) Plugin.Write($"{kind} requests sent: {list.Count}");
                }
                return;
            }
        }

        /// <summary>Guest, from GuestMirrorSystem every frame: a game system only runs when its query has entities, so
        /// the host's requests are created here (not in the prefix, which never ran on the guest).</summary>
        public static void GuestTick(EntityManager em)
        {
            while (Incoming.TryDequeue(out var msg))
            {
                string kind = (string)msg["k"];
                if (!Kinds.ContainsKey(kind) || !Features.On(kind)) continue;
                foreach (JObject r in (JArray)msg["r"]) { r["at"] = UnityEngine.Time.realtimeSinceStartup; Waiting.Add((kind, r)); }
            }
            // requests may arrive before the mirror has made their building on the guest: kept and retried for 3 s
            for (int i = Waiting.Count - 1; i >= 0; i--)
            {
                var (kind, r) = Waiting[i];
                bool done = true;
                try { done = Apply(em, kind, Kinds[kind], r); }
                catch (Exception ex) { if (_logged++ < 5) Plugin.Write($"{kind} request skipped: {ex.Message}"); }
                if (done || UnityEngine.Time.realtimeSinceStartup - (float)r["at"] > 3f) Waiting.RemoveAt(i);
            }
        }

        private static readonly List<(string, JObject)> Waiting = new List<(string, JObject)>();

        /// <summary>False while the target is not on the guest yet.</summary>
        private static bool Apply(EntityManager em, string kind, Kind k, JObject r)
        {
            var data = Commands.ReadStruct(k.Comp, r["d"], 0);
            Entity target;
            if (k.OnEntity)
            {
                target = Commands.InMapper != null ? Commands.InMapper((string)r["e"]) : Entity.Null;
                if (target == Entity.Null || !Safe.Alive(em, target)) return false;
                if (em.HasComponent(target, k.Comp) || em.HasComponent<Unity.Entities.Disabled>(target)) return true;
                FarmLinks.Prune(em, target);
            }
            else
            {
                if (kind == "helper" && ((Components.RawComponents.ConstructionHelperRequest)data).reference == Entity.Null) return false;
                target = em.CreateEntity();
            }
            if (r["x"] is JObject x)
                foreach (var p in x.Properties())
                {
                    var t = typeof(Components.Scaffold).Assembly.GetType(p.Name);
                    if (t == null) continue;
                    if (p.Value.Type == JTokenType.Null) em.AddComponent(target, ComponentType.ReadWrite(t));
                    else System.Linq.Enumerable.First(typeof(EntityManager).GetMethods(), m => m.Name == "AddComponentData" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Entity)).MakeGenericMethod(t)
                        .Invoke(em, new[] { (object)target, Commands.ReadStruct(t, p.Value, 0) });
                }
            System.Linq.Enumerable.First(typeof(EntityManager).GetMethods(), m => m.Name == "AddComponentData" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Entity)).MakeGenericMethod(k.Comp).Invoke(em, new[] { (object)target, data });
            if (k.OnEntity) GuestMirrorSystem.Dying.Add(target);
            if (_sentLog++ < 40) Plugin.Write($"{kind} request replayed on {target.Index}:{target.Version}");
            return true;
        }

        public static void Reset() { foreach (var s in Sent.Values) s.Clear(); Waiting.Clear(); }
    }

    [HarmonyPatch]
    internal static class HelperRequestPatch
    {
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("ConstructionHelpersTrackSystem"), "OnUpdateSimulation");
        private static void Prefix(SystemBase __instance)
        {
            try { RequestSync.Before(__instance, "helper"); }
            catch (Exception ex) { Guard.Report("HelperRequestSync", ex); }
        }
    }

    [HarmonyPatch]
    internal static class DestroyRequestPatch
    {
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("BuildingsDestroyer"), "OnUpdateSimulation");
        private static void Prefix(SystemBase __instance)
        {
            try { RequestSync.Before(__instance, "destroy"); }
            catch (Exception ex) { Guard.Report("DestroyRequestSync", ex); }
        }
    }
}
