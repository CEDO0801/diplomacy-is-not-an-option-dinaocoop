using System;
using System.Collections.Concurrent;
using HarmonyLib;
using DinaoCoop.Json;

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

        // 0.4.0: the interop exposes CutScene's private members as properties: read directly (AccessTools.Field finds nothing)
        private static bool InPlay() => CutScene.InPlay;
        private static bool Blocked() => CutScene.SkipBlocked;

        private static string MissionId()
        {
            try { return Convert.ToString(Il2CppSystems.GameStateSystems.GameState.Settings.missionConfiguration.missionId); }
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
                    try { var inst = CutScene._instance; if (inst != null) inst._holdTimer = 0f; }
                    catch (Exception) { }
                    float now = UnityEngine.Time.realtimeSinceStartup;
                    if (now > _noticeAt)
                    {
                        _noticeAt = now + 3f;
                        Notice(Txt.OnlyHostSkip.S);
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
                SendHostSkip("call");
            }
        }

        // 0.4.5 (f045 pair run 2026-12-20): the host's Escape hold reaches Skip inside OnUiUpdate without SkipPatch (same
        // IL2CPP bypass as the guest's, CutScene.cs: if (_holdTimer > _skipHoldTime) Skip()). The guest, now locked, then
        // stayed in the cutscene. TickPatch sees the hold on the host and sends the skip here.
        private static float _skipSentAt = -100f;
        private static void SendHostSkip(string how)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now - _skipSentAt < 2f) return;
            _skipSentAt = now;
            try { Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "cskip", ["m"] = MissionId() })); Log($"host skipped ({how}), sent (mission {MissionId()})"); }
            catch (Exception ex) { Log("host send: " + ex.Message); }
        }

        // ---- pause and speed (feature "cutpause", owner decision 2026-12-07: the host decides; 2026-12-18: both pause) ----
        // Host: sends {paused, fast} on every change and every 0.5 s while its cutscene plays. Guest: its pause key sends a
        // wish to the host (z15h), its speed toggle is blocked (notice); while its cutscene plays it follows the host's last
        // state (at most 3 s old).
        public static readonly ConcurrentQueue<JObject> States = new ConcurrentQueue<JObject>();
        private static bool _hostPaused, _hostFast;
        private static bool _seenHostFast; // guest: the host's speed at the last follow step (a toggle change without a host change was the guest's)
        private static bool _followed;     // guest: a follow step already ran in this cutscene (its first step only syncs, no notice)
        private static int _sends; private static bool _lastP, _lastF;
        private static int _undoSpeed; // guest: 0 none, 1 = set the toggle back to off, 2 = back to on
        private static float _stateAt = -100f, _sentAt;
        private static bool HostP => Host && Features.On("cutpause");
        private static bool GuestP => Guest && Features.On("cutpause");
        private static CutScene Inst() => CutScene._instance;
        private static UnityEngine.UI.Toggle SpeedToggle(CutScene inst) => inst?.speedToggle;
        private static bool Paused(CutScene inst) => inst._isPaused;

        // the game's warning box; it throws while the cutscene plays in the main menu (playtest 0.3.1 guest log), then
        // the co-op menu shows the text
        internal static void Notice(string text)
        {
            // playtest 0.3.7 #5: in the first start cutscene (played in the guest's menu) the game's box showed nothing
            // and did not throw either. In the menu the co-op overlay always shows it now (drawn over the cutscene).
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "MainMenu") { CoopMenu.Notice(text); Log("notice via overlay (menu)"); return; }
            // 0.4.0: third parameter Il2CppSystem.Nullable<float>, a reflection null is not one: called directly
            if (TryWarn(text, out var err)) { _retryText = null; return; }
            // z15f (zs53): right after the join (26 frames after "guest ready") the game's warning box threw an
            // Il2CppException; later it works. Keep the text and retry from GuestTick for up to 2 s, then the overlay.
            _retryText = text; _retryUntil = UnityEngine.Time.realtimeSinceStartup + 2f; _retryErr = err;
            Log("notice delayed: the game's warning box is not ready yet, retrying");
        }

        private static string _retryText, _retryErr;
        private static float _retryUntil, _retryNext;

        private static bool TryWarn(string text, out string err)
        {
            err = null;
            try { UI.New.UIViewManager.ShowWarningMessage(text, false, new Il2CppSystem.Nullable<float>()); return true; }
            catch (Exception ex)
            {
                var b = ex.GetBaseException(); string m = (b.Message ?? "").Replace("\n", " | ");
                err = b.GetType().Name + ": " + m.Substring(0, Math.Min(300, m.Length));
                return false;
            }
        }

        // guest, every frame (GuestTick): a delayed notice from Notice()
        private static void RetryNotice()
        {
            if (_retryText == null) return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < _retryNext) return;
            _retryNext = now + 0.25f;
            if (TryWarn(_retryText, out var err)) { Log("notice shown after a retry (warning box)"); _retryText = null; return; }
            _retryErr = err;
            if (now < _retryUntil) return;
            CoopMenu.Notice(_retryText); Log("notice via overlay after retries (" + _retryErr + ")");
            _retryText = null;
        }

        private static void Blocked(L what, string logTag)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now <= _noticeAt) return;
            _noticeAt = now + 3f;
            Notice(what.S);
            Log("guest " + logTag + " blocked"); // log text as in 0.4.3
        }

        private static void SendState(CutScene inst)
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
            // z15h (owner 2026-12-18, replaces the decision of 2026-12-07 for pause only): the guest may pause too. Its
            // key does not pause locally: it sends the wish to the host, the host pauses or resumes, and both follow the
            // host's state (cstate). Speed and skip stay host-only.
            private static bool Prefix(CutScene __instance)
            {
                if (GuestP && !_fromHost) { GuestWish(__instance); return false; }
                return true;
            }
            private static void Postfix(CutScene __instance) { if (HostP) SendState(__instance); }
        }

        private static float _wishAt = -100f;
        private static void GuestWish(CutScene inst)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now - _wishAt < 0.3f) return; // one key press, not every frame
            _wishAt = now;
            try
            {
                bool want = !(inst != null && Paused(inst));
                Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "cpause", ["p"] = want }));
                Log("guest pause wish sent: " + (want ? "pause" : "play"));
            }
            catch (Exception ex) { Log("guest pause wish: " + ex.Message); }
        }

        // host: the guest's pause wishes (network thread in, main thread out); older than 3 s = dropped
        private static readonly ConcurrentQueue<(bool want, int at)> _wishes = new ConcurrentQueue<(bool, int)>();
        public static void PauseWish(JObject m) { try { _wishes.Enqueue(((bool)m["p"], Environment.TickCount)); } catch (Exception) { } }

        private static void HostWishes(CutScene inst)
        {
            while (_wishes.TryDequeue(out var w))
            {
                if (!HostP || unchecked(Environment.TickCount - w.at) > 3000 || !InPlay() || inst._playableDirector == null)
                { Log("guest pause wish dropped (no cutscene or too old)"); continue; }
                try
                {
                    if (Paused(inst) != w.want) inst.TogglePause(); // its postfix sends the state
                    if (Paused(inst) != w.want && SetPaused(inst, w.want)) Log("host pause set directly");
                    SendState(inst);
                    Log("guest pause wish applied on the host: " + (w.want ? "pause" : "play") + ", host paused " + Paused(inst));
                }
                catch (Exception ex) { Log("guest pause wish on the host: " + (ex.InnerException ?? ex).Message); }
            }
        }

        [HarmonyPatch(typeof(CutScene), "OnSpeedChangeCallback")]
        private static class SpeedPatch
        {
            private static bool Prefix(CutScene __instance, bool isOn)
            {
                if (GuestP && !_fromHost)
                {
                    _undoSpeed = isOn ? 1 : 2; // undo the click next frame (TickPatch): setting it inside the toggle's own callback did not stick
                    Blocked(Txt.OnlyHostSpeed, "das Tempo ändern"); return false;
                }
                return true;
            }
            private static void Postfix(CutScene __instance) { if (HostP) SendState(__instance); }
        }

        [HarmonyPatch(typeof(CutScene), "OnUiUpdate")]
        private static class TickPatch
        {
            private static bool _deadLogged;
            // z14w (ANALYSE-series87 #5): after the guest played the host's start cutscene (CampaignFlow.Finish unloads the
            // cutscene scene) the CutScene UI kept getting OnUiUpdate with a destroyed director: about 3000
            // NullReferenceExceptions in PlayableDirector.get_time per run. Without a live director the original can do nothing
            // but throw, so it is skipped (Unity null check: a destroyed director compares equal to null).
            private static bool Prefix(CutScene __instance, out int __state)
            {
                __state = -1;
                try
                {
                    if (__instance._playableDirector != null)
                    {
                        if (Guest) { GuestLock(__instance); __state = Paused(__instance) ? 1 : 0; }
                        else if (Host && Features.On("hostkeyskip") && InPlay() && !Blocked() && DNO.Input.PlayerDevices.GetKey(UnityEngine.KeyCode.Escape)
                            && __instance._holdTimer + UnityEngine.Time.unscaledDeltaTime > __instance._skipHoldTime) __state = 2; // Skip() runs in this call
                        return true;
                    }
                    if (!_deadLogged) { _deadLogged = true; Log("cutscene update skipped: director gone (scene unloaded)"); }
                    return false;
                }
                catch (Exception) { return true; }
            }

            private static void Postfix(CutScene __instance, int __state)
            {
                if (__state == 2) SendHostSkip("key");
                else if (__state >= 0) GuestPauseKey(__instance, __state == 1);
                if (_undoSpeed != 0)
                {
                    try { SpeedToggle(__instance)?.SetIsOnWithoutNotify(_undoSpeed == 2); } catch (Exception) { }
                    _undoSpeed = 0;
                }
                if (!_wishes.IsEmpty) HostWishes(__instance);
                try { if (HostP && InPlay() && UnityEngine.Time.realtimeSinceStartup - _sentAt > 0.5f) SendState(__instance); }
                catch (Exception) { }
            }
        }

        // #99 (0.4.1): in 6.7 the guest's TogglePause chose the resume branch (its director was not "Playing" when the host's
        // pause arrived), so _isPaused stayed false and the guest retried every frame (fcamp6). The guest now sets the state
        // directly, the same steps as the game's pause branch: speed 0 (video and cutscene audio), director paused, flag set.
        // Play: director resumed, flag cleared, speed back to x1 or x1.5 (UpdateCurrentSpeed keeps it there afterwards).
        // 0.4.1 z14 (REVIEW-041 #6): the state counts as followed only when the director step worked (no director or an
        // exception: _isPaused unchanged, FollowState retries, at most every 0.5 s); the pause button text follows like
        // in CutScene.TogglePause (UI string cutscene_space_button_continue / _pause).
        private static float _setRetryAt;
        private static bool SetPaused(CutScene inst, bool paused)
        {
            if (UnityEngine.Time.realtimeSinceStartup < _setRetryAt) return false;
            var pd = inst._playableDirector;
            bool ok = pd != null;
            if (!ok) Log("cutscene state: no director yet");
            else if (paused)
            {
                try { inst.SetSpeed(0f); } catch (Exception ex) { Log("pause speed: " + ex.Message); }
                try { pd.Pause(); } catch (Exception ex) { ok = false; Log("pause director: " + ex.Message); }
            }
            else
            {
                try { pd.Resume(); } catch (Exception ex) { ok = false; Log("resume director: " + ex.Message); }
                if (ok) try { inst.SetSpeed(inst._isIncreaseSpeed ? 1.5f : 1f); } catch (Exception ex) { Log("resume speed: " + ex.Message); }
            }
            if (!ok) { _setRetryAt = UnityEngine.Time.realtimeSinceStartup + 0.5f; return false; }
            inst._isPaused = paused;
            try
            {
                var t = inst._pauseText;
                if (t != null) t.text = PauseText(paused);
            }
            catch (Exception ex) { Log("pause text: " + ex.Message); }
            return true;
        }

        /// <summary>0.4.4: the game reads these keys from its cut-scene table (CutScene.cs uses GetCutScenesString);
        /// the UI table has no such key (0.4.3 showed "!!!KEY NOT FOUND!!!"). If the game text is missing: the mod's own.</summary>
        private static string PauseText(bool paused)
        {
            string s = null;
            try { s = UI.LocalizationStrings.GetCutScenesString(paused ? "cutscene_space_button_continue" : "cutscene_space_button_pause"); }
            catch (Exception ex) { Log("pause text: " + ex.Message); }
            if (string.IsNullOrWhiteSpace(s) || s.Contains("NOT FOUND")) s = (paused ? Txt.CutContinue : Txt.CutPause).S;
            return s;
        }

        private static void FollowState()
        {
            while (States.TryDequeue(out var m))
            {
                bool p = (bool)m["p"], f = (bool)m["f"];
                if (p != _hostPaused || f != _hostFast || _stateAt < 0f) Log($"host state: paused {p}, fast {f}");
                _hostPaused = p; _hostFast = f; _stateAt = UnityEngine.Time.realtimeSinceStartup;
            }
            if (!InPlay()) _followed = false;
            if (!GuestP || UnityEngine.Time.realtimeSinceStartup - _stateAt > 3f || !InPlay()) return;
            var inst = Inst();
            if (inst == null) return;
            _fromHost = true;
            try
            {
                if (Paused(inst) != _hostPaused && SetPaused(inst, _hostPaused)) Log("guest follows the host: " + (_hostPaused ? "pause" : "play"));
                var t = SpeedToggle(inst);
                if (t != null && t.isOn != _hostFast)
                {
                    // 0.4.1 #31 (fcamp10): in 6.7 the guest's toggle click reached the toggle but not the SpeedPatch prefix
                    // (the guest's toggle flipped, only this follow step set it back, no notice). A change while the host's
                    // speed stayed the same is the guest's own: set it back and show the notice here.
                    bool guestOwn = _followed && _hostFast == _seenHostFast;
                    t.isOn = _hostFast; Log("guest follows the host: speed " + (_hostFast ? "x1.5" : "x1") + (guestOwn ? " (guest click undone)" : ""));
                    if (guestOwn) Blocked(Txt.OnlyHostSpeed, "das Tempo ändern");
                }
                _seenHostFast = _hostFast; _followed = true;
            }
            catch (Exception ex) { Log("follow: " + (ex.InnerException ?? ex).Message); }
            finally { _fromHost = false; }
        }

        // ---- 0.4.5 B2/B5 (owner playtest 0.4.3): the game's own keys reach Skip/TogglePause inside OnUiUpdate without
        // passing SkipPatch/PausePatch (IL2CPP, the calls do not go through the patched entry). The guest skipped the
        // start cutscene and the outro by holding Escape and paused locally with Space. Now, from OnUiUpdate (which is
        // reached, UIUpdater calls it):
        // - skip: the cutscene's own "not skippable" flag (CutScene._data.skipBlocked, a copy per shown cutscene) is set on
        //   the guest. The game then ignores the Escape hold and Skip() itself does nothing. The host's skip lifts it again.
        // - pause: a local toggle by the game's Space key is undone in the same frame and sent to the host as a wish.
        private static bool _lockSet;
        private static int _lockLogs;
        private static void GuestLock(CutScene inst)
        {
            if (!Features.On("skiplock")) return;
            var d = CutScene._data;
            if (!d.skipBlocked)
            {
                d.skipBlocked = true; CutScene._data = d; _lockSet = true;
                try { if (inst._skipButton != null) inst._skipButton.interactable = false; } catch (Exception) { }
                if (_lockLogs++ < 20) Log("guest skip lock set");
            }
            bool esc = false;
            try { esc = DNO.Input.PlayerDevices.GetKey(UnityEngine.KeyCode.Escape); } catch (Exception) { }
            if (!esc) return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now <= _noticeAt) return;
            _noticeAt = now + 3f;
            Notice(Txt.OnlyHostSkip.S);
            Log("guest skip blocked (key)");
        }

        private static void GuestPauseKey(CutScene inst, bool before)
        {
            if (!GuestP || _fromHost || !Features.On("skiplock")) return;
            try
            {
                if (Paused(inst) == before) return;
                _fromHost = true;
                try { SetPaused(inst, before); } finally { _fromHost = false; }
                Log("guest pause key: local toggle undone");
                GuestWish(inst);
            }
            catch (Exception ex) { Log("guest pause key: " + (ex.InnerException ?? ex).Message); }
        }

        private static void Unlock()
        {
            if (!_lockSet) return;
            _lockSet = false;
            try { var d = CutScene._data; d.skipBlocked = false; CutScene._data = d; } catch (Exception ex) { Log("unlock: " + ex.Message); }
        }

        private static void SkipNow(string why)
        {
            _fromHost = true;
            Unlock();
            try { CutScene.Skip(); Log("guest skipped: " + why); }
            catch (Exception ex) { Log("guest skip failed: " + (ex.InnerException ?? ex).Message); }
            finally { _fromHost = false; }
        }

        /// <summary>Guest, main thread.</summary>
        public static void GuestTick(bool menu = false)
        {
            FollowState();
            RetryNotice();
            if (_lockSet && !InPlay()) _lockSet = false; // the next cutscene brings its own flag
            // z14w (ANALYSE-canvasgroup): no skip before the mod's ShowWithContent (InPlay is true already while it loads)
            bool starting = CampaignFlow.StartNotShown;
            while (Incoming.TryDequeue(out var m))
            {
                string mid = m["m"]?.ToString();
                if (InPlay() && !starting) SkipNow("host skipped");
                else { _pending = mid; _pendingUntil = UnityEngine.Time.realtimeSinceStartup + 20f; Log($"host skipped, no cutscene here yet (mission {mid})"); }
            }
            if (_pending != null)
            {
                // kept while the start job is not shown yet, even if the 20 s run out while it loads
                if (starting) { _pendingUntil = Math.Max(_pendingUntil, UnityEngine.Time.realtimeSinceStartup + 1f); return; }
                if (UnityEngine.Time.realtimeSinceStartup > _pendingUntil || !menu && _pending != MissionId()) { _pending = null; return; }
                if (InPlay()) { _pending = null; SkipNow("host had skipped before"); }
            }
        }
    }
}
