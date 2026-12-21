// 0.4.6 (worker "ctrl", playtest 2026-12-21, item 2): the host's UI must never react to the guest's commands.
//
// The host replays a guest command with the guest's selection swapped in (Replay.Select). The game's
// GameStateUpdateHandler (initialization group) computed the selected state from it and the UI consumers
// (UIUpdateHandler: ButtonsGrid, selection panel, ...) showed the guest's units for a moment; ButtonsGrid also set
// GameState.UIState.currentBuildingCategoryIndex = -1 on the Selection flag or with any selection, which threw the
// host out of an open building category. Build replays put the host into construction mode for a moment, and
// UIBridge.ProcessControlTips showed the construction / unit control tips.
//
// a) Plain unit commands (the selection is kept one frame for UnitCommandSystem): the host's own selection is put back
//    around GameStateUpdateHandler, so the game state never sees the guest's units.
// b) Held commands (training, buildings, disband: the game NEEDS the guest's selection in its state) and build
//    replays: the UI consumers do not run; their flags wait. The selection flags are hidden from the simulation readers
//    (UIBridge overlay, rally flags). After the replay the state is recomputed from the host's selection WITHOUT a
//    Selection task (Replay.Restore), then the waiting flags (minus Selection) go to the consumers.
// c) The control tips panel keeps what it shows while a replay runs.
using System;
using System.Collections.Generic;
using HarmonyLib;
using Unity.Entities;
using GS = Il2CppSystems.GameStateSystems.GameState;
using Flag = Il2CppSystems.GameStateSystems.GameStateUpdateFlag;

namespace DinaoCoop
{
    internal static class HostUiShield
    {
        public static bool On => Plugin.Role == Role.Host && Features.On("uishield");
        public static bool TipsOn => Plugin.Role == Role.Host && Features.On("tipshield");

        // test counters (TestApi046 "uiwatch")
        public static int SwapArounds, Shielded, Unshields, Forced;
        public static int GuestUiRuns;      // UI consumers ran while the game state came from the guest's selection
        public static int CategoryKicks;    // an open building category was closed by a UI run during/after a replay
        public static int TipsBlocked, TipsLeaks;
        public static int LastShieldFrame = -1;

        private const long SelFlags = (long)(Flag.Selection | Flag.Overlay | Flag.SelectedData);
        private const long StateFlags = (long)(Flag.Units | Flag.Buildings | Flag.Selection | Flag.Health | Flag.Progress | Flag.Other | Flag.LinkFlag);

        private static long _acc;
        private static bool _shielding, _stateFromGuest, _dropSelFromSim;
        private static int _until = -1, _since = -1, _tipsUntil = -1, _replayUntil = -1;
        private static List<Entity> _guest;

        private static bool Swapped => Replay.SavedSelection != null;
        private static int Frame => UnityEngine.Time.frameCount;

        /// <summary>Frames where a guest command or building is being replayed (+ a short tail).</summary>
        private static bool ReplayWindow()
        {
            bool now = Swapped || Replay.Held != null || HostInitCommandSystem.ReplayActive || HostInitCommandSystem.ClickActive;
            if (now) _replayUntil = Frame + 3;
            return now || Frame <= _replayUntil;
        }

        internal static void ResetForWorld()
        {
            _acc = 0; _shielding = false; _stateFromGuest = false; _dropSelFromSim = false; _guest = null;
            _until = _since = _tipsUntil = _replayUntil = -1;
        }

        // ---- a) GameStateUpdateHandler: the host's own selection around it during a plain swap

        [HarmonyPatch(typeof(Il2CppSystems.GameStateSystems.GameStateUpdateHandler), "OnUpdateSimulation")]
        internal static class HandlerPatch
        {
            private static void Prefix(Il2CppSystems.GameStateSystems.GameStateUpdateHandler __instance)
            {
                try
                {
                    _guest = null;
                    if (!On || !Swapped || Replay.Holding) return;
                    var em = __instance.World.EntityManager;
                    _guest = new List<Entity>(Commands.Selected.Entities(em));
                    foreach (var e in _guest) Ecs.Remove<Components.RawComponents.Selected>(em, e);
                    foreach (var e in Replay.SavedSelection) if (Safe.Alive(em, e)) Ecs.Add<Components.RawComponents.Selected>(em, e);
                    SwapArounds++;
                }
                catch (Exception ex) { Guard.Report("HostUiShield.HandlerPrefix", ex); }
            }

            private static Exception Finalizer(Il2CppSystems.GameStateSystems.GameStateUpdateHandler __instance, Exception __exception)
            {
                try
                {
                    if (Plugin.Role == Role.Host)
                    {
                        long f = (long)GS.UpdateFlag;
                        if ((f & StateFlags) != 0) _stateFromGuest = Swapped && _guest == null; // the selected state was computed now
                    }
                    if (_guest != null)
                    {
                        var em = __instance.World.EntityManager;
                        foreach (var e in Commands.Selected.Entities(em)) Ecs.Remove<Components.RawComponents.Selected>(em, e);
                        foreach (var e in _guest) if (Safe.Alive(em, e)) Ecs.Add<Components.RawComponents.Selected>(em, e);
                        _guest = null;
                    }
                }
                catch (Exception ex) { Guard.Report("HostUiShield.HandlerFinalizer", ex); }
                return __exception;
            }
        }

        // ---- b) UIUpdateHandler: consumers wait while a replay runs

        [HarmonyPatch(typeof(Il2CppSystems.GameStateSystems.UIUpdateHandler), "OnUpdateSimulation")]
        internal static class UiPatch
        {
            private static int _catBefore, _kickLogs, _releasedAt = -1;
            private static long _flagsBefore;
            private static bool _selBefore, _ran;

            private static bool Prefix(Il2CppSystems.GameStateSystems.UIUpdateHandler __instance)
            {
                try
                {
                    _catBefore = GS.UIState.currentBuildingCategoryIndex;
                    if (Plugin.Role != Role.Host) return true;
                    _flagsBefore = (long)GS.UpdateFlag; _selBefore = GS.SelectionCommonState.HasSelection; _ran = false;
                    bool window = ReplayWindow();
                    if (!On)
                    {
                        if ((long)GS.UpdateFlag != 0 && _stateFromGuest) GuestUiRuns++;
                        return true;
                    }
                    bool shieldNow = Swapped && Replay.Holding || _stateFromGuest || HostInitCommandSystem.ReplayActive || HostInitCommandSystem.ClickActive;
                    if (shieldNow) _until = Frame + 2;
                    if (shieldNow || Frame <= _until)
                    {
                        if (!_shielding) { _shielding = true; _since = Frame; _acc = 0; Snapshot(__instance.World.EntityManager); }
                        if (Frame - _since > 120) // never starve the UI: something is stuck
                        {
                            Forced++;
                            Plugin.Write("host UI shield: on for 120 frames, given up");
                            Release(__instance.World.EntityManager, force: true);
                            return true;
                        }
                        long f = (long)GS.UpdateFlag;
                        _acc |= f;
                        GS.UpdateFlag = (Flag)(f & ~SelFlags); // simulation readers (UIBridge, rally flags) do not see the guest's selection
                        Shielded++;
                        LastShieldFrame = Frame;
                        return false; // consumers wait
                    }
                    if (_shielding) Release(__instance.World.EntityManager, force: false);
                    else if (Frame <= _guardUntil && ((long)GS.UpdateFlag & (long)Flag.Selection) != 0 && !HostSelChanged(__instance.World.EntityManager))
                    {
                        // the game notices the swap back a frame or two later: same host selection, so no Selection for the UI
                        GS.UpdateFlag = (Flag)((long)GS.UpdateFlag & ~(long)Flag.Selection);
                        _dropSelFromSim = true;
                        GuardStrips++;
                    }
                    if ((long)GS.UpdateFlag != 0 && _stateFromGuest) GuestUiRuns++;
                    _ran = true;
                    return true;
                }
                catch (Exception ex) { Guard.Report("HostUiShield.UiPrefix", ex); return true; }
            }

            private static void Postfix()
            {
                try
                {
                    if (Plugin.Role != Role.Host) return;
                    int after = GS.UIState.currentBuildingCategoryIndex;
                    if (_catBefore >= 0 && after < 0 && Frame <= _replayUntil)
                    {
                        CategoryKicks++;
                        if (_kickLogs++ < 30)
                            Plugin.Write($"host UI: building category closed in a replay window (flags {(Flag)_flagsBefore} -> {GS.UpdateFlag}, selection {_selBefore}, " +
                                $"consumers ran {_ran}, released {_releasedAt == Frame}, swapped {Swapped}, held {Replay.Held != null}, fromGuest {_stateFromGuest}, " +
                                $"replay {HostInitCommandSystem.ReplayActive}, click {HostInitCommandSystem.ClickActive}, frame {Frame})");
                    }
                    if (_dropSelFromSim)
                    {
                        // consumers ran without Selection; the simulation readers (rally flags of the host's own trainers,
                        // overlay cells) still need it once to show the host's selection again
                        GS.UpdateFlag = (Flag)((long)GS.UpdateFlag | (long)Flag.Selection | (long)Flag.Overlay);
                        _dropSelFromSim = false;
                    }
                }
                catch (Exception ex) { Guard.Report("HostUiShield.UiPostfix", ex); }
            }

            // the host's own selection when the shield started: a real host click inside the window keeps its Selection flag
            private static readonly HashSet<Entity> _hostSel = new HashSet<Entity>();
            private static void Snapshot(EntityManager em)
            {
                _hostSel.Clear();
                if (Replay.SavedSelection != null) foreach (var e in Replay.SavedSelection) _hostSel.Add(e);
                else foreach (var e in Commands.Selected.Entities(em)) _hostSel.Add(e);
            }
            public static int HostClicksKept, GuardStrips;
            private static int _guardUntil = -1;

            private static bool HostSelChanged(EntityManager em)
            {
                if (Swapped) return false;
                var now = Commands.Selected.Entities(em);
                if (now.Length != _hostSel.Count) return true;
                foreach (var e in now) if (!_hostSel.Contains(e)) return true;
                return false;
            }

            private static void Release(EntityManager em, bool force)
            {
                long cur = (long)GS.UpdateFlag;
                // r2 kick: the release frame's own flags carried Selection (the game saw the swap back this frame)
                bool hadSel = ((_acc | cur) & (long)Flag.Selection) != 0;
                bool hostChanged = hadSel && HostSelChanged(em);
                if (hostChanged) HostClicksKept++;
                // the host's selection is the same as before the replay: no Selection flag (it closes an open category)
                long sel = hostChanged ? 0 : (long)Flag.Selection;
                GS.UpdateFlag = (Flag)(((cur | _acc) & ~sel) | (long)Flag.SelectedData);
                _dropSelFromSim = hadSel && !hostChanged;
                _shielding = false;
                _acc = 0;
                Unshields++;
                _releasedAt = Frame;
                _guardUntil = Frame + 10;
                if (force) _stateFromGuest = false;
            }
        }

        // ---- c) control tips: the panel keeps what it shows while a replay runs

        private static Utility.EnumsStorage.ControlTipsType _lastShown;

        [HarmonyPatch(typeof(UI.ControlTips.ControlTipsPanel), "ShowControlTips")]
        internal static class TipsPatch
        {
            private static bool Prefix(Utility.EnumsStorage.ControlTipsType controlTipsType)
            {
                try
                {
                    if (Plugin.Role != Role.Host) return true;
                    bool window = ReplayWindow();
                    if (window && controlTipsType != _lastShown)
                    {
                        if (TipsOn) { TipsBlocked++; return false; }
                        TipsLeaks++;
                    }
                    _lastShown = controlTipsType;
                    return true;
                }
                catch (Exception ex) { Guard.Report("HostUiShield.Tips", ex); return true; }
            }
        }

        /// <summary>Test line (TestApi046 "uiwatch").</summary>
        internal static string Stats() =>
            $"swaparounds={SwapArounds} shielded={Shielded} unshields={Unshields} forced={Forced} guestuiruns={GuestUiRuns} catkicks={CategoryKicks} " +
            $"hostclicks={UiPatch.HostClicksKept} guardstrips={UiPatch.GuardStrips} tipsblocked={TipsBlocked} tipsleaks={TipsLeaks} cat={GS.UIState.currentBuildingCategoryIndex} shielding={_shielding} fromguest={_stateFromGuest} on={Features.On("uishield")} tips={Features.On("tipshield")}";

        internal static void ResetCounters() { SwapArounds = Shielded = Unshields = Forced = GuestUiRuns = CategoryKicks = TipsBlocked = TipsLeaks = 0; UiPatch.GuardStrips = 0; }
    }
}
