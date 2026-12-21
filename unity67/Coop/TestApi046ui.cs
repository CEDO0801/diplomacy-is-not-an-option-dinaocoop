// 0.4.6 (worker "ui"): test commands for "stop hosting". Test copies only.
//   rstop ask|ok|again    press STOP HOSTING / REALLY STOP? / HOST AGAIN by label (the button must be on screen)
//   rstop state           role, connection, stop counters, the co-op menu's status and drawn markers, held guest input
//   rstop api             host: Peer.StopHosting() without the button (diagnosis only, the bot uses the buttons)
//   rstop sendhold <ms>  test fault: hold the TCP send thread (slow uplink) for the stophostclean mutation
//   rjoin tcp             guest after a stop: join the same host again over the test TCP transport
//   rsave state           the game's save state: inSaveProcess, SAVE button, SaveLoadSystem flags, request/bridge entities, watch log
//   rsave watch on|off    log every UIBridge frame that sees a save start/end entity or changes inSaveProcess
//   rsave menu <name>     save like the pause menu's save panel (SavedGames.SaveGame); quick = the quicksave's request
//   rsave exists <name>   the save file in the profile folder (size, time)   rsave load <name>  load it like the save panel
using DinaoCoop.Json;
using Unity.Entities;

namespace DinaoCoop
{
    internal static class TestApi046ui
    {
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }

        internal static string Handle(World w, EntityManager em, string[] a) => a.Length > 0 && a[0] == "rsave" ? Save(w, em, a) : Menu(a);

        internal static string Menu(string[] a)
        {
            if (a.Length == 0) return null;
            switch (a[0])
            {
                case "rstop":
                {
                    string op = a.Length > 1 ? a[1] : "state";
                    if (op == "ask") return Ok(new JObject { ["press"] = CoopMenu.Press(Txt.StopHosting.De) });
                    if (op == "ok") return Ok(new JObject { ["press"] = CoopMenu.Press(Txt.StopHostingConfirm.De) });
                    if (op == "again") return Ok(new JObject { ["press"] = CoopMenu.Press(Txt.HostAgain.De) });
                    if (op == "api") return Ok(new JObject { ["r"] = Peer.StopHosting() });
                    if (op == "sendhold")
                    {
                        // test fault: hold this side's TCP send thread for <ms> from now (a slow uplink), see Transport.SendLoop
                        int ms = a.Length > 2 ? int.Parse(a[2]) : 0;
                        Transport.TestHoldUntil = ms > 0 ? System.Environment.TickCount64 + ms : 0;
                        return Ok(new JObject { ["holdMs"] = ms });
                    }
                    bool pause = false;
                    try { pause = Il2CppSystems.GameStateSystems.GameState.UIState.mainMenuOpened; } catch (System.Exception) { }
                    // the game's own SAVE button in the pause menu (greyed while the game thinks a save runs)
                    string save = "?";
                    try
                    {
                        var mm = System.Linq.Enumerable.FirstOrDefault(UnityEngine.Resources.FindObjectsOfTypeAll<UI.MainMenuScripts.MainMenu>(), m => m != null && m.gameObject.scene.IsValid());
                        save = mm == null ? "no menu" : mm.saveButton == null ? "no button" : mm.saveButton.Interactable ? "on" : "off";
                    }
                    catch (System.Exception ex) { save = "err " + ex.GetType().Name; }
                    string inSave = "?";
                    try { inSave = Il2CppSystems.GameStateSystems.GameState.CommonState.inSaveProcess ? "yes" : "no"; } catch (System.Exception ex) { inSave = "err " + ex.GetType().Name; }
                    return Ok(new JObject
                    {
                        ["role"] = Plugin.Role.ToString(), ["connected"] = Plugin.Net != null && Plugin.Net.Connected, ["steam"] = Plugin.UseSteam,
                        ["stops"] = Peer.Stops, ["forced"] = Peer.StopsForced, ["stoppedHere"] = Peer.StoppedHere, ["stoppedGen"] = Peer.StoppedGen,
                        ["loadGen"] = ReplaySession.LoadGen, ["status"] = CoopMenu.Status, ["buttons"] = CoopMenu.Buttons(), ["pauseMenu"] = pause,
                        ["holding"] = Replay.Holding, ["savedSel"] = Replay.SavedSelection?.Count ?? -1, ["pending"] = Replay.Pending.Count,
                        ["ground"] = Replay.GroundOverride.HasValue, ["shift"] = Replay.ShiftOverride,
                        ["saveBtn"] = save, ["inSaveProcess"] = inSave, ["msgOn"] = Features.On("stophostmsg"), ["cleanOn"] = Features.On("stophostclean"),
                    });
                }
                case "rjoin":
                {
                    // after a mutation run the guest may still be a guest (its transport can even have reconnected
                    // to the new host listener without a join): end that session first, then join fresh
                    bool was = Plugin.Role == Role.Guest;
                    if (was) Plugin.StopCoop("test rejoin");
                    if (Plugin.Role != Role.Off) return Ok(new JObject { ["r"] = "role " + Plugin.Role });
                    CoopMenu.ResetGuestState();
                    Plugin.StartCoop(Role.Guest, 0, false);
                    return Ok(new JObject { ["r"] = "ok", ["role"] = Plugin.Role.ToString(), ["stoppedOld"] = was });
                }
            }
            return null;
        }
        // ---- save probe (0.4.6 ui: host SAVE greyed) ----
        internal static bool Watch = System.Environment.GetEnvironmentVariable("DINAO_COOP_SAVEWATCH") == "1"; // test runs: from the start
        internal static readonly System.Collections.Generic.List<string> WatchLog = new System.Collections.Generic.List<string>();
        private static Ecs.Query _qReq, _qStart, _qEnd;
        private static bool InSave() { try { return Il2CppSystems.GameStateSystems.GameState.CommonState.inSaveProcess; } catch (System.Exception) { return false; } }
        internal static void Counts(EntityManager em, out int req, out int start, out int end)
        {
            _qReq ??= new Ecs.Query(Ecs.RO<Components.RawComponents.SaveRequest>());
            _qStart ??= new Ecs.Query(Ecs.RO<Components.RawComponents.UIComponents.UIBridgeCommandSaveStarted>());
            _qEnd ??= new Ecs.Query(Ecs.RO<Components.RawComponents.UIComponents.UIBridgeCommandSaveEnded>());
            req = _qReq.Count(em); start = _qStart.Count(em); end = _qEnd.Count(em);
        }
        internal static void WatchNote(string s)
        {
            string line = $"f{UnityEngine.Time.frameCount} {s}";
            lock (WatchLog) { WatchLog.Add(line); if (WatchLog.Count > 60) WatchLog.RemoveAt(0); }
            Plugin.Write("savewatch: " + line);
        }

        [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.GameStateSystems.UIBridge), "OnUpdateSimulation")]
        private static class SaveWatchPatch
        {
            private static void Prefix(Il2CppSystems.GameStateSystems.UIBridge __instance, out string __state)
            {
                __state = null;
                if (!Watch) return;
                try
                {
                    Counts(__instance.EntityManager, out int r, out int st, out int en);
                    __state = $"req {r} start {st} end {en} in {(InSave() ? 1 : 0)}";
                    if (st + en == 0) __state = "-" + __state;
                }
                catch (System.Exception ex) { __state = "err " + ex.GetType().Name; }
            }
            private static void Postfix(string __state)
            {
                if (!Watch || __state == null) return;
                bool quiet = __state.StartsWith("-");
                string before = quiet ? __state.Substring(1) : __state;
                bool now = InSave();
                if (quiet && before.EndsWith("in " + (now ? 1 : 0))) return;
                WatchNote($"bridge {before} -> in {(now ? 1 : 0)}");
            }
        }

        private static string Save(World w, EntityManager em, string[] a)
        {
            string op = a.Length > 1 ? a[1] : "state";
            string name = a.Length > 2 ? a[2] : null;
            if (op == "watch")
            {
                Watch = name != "off";
                lock (WatchLog) WatchLog.Clear();
                return Ok(new JObject { ["watch"] = Watch });
            }
            if (op == "menu" || op == "quick")
            {
                if (op == "quick") name = "QuickSave";
                bool free = !new Ecs.Query(Ecs.RO<Components.RawComponents.SaveRequest>()).Any(em);
                string how;
                var panel = System.Linq.Enumerable.FirstOrDefault(UnityEngine.Resources.FindObjectsOfTypeAll<SavedGames>(), m => m != null && m.gameObject.scene.IsValid());
                if (op == "menu" && panel != null) { panel.SaveGame(name); how = "panel"; }
                else
                {
                    // the quicksave command makes exactly this request (SaveLoadSystem.ProcessQuickCommands)
                    var e = Ecs.Create(em, Ecs.RW<Components.RawComponents.SaveRequest>());
                    Ecs.Set(em, e, new Components.RawComponents.SaveRequest { SaveName = new Unity.Collections.FixedString128Bytes(name) });
                    how = "request";
                }
                if (Watch) WatchNote($"test save '{name}' via {how} (no request before: {free})");
                return Ok(new JObject { ["name"] = name, ["how"] = how, ["free"] = free });
            }
            if (op == "exists")
            {
                string p = System.IO.Path.Combine(Join.ProfileDir(), name ?? "");
                bool ex = System.IO.File.Exists(p);
                return Ok(new JObject { ["path"] = p, ["exists"] = ex, ["size"] = ex ? new System.IO.FileInfo(p).Length : -1,
                    ["mtime"] = ex ? System.IO.File.GetLastWriteTime(p).ToString("HH:mm:ss.fff") : "", ["now"] = System.DateTime.Now.ToString("HH:mm:ss.fff") });
            }
            if (op == "load")
            {
                var e = Ecs.Create(em, Ecs.RW<Components.RawComponents.LoadRequest>());
                Ecs.Set(em, e, new Components.RawComponents.LoadRequest { NameToLoad = new Unity.Collections.FixedString128Bytes(name), FromMenu = false });
                return Ok(new JObject { ["load"] = name });
            }
            // state
            var o = new JObject();
            o["inSaveProcess"] = InSave();
            try
            {
                var mm = System.Linq.Enumerable.FirstOrDefault(UnityEngine.Resources.FindObjectsOfTypeAll<UI.MainMenuScripts.MainMenu>(), m => m != null && m.gameObject.scene.IsValid());
                o["saveBtn"] = mm == null ? "no menu" : mm.saveButton == null ? "no button" : mm.saveButton.Interactable ? "on" : "off";
            }
            catch (System.Exception ex) { o["saveBtn"] = "err " + ex.GetType().Name; }
            try
            {
                var sys = w?.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.SaveLoadSystem>())?.TryCast<Il2CppSystems.SaveLoadSystem>();
                if (sys != null)
                {
                    var t = sys._processThread;
                    o["started"] = sys._saveStarted; o["finished"] = sys._saveFinished; o["loadStarted"] = sys._loadStarted; o["thread"] = t != null && t.IsAlive;
                }
            }
            catch (System.Exception ex) { o["sys"] = "err " + ex.GetType().Name; }
            try
            {
                Counts(em, out int r, out int st, out int en);
                o["requests"] = r; o["startEnt"] = st; o["endEnt"] = en;
                var names = new JArray();
                foreach (var e in _qReq.Entities(em)) names.Add(Ecs.Get<Components.RawComponents.SaveRequest>(em, e).SaveName.ToString());
                o["reqNames"] = names;
            }
            catch (System.Exception ex) { o["ents"] = "err " + ex.GetType().Name; }
            o["bridgeFixed"] = SaveBridge.Fixed; o["bridgeOn"] = Features.On("savebridge");
            o["role"] = Plugin.Role.ToString();
            o["watch"] = Watch;
            lock (WatchLog) o["log"] = new JArray(WatchLog.ToArray());
            return Ok(o);
        }
    }
}
