using HarmonyLib;
using Il2CppSystems.GameStateSystems;

namespace DinaoCoop
{
    /// <summary>Host, playtest 0.3.1 #28: a guest command on a selected building borrows the host's selection for a few
    /// frames and asks the game to recompute the selection state (training, upgrade and auto repair read it). The host's
    /// info panel and button grid consumed that state and flashed the guest's building open. While the selection is
    /// borrowed, and for a few frames after it is given back (the game recomputes the host's own state a frame later),
    /// the UI consumers wait; the update flags they missed are handed to them afterwards. Feature "uiquiet".</summary>
    [HarmonyPatch(typeof(UIUpdateHandler), "OnUpdateSimulation")]
    internal static class UiQuietPatch
    {
        private static GameStateUpdateFlag _missed;
        private static int _quiet, _leaks;

        private static bool Prefix(UIUpdateHandler __instance)
        {
            if (Plugin.Role != Role.Host) return true;
            bool on = Features.On("uiquiet");
            if (on && (Replay.Holding || Replay.Held != null)) _quiet = 3;
            if (on && _quiet > 0)
            {
                _quiet--;
                _missed |= GameState.UpdateFlag;
                return false;
            }
            if (_missed != GameStateUpdateFlag.None) { GameState.UpdateFlag |= _missed; _missed = GameStateUpdateFlag.None; }
            CountLeak(__instance.EntityManager);
            return true;
        }

        /// <summary>Test aid: the UI is about to show a selection although the host itself selected nothing, i.e. the
        /// guest's borrowed one.</summary>
        private static void CountLeak(Unity.Entities.EntityManager em)
        {
            if (GameState.UpdateFlag == GameStateUpdateFlag.None) return;
            if (!GameState.SelectedEntities.IsCreated || GameState.SelectedEntities.Length == 0) return;
            int own = Replay.SavedSelection != null ? Replay.SavedSelection.Count : Commands.Selected.Count(em);
            if (own > 0) return;
            if (_leaks++ < 20) Plugin.Write($"ui shows borrowed selection ({GameState.SelectedEntities.Length} entities), leak {_leaks}");
        }
    }

    /// <summary>Host, playtest 0.3.7 #20: a guest building is placed by replaying the game's own construction commands
    /// on the host for a few frames; the construction overlay (green cells and work ranges) flashed up on the host's
    /// screen. While a guest building is replayed (and briefly after), the overlay is not recomputed; afterwards it is
    /// recomputed once for the host's own state. Feature "quietbuild".</summary>
    [HarmonyPatch(typeof(GameStateUpdateHandler), "UpdateOverlay")]
    internal static class QuietBuildOverlayPatch
    {
        private static bool _missed;
        public static int Skipped, Ran;
        private static int _logs;

        private static bool Busy => HostWall.Replaying || UnityEngine.Time.realtimeSinceStartup < HostWall.QuietUntil;

        private static bool Prefix(GameStateUpdateHandler __instance)
        {
            if (Plugin.Role != Role.Host || !Features.On("quietbuild")) return true;
            if (Busy) { _missed = true; Skipped++; return false; }
            Ran++;
            return true;
        }

        /// <summary>Host, every frame: once the replay is over, have the overlay recomputed for the host.</summary>
        public static void Tick(Unity.Entities.EntityManager em)
        {
            if (!_missed || Busy) return;
            _missed = false;
            GameStateUpdateTasksUtility.UpdateGameState(em, GameStateUpdateTaskType.Overlay);
            if (_logs++ < 20) Plugin.Write($"construction overlay held back during a guest building ({Skipped} frames so far), recomputed for the host");
        }
    }
}
