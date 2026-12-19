using System;
using System.IO;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// Joining without the same save file: a guest that is still in the main menu asks to join; the host saves the
    /// running game (the game's own SaveRequest) as "coop_session", sends both save files, the guest stores them in its
    /// profile, loads that save and skips the loading screen. Then the normal ready/keyframe handshake starts.
    /// </summary>
    internal static class Join
    {
        public const string SaveName = "coop_session";

        public static string ProfileDir()
        {
            var root = Path.Combine(Application.persistentDataPath, "DNOPersistentData");
            var profile = File.ReadAllText(Path.Combine(root, "profile")).Trim('﻿', ' ', '\r', '\n', '\0');
            return Path.Combine(root, profile);
        }

        public static string[] Files => new[] { SaveName, SaveName + ".dat" };

        public static JObject Pending;          // guest: save received, not loaded yet
        public static volatile bool GuestLeft; // host: the guest is in its menu
        public static bool HostRequested;       // host: a guest asked to join
        public static volatile bool ExpectReload; // guest: the host loaded another save; its save follows
    }

    /// <summary>Host: save on request, send the files when they are complete.</summary>
    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup), OrderLast = true)]
    public class HostJoinSystem : SystemBase
    {
        private DateTime _requested;
        private bool _saving;
        private long _lastSize = -1;
        private float _stableSince;

        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        /// <summary>Saves the guest asked for (its menu's Save): saved here on the host, where the real game state is.</summary>
        public static readonly System.Collections.Concurrent.ConcurrentQueue<string> GuestSaves = new System.Collections.Concurrent.ConcurrentQueue<string>();

        private float _stuckSince = -1f;

        /// <summary>If a save threw inside the game, its SaveLoadSystem keeps _saveStarted set without _saveFinished
        /// and never saves again. Clear the flags after 30 s without a running save request.</summary>
        private void Unstick()
        {
            var sys = World.GetExistingSystem<Systems.SaveLoadSystem>();
            if (sys == null) return;
            var started = HarmonyLib.AccessTools.Field(typeof(Systems.SaveLoadSystem), "_saveStarted");
            var finished = HarmonyLib.AccessTools.Field(typeof(Systems.SaveLoadSystem), "_saveFinished");
            var thread = HarmonyLib.AccessTools.Field(typeof(Systems.SaveLoadSystem), "_processThread");
            bool stuck = (bool)started.GetValue(sys) && !(bool)finished.GetValue(sys) && !(thread.GetValue(sys) is System.Threading.Thread t && t.IsAlive);
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!stuck) { _stuckSince = -1f; return; }
            if (_stuckSince < 0) { _stuckSince = now; return; }
            if (now - _stuckSince < 30f) return;
            started.SetValue(sys, false);
            _stuckSince = -1f;
            Plugin.Write("save system was stuck after a failed save: reset");
        }

        private void Tick()
        {
            bool inGame = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "GameWorld" && !UI.LoadingProgressBar.inProgress;
            // a save right after a NEW game started (before its clock ran) threw inside the game's SaveRestOfData and
            // left its save system stuck "in progress" for good: no more saves at all (#17). Wait for the clock.
            var clock = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.CurrentSessionTimeSingleton>());
            if (inGame && (clock.CalculateEntityCount() != 1 || clock.GetSingleton<Components.SingletonComponents.CurrentSessionTimeSingleton>().elapsedTime < 1f)) inGame = false;
            Unstick();
            if (inGame && !_saving && !EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.SaveRequest>()).IsEmpty) return;
            if (inGame && !_saving && GuestSaves.TryDequeue(out var guestSave))
            {
                var se = EntityManager.CreateEntity(ComponentType.ReadWrite<Components.RawComponents.SaveRequest>());
                EntityManager.SetComponentData(se, new Components.RawComponents.SaveRequest { SaveName = new FixedString128Bytes(guestSave), IsAutoSave = false });
                Plugin.Write($"saving '{guestSave}' for the guest");
                return;
            }
            // the game only saves while exactly ONE SaveRequest exists (GetSingleton). At the start of a new game it
            // makes its own (autosave); ours on top of it blocked both for good, and every retry added one more
            // (#17: the guest never followed the host into a second sandbox game, 5 requests were waiting)
            var requests = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.SaveRequest>());
            if (_saving && (DateTime.Now - _requested).TotalSeconds > 20)
            {
                _saving = false; Join.HostRequested = true;
                using (var arr = requests.ToEntityArray(Allocator.Temp))
                    foreach (var r in arr)
                        if (EntityManager.GetComponentData<Components.RawComponents.SaveRequest>(r).SaveName.ToString() == Join.SaveName) EntityManager.DestroyEntity(r);
                Plugin.Write("join: save did not appear, retrying");
            }
            if (Join.HostRequested && !_saving && inGame && !requests.IsEmpty) return; // wait for the game's own save
            if (Join.HostRequested && !_saving && inGame) // a save requested while still loading is ignored by the game
            {
                Join.HostRequested = false;
                var e = EntityManager.CreateEntity(ComponentType.ReadWrite<Components.RawComponents.SaveRequest>());
                EntityManager.SetComponentData(e, new Components.RawComponents.SaveRequest { SaveName = new FixedString128Bytes(Join.SaveName), IsAutoSave = false });
                _requested = DateTime.Now.AddSeconds(-1);
                _saving = true;
                _lastSize = -1;
                Plugin.Write("join: saving the running game for the guest");
            }
            if (!_saving) return;
            string dir = Join.ProfileDir();
            var paths = Join.Files.Select(f => Path.Combine(dir, f)).ToArray();
            if (!paths.All(File.Exists) || paths.Any(p => File.GetLastWriteTime(p) < _requested)) return;
            long size = paths.Sum(p => new FileInfo(p).Length);
            float rt = UnityEngine.Time.realtimeSinceStartup;
            if (size != _lastSize) { _lastSize = size; _stableSince = rt; return; }
            if (rt - _stableSince < 1f) return; // still being written
            var files = new JObject();
            foreach (var f in Join.Files) files[f] = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(dir, f)));
            Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "save", ["name"] = Join.SaveName, ["files"] = files }));
            Plugin.Write($"join: sent save ({size / 1024} KB)");
            _saving = false;
        }
    }

    /// <summary>Guest: ask to join from the main menu, store and load the host's save, skip the loading screen.</summary>
    /// <summary>
    /// Guest: never save locally. The guest's world is a display of the host's game (simulation systems off), so its
    /// own save would be incomplete. A manual save is sent to the host and saved there; autosaves are dropped (the host
    /// autosaves itself).
    /// </summary>
    [HarmonyPatch(typeof(Systems.SaveLoadSystem), "ProcessSave")]
    internal static class GuestSavePatch
    {
        private static bool Prefix(Systems.SaveLoadSystem __instance)
        {
            if (Plugin.Role != Role.Guest || !GuestPuppetSystem.Active) return true;
            try
            {
                var em = __instance.EntityManager;
                var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.SaveRequest>());
                using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                    foreach (var e in arr)
                    {
                        var req = em.GetComponentData<Components.RawComponents.SaveRequest>(e);
                        string name = req.SaveName.ToString();
                        em.DestroyEntity(e);
                        if (req.IsAutoSave) continue;
                        Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "hostsave", ["name"] = name }));
                        Plugin.Write($"save '{name}' sent to the host (the guest does not save locally)");
                        // tell the guest's UI the save is done, as the game does after saving
                        var done = em.CreateEntity(typeof(Components.RawComponents.UIComponents.UIBridgeCommandSaveEnded));
                        em.SetComponentData(done, new Components.RawComponents.UIComponents.UIBridgeCommandSaveEnded { saveName = req.SaveName });
                    }
            }
            catch (Exception ex) { Guard.Report("GuestSavePatch", ex); }
            return false;
        }
    }

    internal class GuestJoinRunner : MonoBehaviour
    {
        private int _askedOn = -1;
        private bool _loading;

        private void Update()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report("GuestJoin", ex); }
        }

        private void Tick()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            CampaignFlow.GuestTick();
            if (scene == "MainMenu") CutSkipSync.GuestTick(menu: true); // in a game world the mirror calls it
            if (Plugin.Net.Connected && scene == "MainMenu" && !_loading && _askedOn != Plugin.Net.Connection
                && Resources.FindObjectsOfTypeAll<SavedGames>().Length > 0)
            {
                _askedOn = Plugin.Net.Connection;
                Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "join", ["v"] = Plugin.Version }));
                Plugin.Write("join: asked the host for its game");
            }
            if (Join.Pending != null && !_loading && !CampaignFlow.Busy && (scene == "MainMenu" || Join.ExpectReload && scene == "GameWorld" && !UI.LoadingProgressBar.inProgress))
            {
                Join.ExpectReload = false;
                var msg = Join.Pending;
                Join.Pending = null;
                string dir = Join.ProfileDir();
                foreach (var kv in (JObject)msg["files"])
                    File.WriteAllBytes(Path.Combine(dir, kv.Key), Convert.FromBase64String((string)kv.Value));
                var sg = Resources.FindObjectsOfTypeAll<SavedGames>().FirstOrDefault();
                if (sg == null) { Plugin.Write("join: no SavedGames object, cannot load"); return; }
                Plugin.Write($"join: loading the host's save '{(string)msg["name"]}'");
                sg.LoadGame((string)msg["name"]);
                _loading = true;
            }
            if (_loading)
            {
                // the loading screen waits for a key: press "continue" for the player
                var inst = AccessTools.Field(typeof(UI.LoadingProgressBar), "_instance").GetValue(null);
                var f = AccessTools.Field(typeof(UI.LoadingProgressBar), "_startAction");
                if (inst != null && f.GetValue(inst) is UnityEngine.Events.UnityAction act)
                {
                    f.SetValue(inst, null);
                    act.Invoke();
                    _loading = false;
                    Plugin.Write("join: loaded, continuing");
                }
            }
        }
    }
}
