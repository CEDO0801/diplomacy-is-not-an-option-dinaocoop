using System;
using System.Collections.Concurrent;
using System.Linq;
using HarmonyLib;
using DinaoCoop.Json;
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
        private static string _sentGuid;
        private static float _sentAt;

        private static bool Connected => Plugin.Net != null && Plugin.Net.Connected;
        private static bool Host(string f) => Plugin.Role == Role.Host && Features.On(f) && Connected;
        private static bool Guest(string f) => Plugin.Role == Role.Guest && Features.On(f) && Connected;
        private static void Log(string s) { if (_logged++ < 60) Plugin.Write("campflow: " + s); }
        private static float Now => Time.realtimeSinceStartup;

        /// <summary>Guest: its own copy of the host's start cutscene still runs (Join waits, at most 400 s; m0_start is
        /// 187 s long).</summary>
        public static bool Busy => _job != null && Now - _job.At < 400f;

        private static CampaignMap Map() =>
            Resources.FindObjectsOfTypeAll<CampaignMap>().FirstOrDefault(m => m != null && m.gameObject.scene.IsValid());

        private static CampaignTree Tree(CampaignMap map)
        {
            // 0.4.0: the interop exposes the private fields as properties (AccessTools.Field finds nothing)
            return map._mainMenu.defaultSettings.field_Public_CommonConfigurationDefinition_0.campaignMissionTree;
        }

        private static void MapNotice(object map, string text)
        {
            if (Now <= _noticeAt) return;
            _noticeAt = Now + 3f;
            // typed calls only (both map types have ShowMessage(string, string)); TryCast instead of a C# type test
            try
            {
                var il = map as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase;
                var cm = il?.TryCast<CampaignMap>();
                if (cm != null) cm.ShowMessage(Txt.MapTitle.S, text);
                else il?.TryCast<UI.CustomCampaignMap>()?.ShowMessage(Txt.MapTitle.S, text);
            }
            catch (Exception ex) { Log("notice: " + (ex.InnerException ?? ex).Message); }
        }

        // ---- campmap: the guest cannot start missions; cutscene-only missions run on both ----

        [HarmonyPatch(typeof(CampaignMap), "StartCampaignGame")]
        private static class MapStartPatch
        {
            private static bool Prefix(CampaignMap __instance)
            {
                if (!Guest("campmap") || _fromHost) return true;
                MapNotice(__instance, Txt.HostPicksMission.S);
                Log("guest mission start blocked");
                return false;
            }

            private static void Postfix(CampaignMap __instance, int difficultyIndex)
            {
                if (Plugin.Role != Role.Host || !Connected) return;
                try
                {
                    int id = __instance._chosenMissionIndex;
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
                MapNotice(__instance, Txt.HostPicksMission.S);
                Log("guest custom mission start blocked");
                return false;
            }
        }

        // 0.4.5 B3 (owner playtest 0.4.3): the real clicks (mission flag -> details window -> difficulty -> perks window ->
        // start) reached StartCampaignGame without MapStartPatch (IL2CPP: the game's delegates call it past the patched
        // entry); the guest started mission 1 alone. Blocked earlier (difficulty choice, the details window stays readable)
        // and at the end of every path that starts a new game (MainMenu.StartNewGame: campaign, custom map, challenge,
        // sandbox, tutorial). The guest's own join loads a save (SavedGames.LoadGame) and is not touched.
        [HarmonyPatch(typeof(CampaignMap), "SelectDifficulty")]
        private static class MapDifficultyPatch
        {
            private static bool Prefix(CampaignMap __instance)
            {
                if (!Guest("campmap") || _fromHost) return true;
                MapNotice(__instance, Txt.OnlyHostStarts.S);
                Log("guest mission start blocked (difficulty)");
                return false;
            }
        }

        [HarmonyPatch(typeof(UI.CustomCampaignMap), "SelectDifficulty")]
        private static class CustomMapDifficultyPatch
        {
            private static bool Prefix(UI.CustomCampaignMap __instance)
            {
                if (!Guest("campmap") || _fromHost) return true;
                MapNotice(__instance, Txt.OnlyHostStarts.S);
                Log("guest custom mission start blocked (difficulty)");
                return false;
            }
        }

        [HarmonyPatch(typeof(UI.MainMenuScripts.MainMenu), "StartNewGame")]
        private static class NewGamePatch
        {
            private static bool Prefix()
            {
                if (!Guest("campmap") || _fromHost) return true;
                var map = Map();
                if (map != null) MapNotice(map, Txt.OnlyHostStarts.S);
                else CoopMenu.Notice(Txt.OnlyHostStarts.S);
                Log("guest mission start blocked (new game)");
                return false;
            }
        }

        // 0.4.3 (owner 2026-12-18): challenge maps (Special Missions, MissionType.Block) like the campaign: only the host
        // starts one; the guest follows into the host's game (save join) and sees its start cutscene (cplay)
        [HarmonyPatch(typeof(UI.MainMenuScripts.SpecialMissionsPanel), "StartMission")]
        private static class SpecialStartPatch
        {
            private static bool Prefix()
            {
                if (!Guest("campmap") || _fromHost) return true;
                CoopMenu.Notice(Txt.HostPicksChallenge.S);
                Log("guest special mission start blocked");
                return false;
            }

            private static void Postfix()
            {
                if (Plugin.Role == Role.Host && Connected) Log("host started a special mission");
            }
        }

        private static void PlayMapMission(int id, int d)
        {
            var map = Map();
            if (map == null || SceneManager.GetActiveScene().name != "MainMenu") { Log($"cutscene-only mission {id}: guest not in its menu, skipped"); return; }
            if (CutScene.InPlay) { Log($"cutscene-only mission {id}: a cutscene already plays, skipped"); return; }
            map._chosenMissionIndex = id;
            _fromHost = true;
            try { map.StartCampaignGame(d, new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int>(0)); Log($"guest runs the host's cutscene-only mission {id}"); }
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
            if (CutScene.InPlay || _job != null || Join.Pending != null) { Log("map open: guest busy, skipped"); return; }
            var mm = Resources.FindObjectsOfTypeAll<UI.MainMenuScripts.MainMenu>().FirstOrDefault(m => m != null && m.gameObject.scene.IsValid());
            if (mm == null) { Log("map open: no main menu"); return; }
            Component map = c == 0 ? (Component)mm.campaignMap : mm.customCampaignMap;
            if (map != null && map.gameObject.activeSelf) { Log("map open: already open here"); return; }
            CoopMenu.PageOpen = false;
            mm.OpenCampaignMap(c);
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
                    var data = CutScene._data; // 0.4.0: static property in the interop
                    var s = Il2CppSystems.GameStateSystems.GameState.Settings;
                    var cs = s?.missionDifficultyConfiguration?.cutScenesConfig;
                    if (cs == null || !cs.startScene.Exist || data.timelineAssetReference == null) { Log("host show: not a start cutscene (none in this mission)"); return; }
                    // 0.4.0: Loadable<T> (Unity content loading) instead of an Addressables reference: compared by LoadableObjectId
                    string guid = data.timelineAssetReference.LoadableObjectId.ToString();
                    if (cs.startScene.timelineAssetReference == null || guid != cs.startScene.timelineAssetReference.LoadableObjectId.ToString()) { Log("host show: another cutscene, not the start one"); return; }
                    if (guid == _sentGuid && Now - _sentAt < 30f) return;
                    _sentGuid = guid; _sentAt = Now;
                    Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "cplay", ["m"] = s.missionConfiguration.missionId, ["d"] = s.difficultyIndex, ["g"] = guid }));
                    Log($"host start cutscene of mission {s.missionConfiguration.missionId}, sent");
                }
                catch (Exception ex) { Log("host show: " + (ex.InnerException ?? ex).Message); }
            }
        }

        private static void PlayStart(int id, int d, string guid)
        {
            var map = Map();
            if (map == null || SceneManager.GetActiveScene().name != "MainMenu") { Log($"start cutscene {id}: guest not in its menu, skipped"); return; }
            // 0.4.1 z14 (REVIEW-041 #2): a job runs from LoadSceneAsync to its end; a second start is refused, not swapped in
            if (CutScene.InPlay || _job != null || Join.Pending != null) { Log($"start cutscene {id}: busy, skipped"); return; }
            // z14w (REVIEW-0.4.1 #6): a finished job's scene 6 load (or its unload) may still be running; its late callback
            // unloads scene 6 by build index, so no new job starts until that cleanup is over
            if (_sceneOps > 0) { Log($"start cutscene {id}: earlier cutscene scene still loading, skipped"); return; }
            // z14w (ANALYSE-canvasgroup): a held unload (see _unloadAt) is still due; no second scene 6 next to the old one
            if (_unloadAt > 0f) { Log($"start cutscene {id}: earlier cutscene scene not unloaded yet, skipped"); return; }
            var cfg = Tree(map).GetNodeByMissionId(id)?.config;
            // 0.4.3: challenge maps are not in the campaign tree
            if (cfg == null) try { cfg = map._mainMenu.defaultSettings.field_Public_CommonConfigurationDefinition_0.GetMissionById(id); } catch (Exception) { }
            if (cfg == null || d < 0 || d >= cfg.difficulties.Length) { Log($"start cutscene {id}/{d}: mission not found"); return; }
            var cs = cfg.difficulties[d].cutScenesConfig;
            if (cs == null || !cs.startScene.Exist || cs.startScene.timelineAssetReference == null) { Log($"start cutscene {id}: none"); return; }
            var data = cs.startScene;
            // 0.4.1 z14 (ANALYSE-99): the host sends the timeline's LoadableObjectId; another one here (other DLC/content) -> skip
            string mine = data.timelineAssetReference.LoadableObjectId.ToString();
            if (!string.IsNullOrEmpty(guid) && guid != mine) { Log($"start cutscene {id}: host timeline {guid}, here {mine}: different content, skipped"); return; }
            // 0.4.1 #99: in 6.7 CutScene.Show throws "Cutscene timeline was not preloaded" unless the timeline was loaded
            // through a ContentSession (CampaignMap.StartCampaignGame: GameContentSessions.AcquireAsync, session.LoadAsync
            // of the timeline, CutScene.ShowWithContent). A plain Loadable.Load() left the director on a stale timeline
            // at time 0 (fcamp13: guest asset dlc1_m1_start, host m0_start). The guest now does the same as the host;
            // GuestTick pumps the job (StartPump); Finish is the one end for done, error, timeout and scene/connection change.
            var j = new StartJob { Gen = ++_gen, Id = id, Data = data, At = Now };
            _job = j;
            try
            {
                var op = SceneManager.LoadSceneAsync(6, LoadSceneMode.Additive);
                if (op == null || op.isDone) j.SceneLoaded = true;
                else
                {
                    _sceneOps++;
                    op.add_completed((Il2CppSystem.Action<AsyncOperation>)new Action<AsyncOperation>(_ =>
                    {
                        _sceneOps = Math.Max(0, _sceneOps - 1);
                        j.SceneLoaded = true;
                        if (j.Done) UnloadCutScene(); // finished while the scene was still loading
                    }));
                }
                Log($"start cutscene {id}: job {j.Gen}, scene 6 loading");
            }
            catch (Exception ex) { Finish(j, "scene load: " + (ex.InnerException ?? ex).Message); }
        }

        private sealed class StartJob
        {
            public int Gen, Id;
            public CutSceneData Data;
            public float At, ShownAt;
            public bool SceneLoaded, Shown, Done;
            public Il2CppSystem.Threading.Tasks.Task<Door407.Core.Runtime.Content.ContentSession> Session;
            public Door407.Core.Runtime.Content.ContentSession Content;
            public Il2CppSystem.Threading.Tasks.Task<UnityEngine.Timeline.TimelineAsset> Timeline;
        }
        private static StartJob _job;
        private static int _gen;
        /// <summary>z14w: scene 6 loads still running (a finished job's late callback must not hit a new job's scene).</summary>
        private static int _sceneOps;
        /// <summary>z14w (ANALYSE-canvasgroup): realtime at which scene 6 of an ended, shown job is unloaded (0 = nothing due).
        /// ShowWithContent starts a tween on a cutscene CanvasGroup that runs about 1 s. Unloading the scene under it gave
        /// 26-38 NullReferenceExceptions in CanvasGroup.set_alpha per early-skipped job (series87 fr01, fr02, finvcity).</summary>
        private static float _unloadAt;
        private const float ShowSettle = 1.5f;
        /// <summary>z14w: a start job runs and ShowWithContent was not called yet. CutScene.InPlay is already true then, so a
        /// waiting host skip must wait for the show (CutSkipSync.GuestTick).</summary>
        public static bool StartNotShown => _job != null && !_job.Shown;
        /// <summary>z14w (REVIEW-0.4.1 #6): content of a job that ended while its timeline was still loading; released once the
        /// load is over, not under the running load.</summary>
        private static readonly System.Collections.Generic.List<(Il2CppSystem.Threading.Tasks.Task<UnityEngine.Timeline.TimelineAsset> load, Door407.Core.Runtime.Content.ContentSession content)> _afterLoad =
            new System.Collections.Generic.List<(Il2CppSystem.Threading.Tasks.Task<UnityEngine.Timeline.TimelineAsset>, Door407.Core.Runtime.Content.ContentSession)>();
        // sessions acquired after their job ended (timeout/abort): released as soon as they arrive; release tasks observed
        private static readonly System.Collections.Generic.List<Il2CppSystem.Threading.Tasks.Task<Door407.Core.Runtime.Content.ContentSession>> _late =
            new System.Collections.Generic.List<Il2CppSystem.Threading.Tasks.Task<Door407.Core.Runtime.Content.ContentSession>>();
        private static readonly System.Collections.Generic.List<Il2CppSystem.Threading.Tasks.Task> _releases = new System.Collections.Generic.List<Il2CppSystem.Threading.Tasks.Task>();

        private static void Release(Door407.Core.Runtime.Content.ContentSession c)
        {
            if (c == null) return;
            try { _releases.Add(global::Content.GameContentSessions.ReleaseAsync(c).AsTask()); }
            catch (Exception ex) { Log("release: " + (ex.InnerException ?? ex).Message); }
        }

        private static void UnloadCutScene()
        {
            try { if (SceneManager.GetSceneByBuildIndex(6).isLoaded) SceneManager.UnloadSceneAsync(6); }
            catch (Exception ex) { Log("unload: " + (ex.InnerException ?? ex).Message); }
        }

        /// <summary>The one end of a start job (done, error, timeout, scene or connection change): exactly once.</summary>
        private static void Finish(StartJob j, string why)
        {
            if (j == null || j.Done) return;
            j.Done = true;
            if (_job == j) _job = null;
            if (j.Content == null && j.Session != null)
            {
                if (!j.Session.IsCompleted) _late.Add(j.Session);
                else if (!j.Session.IsFaulted && !j.Session.IsCanceled) { try { j.Content = j.Session.Result; } catch { } }
            }
            if (j.Content != null && j.Timeline != null && !j.Timeline.IsCompleted) _afterLoad.Add((j.Timeline, j.Content));
            else Release(j.Content);
            if (j.SceneLoaded) // else the scene's completed callback unloads it
            {
                float due = j.Shown ? j.ShownAt + ShowSettle : 0f;
                if (Now >= due) UnloadCutScene();
                else { _unloadAt = due; Log($"start cutscene {j.Id}: scene 6 unload held {due - Now:0.00} s"); }
            }
            if (j.Shown) { try { Audio.AudioManager.SetVolumeToGameStateSettings(); } catch (Exception ex) { Log("audio: " + ex.Message); } }
            Log($"start cutscene {j.Id} (job {j.Gen}) on the guest: {why}");
        }

        /// <summary>Guest, main thread: scene 6 -> session acquired -> timeline loaded -> ShowWithContent (like the host's
        /// map start) -> end. Also releases late sessions and logs failed releases.</summary>
        private static void StartPump()
        {
            for (int i = _late.Count - 1; i >= 0; i--)
            {
                var t = _late[i];
                if (!t.IsCompleted) continue;
                _late.RemoveAt(i);
                if (!t.IsFaulted && !t.IsCanceled) { try { Release(t.Result); Log("late content session released"); } catch (Exception ex) { Log("late release: " + ex.Message); } }
            }
            for (int i = _afterLoad.Count - 1; i >= 0; i--)
            {
                if (!_afterLoad[i].load.IsCompleted) continue;
                var c = _afterLoad[i].content;
                _afterLoad.RemoveAt(i);
                Release(c); Log("content session released after its timeline load ended");
            }
            for (int i = _releases.Count - 1; i >= 0; i--)
            {
                var t = _releases[i];
                if (!t.IsCompleted) continue;
                _releases.RemoveAt(i);
                if (t.IsFaulted) Log("content session release failed: " + (t.Exception?.Message ?? "?"));
            }
            if (_unloadAt > 0f && Now >= _unloadAt)
            {
                _unloadAt = 0f;
                // only in the menu: in a game world a loaded scene 6 would be the game's own cutscene
                if (SceneManager.GetActiveScene().name == "MainMenu") UnloadCutScene();
            }
            var j = _job;
            if (j == null) return;
            try
            {
                if (!j.Shown)
                {
                    if (SceneManager.GetActiveScene().name != "MainMenu") { Finish(j, "left the menu before it played"); return; }
                    if (!Connected) { Finish(j, "connection lost before it played"); return; }
                    if (Now - j.At > 60f) { Finish(j, "content load timed out"); return; }
                    if (!j.SceneLoaded) return;
                    if (j.Session == null)
                    {
                        j.Session = global::Content.GameContentSessions.AcquireAsync(Il2CppSystem.Threading.CancellationToken.None);
                        return;
                    }
                    if (j.Content == null)
                    {
                        if (!j.Session.IsCompleted) return;
                        if (j.Session.IsFaulted || j.Session.IsCanceled) { Finish(j, "content session failed"); return; }
                        j.Content = j.Session.Result;
                        j.Timeline = j.Content.LoadAsync<UnityEngine.Timeline.TimelineAsset>(j.Data.timelineAssetReference, Il2CppSystem.Threading.CancellationToken.None);
                        return;
                    }
                    if (!j.Timeline.IsCompleted) return;
                    if (j.Timeline.IsFaulted || j.Timeline.IsCanceled) { Finish(j, "timeline load failed"); return; }
                    var ci = CutScene._instance;
                    if (ci == null) { Finish(j, "no CutScene instance (scene 6)"); return; }
                    j.Shown = true; j.ShownAt = Now;
                    ci.ShowWithContent(j.Data, j.Content, (Il2CppSystem.Action)new Action(() => Finish(j, "ended")));
                    Log($"guest plays the host's start cutscene of mission {j.Id} (job {j.Gen}, timeline {j.Timeline.Result?.name})");
                    return;
                }
                // shown: the callback ends it; if it never comes (cutscene gone), end it here
                if (!CutScene.InPlay && Now - j.ShownAt > 10f) { Finish(j, "ended without the callback"); return; }
                if (Now - j.At > 400f) Finish(j, "still running after 400 s, released");
            }
            catch (Exception ex) { Finish(j, "start pump: " + (ex.InnerException ?? ex).Message); }
        }

        // ---- winwait: the guest continues from the win screen with the host ----

        private static bool InWin()
        {
            if (!Il2CppSystems.GameStateSystems.GameState.UIState.winLosePanelOpened) return false;
            var vm = UI.New.UIViewManager._instance;
            return vm != null && vm._inWin;
        }

        private static bool GuestWinBlocked(bool win, bool restart, string how)
        {
            if (!Guest("winwait") || _fromHost || !win) return false;
            if (Now > _noticeAt)
            {
                _noticeAt = Now + 3f;
                UI.New.UIViewManager.ShowWarningMessage(Txt.HostDecidesNext.S, false, new Il2CppSystem.Nullable<float>());
                // 0.4.1 #27: the game hides its warning line while the win screen is open (counter-run fui3), so the mod's own
                // Co-op box (IMGUI, drawn over every canvas) shows the hint too; at most once per 3 s, it replaces, never stacks
                CoopMenu.Notice(Txt.HostDecidesNext.S, 3f);
                Log("guest win notice shown (Co-op box)");
            }
            Log($"guest win-screen {how} (restart {restart}) waits for the host");
            return true;
        }

        /// <summary>The game's other path off the win screen: a UI command entity (UIBridgeCommandSkipWinLose with
        /// CommandParameterData, parameter &gt; 0 = restart) that UIBridge handles by calling SkipWinLose and then game
        /// state task 18 (closes winLosePanelOpened). Blocking only SkipWinLose would still close the state on the guest,
        /// and it could no longer follow the host. 0.4.0: the 6.7 interop has no UIBridge_LambdaJob_1_LambdaBody any more
        /// (the commands are handled inside UIBridge.OnUpdateSimulation, native body not inspected), so the guest's
        /// command entities are destroyed right before UIBridge runs: the bridge never sees them.</summary>
        [HarmonyPatch(typeof(Il2CppSystems.GameStateSystems.UIBridge), "OnUpdateSimulation")]
        private static class WinBridgePatch
        {
            private static Ecs.Query _q;
            private static void Prefix(Il2CppSystems.GameStateSystems.UIBridge __instance)
            {
                try
                {
                    if (!Guest("winwait") || _fromHost) return;
                    var em = __instance.EntityManager;
                    _q ??= new Ecs.Query(Ecs.RO(Ecs.TiOf<Components.RawComponents.UIComponents.UIBridgeCommandSkipWinLose>()));
                    if (!_q.Any(em)) return;
                    bool win = InWin();
                    foreach (var e in _q.Entities(em))
                    {
                        Ecs.TryGet<Components.Commands.CommandParameterData>(em, e, out var p);
                        if (GuestWinBlocked(win, p.parameter > 0, "command")) Ecs.Destroy(em, e);
                    }
                }
                catch (Exception ex) { Log("win bridge: " + (ex.InnerException ?? ex).Message); }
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
                Il2CppSystems.GameStateSystems.GameStateUpdateTasksUtility.UpdateGameState(em, (Il2CppSystems.GameStateSystems.GameStateUpdateTaskType)18);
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
                        case "cplay": if (Features.On("campstart")) PlayStart((int)m["m"], (int)m["d"], (string)m["g"]); break;
                        case "cmapopen": if (Features.On("mapopen")) OpenMap((int)m["c"]); break;
                        case "winskip":
                            if (!Features.On("winwait")) break;
                            _winSkip = (bool)m["a"]; _winSkipUntil = Now + 30f;
                            Log("host left the win screen");
                            break;
                        case "hostmenu":
                            if (!Features.On("hostmenu")) break;
                            _hostMenuUntil = Now + 60f;
                            Plugin.Write("host went to its main menu");
                            break;
                    }
                }
                catch (Exception ex) { Log("incoming: " + (ex.InnerException ?? ex).Message); }
            }
            StartPump();
            FollowHostToMenu();
        }

        // 0.4.5 B6: the guest leaves its game for its main menu like the game's own "quit to menu" (pause menu,
        // MainMenu.QuitToMenu: game singleton gone, menu scene loaded). The connection stays; the host's next start
        // brings the guest along (it sent "left" when its world went down). Not while a save of the host loads.
        private static float _hostMenuUntil;
        private static void FollowHostToMenu()
        {
            if (_hostMenuUntil <= 0f) return;
            if (Now > _hostMenuUntil) { _hostMenuUntil = 0f; Plugin.Write("host menu: guest never left its game (expired)"); return; }
            var scene = SceneManager.GetActiveScene().name;
            if (scene == "MainMenu") { _hostMenuUntil = 0f; _hostMenuRetry = 0f; CoopMenu.Notice(Txt.HostWentToMenu.S, 8f); Plugin.Write("host menu: guest is in its main menu"); return; }
            if (scene != "GameWorld" || UI.LoadingProgressBar.inProgress || Join.Pending != null) return;
            var mm = Resources.FindObjectsOfTypeAll<UI.MainMenuScripts.MainMenu>().FirstOrDefault(m => m != null && m.gameObject.scene.IsValid());
            if (mm == null || Now < _hostMenuRetry) return; // the in-game menu object appears with the world
            _hostMenuRetry = Now + 5f; // the scene change takes a few frames; try again only if it never started
            _fromHost = true;
            try { mm.QuitToMenu(); Plugin.Write("host menu: guest follows into its main menu"); }
            catch (Exception ex) { Plugin.Write("host menu: quit failed: " + (ex.InnerException ?? ex).Message); }
            finally { _fromHost = false; }
            CoopMenu.Notice(Txt.HostWentToMenu.S, 8f);
        }
        private static float _hostMenuRetry;
    }
}
