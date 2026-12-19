using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace DinaoCoop.Probe
{
    /// <summary>
    /// 0.4.0 test driver (IL2CPP) for the bots: the boot commands of the old Mono probe, same line protocol
    /// (one command per line, one JSON line back) on 127.0.0.1 only. Test copies only, never the owner's install.
    /// Port: -probeport N (default 47811). Commands: ping, status, saves, load, missions, endless, continue, tomenu,
    /// frames, coopui, log, quit.
    /// </summary>
    [BepInPlugin(Guid, "DINAO Probe 67", "0.4.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "coop.dinao.probe67";
        internal static StreamWriter File;
        internal static int Port = 47811;

        public override void Load()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i].ToLowerInvariant() == "-probeport" && int.TryParse(args[i + 1], out int p)) Port = p;
            File = new StreamWriter(Path.Combine(Paths.BepInExRootPath, "dinao_probe.log"), false, new UTF8Encoding(false)) { AutoFlush = true };
            Write($"probe67 start {DateTime.Now:yyyy-MM-dd HH:mm:ss} unity {Application.unityVersion} product '{Application.productName}' port {Port}");
            ClassInjector.RegisterTypeInIl2Cpp<ProbeRunner>();
            var go = new GameObject("DinaoProbe67Runner") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<ProbeRunner>();
            new Thread(Listen) { IsBackground = true, Name = "dinao-probe67" }.Start();
        }

        internal static void Write(string line)
        {
            try { File?.WriteLine($"[{Time.frameCount,7}] {line}"); } catch { }
        }

        internal static readonly ConcurrentQueue<(string line, Action<string> reply)> Inbox = new ConcurrentQueue<(string, Action<string>)>();

        private static void Listen()
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, Port);
                l.Start();
                Write($"driver listening on 127.0.0.1:{Port}");
                while (true)
                {
                    var c = l.AcceptTcpClient();
                    new Thread(() => Serve(c)) { IsBackground = true }.Start();
                }
            }
            catch (Exception e) { Write("driver listener stopped: " + e.Message); }
        }

        private static void Serve(TcpClient client)
        {
            try
            {
                using (client)
                using (var s = client.GetStream())
                using (var r = new StreamReader(s, Encoding.UTF8))
                using (var w = new StreamWriter(s, new UTF8Encoding(false)) { AutoFlush = true })
                {
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        var done = new ManualResetEventSlim();
                        string answer = null;
                        Inbox.Enqueue((line, a => { answer = a; done.Set(); }));
                        if (!done.Wait(30000)) answer = "{\"ok\":false,\"error\":\"timeout\"}";
                        w.WriteLine(answer);
                    }
                }
            }
            catch (Exception e) { Write("driver client: " + e.Message); }
        }
    }

    public class ProbeRunner : MonoBehaviour
    {
        public ProbeRunner(IntPtr p) : base(p) { }

        private static float _fps = 60f;
        private static readonly List<float> Frames = new List<float>();

        private void Update()
        {
            // Application.runInBackground is read-only in this interop; the game keeps running unfocused (check: status fps)
            if (Time.unscaledDeltaTime > 0f) _fps = _fps * 0.95f + 0.05f / Time.unscaledDeltaTime;
            if (Frames.Count < 20000) Frames.Add(Time.unscaledDeltaTime * 1000f);
            while (Plugin.Inbox.TryDequeue(out var item))
            {
                string reply;
                try { reply = Handle(item.line.Trim()); }
                catch (Exception e) { reply = Json.Obj(("ok", false), ("error", (e.InnerException ?? e).ToString())); }
                if (reply == null) Forward(item.line.Trim(), item.reply); // answered later from the mod's game world
                else item.reply(reply);
            }
        }

        private static T Find<T>() where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
        {
            var all = Resources.FindObjectsOfTypeAll(Il2CppType.Of<T>());
            return all != null && all.Length > 0 ? all[0].TryCast<T>() : null;
        }

        private static T Live<T>() where T : Component
        {
            foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppType.Of<T>()))
            {
                var c = o.TryCast<T>();
                if (c != null && c.gameObject.scene.IsValid()) return c;
            }
            return null;
        }

        private static Type CoopType(string name) =>
            AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType(name)).FirstOrDefault(x => x != null);

        private static string Handle(string line)
        {
            var a = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) return Json.Obj(("ok", false), ("error", "empty"));
            switch (a[0])
            {
                case "ping": return Json.Obj(("ok", true), ("frame", Time.frameCount));
                case "status": return Status();
                case "log": Plugin.Write("bot: " + line.Substring(3).Trim()); return Json.Obj(("ok", true));
                case "saves":
                {
                    string dir = Path.Combine(Application.persistentDataPath, "DNOPersistentData");
                    var names = Directory.Exists(dir)
                        ? Directory.GetFiles(dir, "*.dat").Select(Path.GetFileNameWithoutExtension).OrderBy(x => x).ToList()
                        : new List<string>();
                    bool ready = Find<SavedGames>() != null;
                    return Json.Obj(("ok", ready), ("saves", string.Join(" | ", names)), ("error", ready ? "" : "no SavedGames object yet"));
                }
                case "load":
                {
                    string name = line.Substring(5).Trim();
                    var sg = Find<SavedGames>();
                    if (sg == null) return Json.Obj(("ok", false), ("error", "no SavedGames object"));
                    Plugin.Write($"driver: LoadGame('{name}')");
                    sg.LoadGame(name);
                    return Json.Obj(("ok", true));
                }
                case "missions":
                {
                    var cfg = Find<ScriptableObjectDefinitions.CommonConfigurationDefinition>();
                    if (cfg == null) return Json.Obj(("ok", false), ("error", "no CommonConfigurationDefinition"));
                    var sb = new StringBuilder();
                    foreach (var m in cfg.endlessMissions) sb.Append($"{m.missionId}:{m.name}:{m.faction}:{m.type}; ");
                    return Json.Obj(("ok", true), ("endless", sb.ToString()), ("tutorial", cfg.tutorialMission != null ? cfg.tutorialMission.missionId : -1));
                }
                case "endless":
                {
                    // "endless <missionId>": new endless game on that mission's map (from the main menu)
                    var cfg = Find<ScriptableObjectDefinitions.CommonConfigurationDefinition>();
                    var menu = UI.MainMenuScripts.MainMenu._instance ?? Find<UI.MainMenuScripts.MainMenu>();
                    if (cfg == null || menu == null) return Json.Obj(("ok", false), ("error", "no config or main menu"));
                    int id = int.Parse(a[1]);
                    ScriptableObjectDefinitions.MissionConfiguration mission = null;
                    foreach (var m in cfg.endlessMissions) if (m.missionId == id) mission = m;
                    if (mission == null) return Json.Obj(("ok", false), ("error", "no endless mission " + id));
                    Plugin.Write($"driver: NewEndlessGame({id} {mission.name})");
                    menu.NewEndlessGame(mission, new ScriptableObjectDefinitions.ConfigOverrides.EndlessOverride());
                    return Json.Obj(("ok", true), ("name", mission.name));
                }
                case "continue":
                {
                    // 0.4.0: _instance and _startAction are interop properties
                    var inst = UI.LoadingProgressBar._instance;
                    if (inst == null) return Json.Obj(("ok", false), ("error", "no loading screen"));
                    var act = inst._startAction;
                    if (act == null) return Json.Obj(("ok", false), ("error", "start action not set yet"));
                    inst._startAction = null;
                    act.Invoke();
                    Plugin.Write("driver: continue");
                    return Json.Obj(("ok", true));
                }
                case "tomenu":
                {
                    var m = typeof(UI.New.UIViewManager).GetMethod("QuitToMenu", BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    if (m == null) return Json.Obj(("ok", false), ("error", "no UIViewManager.QuitToMenu"));
                    object target = m.IsStatic ? null : (object)UI.New.UIViewManager._instance;
                    if (!m.IsStatic && target == null) return Json.Obj(("ok", false), ("error", "no UIViewManager instance"));
                    Plugin.Write("driver: QuitToMenu");
                    m.Invoke(target, null);
                    return Json.Obj(("ok", true));
                }
                case "frames":
                {
                    var l = new List<float>(Frames); Frames.Clear();
                    if (l.Count == 0) return Json.Obj(("ok", true), ("n", 0));
                    var so = l.OrderBy(x => x).ToList();
                    float P(float q) => so[Math.Min(so.Count - 1, (int)(q * so.Count))];
                    return Json.Obj(("ok", true), ("n", l.Count), ("avg", l.Average()), ("p50", P(.5f)), ("p95", P(.95f)), ("p99", P(.99f)),
                        ("max", so[so.Count - 1]), ("over25", l.Count(x => x > 25)));
                }
                case "coopui":
                {
                    // "coopui host|join <code>|state|...": the co-op menu's actions (bots cannot click IMGUI)
                    var t = CoopType("DinaoCoop.CoopMenu");
                    if (t == null) return Json.Obj(("ok", false), ("error", "co-op mod not loaded"));
                    var names = new Dictionary<string, string> { ["host"] = "Host", ["join"] = "Join", ["openjoin"] = "OpenJoin", ["friends"] = "Friends",
                        ["mycode"] = "MyCode", ["state"] = "State", ["presence"] = "Presence", ["invite"] = "Invite", ["joinrequest"] = "JoinRequest",
                        ["page"] = "OpenPage", ["close"] = "ClosePage", ["press"] = "Press", ["buttons"] = "Buttons", ["traffic"] = "TrafficReport" };
                    if (a.Length < 2 || !names.TryGetValue(a[1].ToLowerInvariant(), out var mname)) return Json.Obj(("ok", false), ("error", "unknown coopui action"));
                    var m = t.GetMethod(mname, BindingFlags.Static | BindingFlags.Public);
                    if (m == null) return Json.Obj(("ok", false), ("error", "no CoopMenu." + mname));
                    string arg = a.Length > 2 ? line.Substring(line.IndexOf(a[1]) + a[1].Length).Trim() : "";
                    object r = m.Invoke(null, m.GetParameters().Length == 1 ? new object[] { arg } : null);
                    return Json.Obj(("ok", true), ("result", r?.ToString() ?? ""));
                }
                case "campaign":
                {
                    // campaign tree: "id name [faction] ONLYCUTSCENE? cutscene? -> next ids"
                    var cfg = Find<ScriptableObjectDefinitions.CommonConfigurationDefinition>();
                    if (cfg == null) return Json.Obj(("ok", false), ("error", "no config"));
                    var l = new List<string>();
                    foreach (var n in cfg.campaignMissionTree.nodes)
                    {
                        if (n.config == null) { l.Add(n.name + " (no config)"); continue; }
                        var nx = new List<string>(); foreach (var x in n.nextMissionsLinks) nx.Add(x.nextMission + (x.byTrigger ? "*" : ""));
                        bool cut = n.config.difficulties != null && n.config.difficulties.Length > 0 && n.config.difficulties[0].HasCutScenes;
                        l.Add($"{n.config.missionId} {n.name} [{n.faction}] {(n.config.onlyCutscene ? "ONLYCUTSCENE " : "")}{(cut ? "cutscene " : "")}-> {string.Join(",", nx)}");
                    }
                    return Json.Obj(("ok", true), ("list", string.Join("~", l)));
                }
                case "specials":
                {
                    // challenge maps (Special Missions): "block|internal|title ~ id title type diffs cutscene ; ..."
                    var cfg = Find<ScriptableObjectDefinitions.CommonConfigurationDefinition>();
                    if (cfg == null) return Json.Obj(("ok", false), ("error", "no config"));
                    var l = new List<string>();
                    foreach (var bl in cfg.specialMissionBlocks)
                    {
                        var ms = new List<string>();
                        if (bl.missions != null)
                            foreach (var m in bl.missions)
                            {
                                if (m == null) { ms.Add("null"); continue; }
                                string t; try { t = UI.LocalizationStrings.GetMissionsString(m.missionTitle); } catch (Exception) { t = m.missionTitle; }
                                bool cut = m.difficulties != null && m.difficulties.Length > 0 && m.difficulties[0].HasCutScenes;
                                ms.Add($"{m.missionId} {t} [{m.type}] d{m.difficulties?.Length ?? 0}{(cut ? " cutscene" : "")}{(m.onlyCutscene ? " ONLYCUTSCENE" : "")}");
                            }
                        string bt; try { bt = UI.LocalizationStrings.GetMissionsString(bl.blockTitle); } catch (Exception) { bt = bl.blockTitle; }
                        l.Add($"{bl.name}|{(bl.isInternal ? "internal" : "public")}|{bt} = " + string.Join(" ; ", ms));
                    }
                    return Json.Obj(("ok", true), ("list", string.Join("~", l)));
                }
                case "spstart":
                {
                    // "spstart <missionId> [difficulty]": the challenge panel's start button (SpecialMissionsPanel.StartMission)
                    var cfg = Find<ScriptableObjectDefinitions.CommonConfigurationDefinition>();
                    if (cfg == null) return Json.Obj(("ok", false), ("error", "no config"));
                    int id = int.Parse(a[1]), d = a.Length > 2 ? int.Parse(a[2]) : 0;
                    ScriptableObjectDefinitions.MissionConfiguration mc = null;
                    foreach (var bl in cfg.specialMissionBlocks) if (bl.missions != null) foreach (var m in bl.missions) if (m != null && m.missionId == id) mc = m;
                    if (mc == null) return Json.Obj(("ok", false), ("error", "no special mission " + id));
                    UI.MainMenuScripts.SpecialMissionsPanel sp = null;
                    foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppType.Of<UI.MainMenuScripts.SpecialMissionsPanel>()))
                    { var c = o.TryCast<UI.MainMenuScripts.SpecialMissionsPanel>(); if (c != null && c.gameObject.scene.IsValid()) { sp = c; break; } }
                    if (sp == null) return Json.Obj(("ok", false), ("error", "no SpecialMissionsPanel"));
                    sp._chosenMissionConfiguration = mc;
                    var pd = UI.Profiles.CurrentProfileData;
                    pd.lastChosenMissionId = new Il2CppSystem.Nullable<int>(id);
                    pd.lastChosenMissionDifficulty = new Il2CppSystem.Nullable<int>(d);
                    sp.StartMission();
                    return Json.Obj(("ok", true), ("mission", id), ("difficulty", d));
                }
                case "campmap":
                {
                    // "campmap open [i]" = the menu's campaign button; "campmap state" = map shown?
                    var mm = Live<UI.MainMenuScripts.MainMenu>();
                    if (mm == null) return Json.Obj(("ok", false), ("error", "no main menu"));
                    if (a.Length > 1 && a[1] == "open") mm.OpenCampaignMap(a.Length > 2 ? int.Parse(a[2]) : 0);
                    var map = mm.campaignMap;
                    return Json.Obj(("ok", true), ("open", map != null && map.gameObject.activeSelf));
                }
                case "mapstart":
                {
                    // "mapstart <missionId> [difficulty]": the start button on the campaign map
                    var map = Live<CampaignMap>();
                    if (map == null) return Json.Obj(("ok", false), ("error", "no map"));
                    map._chosenMissionIndex = int.Parse(a[1]);
                    map.StartCampaignGame(a.Length > 2 ? int.Parse(a[2]) : 0, new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int>(0));
                    return Json.Obj(("ok", true));
                }
                case "cutscene":
                {
                    // "cutscene state|skip|pause": skip = CutScene.Skip (skip key held), pause = the pause key
                    string op = a.Length > 1 ? a[1] : "state";
                    if (op == "skip") CutScene.Skip();
                    var ci = CutScene._instance;
                    if (op == "pause" && ci != null) ci.TogglePause();
                    bool paused = ci != null && ci._isPaused;
                    var d = ci == null ? null : ci._playableDirector;
                    string dir = d == null ? "" : $"{d.state} t={d.time:0.0}";
                    return Json.Obj(("ok", true), ("inPlay", CutScene.InPlay), ("paused", paused), ("dir", dir));
                }
                case "winlose":
                {
                    // "winlose" = is the win/lose screen open; "winlose skip" = the player's click (SkipWinLoseWithCheck)
                    if (a.Length > 1 && a[1] == "skip") UI.New.UIViewManager.SkipWinLoseWithCheck();
                    var vm = UI.New.UIViewManager._instance;
                    var wp = vm == null ? null : vm._winPanel;
                    return Json.Obj(("ok", true), ("open", Il2CppSystems.GameStateSystems.GameState.UIState.winLosePanelOpened), ("panel", wp != null && wp.gameObject.activeInHierarchy));
                }
                case "sbstart":
                {
                    // "sbstart state|show|go [preset]": a fresh sandbox from the main menu (SandboxPanel.StartMission),
                    // optionally with the attacks of wave preset N (the attacks panel's preset list), so waves come.
                    UI.Sandbox.SandboxPanel sp = null;
                    foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppType.Of<UI.Sandbox.SandboxPanel>()))
                    { var c = o.TryCast<UI.Sandbox.SandboxPanel>(); if (c != null && c.gameObject.scene.IsValid()) { sp = c; break; } }
                    UI.Sandbox.SandboxAttacksSetupPanel pn = null;
                    foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppType.Of<UI.Sandbox.SandboxAttacksSetupPanel>()))
                    { var c = o.TryCast<UI.Sandbox.SandboxAttacksSetupPanel>(); if (c != null && c.gameObject.scene.IsValid()) { pn = c; break; } }
                    var log = new List<string>();
                    string op = a.Length > 1 ? a[1] : "state";
                    if (sp == null) return Json.Obj(("ok", false), ("error", "no SandboxPanel"), ("attacksPanel", pn != null));
                    if (op == "show" || op == "go") { sp.Show(); log.Add("show"); }
                    if (op == "go" && a.Length > 2)
                    {
                        // the main menu has no attacks panel: the presets come from the sandbox global config asset
                        int n = int.Parse(a[2]);
                        ScriptableObjectDefinitions.ConfigOverrides.SandboxGlobalConfig gc = null;
                        foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppType.Of<ScriptableObjectDefinitions.ConfigOverrides.SandboxGlobalConfig>()))
                        { gc = o.TryCast<ScriptableObjectDefinitions.ConfigOverrides.SandboxGlobalConfig>(); if (gc != null) break; }
                        var pr = gc?.attackPresets;
                        if (pr == null || n >= pr.Length) return Json.Obj(("ok", false), ("error", "no preset " + n + " (global config " + (gc != null) + ")"));
                        var set = UI.Sandbox.SandboxAttackSet.FromConfig(pr[n].config);
                        Il2CppSystems.GameStateSystems.GameState.SandboxAttackSet = set;
                        log.Add("state set " + (set.attacks?.Length ?? -1) + " preset " + pr[n].name);
                    }
                    if (op == "go") { sp.StartMission(); log.Add("start"); }
                    if (op == "set") { log.Add("attacks " + (Il2CppSystems.GameStateSystems.GameState.SandboxAttackSet?.attacks?.Length ?? -1)); }
                    var st = Il2CppSystems.GameStateSystems.GameState.SandboxAttackSet;
                    return Json.Obj(("ok", true), ("log", string.Join("; ", log)), ("panelActive", sp.gameObject.activeInHierarchy), ("attacksPanel", pn != null),
                        ("stateAttacks", st?.attacks?.Length ?? -1));
                }
                case "shot":
                {
                    // "shot <name>": in-game screenshot of this copy's own window (never the desktop) into its BepInEx folder
                    string f = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, (a.Length > 1 ? a[1] : "shot") + ".png");
                    var tex = ScreenCapture.CaptureScreenshotAsTexture();
                    if (tex == null) return Json.Obj(("ok", false), ("error", "no texture"));
                    byte[] png = ImageConversion.EncodeToPNG(tex);
                    UnityEngine.Object.Destroy(tex);
                    File.WriteAllBytes(f, png);
                    return Json.Obj(("ok", true), ("file", f), ("bytes", png.Length));
                }
                case "mpanel":
                {
                    // "mpanel [toggle|hide|show]": the in-level mission panel (UIState.missionPanelOpened) and how much screen it covers
                    MissionPanel mp = null;
                    foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppType.Of<MissionPanel>()))
                    { var c = o.TryCast<MissionPanel>(); if (c != null && c.gameObject.scene.IsValid()) { mp = c; break; } }
                    bool before = Il2CppSystems.GameStateSystems.GameState.UIState.missionPanelOpened;
                    if (mp == null) return Json.Obj(("ok", false), ("error", "no MissionPanel"), ("flag", before));
                    string op = a.Length > 1 ? a[1] : "state";
                    if (op == "toggle") mp.Toggle();
                    else if (op == "show") mp.Show();
                    else if (op == "hide") mp.Hide(null);
                    var rts = new StringBuilder();
                    foreach (var rt in mp.GetComponentsInChildren<RectTransform>(false))
                    {
                        if (rts.Length > 600) break;
                        var r = rt.rect;
                        if (r.width * r.height < 0.05f * Screen.width * Screen.height) continue;
                        var wc = new Vector3[4]; rt.GetWorldCorners(wc);
                        rts.Append($"{rt.name}:{wc[0].x:0}..{wc[2].x:0}x{wc[0].y:0}..{wc[2].y:0}; ");
                    }
                    return Json.Obj(("ok", true), ("flagBefore", before), ("flag", Il2CppSystems.GameStateSystems.GameState.UIState.missionPanelOpened),
                        ("active", mp.gameObject.activeInHierarchy), ("screen", $"{Screen.width}x{Screen.height}"), ("big", rts.ToString()));
                }
                case "quit": Application.Quit(); return Json.Obj(("ok", true));
                default: return null; // ECS commands (census, economy, cmd, ...): DinaoCoop.TestApi
            }
        }

        private static System.Reflection.MethodInfo _submit;

        /// <summary>0.4.0: commands that need ECS go to the co-op mod's TestApi (it has the raw ECS access).</summary>
        private static void Forward(string line, Action<string> reply)
        {
            _submit ??= CoopType("DinaoCoop.TestApi")?.GetMethod("Submit", BindingFlags.Static | BindingFlags.Public);
            if (_submit == null) { reply(Json.Obj(("ok", false), ("error", "unknown command (no co-op mod TestApi)"))); return; }
            try { _submit.Invoke(null, new object[] { line, reply }); }
            catch (Exception e) { reply(Json.Obj(("ok", false), ("error", (e.InnerException ?? e).Message))); }
        }

        private static string Status()
        {
            var parts = new List<(string, object)>
            {
                ("ok", true), ("frame", Time.frameCount), ("scene", UnityEngine.SceneManagement.SceneManager.GetActiveScene().name),
                ("screen", $"{Screen.width}x{Screen.height} {Screen.fullScreenMode}"), ("focused", Application.isFocused),
                ("timeScale", Time.timeScale), ("fps", (int)_fps), ("loading", UI.LoadingProgressBar._instance != null),
            };
            // the co-op mod's game world pointer (0 until a game world with UIInputHandler runs)
            var runner = CoopType("DinaoCoop.Runner");
            var gw = runner?.GetField("GameWorld", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null);
            if (gw is IntPtr p) parts.Add(("coopWorld", p != IntPtr.Zero));
            return Json.Obj(parts.ToArray());
        }
    }

    internal static class Json
    {
        public static string Obj(params (string key, object value)[] kv)
        {
            var sb = new StringBuilder("{");
            for (int i = 0; i < kv.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"').Append(kv[i].key).Append("\":");
                var v = kv[i].value;
                if (v is bool b) sb.Append(b ? "true" : "false");
                else if (v is int || v is long) sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
                else if (v is float f) sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
                else sb.Append('"').Append(Escape(v?.ToString() ?? "")).Append('"');
            }
            return sb.Append('}').ToString();
        }

        private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "");
    }
}
