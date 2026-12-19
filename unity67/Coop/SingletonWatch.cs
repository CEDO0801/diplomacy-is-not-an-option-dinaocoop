using System;
using HarmonyLib;
using Unity.Entities;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>Test mode only (DINAO_COOP_TESTMODE=1): ANALYSE-singleton probe. Logs LoadRequest/SaveRequest counts
    /// per Driver slot when they change, the stack of every SavedGames.LoadGame call, and the first "Singleton" error
    /// with Unity's stack. Never active in a player build.</summary>
    internal static class SingletonWatch
    {
        static Ecs.Query _load, _save;
        static int _lastLoad = -1, _lastSave = -1, _hits;
        static bool _gotError;

        internal static void Register()
        {
            if (!Plugin.TestMode) return;
            Driver.On(Slot.InitFirst, 1, "SingletonWatch.InitFirst", w => Tick(w, "InitFirst"));
            Driver.On(Slot.AfterInput, 1, "SingletonWatch.AfterInput", w => Tick(w, "AfterInput"));
            Driver.On(Slot.SimLast, 999, "SingletonWatch.SimLast", w => Tick(w, "SimLast"));
            Application.add_logMessageReceivedThreaded(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Application.LogCallback>(new Action<string, string, LogType>(OnLog)));
            Plugin.Write("singleton watch: on (test mode)");
        }

        static void Tick(World w, string where)
        {
            if (w == null || !w.IsCreated) return;
            var em = w.EntityManager;
            if (_load == null) _load = new Ecs.Query(Ecs.RO<Components.RawComponents.LoadRequest>());
            if (_save == null) _save = new Ecs.Query(Ecs.RO<Components.RawComponents.SaveRequest>());
            int l = _load.Count(em), s = _save.Count(em);
            if (l == _lastLoad && s == _lastSave) return;
            string ids = "";
            if (l > 0) foreach (var e in _load.Entities(em)) ids += " L" + e.Index + ":" + e.Version;
            if (s > 0) foreach (var e in _save.Entities(em)) ids += " S" + e.Index + ":" + e.Version;
            Plugin.Write($"singleton watch: {where} f{Time.frameCount} LoadRequest {_lastLoad}->{l} SaveRequest {_lastSave}->{s}{ids}");
            _lastLoad = l; _lastSave = s;
        }

        static void OnLog(string msg, string stack, LogType type)
        {
            if (_gotError || msg == null || msg.IndexOf("Singleton", StringComparison.Ordinal) < 0) return;
            _gotError = true;
            Plugin.Write($"singleton watch: first error load {_lastLoad} save {_lastSave}: {msg}\n{stack}");
        }

        [HarmonyPatch(typeof(SavedGames), nameof(SavedGames.LoadGame))]
        static class LoadGamePatch
        {
            static bool Prepare() => Plugin.TestMode;
            static void Prefix(string __0)
            {
                if (_hits++ > 20) return;
                Plugin.Write($"singleton watch: LoadGame('{__0}') f{Time.frameCount} load {_lastLoad} save {_lastSave}\n{Environment.StackTrace}");
            }
        }
    }
}
