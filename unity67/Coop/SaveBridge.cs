using System;
using HarmonyLib;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.6 (worker "ui"): the host's SAVE in the pause menu stayed greyed after a guest joined (old, since the join save).
    /// The game tells its UI about a save with two bridge entities: SaveLoadSystem makes UIBridgeCommandSaveStarted when
    /// the save thread starts and UIBridgeCommandSaveEnded one update after it finished. UIBridge.OnUpdateSimulation
    /// handles the END first (UIViewManager.SaveProcessEndHandle, inSaveProcess = false) and the START after it
    /// (SaveProcessStartHandle: SAVE and LOAD greyed, inSaveProcess = true). When both are there in the same bridge update,
    /// the save ends "before" it starts and the menu stays greyed until the next save (decomp UIBridge.cs 1722-1739).
    /// The host's join save (coop_session) hits this: the bridge did not run in the update after the request, so it saw
    /// both at once (pair 1 run s1 2026-12-21: savewatch "bridge req 0 start 1 end 1 in 0 -> in 1").
    /// Fix: when both are there, drop the start; the bridge then only handles the end, as for a save that already ended.
    /// Feature "savebridge" (on by default); off = the game's own order (mutation).
    /// </summary>
    [HarmonyPatch(typeof(Il2CppSystems.GameStateSystems.UIBridge), "OnUpdateSimulation")]
    internal static class SaveBridge
    {
        private static Ecs.Query _start, _end;
        private static int _lastFrame = -1, _logged;
        internal static int Fixed;

        [HarmonyPriority(Priority.First)]
        private static void Prefix(Il2CppSystems.GameStateSystems.UIBridge __instance)
        {
            int prev = _lastFrame;
            _lastFrame = UnityEngine.Time.frameCount;
            try
            {
                if (!Features.On("savebridge")) return;
                var em = __instance.EntityManager;
                _start ??= new Ecs.Query(Ecs.RO<Components.RawComponents.UIComponents.UIBridgeCommandSaveStarted>());
                _end ??= new Ecs.Query(Ecs.RO<Components.RawComponents.UIComponents.UIBridgeCommandSaveEnded>());
                if (!_start.Any(em) || !_end.Any(em)) return;
                var starts = _start.Entities(em);
                foreach (var e in starts) Ecs.Destroy(em, e);
                Fixed++;
                if (_logged++ < 8)
                    Plugin.Write($"save bridge: start and end of a save in one UI update (bridge before: f{prev}, now f{_lastFrame}), start dropped: SAVE stays usable");
            }
            catch (Exception ex) { Guard.Report("SaveBridge", ex); }
        }
    }
}
