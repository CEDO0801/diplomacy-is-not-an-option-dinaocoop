using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace DinaoCoop
{
    /// <summary>Which game commands go to the host, and how a command entity is written to and read from JSON.</summary>
    internal static class Commands
    {
        // Commands that change the shared game. Everything else (camera, selection, UI, map editor, placement
        // preview) stays local to the player who made it.
        private static readonly string[] ForwardPrefixes =
        {
            "Components.Commands.UnitCommands.",
            "Components.Commands.SquadCommands.",
            "Components.Commands.BuildingCommands.",
            "Components.Commands.ResearchCommands.RunResearchCommand",
        };

        private static readonly HashSet<string> ForwardNames = new HashSet<string>
        {
            "BuildingAutoRepairCommand", "BuildingCancelUpgradeCommand", "BuildingDestroyCommand", "BuildingQueueUpCommand",
            "BuildingRepairCommand", "BuildingUpgradeCommand", "BuildingConstructionPauseCommand", "GateToggleCommand",
            "GateAllOpenCloseCommand", "UnitTrainCommand", "UnitTrainCancelCommand", "UnitTrainerFlagSetCommand", "MarketDealCommand", "ToggleMarketDealRepeatStateCommand",
            "TimeControlCommand", "AutoRepairGlobalCommand", "ResourceRestrictionCommand", "ApplyFormationOrderCommand",
            "ApplyFormationPresetCommand", "UpdateFormationDensityCommand", "UpdateFormationFactorCommand",
            "TowerActionSwitchCommand", "WorkLinkSetCommand",
            // playtest 0.3.7 #23: cancelling a research is its own command (ResearchSystem refunds and clears it)
            "CloseResearchCommand",
            "WorkersDistributionLimitChangeCommand", "WorkersRadiusChangeCommand",
        };

        public static EntityQuery Forwarded;
        public static EntityQuery Selected;
        public static Assembly GameAssembly;
        internal static readonly MethodInfo GetData = typeof(EntityManager).GetMethods()
            .First(m => m.Name == "GetComponentData" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
        internal static readonly MethodInfo SetData = typeof(EntityManager).GetMethods()
            .First(m => m.Name == "SetComponentData" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2
                        && m.GetParameters()[0].ParameterType == typeof(Entity));

        public static void Init(EntityManager em)
        {
            GameAssembly = typeof(Systems.GameStateSystems.UIInputHandler).Assembly;
            var types = new List<ComponentType>();
            foreach (var t in GameAssembly.GetTypes())
            {
                if (!t.IsValueType || t.FullName == null || !typeof(IComponentData).IsAssignableFrom(t)) continue;
                if (!IsForwarded(t)) continue;
                types.Add(ComponentType.ReadOnly(t));
            }
            Forwarded = em.CreateEntityQuery(new EntityQueryDesc { Any = types.ToArray() });
            Selected = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.Selected>());
            Plugin.Write($"forwarded command types: {types.Count}");
        }

        public static bool IsForwarded(Type t)
        {
            string n = t.FullName;
            if (n == null || !n.StartsWith("Components.Commands.")) return false;
            // playtest 0.2.9 #5: the tower button only switches the clicking player's UI into "pick a target" (UIBridge
            // is its only reader). Sent away, the guest never got the mode and its target click made no command; the
            // UnitOutTowerCommand that the target click makes goes to the host as a unit command
            if (t.Name == "TowerActionSwitchCommand" && Features.On("towerlocal")) return false;
            // playtest 0.3.0 #24: control groups (Ctrl+1..9) are each player's own selection helper. Sent away, the
            // host's SquadsSystem read Selected a frame later, after the guest's selection was given back, and the
            // guest (SquadsSystem off) never got a SquadMarker to select by: they stay on the guest
            if (n.StartsWith("Components.Commands.SquadCommands.") && Features.On("squadlocal")) return false;
            return ForwardPrefixes.Any(p => n.StartsWith(p)) || ForwardNames.Contains(t.Name);
        }

        // ---- entity ids on the wire (step 2: entity index:version, identical on both sides after loading a save)

        public static string ToWire(Entity e) => e == Entity.Null ? "null" : $"{e.Index}:{e.Version}";

        /// <summary>Id of a local entity in the host's terms. The guest in puppet mode translates its puppets back.</summary>
        public static Func<Entity, string> OutMapper;
        public static string OutId(Entity e) => OutMapper != null && e != Entity.Null ? OutMapper(e) : ToWire(e);

        /// <summary>Host id -> local entity when reading component data (the guest maps to its puppets).</summary>
        public static Func<string, Entity> InMapper;

        public static Entity FromWire(string s)
        {
            if (string.IsNullOrEmpty(s) || s == "null") return Entity.Null;
            var p = s.Split(':');
            return new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
        }

        // ---- command entity <-> JSON

        public static JObject Serialize(EntityManager em, Entity cmd)
        {
            var comps = new JArray();
            using (var types = em.GetComponentTypes(cmd, Allocator.Temp))
            {
                foreach (var ct in types)
                {
                    var t = ct.GetManagedType();
                    if (t == null || !typeof(IComponentData).IsAssignableFrom(t)) continue;
                    var jc = new JObject { ["n"] = t.FullName };
                    if (!TypeManager.GetTypeInfo(ct.TypeIndex).IsZeroSized)
                    {
                        object boxed = GetData.MakeGenericMethod(t).Invoke(em, new object[] { cmd });
                        jc["f"] = WriteStruct(boxed, 0);
                    }
                    comps.Add(jc);
                }
            }
            var sel = new JArray();
            using (var arr = Selected.ToEntityArray(Allocator.Temp))
                foreach (var e in arr) sel.Add(OutId(e));
            var msg = new JObject { ["t"] = "cmd", ["c"] = comps, ["sel"] = sel };
            // a market deal command carries no data: the market system reads the clicking player's market panel values
            // from GameState.UIState (playtest 2026-11-28: the host traded its own panel values for the guest)
            if (Has(comps, "MarketDealCommand"))
                msg["deal"] = WriteStruct(Systems.GameStateSystems.GameState.UIState.marketPanelDeal, 0);
            return msg;
        }

        public static bool Has(JArray comps, string typeName)
        {
            foreach (JObject jc in comps)
                if (((string)jc["n"])?.EndsWith("." + typeName) == true) return true;
            return false;
        }

        /// <summary>Market commands also run on the guest itself (zeppelin, market window); everything else only on the host.</summary>
        public static bool RunsOnBoth(JArray comps) => Has(comps, "MarketDealCommand") || Has(comps, "ToggleMarketDealRepeatStateCommand");

        /// <summary>Put the sender's market deal where the market system reads it, before its command is created.</summary>
        public static void ApplyDeal(JObject msg)
        {
            if (msg["deal"] == null) return;
            var deal = (Components.Structs.MarketDeal)ReadStruct(typeof(Components.Structs.MarketDeal), msg["deal"], 0);
            Systems.GameStateSystems.GameState.UIState.marketPanelDeal = deal;
        }

        public static Entity Create(EntityManager em, JArray comps, out string summary)
        {
            var types = new List<(Type type, JToken fields)>();
            foreach (JObject jc in comps)
            {
                var t = GameAssembly.GetType((string)jc["n"]) ?? Type.GetType((string)jc["n"]);
                if (t == null) { Plugin.Write($"unknown component {(string)jc["n"]}"); continue; }
                types.Add((t, jc["f"]));
            }
            var e = em.CreateEntity(types.Select(x => ComponentType.ReadWrite(x.type)).ToArray());
            foreach (var (type, fields) in types)
            {
                if (fields == null) continue;
                object boxed = ReadStruct(type, fields, 0);
                SetData.MakeGenericMethod(type).Invoke(em, new[] { e, boxed });
            }
            summary = string.Join(",", types.Select(x => x.type.Name + (x.fields != null ? x.fields.ToString(Newtonsoft.Json.Formatting.None) : "")));
            return e;
        }

        internal static JToken WriteStruct(object v, int depth)
        {
            switch (v)
            {
                case null: return JValue.CreateNull();
                case Entity e: return OutId(e);
                case float2 f2: return new JArray(f2.x, f2.y);
                case float3 f3: return new JArray(f3.x, f3.y, f3.z);
                case float4 f4: return new JArray(f4.x, f4.y, f4.z, f4.w);
                case int2 i2: return new JArray(i2.x, i2.y);
                case bool b: return b;
                case float f: return f;
                case double d: return d;
            }
            var t = v.GetType();
            if (t.IsEnum) return Convert.ToInt64(v);
            if (t.IsPrimitive) return Convert.ToDouble(v);
            var o = new JObject();
            if (depth > 4) return o;
            foreach (var fi in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                o[fi.Name] = WriteStruct(fi.GetValue(v), depth + 1);
            return o;
        }

        internal static object ReadStruct(Type t, JToken j, int depth)
        {
            if (t == typeof(Entity)) return InMapper != null ? InMapper((string)j) : FromWire((string)j);
            if (t == typeof(float2)) return new float2((float)j[0], (float)j[1]);
            if (t == typeof(float3)) return new float3((float)j[0], (float)j[1], (float)j[2]);
            if (t == typeof(float4)) return new float4((float)j[0], (float)j[1], (float)j[2], (float)j[3]);
            if (t == typeof(int2)) return new int2((int)j[0], (int)j[1]);
            if (t == typeof(bool)) return (bool)j;
            if (t.IsEnum) return Enum.ToObject(t, (long)j);
            if (t.IsPrimitive) return Convert.ChangeType((double)j, t);
            object o = Activator.CreateInstance(t);
            if (depth > 4 || !(j is JObject jo)) return o;
            foreach (var fi in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (jo.TryGetValue(fi.Name, out var fj) && fj.Type != JTokenType.Null)
                    fi.SetValue(o, ReadStruct(fi.FieldType, fj, depth + 1));
            return o;
        }
    }
}
