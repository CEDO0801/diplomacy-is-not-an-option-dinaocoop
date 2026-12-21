using System;
using System.IO;
using System.Linq;
using HarmonyLib;
using DinaoCoop.Json;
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
            // 0.4.0: the 6.7 build has no "profile" file and no profile subfolder; saves sit directly in
            // DNOPersistentData (seen in test copy A, 2026-12-13). The old layout still works if it is there.
            var file = Path.Combine(root, "profile");
            if (File.Exists(file))
            {
                var profile = File.ReadAllText(file).Trim('﻿', ' ', '\r', '\n', '\0');
                var dir = Path.Combine(root, profile);
                if (profile.Length > 0 && Directory.Exists(dir)) return dir;
            }
            return root;
        }

        public static string[] Files => new[] { SaveName, SaveName + ".dat" };

        /// <summary>z14x S7 (REVIEW-STEAM): a file name from the host is written only if it is a bare name (no folder,
        /// no "..", no drive) and one of the join save's own files.</summary>
        public static bool SafeFile(string name) =>
            !string.IsNullOrEmpty(name) && Path.GetFileName(name) == name && Array.IndexOf(Files, name) >= 0;

        /// <summary>z14z S7 rest (REVIEW-Z14X): the whole "save" message is checked before anything is written:
        /// every file name must be a join save file, both files must be there and decode. Null = refused (why says why);
        /// the guest then writes nothing and loads nothing. The guest always loads its own <see cref="SaveName"/>.</summary>
        public static System.Collections.Generic.Dictionary<string, byte[]> Accept(JObject msg, out string why)
        {
            why = null;
            if (!(msg?["files"] is JObject files)) { why = "no files in the message"; return null; }
            var got = new System.Collections.Generic.Dictionary<string, byte[]>();
            foreach (var kv in files)
            {
                if (!SafeFile(kv.Key)) { why = $"file name '{kv.Key}' is not a join save file"; return null; }
                try { got[kv.Key] = Convert.FromBase64String((string)kv.Value); }
                catch (Exception e) { why = $"file '{kv.Key}' unreadable ({e.GetType().Name})"; return null; }
            }
            foreach (var f in Files) if (!got.ContainsKey(f)) { why = $"file '{f}' missing"; return null; }
            return got;
        }

        public static JObject Pending;          // guest: save received, not loaded yet
        public static volatile bool GuestLeft; // host: the guest is in its menu
        public static bool HostRequested;       // host: a guest asked to join
        public static volatile bool ExpectReload; // guest: the host loaded another save; its save follows
    }

    /// <summary>Host: save on request, send the files when they are complete.</summary>
    public class HostJoinSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        private DateTime _requested;
        private bool _saving;
        private Ecs.Query _requests, _clock;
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
            // 0.4.0: GetExistingSystem<T> returns a SystemHandle in Entities 1.x; the managed system by Il2CppType. The
            // private fields are interop properties (AccessTools.Field would be null).
            var sys = World?.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.SaveLoadSystem>())
                ?.TryCast<Il2CppSystems.SaveLoadSystem>();
            if (sys == null) return;
            var thread = sys._processThread;
            bool stuck = sys._saveStarted && !sys._saveFinished && !(thread != null && thread.IsAlive);
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!stuck) { _stuckSince = -1f; return; }
            if (_stuckSince < 0) { _stuckSince = now; return; }
            if (now - _stuckSince < 30f) return;
            sys._saveStarted = false;
            _stuckSince = -1f;
            Plugin.Write("save system was stuck after a failed save: reset");
        }

        private void Tick()
        {
            SaveCopy.HostTick(); // 0.4.7: the next part of a save copy for the guest
            bool inGame = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "GameWorld" && !UI.LoadingProgressBar.inProgress;
            // a save right after a NEW game started (before its clock ran) threw inside the game's SaveRestOfData and
            // left its save system stuck "in progress" for good: no more saves at all (#17). Wait for the clock.
            if (_clock == null) _clock = new Ecs.Query(Ecs.RO<Components.SingletonComponents.CurrentSessionTimeSingleton>());
            if (inGame && (_clock.Count(EntityManager) != 1 || Ecs.Get<Components.SingletonComponents.CurrentSessionTimeSingleton>(EntityManager, _clock.Single(EntityManager)).elapsedTime < 1f)) inGame = false;
            Unstick();
            if (_requests == null) _requests = new Ecs.Query(Ecs.RO<Components.RawComponents.SaveRequest>());
            if (inGame && !_saving && _requests.Any(EntityManager)) return;
            if (inGame && !_saving && GuestSaves.TryDequeue(out var guestSave))
            {
                // 0.4.7: the name comes from the other PC and becomes a file name here: only a plain save name
                if (!SaveCopy.SafeSaveName(guestSave)) { Plugin.Write("guest save refused: not a plain save name"); return; }
                var se =Ecs.Create(EntityManager, Ecs.RW<Components.RawComponents.SaveRequest>());
                Ecs.Set(EntityManager, se, new Components.RawComponents.SaveRequest { SaveName = new FixedString128Bytes(guestSave), IsAutoSave = false });
                Plugin.Write($"saving '{guestSave}' for the guest");
                return;
            }
            // the game only saves while exactly ONE SaveRequest exists (GetSingleton). At the start of a new game it
            // makes its own (autosave); ours on top of it blocked both for good, and every retry added one more
            // (#17: the guest never followed the host into a second sandbox game, 5 requests were waiting)
            if (_requests == null) _requests = new Ecs.Query(Ecs.RO<Components.RawComponents.SaveRequest>());
            var requests = _requests;
            if (_saving && (DateTime.Now - _requested).TotalSeconds > 20)
            {
                _saving = false; Join.HostRequested = true;
                    foreach (var r in requests.Entities(EntityManager))
                        if (Ecs.Get<Components.RawComponents.SaveRequest>(EntityManager, r).SaveName.ToString() == Join.SaveName) Ecs.Destroy(EntityManager, r);
                Plugin.Write("join: save did not appear, retrying");
            }
            if (Join.HostRequested && !_saving && inGame && requests.Any(EntityManager)) return; // wait for the game's own save
            if (Join.HostRequested && !_saving && inGame) // a save requested while still loading is ignored by the game
            {
                Join.HostRequested = false;
                var e = Ecs.Create(EntityManager, Ecs.RW<Components.RawComponents.SaveRequest>());
                Ecs.Set(EntityManager, e, new Components.RawComponents.SaveRequest { SaveName = new FixedString128Bytes(Join.SaveName), IsAutoSave = false });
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
    [HarmonyPatch(typeof(Il2CppSystems.SaveLoadSystem), "ProcessSave")]
    internal static class GuestSavePatch
    {
        private static bool Prefix(Il2CppSystems.SaveLoadSystem __instance)
        {
            if (Plugin.Role != Role.Guest || !GuestPuppetSystem.Active) return true;
            try
            {
                var em = __instance.EntityManager;
                var q = new Ecs.Query(Ecs.RO<Components.RawComponents.SaveRequest>()); // 0.4.0: called from the game's SaveLoadSystem (system context)
                    foreach (var e in q.Entities(em))
                    {
                        var req = Ecs.Get<Components.RawComponents.SaveRequest>(em, e);
                        string name = req.SaveName.ToString();
                        Ecs.Destroy(em, e);
                        if (req.IsAutoSave) continue;
                        Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "hostsave", ["name"] = name }));
                        Plugin.Write($"save '{name}' sent to the host (the guest does not save locally)");
                        // tell the guest's UI the save is done, as the game does after saving
                        var done = Ecs.Create(em, Ecs.RW<Components.RawComponents.UIComponents.UIBridgeCommandSaveEnded>());
                        Ecs.Set(em, done, new Components.RawComponents.UIComponents.UIBridgeCommandSaveEnded { saveName = req.SaveName });
                    }
            }
            catch (Exception ex) { Guard.Report("GuestSavePatch", ex); }
            return false;
        }
    }

    internal class GuestJoinRunner : MonoBehaviour
    {
        public GuestJoinRunner(IntPtr p) : base(p) { }
        private int _askedOn = -1;
        private bool _loading;
        private bool _sawLoad;   // 0.4.3: the loading screen (or a non-game scene) was seen since LoadGame
        private float _loadAt;

        private void Update()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report("GuestJoin", ex); }
        }

        private void Tick()
        {
            // z14x S1c/S6: after ABBRECHEN (Plugin.StopCoop) there is no transport until the next start
            if (Plugin.Role != Role.Guest || Plugin.Net == null) return;
            SaveCopy.GuestTick(); // 0.4.7: write save copies that passed their check
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            CampaignFlow.GuestTick();
            if (scene == "MainMenu") CutSkipSync.GuestTick(menu: true); // in a game world the mirror calls it
            // 0.4.1 #5: a reconnect while in the host's game is a new connection too; without this the guest asked
            // for the host's game again as soon as it left to its menu (bot fsess2: rejoined 1 s after leaving)
            if (Plugin.Net.Connected && scene == "GameWorld" && GuestPuppetSystem.Active) _askedOn = Plugin.Net.Connection;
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
                // z14z S7 rest: all or nothing, and the load name is the guest's own (not msg["name"])
                var files = Join.Accept(msg, out string why);
                if (files == null)
                {
                    Plugin.Write($"join: the host's save refused ({why}); nothing written, nothing loaded");
                    CoopMenu.Status = Txt.SaveRefused.S;
                    return;
                }
                string dir = Join.ProfileDir();
                foreach (var kv in files) File.WriteAllBytes(Path.Combine(dir, kv.Key), kv.Value);
                var sg = Resources.FindObjectsOfTypeAll<SavedGames>().FirstOrDefault();
                if (sg == null) { Plugin.Write("join: no SavedGames object, cannot load"); return; }
                string hostName = (string)msg["name"];
                if (hostName != Join.SaveName) Plugin.Write($"join: the host named the save '{hostName}'; loading '{Join.SaveName}'");
                Plugin.Write($"join: loading the host's save '{Join.SaveName}'");
                SaveCopy.NewWorld(); // 0.4.7: copies of this host world get their own names
                sg.LoadGame(Join.SaveName);
                _loading = true;
                _sawLoad = false;
                _loadAt = UnityEngine.Time.realtimeSinceStartup;
                return;
            }
            if (_loading)
            {
                // the loading screen waits for a key: press "continue" for the player
                // 0.4.0: _instance and _startAction are interop properties (AccessTools.Field would be null)
                var inst = UI.LoadingProgressBar._instance;
                var act = inst != null ? inst._startAction : null;
                // 0.4.3 (spf_1304636778b): someone else continued the loading screen first (the player, or a test
                // bot's "continue"). _loading then stayed true for good and every later save from the host was
                // ignored (host reloads, guest kept the old world). The load is over once the loading screen was
                // seen and the game world runs again without it.
                bool inLoad = UI.LoadingProgressBar.inProgress || scene != "GameWorld";
                if (inLoad) _sawLoad = true;
                else if (act == null && (_sawLoad || UnityEngine.Time.realtimeSinceStartup - _loadAt > 120f))
                {
                    _loading = false;
                    Plugin.Write("join: loaded, loading screen was continued elsewhere");
                    return;
                }
                if (act != null)
                {
                    inst._startAction = null;
                    act.Invoke();
                    _loading = false;
                    Plugin.Write("join: loaded, continuing");
                }
            }
        }
    }
}
