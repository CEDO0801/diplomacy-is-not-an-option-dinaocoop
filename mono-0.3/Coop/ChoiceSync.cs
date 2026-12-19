using System;
using System.Collections.Concurrent;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine.Events;

namespace DinaoCoop
{
    /// <summary>
    /// Campaign choices (inventory 2026-12-02). The host decides, the guest follows; owner decision 2026-12-03.
    /// 1. Branch panel (missions 1a, 1, 3, 3a, 5, 5a, 5b): a cutscene ends in ChangeMissionBranchPanel. "Stay" closes the
    ///    panel (Close), "other branch" (GoToOtherBranch) adds a campaign link and starts the other mission with
    ///    MainMenu.StartNewMissionFromGame; the guest follows that new game like any new game of the host.
    ///    The mission scripts also run on the guest, so the guest may see its own panel: its buttons do nothing (notice), and
    ///    when the host stays, the guest's panel closes (also when it opens only later in the same mission).
    /// 2. End of campaign (mission 10): EndCampaignChoiceWindow with two buttons (two endings). The guest's buttons are
    ///    disabled; the host's click is sent and the guest's window runs the same button.
    /// </summary>
    internal static class ChoiceSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static UI.ChangeMissionBranchPanel _panel;
        private static UI.EndCampaignChoiceWindow _end;
        private static string _pendingStay, _pendingEnd;
        private static string _endMission;
        private static int _logged;

        private static bool Host => Plugin.Role == Role.Host && Features.On("choices") && (Plugin.Net?.Connected ?? false);
        private static bool Guest => Plugin.Role == Role.Guest && Features.On("choices");

        private static string MissionId()
        {
            try { return Convert.ToString(Systems.GameStateSystems.GameState.Settings.missionConfiguration.missionId); }
            catch (Exception) { return ""; }
        }

        private static void Log(string s) { if (_logged++ < 30) Plugin.Write("choice: " + s); }

        private static void Send(string k)
        {
            Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "choice", ["k"] = k, ["m"] = MissionId() }));
            Log($"sent {k} (mission {MissionId()})");
        }

        private static void Notice()
        {
            try { AccessTools.Method(typeof(UI.New.UIViewManager), "ShowWarningMessage").Invoke(null, new object[] { "Der Host entscheidet", false, null }); }
            catch (Exception ex) { Log("notice: " + ex.Message); }
        }

        private static object Button(UI.EndCampaignChoiceWindow w, bool right) => Traverse.Create(w).Field(right ? "_rightButton" : "_leftButton").GetValue();
        private static UnityEvent OnClick(object button) => (UnityEvent)AccessTools.Property(button.GetType(), "onClick").GetValue(button);
        private static void SetInteractable(object button, bool on) => AccessTools.Property(button.GetType(), "interactable").SetValue(button, on);

        // ---- branch panel ----
        [HarmonyPatch(typeof(UI.ChangeMissionBranchPanel), "Show")]
        private static class PanelShow
        {
            private static void Postfix(UI.ChangeMissionBranchPanel __instance)
            {
                _panel = __instance;
                if (!Guest) return;
                Log("branch panel shown on the guest");
                if (_pendingStay == MissionId()) { _pendingStay = null; Close(__instance, "host had stayed before"); }
            }
        }

        [HarmonyPatch(typeof(UI.ChangeMissionBranchPanel), "Close")]
        private static class PanelClose
        {
            private static void Postfix(UI.ChangeMissionBranchPanel __instance)
            {
                if (_panel == __instance) _panel = null;
                if (Host) Send("stay");
            }
        }

        [HarmonyPatch(typeof(UI.ChangeMissionBranchPanel), "LeftButtonClick")]
        private static class PanelLeft { private static bool Prefix() { if (!Guest) return true; Notice(); Log("guest clicked stay: blocked"); return false; } }

        [HarmonyPatch(typeof(UI.ChangeMissionBranchPanel), "RightButtonCLick")]
        private static class PanelRight { private static bool Prefix() { if (!Guest) return true; Notice(); Log("guest clicked other branch: blocked"); return false; } }

        [HarmonyPatch(typeof(UI.ChangeMissionBranchPanel), "GoToOtherBranch")]
        private static class PanelOther
        {
            private static bool Prefix(UI.ChangeMissionBranchPanel __instance)
            {
                if (Guest) { Log("guest GoToOtherBranch: blocked, follows the host's new game"); return false; }
                if (Host)
                {
                    // the game adds _data.campaignTreeLinkId to the profile; the guest adds the same (feature "branchlink")
                    int link = 0;
                    try { link = Traverse.Create(__instance).Field("_data").Field("campaignTreeLinkId").GetValue<int>(); }
                    catch (Exception ex) { Log("link id: " + ex.Message); }
                    Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "choice", ["k"] = "other", ["m"] = MissionId(), ["l"] = link }));
                    Log($"sent other (mission {MissionId()}, link {link})");
                }
                return true;
            }
        }

        private static void Close(UI.ChangeMissionBranchPanel p, string why)
        {
            try { AccessTools.Method(typeof(UI.ChangeMissionBranchPanel), "Close").Invoke(p, null); Log("guest panel closed: " + why); }
            catch (Exception ex) { Log("guest close failed: " + (ex.InnerException ?? ex).Message); }
        }

        // ---- end of campaign ----
        [HarmonyPatch(typeof(UI.EndCampaignChoiceWindow), "ShowTwoButtons")]
        private static class EndShow
        {
            private static void Postfix(UI.EndCampaignChoiceWindow __instance)
            {
                _end = __instance; _endMission = MissionId();
                try
                {
                    if (Host)
                    {
                        OnClick(Button(__instance, false)).AddListener(() => { if (Host) Send("endL"); });
                        OnClick(Button(__instance, true)).AddListener(() => { if (Host) Send("endR"); });
                    }
                    else if (Guest)
                    {
                        SetInteractable(Button(__instance, false), false);
                        SetInteractable(Button(__instance, true), false);
                        Log("end choice shown on the guest, buttons off");
                        if (_pendingEnd != null && _pendingEnd.EndsWith("|" + _endMission)) { var k = _pendingEnd.Split('|')[0]; _pendingEnd = null; RunEnd(k); }
                    }
                }
                catch (Exception ex) { Log("end show: " + ex.Message); }
            }
        }

        private static void RunEnd(string k)
        {
            try { OnClick(Button(_end, k == "endR")).Invoke(); Log("guest ran the host's end choice " + k); _end = null; }
            catch (Exception ex) { Log("guest end choice failed: " + (ex.InnerException ?? ex).Message); }
        }

        /// <summary>Guest, main thread.</summary>
        public static void GuestTick()
        {
            while (Incoming.TryDequeue(out var m))
            {
                string k = (string)m["k"], mid = m["m"]?.ToString();
                Log($"from the host: {k} (mission {mid}, here {MissionId()})");
                if (k == "stay")
                {
                    if (_panel != null) Close(_panel, "host stayed");
                    else _pendingStay = mid;
                }
                else if (k == "endL" || k == "endR")
                {
                    if (_end != null && _endMission == mid) RunEnd(k);
                    else _pendingEnd = k + "|" + mid;
                }
                else if (k == "other" && Features.On("branchlink"))
                {
                    // the host's new game brings the guest along; the branch link goes into the guest's profile too,
                    // so the guest's own campaign tree shows the same path (0.3.0 known issue)
                    int link = m["l"]?.Value<int>() ?? 0;
                    try
                    {
                        UI.Profiles.CurrentProfileData.CurrentCampaignProfile.AddLink(link); // ignores 0, -1 and doubles
                        UI.Profiles.SaveProfileToJson();
                        Log($"guest profile: link {link} added");
                    }
                    catch (Exception ex) { Log("guest link: " + ex.Message); }
                }
            }
        }
    }
}
