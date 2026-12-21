using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DinaoCoop.Json;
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

        // 0.4.0: queries are Ecs queries (use .Entities(em) / .Any(em) / .Count(em) from a Driver handler)
        public static Ecs.QueryAny Forwarded;
        public static Ecs.Query Selected;
        public static Assembly GameAssembly;

        /// <summary>Needs Ecs.LoadTypes() first (Plugin.Hook does it). Command types come from the game's TypeManager.</summary>
        public static void Init(EntityManager em)
        {
            GameAssembly = typeof(Il2CppSystems.GameStateSystems.UIInputHandler).Assembly;
            var types = new List<TypeIndex>();
            foreach (var kv in Ecs.ByName)
                if (IsForwarded(kv.Key)) types.Add(kv.Value);
            Forwarded = new Ecs.QueryAny(types);
            Selected = new Ecs.Query(Ecs.RO<Components.RawComponents.Selected>());
            Plugin.Write($"forwarded command types: {types.Count}");
        }

        internal static string ShortName(string n) { int i = Math.Max(n.LastIndexOf('.'), n.LastIndexOf('+')); return i < 0 ? n : n.Substring(i + 1); }

        public static bool IsForwarded(Type t) => t != null && IsForwarded(t.FullName);

        /// <summary>By IL2CPP full name (the TypeManager's name, same as the old Mono FullName for Components.*).</summary>
        public static bool IsForwarded(string n)
        {
            if (n == null || !n.StartsWith("Components.Commands.")) return false;
            string name = ShortName(n);
            // playtest 0.2.9 #5: the tower button only switches the clicking player's UI into "pick a target" (UIBridge
            // is its only reader). Sent away, the guest never got the mode and its target click made no command; the
            // UnitOutTowerCommand that the target click makes goes to the host as a unit command
            if (name == "TowerActionSwitchCommand" && Features.On("towerlocal")) return false;
            // playtest 0.3.0 #24: control groups (Ctrl+1..9) are each player's own selection helper. Sent away, the
            // host's SquadsSystem read Selected a frame later, after the guest's selection was given back, and the
            // guest (SquadsSystem off) never got a SquadMarker to select by: they stay on the guest
            if (n.StartsWith("Components.Commands.SquadCommands.") && Features.On("squadlocal")) return false;
            // 0.4.6 (playtest 2026-12-21): attack-move, patrol, attack point and the cast buttons only switch the
            // clicking player's mouse mode (UIBridge turns them into GameState.UIState.unitActionType / cast type).
            // Sent away, the guest lost its mode (its next click was a plain move) and the HOST's mouse got it. They
            // stay on the guest; the ground click they lead to (UnitMoveAttackCommand, UnitPatrolCommand, ...) is sent.
            if ((name == "UnitSwitchActionCommand" || name == "UnitCastSwitchActionCommand") && Features.On("actlocal")) return false;
            return ForwardPrefixes.Any(p => n.StartsWith(p)) || ForwardNames.Contains(name);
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
            foreach (var ti in Ecs.Types(em, cmd))
            {
                string n = Ecs.Name(ti);
                // the old Mono build sent IComponentData only; buffers, shared and Unity's own components stay local
                if (!Ecs.Info.TryGetValue(ti.Value, out var info) || info.Category != TypeManager.TypeCategory.ComponentData) continue;
                if (!n.StartsWith("Components.")) continue;
                var jc = new JObject { ["n"] = n };
                if (Ecs.Size(ti) > 0)
                {
                    var t = Ecs.ManagedType(n);
                    if (!Ecs.IsPlainStruct(t)) { Plugin.Write($"command component {n} is not a plain interop struct, data not sent"); continue; }
                    jc["f"] = WriteStruct(Ecs.GetBoxed(em, cmd, ti, t), 0);
                }
                comps.Add(jc);
            }
            var sel = new JArray();
            foreach (var e in Selected.Entities(em)) sel.Add(OutId(e));
            var msg = new JObject { ["t"] = "cmd", ["c"] = comps, ["sel"] = sel };
            // a market deal command carries no data: the market system reads the clicking player's market panel values
            // from GameState.UIState (playtest 2026-11-28: the host traded its own panel values for the guest)
            if (Has(comps, "MarketDealCommand"))
                msg["deal"] = WriteStruct(Il2CppSystems.GameStateSystems.GameState.UIState.marketPanelDeal, 0);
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
            var ui = Il2CppSystems.GameStateSystems.GameState.UIState; // 0.4.0: struct property, read-modify-write
            ui.marketPanelDeal = deal;
            Il2CppSystems.GameStateSystems.GameState.UIState = ui;
        }

        public static Entity Create(EntityManager em, JArray comps, out string summary)
        {
            var types = new List<(TypeIndex ti, Type type, JToken fields)>();
            foreach (JObject jc in comps)
            {
                string n = (string)jc["n"];
                if (!Ecs.TryTi(n, out var ti)) { Plugin.Write($"unknown component {n}"); continue; }
                var t = Ecs.ManagedType(n);
                if (jc["f"] != null && !Ecs.IsPlainStruct(t)) { Plugin.Write($"component {n} has no plain interop struct, skipped"); continue; }
                types.Add((ti, t, jc["f"]));
            }
            var e = Ecs.Create(em, types.Select(x => Ecs.RW(x.ti)).ToArray());
            foreach (var (ti, type, fields) in types)
            {
                if (fields == null) continue;
                Ecs.SetBoxed(em, e, ti, ReadStruct(type, fields, 0));
            }
            summary = string.Join(",", types.Select(x => ShortName(Ecs.Name(x.ti)) + (x.fields != null ? x.fields.ToString(DinaoCoop.Json.Formatting.None) : "")));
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
