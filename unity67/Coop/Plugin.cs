using System.Collections.Generic;
using System;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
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
    public class Plugin : BasePlugin
    {
        public const string Guid = "coop.dinao";
        public const string Version = "0.4.6-dev-merge";
        /// <summary>Name shown to players (menu, co-op page); the join check and BepInEx use Version.</summary>
        public const string Label = "0.4.6-dev-merge (Unity 6.7)";

        internal static ManualLogSource Log;
        internal static StreamWriter File;
        internal static Role Role = Role.Off;
        internal static string HostAddress = "127.0.0.1";
        internal static int Port = 47900;
        internal static Transport Net;
        internal static bool UseSteam;
        internal static ulong SteamHostId;
        internal static int RateKB = 2048;
        /// <summary>"-coop solo" (tests only): no co-op session, no co-op systems; only the test API sees the game world
        /// (single-player reference runs, e.g. "does the game itself show the boss bar here").</summary>
        internal static bool SoloTest;
        /// <summary>0.4.1 z14 (REVIEW-041): test-only paths (camera trace, DINAO_COOP_TESTNOBORDER) need DINAO_COOP_TESTMODE=1;
        /// a player build has none of them active, whatever else is set.</summary>
        internal static readonly bool TestMode = Environment.GetEnvironmentVariable("DINAO_COOP_TESTMODE") == "1";
        /// <summary>M35 (REVIEW-0.4.1 #3): test recorder Harmony patches need DINAO_COOP_TESTMODE=1 AND DINAO_COOP_TESTREC=1.</summary>
        internal static readonly bool TestRec = TestMode && Environment.GetEnvironmentVariable("DINAO_COOP_TESTREC") == "1";
        /// <summary>Test classes (TestApi* groups, TimeTaskLog) actually patched at Load; 0 in a player build.</summary>
        internal static int TestPatched;
        /// <summary>"-coop solo" was given but test mode is off (ignored).</summary>
        private static bool _soloRefused;

        /// <summary>M35 probe: one line from the real state flags, so a run without DINAO_COOP_TESTMODE can grep the logs
        /// ("test gate: ... TestApi off, recorder off, scan off, solo off, camtrace off").</summary>
        internal static string GateLine() =>
            $"test gate: testmode={(TestMode ? 1 : 0)} testrec={(TestRec ? 1 : 0)}: TestApi {(TestApi.Registered ? "on" : "off")}, " +
            $"recorder {(TestPatched > 0 ? "on" : "off")} ({TestPatched} classes), scan {(ScreenScan.Allowed ? "on" : "off")}, " +
            $"solo {(SoloTest ? "on" : "off")}{(_soloRefused ? " (refused: -coop solo without testmode)" : "")}, camtrace {(JoinCamera.TraceOn ? "on" : "off")}";

        /// <summary>Harmony classes that exist only for test bots: nested in a TestApi* group file class, or TimeTaskLog.</summary>
        private static bool IsTestPatch(Type t) =>
            (t.DeclaringType != null && t.DeclaringType.Name.StartsWith("TestApi")) || t == typeof(TimeTaskLog);

        private static GameObject _go;

        public override void Load()
        {
            Log = base.Log;
            ParseArgs();
            // IL2CPP: every own MonoBehaviour must be registered before AddComponent (and needs an IntPtr constructor)
            ClassInjector.RegisterTypeInIl2Cpp<Runner>();
            ClassInjector.RegisterTypeInIl2Cpp<CoopMenu>();
            ClassInjector.RegisterTypeInIl2Cpp<PartnerView>();
            ClassInjector.RegisterTypeInIl2Cpp<FormationMirror>();
            ClassInjector.RegisterTypeInIl2Cpp<PingView>();
            ClassInjector.RegisterTypeInIl2Cpp<NetList>();
            ClassInjector.RegisterTypeInIl2Cpp<SteamPump>();
            ClassInjector.RegisterTypeInIl2Cpp<GuestJoinRunner>();
            Ecs.Init();
            var harmony = new HarmonyLib.Harmony(Guid);
            // 0.4.0: patch class by class. PatchAll stops at the first missing target (Unity 6 renamed many game
            // methods), so one bad patch would disable the whole mod. Each failure is logged and skipped.
            int ok = 0, bad = 0;
            foreach (var t in HarmonyLib.AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
            {
                if (!t.IsDefined(typeof(HarmonyLib.HarmonyPatch), true)) continue;
                // 0.4.1: the test recorders inside the TestApi group files (TestApiUi/Session/Units/Build) patch game
                // methods only for bots; off unless DINAO_COOP_TESTREC=1 (host crash bd1/bd2/rj4 under investigation).
                // M35: also needs DINAO_COOP_TESTMODE=1, and TimeTaskLog (top-level class, diagnosis) counts as a test patch.
                bool test = IsTestPatch(t);
                if (test && !TestRec)
                { Log.LogInfo($"test recorder not patched (needs DINAO_COOP_TESTMODE=1 and DINAO_COOP_TESTREC=1): {t.Name}"); continue; }
                try { harmony.CreateClassProcessor(t).Patch(); ok++; if (test) TestPatched++; }
                catch (Exception ex) { bad++; Log.LogWarning($"patch skipped {t.FullName}: {(ex.InnerException ?? ex).Message}"); }
            }
            Log.LogInfo($"harmony: {ok} patch classes ok, {bad} skipped");
            Driver.Install(harmony);
            Runner.RegisterHandlers();
            Watchdog.Start(BepInEx.Paths.BepInExRootPath);
            PartnerView.Register(); // 0.4.0: PartnerView ECS work runs in Driver slot SimLast 510 (h34aa)
            FormationMirror.Register(); // 0.4.0: host SimLast 500, guest BeforeTransforms 300 (m6726)
            SingletonWatch.Register(); // test mode only: ANALYSE-singleton probe
            _go = new GameObject("DinaoCoopRunner") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(_go);
            _go.AddComponent<Runner>();
            _go.AddComponent<CoopMenu>();
            _go.AddComponent<PartnerView>();
            _go.AddComponent<FormationMirror>();
            _go.AddComponent<PingView>();
            _go.AddComponent<NetList>();
            Log.LogInfo(GateLine());
            if (Role != Role.Off) StartCoop(Role, SteamHostId, UseSteam); // test runs: -coop host|guest
            else Log.LogInfo("co-op idle: choose host or join in the main menu");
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
            Write(GateLine()); // M35: also in dinao_coop.log (the BepInEx log has it from Load)
            if (UseSteam)
            {
                // z14x S3 (REVIEW-STEAM): the native layouts behind the raw Steam reads, once per Steam session
                bool layoutOk;
                try { Write(SteamTransport.SelfTest(out layoutOk)); }
                catch (Exception ex) { layoutOk = false; Write("steam layout: check failed: " + ex.Message); }
                // z14z 8.3 (REVIEW-Z14X): the check is the only place that notices a missing fixlayout on the
                // player's PC; the raw reads would then use random lengths. Steam co-op does not start.
                if (!layoutOk) { BlockSteam("layout mismatch", false); return; }
                // z14z A: the receive path through Steam once per process (socket pair on this PC, no second player);
                // when Steam is not up yet (command-line start) the transport runs it after its setup
                if (!SteamTransport.Sim && SteamNative.LoopbackOnce() == SteamNative.Verdict.Broken) { BlockSteam("loopback test broken", false); return; }
                CoopMenu.SteamBlocked = "";
            }
            // z14x S6: a second start (menu after an abort, test restart) replaces the old transport instead of leaving
            // it open, and never adds a second pump or join runner
            if (Net != null)
            {
                Write("transport: closing the previous one");
                try { Net.Close(); } catch (Exception ex) { Write("transport close: " + ex.Message); }
            }
            if (UseSteam)
                Net = Role == Role.Host ? (Transport)SteamTransport.Host() : SteamTransport.Join(SteamHostId);
            else
                Net = Role == Role.Host ? Transport.Listen(Port) : Transport.Connect(HostAddress, Port);
            Write($"transport: {(UseSteam ? "steam" + (Role == Role.Guest ? " -> host " + SteamHostId : "") : "tcp")}");
            if (UseSteam && _go.GetComponent<SteamPump>() == null) _go.AddComponent<SteamPump>();
            if (Role == Role.Guest && _go.GetComponent<GuestJoinRunner>() == null) _go.AddComponent<GuestJoinRunner>();
        }

        /// <summary>z14x S1c: end a co-op start that has not become a game yet (ABBRECHEN on the join page): close the
        /// transport, remove pump and join runner, back to the idle state of a fresh start, so a new join works.</summary>
        /// <summary>z14z 8.3: Steam co-op cannot work with this install (layout self test or loopback test failed): stop
        /// it and show "Steam-Co-op geht so nicht, Mod neu installieren" in the co-op menu. fromPump: called inside the
        /// pump's own Update, so the pump is removed at the end of the frame.</summary>
        internal static void BlockSteam(string why, bool fromPump)
        {
            Write($"steam co-op blocked: {why}; the co-op menu asks to reinstall the mod");
            StopCoop("steam co-op blocked", fromPump);
            CoopMenu.BlockSteam(why);
        }

        internal static void StopCoop(string why) => StopCoop(why, false);

        internal static void StopCoop(string why, bool deferPump)
        {
            Write($"co-op stopped ({why}): role {Role} -> Off");
            try { Net?.Close(); } catch (Exception ex) { Write("transport close: " + ex.Message); }
            if (_go != null)
            {
                var pump = _go.GetComponent<SteamPump>();
                if (pump != null) { if (deferPump) UnityEngine.Object.Destroy(pump); else UnityEngine.Object.DestroyImmediate(pump); }
                var runner = _go.GetComponent<GuestJoinRunner>();
                if (runner != null) UnityEngine.Object.DestroyImmediate(runner);
            }
            Net = null;
            Role = Role.Off;
            UseSteam = false;
            SteamHostId = 0;
            Join.Pending = null;
            Join.ExpectReload = false;
            Peer.Reset();
            CoopMenu.ResetGuestState();
        }

        /// <summary>Test: how many pumps and join runners the runner object carries (S6: never more than one each).</summary>
        internal static (int pumps, int runners) CoopComponents() =>
            _go == null ? (0, 0) : (_go.GetComponents<SteamPump>().Length, _go.GetComponents<GuestJoinRunner>().Length);

        private static void ParseArgs()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                string a = args[i].ToLowerInvariant(), v = args[i + 1];
                if (a == "-coop")
                {
                    Role = v.ToLowerInvariant() == "host" ? Role.Host : v.ToLowerInvariant() == "guest" ? Role.Guest : Role.Off;
                    bool solo = v.ToLowerInvariant() == "solo";
                    SoloTest = solo && TestMode; // M35: "-coop solo" is a test run, ignored without DINAO_COOP_TESTMODE=1
                    _soloRefused = solo && !TestMode;
                }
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

    /// <summary>Per-frame MonoBehaviour work (frame watch, host load watch). The co-op systems run as Driver
    /// handlers (0.4.0): an injected SystemBase crashes under IL2CPP, and ECS calls are only valid in system context.</summary>
    internal class Runner : MonoBehaviour
    {
        public Runner(IntPtr p) : base(p) { }

        /// <summary>The game world (the one whose UIInputHandler runs); handlers ignore all other worlds.</summary>
        internal static IntPtr GameWorld;
        private static bool _initDone;
        private static IntPtr _initWorld;
        private bool _wasLoading;

        private static bool Game(World w) => Plugin.Role != Role.Off && w != null && w.Pointer == GameWorld && GameWorld != IntPtr.Zero;

        private static void Add<T>(Slot slot, int order, T sys, Role only) where T : CoopSystem
            => Driver.On(slot, order, typeof(T).Name, w => { if (Game(w) && (only == Role.Off || Plugin.Role == only)) sys.Tick(w); });

        /// <summary>Called once from Plugin.Load. Role can still change later (menu), each handler checks it per frame.
        /// Orders follow the 0.3.x [UpdateAfter]/[UpdateBefore] attributes.</summary>
        internal static void RegisterHandlers()
        {
            Driver.On(Slot.AfterInput, -1000, "Hook", Hook);
            Add(Slot.AfterInput, 100, new GuestCaptureSystem(), Role.Guest);
            Add(Slot.AfterInput, 200, new GuestApplySystem(), Role.Guest);
            Add(Slot.AfterInput, 300, new HostApplySystem(), Role.Host);
            Add(Slot.InitFirst, 100, new GuestInitCommandSystem(), Role.Guest);
            Add(Slot.InitFirst, 200, new HostInitCommandSystem(), Role.Host);
            Add(Slot.InitLast, 100, new ActionSnapshotSystem(), Role.Off);
            Add(Slot.BeforeTransforms, 100, new GuestPuppetSystem(), Role.Guest);
            Add(Slot.BeforeTransforms, 200, new GuestMirrorSystem(), Role.Guest);
            Add(Slot.TransformsFirst, 100, new ChildGuardSystem(), Role.Guest);
            Add(Slot.SimLast, 100, new HostSnapshotSystem(), Role.Host);
            Add(Slot.SimLast, 200, new HostMirrorSystem(), Role.Host);
            Add(Slot.SimLast, 300, new HostJoinSystem(), Role.Host);
            Add(Slot.SimLast, 400, new RestoreSelectionSystem(), Role.Off);
            Ctrl046.Register(); // 0.4.6 worker ctrl: PrioLocal, SimGuard
            TestApi.Register();
        }

        /// <summary>Runs in system context right after UIInputHandler, so w is the game world.</summary>
        private static void Hook(World w)
        {
            if ((Plugin.Role == Role.Off && !Plugin.SoloTest) || w == null || !w.IsCreated) return; // not chosen yet (menu buttons)
            GameWorld = w.Pointer;
            if (_initDone && _initWorld == w.Pointer) return;
            var em = w.EntityManager;
            if (!Ecs.TypesLoaded) { Ecs.LoadTypes(); Plugin.Write($"ECS types: {Ecs.ByName.Count}"); }
            Commands.Init(em);
            Snapshot.Init(em);
            try { Mirror.Init(em); }
            catch (Exception ex) { Plugin.Write($"mirror init failed, mirror off: {ex}"); Mirror.Types.Clear(); Mirror.ManagedTypes.Clear(); }
            _initDone = true;
            _initWorld = w.Pointer;
            Plugin.Write($"hooked world '{w.Name}' role={Plugin.Role}");
        }

        private void Update()
        {
            Watchdog.Beat();
            if (Plugin.Role != Role.Off && Plugin.Net != null && Plugin.Net.Connected) FrameWatch.Tick();
            try { SteamJoin.Tick(); } catch (Exception ex) { Guard.Report("SteamJoin", ex); }
            try { ScreenScan.Run(); } catch (Exception ex) { Guard.Report("TestApi.ScreenScan", ex); ScreenScan.On = false; } // tests only (On after a bot command)
            try { if (Plugin.Role != Role.Off) WatchHostLoad(); }
            catch (Exception ex) { Guard.Report("Runner", ex); }
            try { ReplaySession.WatchLoad(); }
            catch (Exception ex) { Guard.Report("Runner", ex); }
            try { if (Plugin.Role != Role.Off && Plugin.Net != null) MenuDrain(); }
            catch (Exception ex) { Guard.Report("MenuDrain", ex); }
            try { Peer.Tick(); Peer.KickTick(); }
            catch (Exception ex) { Guard.Report("Peer", ex); }
            if (Plugin.TestMode) try { TestApi045.Tick(); } catch (Exception ex) { Guard.Report("TestApi045", ex); }
        }

        /// <summary>0.4.0: the Driver slots only run in the game world (Hook needs UIInputHandler), so in the main menu
        /// nobody read the inbox: the guest never saw the host's "save" and stayed in its menu (pair1/pair2,
        /// 2026-12-13). In 0.3.x the ECS systems also ran in the menu. Outside GameWorld the inbox is read here;
        /// commands for a game that is not running are dropped (in 0.3.x they hit the menu world).</summary>
        private static void MenuDrain()
        {
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "GameWorld") return;
            if (Plugin.Net.Inbox.IsEmpty) return;
            Replay.Drain();
            if (Replay.Pending.Count > 0) { Plugin.Write($"menu: dropped {Replay.Pending.Count} commands (no game running)"); Replay.Pending.Clear(); }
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
                Plugin.Net.Send(Replay.Line(new DinaoCoop.Json.JObject { ["t"] = "hostloading" }));
                Join.HostRequested = true;
                Plugin.Write("host loads another save: guest told, its new save follows after loading");
            }
            _wasLoading = loading;
            WatchHostMenu(loading);
        }

        // 0.4.5 B6 (owner playtest 0.4.3): the host went to the main menu, the guest got the same "hostloading" as for a
        // save load and waited in its frozen game until the host's next start. The host now says "hostmenu" once it
        // stands in its menu (after a game, no loading screen for 1 s); the guest leaves its game for its menu.
        private string _hostScene;
        private bool _fromGame;
        private float _menuSince = -1f;
        private void WatchHostMenu(bool loading)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            if (scene != _hostScene)
            {
                if (scene == "GameWorld") _fromGame = true;
                _menuSince = scene == "MainMenu" ? UnityEngine.Time.realtimeSinceStartup : -1f;
                _hostScene = scene;
            }
            if (!_fromGame || _menuSince < 0f || loading || UnityEngine.Time.realtimeSinceStartup - _menuSince < 1f) return;
            _fromGame = false;
            if (!Plugin.Net.Connected || !Features.On("hostmenu")) return;
            Plugin.Net.Send(Replay.Line(new DinaoCoop.Json.JObject { ["t"] = "hostmenu" }));
            Plugin.Write("host is in its main menu: guest told");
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
