using System;
using System.Collections.Concurrent;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScriptableObjectDefinitions;
using Unity.Entities;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DinaoCoop
{
    /// <summary>
    /// Campaign flow between missions, host decides (playtest 0.3.0 #1, #4, #6b, 2026-12-07).
    /// campmap: the guest cannot start a mission on the campaign map (CampaignMap.StartCampaignGame). When the host
    ///   starts a cutscene-only mission there (onlyCutscene: cutscene in the menu, then marked done, map again), the
    ///   guest runs the same start, so it sees the cutscene and gets the mission marked done. The host's skip reaches
    ///   the guest in the menu too (CutSkipSync.GuestTick is called from GuestJoinRunner there).
    /// winwait: on the win screen the guest's "continue" (SkipWinLose(false)) waits for the host's; the host sends it.
    /// campstart: a normal mission's start cutscene plays on the host inside its new world (UIViewManager.StartInit,
    ///   probe 2026-12-07: map start, loader, then m0_start in GameWorld), and the host saves for the guest only
    ///   afterwards. The host sends "cplay" when it starts; a guest waiting in its menu plays the same
    ///   cutscene there (like the cutscene-only path: scene 6 additive, timeline, CutScene.CreateShowTask). The guest
    ///   loads the host's save only after its cutscene ended (Join waits on Busy).
    /// </summary>
    internal static class CampaignFlow
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static bool _fromHost;
        private static int _logged;
        private static float _noticeAt;
        private static bool? _winSkip;
        private static float _winSkipUntil;
        private static bool _ownCut;
        private static float _ownCutAt;
        private static string _sentGuid;
        private static float _sentAt;

        private static bool Connected => Plugin.Net != null && Plugin.Net.Connected;
        private static bool Host(string f) => Plugin.Role == Role.Host && Features.On(f) && Connected;
        private static bool Guest(string f) => Plugin.Role == Role.Guest && Features.On(f) && Connected;
        private static void Log(string s) { if (_logged++ < 60) Plugin.Write("campflow: " + s); }
        private static float Now => Time.realtimeSinceStartup;

        /// <summary>Guest: its own copy of the host's start cutscene still runs (Join waits, at most 400 s; m0_start is
        /// 187 s long).</summary>
        public static bool Busy => _ownCut && Now - _ownCutAt < 400f;

        private static CampaignMap Map() =>
            Resources.FindObjectsOfTypeAll<CampaignMap>().FirstOrDefault(m => m != null && m.gameObject.scene.IsValid());

        private static CampaignTree Tree(CampaignMap map)
        {
            var mm = AccessTools.Field(typeof(CampaignMap), "_mainMenu").GetValue(map);
            var ds = AccessTools.Field(mm.GetType(), "defaultSettings").GetValue(mm);
            var cf = AccessTools.GetDeclaredFields(ds.GetType()).First(f => f.FieldType == typeof(CommonConfigurationDefinition));
            return ((CommonConfigurationDefinition)cf.GetValue(ds)).campaignMissionTree;
        }

        private static void MapNotice(object map, string text)
        {
            if (Now <= _noticeAt) return;
            _noticeAt = Now + 3f;
            try { AccessTools.Method(map.GetType(), "ShowMessage").Invoke(map, new object[] { "Koop", text }); }
            catch (Exception ex) { Log("notice: " + (ex.InnerException ?? ex).Message); }
        }

        // ---- campmap: the guest cannot start missions; cutscene-only missions run on both ----

        [HarmonyPatch(typeof(CampaignMap), "StartCampaignGame")]
        private static class MapStartPatch
        {
            private static bool Prefix(CampaignMap __instance)
            {
                if (!Guest("campmap") || _fromHost) return true;
                MapNotice(__instance, "Der Host wählt und startet die Mission.");
                Log("guest mission start blocked");
                return false;
            }

            private static void Postfix(CampaignMap __instance, int difficultyIndex)
            {
                if (Plugin.Role != Role.Host || !Connected) return;
                try
                {
                    int id = (int)AccessTools.Field(typeof(CampaignMap), "_chosenMissionIndex").GetValue(__instance);
                    var cfg = Tree(__instance).GetNodeByMissionId(id)?.config;
                    if (cfg == null) return;
                    if (!cfg.onlyCutscene || !Features.On("campmap")) return; // normal mission: "cplay" from its world (ShowPatch)
                    Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "cmap", ["m"] = id, ["d"] = difficultyIndex }));
                    Log($"host started cutscene-only mission {id}, sent");
                }
                catch (Exception ex) { Log("host map start: " + (ex.InnerException ?? ex).Message); }
            }
        }

        [HarmonyPatch(typeof(UI.CustomCampaignMap), "StartCampaignGame")]
        private static class CustomMapStartPatch
        {
            private static bool Prefix(UI.CustomCampaignMap __instance)
            {
                if (!Guest("campmap") || _fromHost) return true;
                MapNotice(__instance, "Der Host wählt und startet die Mission.");
                Log("guest custom mission start blocked");
                return false;
            }
        }

        private static void PlayMapMission(int id, int d)
        {
            var map = Map();
            if (map == null || SceneManager.GetActiveScene().name != "MainMenu") { Log($"cutscene-only mission {id}: guest not in its menu, skipped"); return; }
            if (CutScene.InPlay) { Log($"cutscene-only mission {id}: a cutscene already plays, skipped"); return; }
            AccessTools.Field(typeof(CampaignMap), "_chosenMissionIndex").SetValue(map, id);
            _fromHost = true;
            try { map.StartCampaignGame(d, new int[0]); Log($"guest runs the host's cutscene-only mission {id}"); }
            catch (Exception ex) { Log("guest map start: " + (ex.InnerException ?? ex).Message); }
            finally { _fromHost = false; }
        }

        // ---- mapopen: the guest's menu follows the host onto the campaign map (playtest 0.3.7 #4) ----

        [HarmonyPatch(typeof(UI.MainMenuScripts.MainMenu), "OpenCampaignMap")]
        private static class OpenMapPatch
        {
            private static void Postfix(int __0)
            {
                if (!Host("mapopen")) return;
                try { Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "cmapopen", ["c"] = __0 })); Log($"host opened the campaign map ({__0}), sent"); }
                catch (Exception ex) { Log("host map open: " + ex.Message); }
            }
        }

        private static void OpenMap(int c)
        {
            if (SceneManager.GetActiveScene().name != "MainMenu" || UI.LoadingProgressBar.inProgress) { Log("map open: guest not in its menu, skipped"); return; }
            if (CutScene.InPlay || _ownCut || Join.Pending != null) { Log("map open: guest busy, skipped"); return; }
            var mm = Resources.FindObjectsOfTypeAll<UI.MainMenuScripts.MainMenu>().FirstOrDefault(m => m != null && m.gameObject.scene.IsValid());
            if (mm == null) { Log("map open: no main menu"); return; }
            var field = c == 0 ? "campaignMap" : "customCampaignMap";
            var map = AccessTools.Field(typeof(UI.MainMenuScripts.MainMenu), field).GetValue(mm) as Component;
            if (map != null && map.gameObject.activeSelf) { Log("map open: already open here"); return; }
            CoopMenu.PageOpen = false;
            AccessTools.Method(typeof(UI.MainMenuScripts.MainMenu), "OpenCampaignMap").Invoke(mm, new object[] { c });
            Log($"guest follows the host onto the campaign map ({c})");
        }

        // ---- campstart: the host's start cutscene also on the waiting guest ----

        [HarmonyPatch(typeof(CutScene), "Show")]
        private static class ShowPatch
        {
            private static void Postfix()
            {
                if (!Host("campstart") || SceneManager.GetActiveScene().name != "GameWorld") return;
                try
                {
                    var data = (CutSceneData)AccessTools.Field(typeof(CutScene), "_data").GetValue(null);
                    var s = Systems.GameStateSystems.GameState.Settings;
                    var cs = s?.missionDifficultyConfiguration?.cutScenesConfig;
                    if (cs == null || !cs.startScene.Exist || data.timelineAssetReference == null) { Log("host show: not a start cutscene (none in this mission)"); return; }
                    string guid = data.timelineAssetReference.AssetGUID;
                    if (guid != cs.startScene.timelineAssetReference.AssetGUID) { Log("host show: another cutscene, not the start one"); return; }
                    if (guid == _sentGuid && Now - _sentAt < 30f) return;
                    _sentGuid = guid; _sentAt = Now;
                    Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "cplay", ["m"] = s.missionConfiguration.missionId, ["d"] = s.difficultyIndex }));
                    Log($"host start cutscene of mission {s.missionConfiguration.missionId}, sent");
                }
                catch (Exception ex) { Log("host show: " + (ex.InnerException ?? ex).Message); }
            }
        }

        private static void PlayStart(int id, int d)
        {
            var map = Map();
            if (map == null || SceneManager.GetActiveScene().name != "MainMenu") { Log($"start cutscene {id}: guest not in its menu, skipped"); return; }
            if (CutScene.InPlay || Join.Pending != null) { Log($"start cutscene {id}: busy, skipped"); return; }
            var cfg = Tree(map).GetNodeByMissionId(id)?.config;
            if (cfg == null || d < 0 || d >= cfg.difficulties.Length) { Log($"start cutscene {id}/{d}: mission not found"); return; }
            var cs = cfg.difficulties[d].cutScenesConfig;
            if (cs == null || !cs.startScene.Exist) { Log($"start cutscene {id}: none"); return; }
            var data = cs.startScene;
            var r = data.timelineAssetReference;
            _ownCut = true; _ownCutAt = Now;
            SceneManager.LoadScene(6, LoadSceneMode.Additive);
            Action show = () =>
            {
                try
                {
                    CutScene.CreateShowTask(data, () =>
                    {
                        _ownCut = false;
                        try { SceneManager.UnloadSceneAsync(6); Audio.AudioManager.SetVolumeToGameStateSettings(); r.ReleaseAsset(); }
                        catch (Exception ex) { Log("end: " + ex.Message); }
                        Log($"start cutscene {id} ended on the guest");
                    });
                    Log($"guest plays the host's start cutscene of mission {id}");
                }
                catch (Exception ex) { _ownCut = false; Log("show: " + (ex.InnerException ?? ex).Message); }
            };
            if (r.OperationHandle.IsValid()) show();
            else r.LoadAssetAsync<UnityEngine.Timeline.TimelineAsset>().Completed += _ => show();
        }

        // ---- winwait: the guest continues from the win screen with the host ----

        private static bool InWin()
        {
            if (!Systems.GameStateSystems.GameState.UIState.winLosePanelOpened) return false;
            var vm = AccessTools.Field(typeof(UI.New.UIViewManager), "_instance").GetValue(null);
            return vm != null && (bool)AccessTools.Field(typeof(UI.New.UIViewManager), "_inWin").GetValue(vm);
        }

        private static bool GuestWinBlocked(bool win, bool restart, string how)
        {
            if (!Guest("winwait") || _fromHost || !win) return false;
            if (Now > _noticeAt)
            {
                _noticeAt = Now + 3f;
                AccessTools.Method(typeof(UI.New.UIViewManager), "ShowWarningMessage").Invoke(null, new object[] { "Der Host entscheidet, wann es weitergeht", false, null });
            }
            Log($"guest win-screen {how} (restart {restart}) waits for the host");
            return true;
        }

        /// <summary>The game's other path off the win screen: a UI command whose bridge job calls SkipWinLose and then
        /// game state task 18 (closes winLosePanelOpened). Blocking only SkipWinLose would still close the state on the
        /// guest, and it could no longer follow the host. So the whole job body is skipped.</summary>
        [HarmonyPatch(typeof(Systems.GameStateSystems.UIBridge), "UIBridge_LambdaJob_1_LambdaBody")]
        private static class WinBridgePatch
        {
            private static bool Prefix(ref Components.Commands.CommandParameterData __1)
            {
                try { return !GuestWinBlocked(InWin(), __1.parameter > 0, "command"); }
                catch (Exception ex) { Log("win bridge: " + (ex.InnerException ?? ex).Message); return true; }
            }
        }

        [HarmonyPatch(typeof(UI.New.UIViewManager), "SkipWinLose")]
        private static class WinSkipPatch
        {
            private static bool Prefix(bool restart, out bool __state)
            {
                __state = false;
                try { __state = InWin(); return !GuestWinBlocked(__state, restart, "click"); }
                catch (Exception ex) { Log("win prefix: " + (ex.InnerException ?? ex).Message); return true; }
            }

            private static void Postfix(bool restart, bool __state)
            {
                if (!__state || !Host("winwait")) return;
                try { Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "winskip", ["a"] = restart })); Log($"host left the win screen (restart {restart}), sent"); }
                catch (Exception ex) { Log("win send: " + ex.Message); }
            }
        }

        /// <summary>Guest, inside its game world (mirror tick).</summary>
        public static void WorldTick(EntityManager em)
        {
            if (_winSkip == null) return;
            if (Now > _winSkipUntil) { Log("host's win-screen continue expired"); _winSkip = null; return; }
            if (!InWin()) return;
            bool restart = _winSkip.Value;
            _winSkip = null;
            _fromHost = true;
            try
            {
                UI.New.UIViewManager.SkipWinLose(restart);
                Systems.GameStateSystems.GameStateUpdateTasksUtility.UpdateGameState(em, (Systems.GameStateSystems.GameStateUpdateTaskType)18);
                Log($"guest follows the host off the win screen (restart {restart})");
            }
            catch (Exception ex) { Log("guest win skip: " + (ex.InnerException ?? ex).Message); }
            finally { _fromHost = false; }
        }

        /// <summary>Guest, main thread, any scene (GuestJoinRunner).</summary>
        public static void GuestTick()
        {
            while (Incoming.TryDequeue(out var m))
            {
                try
                {
                    switch ((string)m["t"])
                    {
                        case "cmap": if (Features.On("campmap")) PlayMapMission((int)m["m"], (int)m["d"]); break;
                        case "cplay": if (Features.On("campstart")) PlayStart((int)m["m"], (int)m["d"]); break;
                        case "cmapopen": if (Features.On("mapopen")) OpenMap((int)m["c"]); break;
                        case "winskip":
                            if (!Features.On("winwait")) break;
                            _winSkip = (bool)m["a"]; _winSkipUntil = Now + 30f;
                            Log("host left the win screen");
                            break;
                    }
                }
                catch (Exception ex) { Log("incoming: " + (ex.InnerException ?? ex).Message); }
            }
            if (_ownCut && !CutScene.InPlay && Now - _ownCutAt > 10f) _ownCut = false; // ended without the callback
        }
    }
}
