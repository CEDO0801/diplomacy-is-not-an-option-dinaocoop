using System; using System.Collections.Generic; using System.Linq; using System.Reflection; using System.Text; using HarmonyLib; using UnityEngine;
namespace DinaoCoop.Probe
{
    /// <summary>Campaign inventory (2026-12-01): what the game's mission scripts do on this copy, with the game's own session time.</summary>
    internal static class StoryLog
    {
        public static readonly List<string> Lines = new List<string>();
        private static readonly HashSet<string> Often = new HashSet<string>();

        public static void Install()
        {
            var h = new Harmony("dinao.storylog");
            var pre = new HarmonyMethod(typeof(StoryLog).GetMethod(nameof(Pre), BindingFlags.Static | BindingFlags.NonPublic));
            void P(Type t, params string[] names)
            {
                if (t == null) return;
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (names.Contains(m.Name) && !m.ContainsGenericParameters)
                        try { h.Patch(m, pre); } catch (Exception ex) { Plugin.Write("storylog " + m.Name + ": " + ex.Message); }
            }
            P(typeof(Systems.MissionEventsSystems.EventTriggersSystem), "PerformEvent", "ProcessWinEndOfMission", "ProcessLoseEndOfMission");
            P(typeof(Systems.MissionEventsSystems.QuestSystem), "ProcessQuestCompleted");
            P(typeof(Systems.MissionEventsSystems.InnerMissionEventSystem), "CameraToPosition", "CameraToPositionAlternative", "CameraToPositionFullAlternative", "TriggerToBuffer", "Autosave",
                "AddFogRevealToPosition", "AddDeadFogRevealToPosition", "TriggerFinalWaveWithWavesOverride", "SpawnMission6Effect", "Mission6KillEnemies");
            foreach (var m in typeof(Systems.MissionEventsSystems.InnerMissionEventSystem).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                if (m.Name.StartsWith("Mission") && m.Name.EndsWith("Start") && m.GetParameters().Length == 0) try { h.Patch(m, pre); } catch { }
            P(typeof(UI.New.UIViewManager), "ShowCharacterMessage", "HideCharacterMessages", "ShowWin", "ShowLose", "ShowWinPanel", "ShowLosePanel", "PlayCutscene", "ShowCutscene", "StartCutscene", "ShowTwoButtons");
            P(AccessTools.TypeByName("UI.EndCampaignChoiceWindow"), "ShowTwoButtons");
        }

        private static void Pre(MethodBase __originalMethod, object[] __args)
        {
            try
            {
                float t = Systems.GameStateSystems.GameState.CommonState.elapsedTime;
                var a = string.Join(",", __args.Select(Show));
                string key = __originalMethod.Name + "(" + a + ")";
                if (Often.Count(x => x == key) > 0 && Lines.Count(l => l.EndsWith(key)) > 5) return;
                Often.Add(key);
                Lines.Add($"{t:F1} {key}");
            }
            catch { }
        }

        private static string Show(object o)
        {
            if (o == null) return "null";
            if (o is string || o.GetType().IsPrimitive) return o.ToString();
            if (o is ScriptableObjectDefinitions.EventTrigger e) return $"{e.type}/{e.time:F0}/{e.value}/{e.objectCount}/{e.objectTagSetId}/{e.intValues.x}";
            if (o is Unity.Mathematics.float3 f) return $"{f.x:F0};{f.z:F0}";
            var sb = new StringBuilder(o.GetType().Name);
            foreach (var f2 in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Take(6))
            { object v; try { v = f2.GetValue(o); } catch { continue; } if (v is string || v is int || v is float || v is bool) sb.Append('|').Append(v); }
            return sb.ToString().Substring(0, Math.Min(110, sb.Length));
        }
    }
}
