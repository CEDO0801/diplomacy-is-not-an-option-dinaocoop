using System;
using System.Collections.Concurrent;
using HarmonyLib;
using Newtonsoft.Json.Linq;

namespace DinaoCoop
{
    /// <summary>
    /// Cutscene skip: only the host may skip (owner decision 2026-12-06). The mission scripts run on both sides, so both
    /// play the same cutscene. The game's only skip path is holding the skip key: CutScene.OnUiUpdate -> CutScene.Skip
    /// (static; UIViewManager.SkipCutScene is empty). Guest: Skip is blocked with a notice. Host: a real skip is sent and
    /// the guest skips too; when the guest's cutscene starts only a little later, the skip waits up to 20 s for it.
    /// </summary>
    internal static class CutSkipSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static bool _fromHost;
        private static string _pending;
        private static float _pendingUntil, _noticeAt;
        private static int _logged;

        private static bool Host => Plugin.Role == Role.Host && Features.On("cutskip") && (Plugin.Net?.Connected ?? false);
        private static bool Guest => Plugin.Role == Role.Guest && Features.On("cutskip");
        private static void Log(string s) { if (_logged++ < 30) Plugin.Write("cutskip: " + s); }

        private static bool InPlay() => (bool)AccessTools.Property(typeof(CutScene), "InPlay").GetValue(null);
        private static bool Blocked() => (bool)AccessTools.Property(typeof(CutScene), "SkipBlocked").GetValue(null);

        private static string MissionId()
        {
            try { return Convert.ToString(Systems.GameStateSystems.GameState.Settings.missionConfiguration.missionId); }
            catch (Exception) { return ""; }
        }

        [HarmonyPatch(typeof(CutScene), "Skip")]
        private static class SkipPatch
        {
            private static bool Prefix(out bool __state)
            {
                __state = false;
                if (Guest && !_fromHost)
                {
                    // the key is still held: OnUiUpdate calls Skip every frame while the hold timer is full
                    try { var inst = AccessTools.Field(typeof(CutScene), "_instance").GetValue(null); if (inst != null) Traverse.Create(inst).Field("_holdTimer").SetValue(0f); }
                    catch (Exception) { }
                    float now = UnityEngine.Time.realtimeSinceStartup;
                    if (now > _noticeAt)
                    {
                        _noticeAt = now + 3f;
                        Notice("Nur der Host kann überspringen");
                        Log("guest skip blocked");
                    }
                    return false;
                }
                try { __state = Host && InPlay() && !Blocked(); } catch (Exception) { }
                return true;
            }

            // only a skip that went through is sent: the game's Skip throws for stayOnEnd cutscenes without a video
            // clip (the branch cutscenes, 2026-12-06 probe), and the postfix does not run then
            private static void Postfix(bool __state)
            {
                if (!__state) return;
                try { Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "cskip", ["m"] = MissionId() })); Log($"host skipped, sent (mission {MissionId()})"); }
                catch (Exception ex) { Log("host send: " + ex.Message); }
            }
        }

        // ---- pause and speed (feature "cutpause", owner decision 2026-12-07: the host decides) ----
        // Host: sends {paused, fast} on every change and every 0.5 s while its cutscene plays. Guest: its own pause key and
        // speed toggle are blocked (notice); while its cutscene plays it follows the host's last state (at most 3 s old).
        public static readonly ConcurrentQueue<JObject> States = new ConcurrentQueue<JObject>();
        private static bool _hostPaused, _hostFast;
        private static int _sends; private static bool _lastP, _lastF;
        private static int _undoSpeed; // guest: 0 none, 1 = set the toggle back to off, 2 = back to on
        private static float _stateAt = -100f, _sentAt;
        private static bool HostP => Host && Features.On("cutpause");
        private static bool GuestP => Guest && Features.On("cutpause");
        private static object Inst() => AccessTools.Field(typeof(CutScene), "_instance").GetValue(null);
        private static UnityEngine.UI.Toggle SpeedToggle(object inst) => (UnityEngine.UI.Toggle)AccessTools.Field(typeof(CutScene), "speedToggle").GetValue(inst);
        private static bool Paused(object inst) => (bool)AccessTools.Field(typeof(CutScene), "_isPaused").GetValue(inst);

        // the game's warning box; it throws while the cutscene plays in the main menu (playtest 0.3.1 guest log), then
        // the co-op menu shows the text
        private static void Notice(string text)
        {
            // playtest 0.3.7 #5: in the first start cutscene (played in the guest's menu) the game's box showed nothing
            // and did not throw either. In the menu the co-op overlay always shows it now (drawn over the cutscene).
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "MainMenu") { CoopMenu.Notice(text); Log("notice via overlay (menu)"); return; }
            try { AccessTools.Method(typeof(UI.New.UIViewManager), "ShowWarningMessage").Invoke(null, new object[] { text, false, null }); }
            catch (Exception ex) { CoopMenu.Notice(text); Log("notice via menu (" + ex.GetBaseException().GetType().Name + ")"); }
        }

        private static void Blocked(string what)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now <= _noticeAt) return;
            _noticeAt = now + 3f;
            Notice("Nur der Host kann " + what);
            Log("guest " + what + " blocked");
        }

        private static void SendState(object inst)
        {
            try
            {
                var t = SpeedToggle(inst);
                bool p = Paused(inst), f = t != null && t.isOn;
                Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "cstate", ["p"] = p, ["f"] = f }));
                if (_sends++ < 3 || p != _lastP || f != _lastF) Log($"host state sent: paused {p}, fast {f}");
                _lastP = p; _lastF = f;
                _sentAt = UnityEngine.Time.realtimeSinceStartup;
            }
            catch (Exception ex) { Log("state send: " + ex.Message); }
        }

        [HarmonyPatch(typeof(CutScene), "TogglePause")]
        private static class PausePatch
        {
            private static bool Prefix()
            {
                if (GuestP && !_fromHost) { Blocked("pausieren"); return false; }
                return true;
            }
            private static void Postfix(CutScene __instance) { if (HostP) SendState(__instance); }
        }

        [HarmonyPatch(typeof(CutScene), "OnSpeedChangeCallback")]
        private static class SpeedPatch
        {
            private static bool Prefix(CutScene __instance, bool isOn)
            {
                if (GuestP && !_fromHost)
                {
                    _undoSpeed = isOn ? 1 : 2; // undo the click next frame (TickPatch): setting it inside the toggle's own callback did not stick
                    Blocked("das Tempo ändern"); return false;
                }
                return true;
            }
            private static void Postfix(CutScene __instance) { if (HostP) SendState(__instance); }
        }

        [HarmonyPatch(typeof(CutScene), "OnUiUpdate")]
        private static class TickPatch
        {
            private static void Postfix(CutScene __instance)
            {
                if (_undoSpeed != 0)
                {
                    try { SpeedToggle(__instance)?.SetIsOnWithoutNotify(_undoSpeed == 2); } catch (Exception) { }
                    _undoSpeed = 0;
                }
                try { if (HostP && InPlay() && UnityEngine.Time.realtimeSinceStartup - _sentAt > 0.5f) SendState(__instance); }
                catch (Exception) { }
            }
        }

        private static void FollowState()
        {
            while (States.TryDequeue(out var m))
            {
                bool p = (bool)m["p"], f = (bool)m["f"];
                if (p != _hostPaused || f != _hostFast || _stateAt < 0f) Log($"host state: paused {p}, fast {f}");
                _hostPaused = p; _hostFast = f; _stateAt = UnityEngine.Time.realtimeSinceStartup;
            }
            if (!GuestP || UnityEngine.Time.realtimeSinceStartup - _stateAt > 3f || !InPlay()) return;
            var inst = Inst();
            if (inst == null) return;
            _fromHost = true;
            try
            {
                if (Paused(inst) != _hostPaused) { AccessTools.Method(typeof(CutScene), "TogglePause").Invoke(inst, null); Log("guest follows the host: " + (_hostPaused ? "pause" : "play")); }
                var t = SpeedToggle(inst);
                if (t != null && t.isOn != _hostFast) { t.isOn = _hostFast; Log("guest follows the host: speed " + (_hostFast ? "x1.5" : "x1")); }
            }
            catch (Exception ex) { Log("follow: " + (ex.InnerException ?? ex).Message); }
            finally { _fromHost = false; }
        }

        private static void SkipNow(string why)
        {
            _fromHost = true;
            try { AccessTools.Method(typeof(CutScene), "Skip").Invoke(null, null); Log("guest skipped: " + why); }
            catch (Exception ex) { Log("guest skip failed: " + (ex.InnerException ?? ex).Message); }
            finally { _fromHost = false; }
        }

        /// <summary>Guest, main thread.</summary>
        public static void GuestTick(bool menu = false)
        {
            FollowState();
            while (Incoming.TryDequeue(out var m))
            {
                string mid = m["m"]?.ToString();
                if (InPlay()) SkipNow("host skipped");
                else { _pending = mid; _pendingUntil = UnityEngine.Time.realtimeSinceStartup + 20f; Log($"host skipped, no cutscene here yet (mission {mid})"); }
            }
            if (_pending != null)
            {
                if (UnityEngine.Time.realtimeSinceStartup > _pendingUntil || !menu && _pending != MissionId()) { _pending = null; return; }
                if (InPlay()) { _pending = null; SkipNow("host had skipped before"); }
            }
        }
    }
}
