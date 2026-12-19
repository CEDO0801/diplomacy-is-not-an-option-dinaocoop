using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using DinaoCoop.Json;
using HarmonyLib;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.1 test commands, group Session/Campaign (see TestApiExt). null = not my command. Test copies only: nothing here
    /// runs unless the probe asks. No Harmony patch on game methods here (host crash 2026-12-14): texts are read from the
    /// screen (TMP/UI scan) and the mod's log lines. Never starts a Steam join, never invites, never prints the clipboard or a Steam id.
    /// Commands (menu and game world unless noted):
    ///   sessstate                         role, link, join flags, rate, rtt, bytes, co-op page fields
    ///   sessjoinv &lt;version&gt;              guest: send the join request with another mod version (version refusal, #8)
    ///   sessdrop                          close this copy's TCP link (the guest reconnects by itself, #7)
    ///   sessguard [n] [driver]            n test throws in a guarded path: Guard.Report (default) or a Driver handler (#108)
    ///   sessstall &lt;ms&gt;                   game world: block the main thread (watchdog line, frame-watch line, #109)
    ///   sesssave &lt;sesstest...&gt;           game world: the save panel's save handler SavedGames.SaveGame (#9)
    ///   sessdelsave &lt;sesstest...&gt;        remove a test save again (only names starting with "sesstest")
    ///   sesscode [set &lt;text&gt;]             the join panel's code field (no valid Steam id accepted, #16)
    ///   sessclip save|restore|has &lt;text&gt;|set &lt;text&gt;|mycode   clipboard for #16 (content never returned)
    ///   sesspress paste|connect|copy      the next repaint clicks EINFÜGEN / VERBINDEN / CODE KOPIEREN (co-op page)
    ///   sessprofile [link]                campaign profile: links, completed missions (#102, #103)
    ///   sessnotice [needle]               active TMP/UI texts with the needle + the co-op overlay notice (no patch)
    ///   sesstrig [kill]                   game world: WaveDestroy trigger counts; kill = host test setup, enemies to 0 HP (#90)
    ///   sesscut state|speed               cutscene: state; speed = a click on the cutscene's speed toggle (#99/#31)
    ///   sessend state|show|click L|R|hide game world: the end-of-campaign window with two test buttons (#101)
    /// </summary>
    internal static class TestApiSession
    {
        private static string Err(string e) => TestApiExt.Err(e);
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }
        private static string Scene() => UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;

        private static readonly FieldInfo CodeF = AccessTools.Field(typeof(CoopMenu), "_code");
        private static readonly FieldInfo JoinOpenF = AccessTools.Field(typeof(CoopMenu), "_joinOpen");
        private static readonly FieldInfo PressF = AccessTools.Field(typeof(CoopMenu), "_press");
        private static readonly FieldInfo ClientF = AccessTools.Field(typeof(Transport), "_client");

        internal static string Handle(World w, EntityManager em, string[] a)
        {
            if (a.Length == 0) return null;
            switch (a[0])
            {
                case "sessstall":
                {
                    // the main thread stops for <ms> inside the TestApi driver handler: the watchdog names it
                    int ms = a.Length > 1 && int.TryParse(a[1], out var m0) ? Math.Max(200, Math.Min(6000, m0)) : 4500;
                    Plugin.Write($"test: main thread blocked for {ms} ms (sessstall)");
                    var t0 = DateTime.UtcNow;
                    System.Threading.Thread.Sleep(ms);
                    return Ok(new JObject { ["ms"] = (int)(DateTime.UtcNow - t0).TotalMilliseconds, ["where"] = Watchdog.Where ?? "" });
                }
                case "sesssave":
                {
                    string name = Rest(a, 1);
                    if (!name.StartsWith("sesstest")) return Err("save name must start with sesstest");
                    var sg = SavedGamesObj();
                    if (sg == null) return Err("no SavedGames object");
                    Plugin.Write($"test: SavedGames.SaveGame('{name}') (the save panel's save)");
                    sg.SaveGame(name);
                    return Ok(new JObject { ["name"] = name, ["role"] = Plugin.Role.ToString() });
                }
                case "sessend": return End(a);
                case "sesstrig": return Trig(w, em, a);
            }
            return Common(a);
        }

        internal static string Menu(string[] a)
        {
            if (a.Length == 0) return null;
            if (a[0] == "sessstall" || a[0] == "sesssave" || a[0] == "sessend" || a[0] == "sesstrig") return Err(a[0] + " needs the game world");
            return Common(a);
        }

        private static string Rest(string[] a, int from) => a.Length > from ? string.Join(" ", a.Skip(from)) : "";

        private static string Common(string[] a)
        {
            ClipAutoRestore();
            switch (a[0])
            {
                case "sessstate": return State();
                case "sessjoinv":
                {
                    if (Plugin.Role != Role.Guest) return Err("guest only");
                    if (!(Plugin.Net?.Connected ?? false)) return Err("not connected");
                    string v = a.Length > 1 ? a[1] : "0.0.0-test";
                    if (v == Plugin.Version) return Err("same version as mine");
                    Plugin.Write($"test: join request with mod version {v} sent (sessjoinv)");
                    Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "join", ["v"] = v }));
                    return Ok(new JObject { ["sent"] = v });
                }
                case "sessdrop":
                {
                    if (Plugin.Net == null) return Err("no transport");
                    if (!(Plugin.Net is Transport) || Plugin.Net.GetType() != typeof(Transport)) return Err("not the TCP transport: " + Plugin.Net.GetType().Name);
                    var c = ClientF?.GetValue(Plugin.Net) as TcpClient;
                    if (c == null) return Err("no TCP client (not connected)");
                    int conn = Plugin.Net.Connection;
                    Plugin.Write($"test: TCP link closed on purpose (sessdrop, connection {conn})");
                    c.Close();
                    return Ok(new JObject { ["connection"] = conn });
                }
                case "sessguard":
                {
                    int n = a.Length > 1 && int.TryParse(a[1], out var n0) ? Math.Max(1, Math.Min(20, n0)) : 5;
                    bool driver = a.Contains("driver");
                    if (driver)
                    {
                        if (!_throwRegistered)
                        {
                            _throwRegistered = true;
                            Driver.On(Slot.SimLast, 905, "TestApiSession.throw", w =>
                            {
                                if (_throwLeft <= 0) return;
                                _throwLeft--; _thrown++;
                                throw new InvalidOperationException("sessguard driver test throw " + _thrown);
                            });
                        }
                        _throwLeft += n;
                        Plugin.Write($"test: {n} throws armed in a driver handler (sessguard)");
                        return Ok(new JObject { ["armed"] = n, ["thrown"] = _thrown });
                    }
                    for (int i = 0; i < n; i++)
                    {
                        try { throw new InvalidOperationException("sessguard test throw " + (i + 1)); }
                        catch (Exception ex) { Guard.Report("TestApiSession.guard", ex); }
                    }
                    return Ok(new JObject { ["thrown"] = n });
                }
                case "sessdelsave":
                {
                    string name = Rest(a, 1);
                    if (!name.StartsWith("sesstest")) return Err("only test saves (sesstest...)");
                    var sg = SavedGamesObj();
                    if (sg == null) return Err("no SavedGames object");
                    sg.RemoveGame(name);
                    Plugin.Write($"test: test save '{name}' removed");
                    return Ok(new JObject { ["removed"] = name });
                }
                case "sesscode":
                {
                    if (a.Length > 1 && a[1] == "set") // "sesscode set" alone empties the field
                    {
                        string t = Rest(a, 2);
                        if (ValidCode(t)) return Err("refused: that looks like a real Steam id (would start a Steam join)");
                        CodeF.SetValue(null, t); // what typing into the field leaves there (GuiCompat.TextField takes real keys only)
                    }
                    return Ok(new JObject { ["code"] = (string)CodeF.GetValue(null) ?? "", ["status"] = CoopMenu.Status ?? "" });
                }
                case "sessclip": return Clip(a);
                case "sesspress":
                {
                    string op = a.Length > 1 ? a[1] : "";
                    string label;
                    if (op == "paste") label = "EINFÜGEN";
                    else if (op == "connect")
                    {
                        if (Plugin.Role != Role.Off) return Err("connect only on a copy without co-op role");
                        if (ValidCode((string)CodeF.GetValue(null) ?? "")) return Err("refused: the code field holds a valid Steam id");
                        label = "VERBINDEN";
                    }
                    else if (op == "copy")
                    {
                        if (Plugin.Role != Role.Host) return Err("copy only on the host");
                        label = "CODE KOPIEREN";
                    }
                    else return Err("sesspress paste|connect|copy");
                    if (!CoopMenu.PageOpen) return Err("co-op page not open");
                    PressF.SetValue(null, label.ToUpperInvariant());
                    return Ok(new JObject { ["press"] = op });
                }
                case "sessprofile": return Profile(a);
                case "sessnotice": return Notice(Rest(a, 1));
                case "sesscut":
                {
                    var ci = CutScene._instance;
                    var o = new JObject { ["inPlay"] = CutScene.InPlay, ["exists"] = ci != null };
                    if (ci == null) return Ok(o);
                    var tg = ci.speedToggle;
                    if (a.Length > 1 && a[1] == "dplay")
                    {
                        // 0.4.1 #99 experiment: does the guest's director run when it is told to play?
                        var pd0 = ci._playableDirector;
                        if (pd0 == null) return Err("no director");
                        pd0.Play();
                        o["dplay"] = true;
                    }
                    if (a.Length > 1 && a[1] == "speed")
                    {
                        if (tg == null) return Err("no speed toggle");
                        // 0.4.1 fcamp6: the control panel hides after the cutscene's afk time; a player moves the mouse / presses a
                        // key first (OnUiUpdate: anyKeyDown -> ShowUI), then the toggle can be clicked. The bot does the same.
                        bool shown = ci.controlPanel != null && ci.controlPanel.activeSelf;
                        if (!shown) { try { ci.ShowUI(); } catch (Exception ex) { o["showErr"] = ex.Message; } }
                        o["panelWasShown"] = shown;
                        // a left click on the toggle, as the EventSystem delivers it (Toggle.OnPointerClick -> onValueChanged)
                        // 0.4.1 fcamp8: the guest's panel was hidden; ShowUI activates it, but in the same frame the toggle can
                        // still count as inactive and Toggle.OnPointerClick then does nothing. Fallback: flip isOn, which runs
                        // the same onValueChanged -> OnSpeedChangeCallback path the click runs.
                        bool live = tg.IsActive() && tg.IsInteractable();
                        o["clickLive"] = live;
                        if (live) tg.OnPointerClick(Click());
                        else tg.isOn = !tg.isOn;
                        o["clicked"] = true;
                    }
                    // 0.4.1 #99 diagnosis: TogglePause pauses only when the director's state is Playing, else it resumes
                    try
                    {
                        var pd = ci._playableDirector;
                        o["dir"] = pd == null ? "null" : pd.state.ToString();
                        o["dirTime"] = pd == null ? -1.0 : Math.Round(pd.time, 2);
                        var vp = ci._player;
                        o["video"] = vp == null ? "null" : (vp.isPlaying ? "playing" : "not playing") + " x" + vp.playbackSpeed;
                        o["vtime"] = vp == null ? -1.0 : Math.Round(vp.time, 2);
                        o["prepared"] = vp != null && vp.isPrepared;
                        // 0.4.1 #99: the guest's start cutscene (played in its menu) stays at director time 0, state Paused.
                        // Is the timeline asset on the director, how long is it, and is the Loadable's target there?
                        var asset = pd?.playableAsset;
                        o["asset"] = asset == null ? "null" : asset.name;
                        o["dur"] = asset == null ? -1.0 : Math.Round(asset.duration, 2);
                        o["dataTarget"] = CutScene._data.timelineAssetReference == null ? "no ref" : (CutScene._data.timelineAssetReference.Target == null ? "null" : "set");
                        o["panel"] = ci.controlPanel != null && ci.controlPanel.activeSelf;
                        o["incSpeed"] = ci._isIncreaseSpeed;
                        o["pauseText"] = ci._pauseText == null ? "null" : ci._pauseText.text; // 0.4.4: KEY NOT FOUND check
                    }
                    catch (Exception ex) { o["diagErr"] = ex.GetBaseException().Message; }
                    o["paused"] = ci._isPaused;
                    o["fast"] = tg != null && tg.isOn;
                    o["toggleOn"] = tg != null && tg.isActiveAndEnabled && tg.interactable;
                    return Ok(o);
                }
            }
            return null;
        }

        // ------------------------------------------------------------------ state

        private static string State()
        {
            var net = Plugin.Net;
            var o = new JObject
            {
                ["role"] = Plugin.Role.ToString(), ["version"] = Plugin.Version, ["solo"] = Plugin.SoloTest, ["scene"] = Scene(),
                ["connected"] = net?.Connected ?? false, ["connection"] = net?.Connection ?? -1, ["transport"] = net?.GetType().Name ?? "",
                ["sent"] = net?.BytesSent ?? -1L, ["recv"] = net?.BytesReceived ?? -1L,
                ["off"] = Features.OffList, ["netlistOn"] = Features.On("netlist"), ["rateKB"] = Plugin.RateKB,
                ["rtt"] = NetList.Rtt, ["lastRtt"] = NetList.LastRtt, ["upKBs"] = NetList.UpKBs, ["downKBs"] = NetList.DownKBs, ["drops"] = NetList.Drops,
                ["guestLeft"] = Join.GuestLeft, ["hostRequested"] = Join.HostRequested, ["expectReload"] = Join.ExpectReload, ["pending"] = Join.Pending != null,
                ["guestReady"] = HostSnapshotSystem.GuestReady, ["puppetActive"] = GuestPuppetSystem.Active, ["norestartBlocked"] = GuestNoRestartPatch.Blocked,
                ["status"] = CoopMenu.Status ?? "", ["page"] = CoopMenu.PageOpen, ["joinOpen"] = JoinOpenF != null && (bool)JoinOpenF.GetValue(null),
                ["code"] = (string)CodeF?.GetValue(null) ?? "", ["press"] = (string)PressF?.GetValue(null) ?? "",
                ["guardThrown"] = _thrown, ["guardArmed"] = _throwLeft, ["clipSaved"] = _clipSaved != null,
            };
            return Ok(o);
        }

        // ------------------------------------------------------------------ guard test

        private static bool _throwRegistered;
        private static int _throwLeft, _thrown;

        // ------------------------------------------------------------------ saves

        private static SavedGames SavedGamesObj()
        {
            SavedGames any = null;
            foreach (var s in UnityEngine.Resources.FindObjectsOfTypeAll<SavedGames>())
            {
                if (s == null) continue;
                if (s.gameObject.scene.IsValid()) return s;
                any ??= s;
            }
            return any;
        }

        // ------------------------------------------------------------------ join code and clipboard

        /// <summary>CoopMenu.Join would start a real Steam join with such a code.</summary>
        private static bool ValidCode(string t) => ulong.TryParse((t ?? "").Trim(), out ulong id) && id >= 0x0110000100000000UL;

        private static string _clipSaved;
        private static float _clipRestoreAt = -1f;

        /// <summary>The owner's clipboard comes back at the latest 20 s after the test changed it, even if the bot died.</summary>
        private static void ClipAutoRestore()
        {
            if (_clipSaved == null || _clipRestoreAt < 0 || UnityEngine.Time.realtimeSinceStartup < _clipRestoreAt) return;
            UnityEngine.GUIUtility.systemCopyBuffer = _clipSaved;
            _clipSaved = null; _clipRestoreAt = -1f;
            Plugin.Write("test: clipboard restored (automatic)");
        }

        private static string Clip(string[] a)
        {
            string op = a.Length > 1 ? a[1] : "";
            string cur = UnityEngine.GUIUtility.systemCopyBuffer ?? "";
            switch (op)
            {
                case "save":
                    if (_clipSaved == null) _clipSaved = cur;
                    _clipRestoreAt = UnityEngine.Time.realtimeSinceStartup + 20f;
                    return Ok(new JObject { ["saved"] = true });
                case "set":
                    if (_clipSaved == null) return Err("sessclip save first");
                    UnityEngine.GUIUtility.systemCopyBuffer = Rest(a, 2);
                    _clipRestoreAt = UnityEngine.Time.realtimeSinceStartup + 20f;
                    return Ok(new JObject { ["set"] = true });
                case "has":
                    return Ok(new JObject { ["same"] = cur == Rest(a, 2) });
                case "mycode":
                {
                    // is the clipboard this copy's join code? (neither value is returned)
                    string code = CoopMenu.MyCode();
                    return Ok(new JObject { ["same"] = code != "" && cur == code, ["codeKnown"] = code != "", ["validCode"] = ValidCode(cur) });
                }
                case "restore":
                    if (_clipSaved == null) return Ok(new JObject { ["restored"] = false });
                    UnityEngine.GUIUtility.systemCopyBuffer = _clipSaved;
                    _clipSaved = null; _clipRestoreAt = -1f;
                    return Ok(new JObject { ["restored"] = true });
            }
            return Err("sessclip save|set <text>|has <text>|mycode|restore");
        }

        // ------------------------------------------------------------------ campaign profile

        private static string Profile(string[] a)
        {
            var pd = UI.Profiles.CurrentProfileData;
            if (pd == null) return Err("no profile");
            var cp = pd.CurrentCampaignProfile;
            var links = new List<int>();
            var missions = new List<int>();
            if (cp?.completedLinks != null) for (int i = 0; i < cp.completedLinks.Count; i++) links.Add(cp.completedLinks[i]);
            if (pd.completedMissionIds != null) for (int i = 0; i < pd.completedMissionIds.Count; i++) missions.Add(pd.completedMissionIds[i]);
            var o = new JObject
            {
                ["index"] = pd.activeCampaignProfileIndex, ["links"] = string.Join(" ", links), ["nlinks"] = links.Count,
                ["nall"] = cp?.allCompletedLinks?.Count ?? -1, ["missions"] = string.Join(" ", missions), ["nmissions"] = missions.Count,
            };
            if (a.Length > 1 && int.TryParse(a[1], out int l))
                o["has"] = links.Contains(l) || (cp?.allCompletedLinks != null && cp.allCompletedLinks.Contains(l));
            return Ok(o);
        }

        // ------------------------------------------------------------------ end of campaign window (#101)

        private static int _endLeft, _endRight;

        private static UI.EndCampaignChoiceWindow EndWindow()
        {
            UI.EndCampaignChoiceWindow any = null;
            foreach (var x in UnityEngine.Resources.FindObjectsOfTypeAll<UI.EndCampaignChoiceWindow>())
            {
                if (x == null) continue;
                if (x.gameObject.scene.IsValid()) return x;
                any ??= x;
            }
            return any;
        }

        private static UnityEngine.EventSystems.PointerEventData Click()
            => new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current) { button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };

        private static string End(string[] a)
        {
            var win = EndWindow();
            if (win == null) return Err("no EndCampaignChoiceWindow");
            string op = a.Length > 1 ? a[1] : "state";
            if (op == "show")
            {
                // test buttons: the window's real actions would end the campaign; these only count
                win.ShowTwoButtons("Test L", "Test R",
                    (UnityEngine.Events.UnityAction)new Action(() => { _endLeft++; Plugin.Write("test: end choice left action ran"); }),
                    (UnityEngine.Events.UnityAction)new Action(() => { _endRight++; Plugin.Write("test: end choice right action ran"); }),
                    null);
            }
            else if (op == "hide") win.Hide();
            else if (op == "click")
            {
                // a left click as the EventSystem delivers it: every pointer-click handler on the button object
                bool right = a.Length > 2 && a[2].ToUpperInvariant() == "R";
                var b = right ? win._rightButton : win._leftButton;
                if (b == null) return Err("no button");
                var ped = Click();
                b.OnPointerClick(ped);
                var trig = b.GetComponent<UnityEngine.EventSystems.EventTrigger>();
                if (trig != null) trig.OnPointerClick(ped);
            }
            var lb = win._leftButton; var rb = win._rightButton; var cv = win._canvas;
            return Ok(new JObject
            {
                ["scene"] = win.gameObject.scene.IsValid(), ["active"] = win.gameObject.activeInHierarchy, ["canvas"] = cv != null && cv.enabled,
                ["leftInteract"] = lb != null && lb.interactable, ["rightInteract"] = rb != null && rb.interactable,
                ["leftRan"] = _endLeft, ["rightRan"] = _endRight,
            });
        }

        // ------------------------------------------------------------------ on-screen texts (no patch, 2026-12-14 rule)

        private static readonly FieldInfo NoticeF = AccessTools.Field(typeof(CoopMenu), "_notice");
        private static readonly FieldInfo NoticeUntilF = AccessTools.Field(typeof(CoopMenu), "_noticeUntil");

        /// <summary>What the player can read right now: active TMP texts and legacy UI texts with the needle, and the
        /// co-op overlay notice. Reads only; no game method is patched.</summary>
        private static string Notice(string needle)
        {
            var arr = new JArray(); int tmp = 0, legacy = 0;
            try
            {
                foreach (var t in UnityEngine.Object.FindObjectsOfType<TMPro.TMP_Text>())
                {
                    if (t == null || !t.isActiveAndEnabled) continue;
                    string s = t.text ?? "";
                    if (needle != "" && s.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    tmp++;
                    if (arr.Count < 6) arr.Add(s.Length > 120 ? s.Substring(0, 120) : s);
                }
            }
            catch (Exception ex) { arr.Add("tmp scan: " + ex.GetType().Name); }
            try
            {
                foreach (var t in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Text>())
                {
                    if (t == null || !t.isActiveAndEnabled) continue;
                    string s = t.text ?? "";
                    if (needle != "" && s.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    legacy++;
                    if (arr.Count < 6) arr.Add(s.Length > 120 ? s.Substring(0, 120) : s);
                }
            }
            catch (Exception ex) { arr.Add("text scan: " + ex.GetType().Name); }
            string ov = "";
            try
            {
                float until = NoticeUntilF == null ? 0f : (float)NoticeUntilF.GetValue(null);
                if (until > UnityEngine.Time.realtimeSinceStartup) ov = (string)NoticeF?.GetValue(null) ?? "";
            }
            catch (Exception) { }
            bool ovHit = ov != "" && (needle == "" || ov.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0);
            return Ok(new JObject { ["needle"] = needle, ["tmp"] = tmp, ["legacy"] = legacy, ["overlay"] = ovHit, ["hits"] = tmp + legacy + (ovHit ? 1 : 0), ["texts"] = arr, ["status"] = CoopMenu.Status ?? "" });
        }

        // ------------------------------------------------------------------ campaign wave triggers (#90)

        /// <summary>"sesstrig": the WaveDestroy entries of this copy's EventTriggersSystem with their pull counts (the
        /// same key as WaveTriggerSync). "sesstrig kill" (host, test setup only): every enemy unit gets currentHealth 0, so
        /// the game's own systems end the wave and pull its WaveDestroy trigger.</summary>
        private static string Trig(World w, EntityManager em, string[] a)
        {
            int killed = -1;
            if (a.Length > 1 && a[1] == "kill")
            {
                if (Plugin.Role == Role.Guest) return Err("kill only on the host (the guest shows the host's units)");
                killed = 0;
                var q = new Ecs.Query(Ecs.RO(Ecs.Ti("Components.Enemy")), Ecs.RW<Components.Health>());
                foreach (var e in q.Entities(em))
                {
                    var h = Ecs.Get<Components.Health>(em, e);
                    if (h.currentHealth <= 0) continue;
                    h.currentHealth = 0; Ecs.Set(em, e, h); killed++;
                }
                Plugin.Write($"test: {killed} enemy units set to 0 health (sesstrig kill)");
            }
            var sys = w?.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.MissionEventsSystems.EventTriggersSystem>())
                ?.TryCast<Il2CppSystems.MissionEventsSystems.EventTriggersSystem>();
            if (sys == null) return Err("no EventTriggersSystem");
            var counts = sys._triggerCounts;
            string pulled = null;
            // 0.4.1 #90: "sesstrig pull <i>" (host, test setup): the host's EventTriggersSystem pulls its i-th WaveDestroy
            // trigger as the wave end does (PullTrigger), so the sync path host -> guest is measured without a full wave
            if (a.Length > 2 && a[1] == "pull" && counts != null)
            {
                if (Plugin.Role == Role.Guest) return Err("pull only on the host");
                int want = int.Parse(a[2]), i = 0;
                var pick = new ScriptableObjectDefinitions.EventTrigger(); bool got = false;
                foreach (var kv in counts)
                    if (kv.Key.type.ToString() == "WaveDestroy" && i++ == want) { pick = kv.Key; got = true; break; }
                if (!got) return Err("no WaveDestroy trigger " + want);
                sys.PullTrigger(pick, false);
                pulled = $"{pick.type}/{pick.time}/{pick.value}/{pick.objectCount}/{pick.objectTagSetId}";
                Plugin.Write($"test: host pulled {pulled} (sesstrig pull)");
            }
            var arr = new JArray(); int sum = 0, n = 0;
            if (counts != null)
                foreach (var kv in counts)
                {
                    var t = kv.Key;
                    if (t.type.ToString() != "WaveDestroy") continue;
                    n++; sum += kv.Value;
                    arr.Add($"{t.type}/{t.time}/{t.value}/{t.objectCount}/{t.objectTagSetId}={kv.Value}");
                }
            int enemies = new Ecs.Query(Ecs.RO(Ecs.Ti("Components.Enemy"))).Entities(em).Length;
            return Ok(new JObject { ["n"] = n, ["sum"] = sum, ["list"] = arr, ["enemies"] = enemies, ["killed"] = killed, ["pulled"] = pulled, ["wavetrigOn"] = Features.On("wavetrig") });
        }
    }
}
