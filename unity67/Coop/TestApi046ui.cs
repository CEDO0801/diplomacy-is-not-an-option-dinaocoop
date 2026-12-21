// 0.4.6 (worker "ui"): test commands for "stop hosting". Test copies only.
//   rstop ask|ok|again    press STOP HOSTING / REALLY STOP? / HOST AGAIN by label (the button must be on screen)
//   rstop state           role, connection, stop counters, the co-op menu's status and drawn markers, held guest input
//   rstop api             host: Peer.StopHosting() without the button (diagnosis only, the bot uses the buttons)
//   rstop sendhold <ms>  test fault: hold the TCP send thread (slow uplink) for the stophostclean mutation
//   rjoin tcp             guest after a stop: join the same host again over the test TCP transport
using DinaoCoop.Json;
using Unity.Entities;

namespace DinaoCoop
{
    internal static class TestApi046ui
    {
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }

        internal static string Handle(World w, EntityManager em, string[] a) => Menu(a);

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
    }
}
