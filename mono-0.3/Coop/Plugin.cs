using System.Collections.Generic;
using System;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using Unity.Entities;
using UnityEngine;

namespace DinaoCoop
{
    public enum Role { Off, Host, Guest }

    /// <summary>
    /// Co-op for Diplomacy is Not an Option: the host simulates, the guest sends its commands.
    /// Off unless started with -coop host|guest, so the game behaves like the base game by default.
    /// </summary>
    [BepInPlugin(Guid, "DINAO Coop", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "coop.dinao";
        public const string Version = "0.3.10";
        /// <summary>Name shown to players (menu, co-op page); the join check and BepInEx use Version.</summary>
        public const string Label = "0.3.10 (fertig vor Unity 6.7 Update)";

        internal static ManualLogSource Log;
        internal static StreamWriter File;
        internal static Role Role = Role.Off;
        internal static string HostAddress = "127.0.0.1";
        internal static int Port = 47900;
        internal static Transport Net;
        internal static bool UseSteam;
        internal static ulong SteamHostId;
        internal static int RateKB = 2048;

        private static GameObject _go;

        private void Awake()
        {
            Log = Logger;
            ParseArgs();
            new HarmonyLib.Harmony(Guid).PatchAll(typeof(Plugin).Assembly); // patches check the role themselves
            _go = new GameObject("DinaoCoopRunner") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(_go);
            _go.AddComponent<Runner>();
            _go.AddComponent<CoopMenu>();
            _go.AddComponent<PartnerView>();
            _go.AddComponent<FormationMirror>();
            _go.AddComponent<PingView>();
            _go.AddComponent<NetList>();
            if (Role != Role.Off) StartCoop(Role, SteamHostId, UseSteam); // test runs: -coop host|guest
            else Logger.LogInfo("co-op idle: choose host or join in the main menu");
        }

        /// <summary>Start co-op as host or guest (from the menu buttons or the command line).</summary>
        internal static void StartCoop(Role role, ulong steamHostId, bool steam)
        {
            Role = role;
            UseSteam = steam;
            SteamHostId = steamHostId;
            if (File == null)
                File = new StreamWriter(Path.Combine(Paths.BepInExRootPath, "dinao_coop.log"), false, new UTF8Encoding(false)) { AutoFlush = true };
            Write($"DINAO Coop {Version} role={Role} host={HostAddress} port={Port} off={Features.OffList}");
            if (UseSteam)
                Net = Role == Role.Host ? (Transport)SteamTransport.Host() : SteamTransport.Join(SteamHostId);
            else
                Net = Role == Role.Host ? Transport.Listen(Port) : Transport.Connect(HostAddress, Port);
            Write($"transport: {(UseSteam ? "steam" + (Role == Role.Guest ? " -> host " + SteamHostId : "") : "tcp")}");
            if (UseSteam) _go.AddComponent<SteamPump>();
            if (Role == Role.Guest) _go.AddComponent<GuestJoinRunner>();
        }

        private static void ParseArgs()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                string a = args[i].ToLowerInvariant(), v = args[i + 1];
                if (a == "-coop") Role = v.ToLowerInvariant() == "host" ? Role.Host : v.ToLowerInvariant() == "guest" ? Role.Guest : Role.Off;
                else if (a == "-coophost") HostAddress = v;
                else if (a == "-coopport" && int.TryParse(v, out int p)) Port = p;
                else if (a == "-coopnet") UseSteam = v.ToLowerInvariant() == "steam";
                else if (a == "+coopjoin" && ulong.TryParse(v, out ulong jid)) { Role = Role.Guest; SteamHostId = jid; UseSteam = true; } // Steam "Join game"
                else if (a == "-cooprate" && int.TryParse(v, out int r)) RateKB = Math.Max(64, r);
                else if (a == "-coopsteam" && ulong.TryParse(v, out ulong id)) { SteamHostId = id; UseSteam = true; }
            }
        }

        internal static void Write(string line)
        {
            string stamped = $"[{Time.frameCount,7} {Time.realtimeSinceStartup,8:F2}] {line}";
            try { File?.WriteLine(stamped); } catch { }
            Log?.LogInfo(line);
        }
    }

    /// <summary>Hooks the co-op systems into the game's ECS world once it exists.</summary>
    internal class Runner : MonoBehaviour
    {
        private World _hooked;

        private bool _wasLoading;

        private void Update()
        {
            if (Plugin.Role != Role.Off && Plugin.Net != null && Plugin.Net.Connected) FrameWatch.Tick();
            try { Hook(); if (Plugin.Role != Role.Off) WatchHostLoad(); }
            catch (Exception ex) { Guard.Report("Runner", ex); }
        }

        /// <summary>Host loads another save while the guest plays: tell the guest, stop streaming, and send the new
        /// game as soon as it is loaded (the guest crashed when the new world's frames hit its old one, 2026-11-27).</summary>
        private void WatchHostLoad()
        {
            if (Plugin.Role != Role.Host) return;
            bool loading = UI.LoadingProgressBar.inProgress;
            if (loading && !_wasLoading && Join.GuestLeft && !HostSnapshotSystem.GuestReady && Plugin.Net.Connected)
            {
                Join.HostRequested = true;
                Plugin.Write("host loads a game: the guest waits in its menu and gets it");
            }
            else if (loading && !_wasLoading && HostSnapshotSystem.GuestReady && Plugin.Net.Connected)
            {
                HostSnapshotSystem.GuestReady = false;
                Plugin.Net.Send(Replay.Line(new Newtonsoft.Json.Linq.JObject { ["t"] = "hostloading" }));
                Join.HostRequested = true;
                Plugin.Write("host loads another save: guest told, its new save follows after loading");
            }
            _wasLoading = loading;
        }

        private void Hook()
        {
            if (Plugin.Role == Role.Off) return; // not chosen yet (menu buttons)
            if (_hooked != null && _hooked.IsCreated) return;
            _hooked = null;
            foreach (var world in World.All)
            {
                if (!world.IsCreated || world.GetExistingSystem<Systems.GameStateSystems.UIInputHandler>() == null) continue;
                var sim = world.GetExistingSystem<SimulationSystemGroup>();
                Commands.Init(world.EntityManager);
                Snapshot.Init(world.EntityManager);
                try { Mirror.Init(world.EntityManager); }
                catch (Exception ex) { Plugin.Write($"mirror init failed, mirror off: {ex}"); Mirror.Types.Clear(); Mirror.ManagedTypes.Clear(); }
                if (Plugin.Role == Role.Guest)
                {
                    Add(world, sim, typeof(GuestCaptureSystem));
                    Add(world, sim, typeof(GuestApplySystem));
                    Add(world, world.GetExistingSystem<InitializationSystemGroup>(), typeof(GuestInitCommandSystem));
                    Add(world, sim, typeof(GuestPuppetSystem));
                    Add(world, world.GetExistingSystem<Unity.Transforms.TransformSystemGroup>(), typeof(ChildGuardSystem));
                    Add(world, sim, typeof(GuestMirrorSystem));
                }
                else
                {
                    Add(world, sim, typeof(HostApplySystem));
                    Add(world, world.GetExistingSystem<InitializationSystemGroup>(), typeof(HostInitCommandSystem));
                    Add(world, sim, typeof(HostSnapshotSystem));
                    Add(world, sim, typeof(HostMirrorSystem));
                    Add(world, sim, typeof(HostJoinSystem));
                }
                Add(world, sim, typeof(RestoreSelectionSystem));
                Add(world, world.GetExistingSystem<InitializationSystemGroup>(), typeof(ActionSnapshotSystem));
                _hooked = world;
                return;
            }
        }

        private static void Add(World world, ComponentSystemGroup group, Type t)
        {
            var sys = world.GetOrCreateSystem(t);
            group.AddSystemToUpdateList(sys);
            group.SortSystems();
            Plugin.Write($"added {t.Name} to world '{world.Name}'");
        }

        private void OnApplicationQuit() => Plugin.Net?.Close();
    }

    /// <summary>
    /// Exceptions in the mod must never reach the game: it treats unhandled exceptions as fatal and quits
    /// (seen 2026-11-25). Log the first few of each kind and carry on.
    /// </summary>
    internal static class Guard
    {
        private static readonly Dictionary<string, int> Counts = new Dictionary<string, int>();

        public static void Report(string where, Exception ex)
        {
            string key = where + ex.GetType().Name;
            Counts.TryGetValue(key, out int n);
            Counts[key] = n + 1;
            if (n < 3) Plugin.Write($"ERROR in {where} (caught, game continues): {ex}");
            else if (n == 3) Plugin.Write($"ERROR in {where}: further {ex.GetType().Name} not logged");
        }
    }
}
