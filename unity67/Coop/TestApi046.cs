// 0.4.6 (worker "ctrl", playtest 2026-12-21): test commands for the five control items. Test copies only.
//   lat [reset]                 item 3: guest echo times, host waits, the guest commands the host ran (names + param)
//   uiwatch [reset]             item 2: host UI shield counters, open building category
//   prio [id ...]               item 4b: attack priority counters, UnitSearchFilterState of these entities (-1 none)
//   sims                        item 1: puppet-mode systems that are off in this world now, restore runs
//   panel [res W H]             item 5: where the co-op list was drawn, the resource bar, the screen; res = window size
//   uimode                      item 4a: this side's mouse mode (unitActionType, cast type), priority flags of the selection
//   ukeys <PlayerActionType>|all  the game's hotkeys (one action or all) with the Input System key name of each
//   ugrid                       the selection's grid buttons as the hotkeys see them (GridAction cell -> action, param)
//   pausedev                    item 3: the guest puppet clock's delay and smoothed deviation
using System;
using DinaoCoop.Json;
using Unity.Entities;

namespace DinaoCoop
{
    internal static class TestApi046
    {
        private static string Err(string e) => TestApiExt.Err(e);
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }

        private static Entity Ent(string s) { var p = s.Split(':'); var e = new Entity(); e.Index = int.Parse(p[0]); e.Version = int.Parse(p[1]); return e; }

        internal static string Handle(World w, EntityManager em, string[] a)
        {
            if (a.Length == 0) return null;
            switch (a[0])
            {
                case "prio":
                {
                    var f = new JArray();
                    for (int i = 1; i < a.Length; i++) f.Add(PrioLocal.FilterOf(em, Ent(a[i])));
                    return Ok(new JObject { ["own"] = PrioLocal.Own, ["fromHost"] = PrioLocal.FromHost, ["units"] = PrioLocal.Units, ["filters"] = f, ["on"] = Features.On("prilocal") });
                }
                case "sims":
                {
                    int off = SimGuard.CountOff(w, out int known);
                    var offNames = new JArray();
                    foreach (var sy in w.Systems)
                        if (sy != null && !sy.Enabled && System.Array.IndexOf(GuestPuppetSystem.SimSystemNames, sy.GetIl2CppType().Name) >= 0) offNames.Add(sy.GetIl2CppType().Name);
                    return Ok(new JObject { ["off"] = off, ["offNames"] = offNames, ["known"] = known, ["tracked"] = SimGuard.OffCount, ["restoreRuns"] = SimGuard.RestoreRuns,
                        ["lastRestored"] = SimGuard.LastRestored, ["staleDrops"] = SimGuard.StaleDrops, ["role"] = Plugin.Role.ToString(), ["puppets"] = GuestPuppetSystem.Active, ["on"] = Features.On("simrestore") });
                }
                case "ugrid":
                {
                    // UIInputHandler.ConvertGridActions: a GridAction key (param = cell) becomes the button's action in that cell
                    var st = Il2CppSystems.GameStateSystems.GameState.PlayerActionState;
                    var arr = new JArray();
                    for (int i = 0; i < 64; i++)
                    {
                        if (!st.HasGridAction(i)) continue;
                        var cb = st.GetGridAction(i);
                        arr.Add(new JObject { ["cell"] = i, ["action"] = cb.ActionId.ActionType.ToString(), ["param"] = cb.Parameter });
                    }
                    return Ok(new JObject { ["n"] = arr.Count, ["list"] = arr });
                }
            }
            return Menu(a);
        }

        internal static string Menu(string[] a)
        {
            if (a.Length == 0) return null;
            switch (a[0])
            {
                case "lat":
                {
                    if (a.Length > 1 && a[1] == "reset") Lat.Reset();
                    var o = Lat.Stats();
                    o["rtt"] = Math.Round(NetList.Rtt, 1);
                    o["role"] = Plugin.Role.ToString();
                    return Ok(o);
                }
                case "uiwatch":
                    if (a.Length > 1 && a[1] == "reset") HostUiShield.ResetCounters();
                    return Ok(new JObject { ["line"] = HostUiShield.Stats(), ["swaparounds"] = HostUiShield.SwapArounds, ["shielded"] = HostUiShield.Shielded,
                        ["unshields"] = HostUiShield.Unshields, ["forced"] = HostUiShield.Forced, ["guestUiRuns"] = HostUiShield.GuestUiRuns,
                        ["catKicks"] = HostUiShield.CategoryKicks, ["tipsBlocked"] = HostUiShield.TipsBlocked, ["tipsLeaks"] = HostUiShield.TipsLeaks,
                        ["cat"] = Il2CppSystems.GameStateSystems.GameState.UIState.currentBuildingCategoryIndex });
                case "panel":
                {
                    if (a.Length > 3 && a[1] == "res")
                    {
                        int pw = int.Parse(a[2]), ph = int.Parse(a[3]);
                        UnityEngine.Screen.SetResolution(pw, ph, UnityEngine.FullScreenMode.Windowed, new UnityEngine.RefreshRate { numerator = 60, denominator = 1 });
                        Plugin.Write($"test: window size {pw}x{ph}");
                    }
                    if (a.Length > 2 && a[1] == "shot")
                    {
                        // in-game picture of this copy's own window only (never the desktop)
                        string path = string.Join(" ", a, 2, a.Length - 2);
                        var tex = UnityEngine.ScreenCapture.CaptureScreenshotAsTexture();
                        if (tex == null) return Err("no texture");
                        byte[] png = UnityEngine.ImageConversion.EncodeToPNG(tex);
                        UnityEngine.Object.Destroy(tex);
                        System.IO.File.WriteAllBytes(path, png);
                        return Ok(new JObject { ["shot"] = path, ["bytes"] = png.Length });
                    }
                    var r = NetList.LastRect; var b = NetList.LastBar;
                    // the game's own UI pieces the drawn list lies on (test: must stay empty)
                    var over = new JArray();
                    if (r.width > 0)
                        foreach (var (name, gr) in NetList.GameUiIn(-1e9f, r.yMax))
                            if (gr.Overlaps(r)) over.Add($"{name} {gr.xMin:0}..{gr.xMax:0} y {gr.yMin:0}..{gr.yMax:0}");
                    return Ok(new JObject { ["place"] = NetList.LastPlace, ["x"] = r.x, ["y"] = r.y, ["w"] = r.width, ["h"] = r.height,
                        ["barL"] = b.xMin, ["barR"] = b.xMax, ["barTop"] = b.yMin, ["barBottom"] = b.yMax, ["barMiss"] = NetList.BarMiss,
                        ["limit"] = NetList.LastLimit, ["barEnd"] = NetList.LastBarEnd, ["fullScans"] = NetList.FullScans, ["limitBy"] = NetList.LimitBy, ["limitMs"] = NetList.LimitMs, ["overlap"] = over,
                        ["screenW"] = UnityEngine.Screen.width, ["screenH"] = UnityEngine.Screen.height, ["mode"] = NetList.Mode });
                }
                case "uimode":
                {
                    var ui = Il2CppSystems.GameStateSystems.GameState.UIState;
                    var sc = Il2CppSystems.GameStateSystems.GameState.SelectionCommonState;
                    return Ok(new JObject { ["action"] = (int)ui.unitActionType, ["actionName"] = ui.unitActionType.ToString(), ["cast"] = (int)ui.unitCastActionType,
                        ["allNearest"] = sc.AllNearestFilter, ["allStrongest"] = sc.AllStrongestFilter, ["units"] = sc.unitsSelectedCount, ["actlocal"] = Features.On("actlocal") });
                }
                case "ukeys":
                {
                    if (a.Length < 2) return Err("ukeys <PlayerActionType>|all");
                    var at = typeof(Il2CppSystems.InputSystems.PlayerActionGroups.PlayerActionType);
                    int want = a[1] == "all" ? -1 : int.TryParse(a[1], out var w0) ? w0 : (int)Enum.Parse(at, a[1], true);
                    var arr = new JArray();
                    // run r4: all PlayerHotkey assets mix the key presets (cell 6 was G in one run, S in the next). The game
                    // binds only its config's hotkeys with the player's own keys (PlayerInputSystem.Reinitialize).
                    var pim = Il2CppSystems.InputSystems.PlayerInputManager.Instance;
                    var hks = new System.Collections.Generic.List<ScriptableObjectDefinitions.Input.PlayerHotkey>();
                    bool active = pim != null && pim.PlayerHotkeys != null;
                    if (active) foreach (var o in pim.PlayerHotkeys) hks.Add(o);
                    else foreach (var o in UnityEngine.Resources.FindObjectsOfTypeAll<ScriptableObjectDefinitions.Input.PlayerHotkey>()) hks.Add(o);
                    foreach (var o in hks)
                    {
                        if (o == null || want >= 0 && (int)o.playerAction != want) continue;
                        var rb = o.GetRawBinding();
                        if (active) try { rb = pim._hotkeyBindingMap[o.HotkeyId].binding; } catch (Exception) { }
                        int id = rb.buttonId;
                        bool kb = rb.sourceType.ToString() == "Keyboard"; // mouse button ids are no keys
                        // the game reads keyboard ids as KeyCode (PlayerInputSystem: PlayerDevices.GetKey((KeyCode)buttonId)); rkey wants Input System names
                        string code = kb && Enum.IsDefined(typeof(UnityEngine.KeyCode), id) ? ((UnityEngine.KeyCode)id).ToString() : "";
                        string kn = code.StartsWith("Alpha") ? "Digit" + code.Substring(5) : code.StartsWith("Keypad") ? "Numpad" + code.Substring(6) : code;
                        string key = kn != "" && Enum.TryParse(kn, true, out UnityEngine.InputSystem.Key ik) ? ik.ToString() : "";
                        arr.Add(new JObject { ["name"] = o.name, ["action"] = Enum.GetName(at, (int)o.playerAction) ?? ((int)o.playerAction).ToString(), ["param"] = o.actionParameter, ["source"] = rb.sourceType.ToString(), ["button"] = id,
                            ["key"] = key, ["keyCode"] = code, ["event"] = o.interactionEventType.ToString(), ["mod"] = o.modificationType.ToString() });
                    }
                    return Ok(new JObject { ["n"] = arr.Count, ["active"] = active, ["list"] = arr });
                }
                case "pausedev":
                    return Ok(new JObject { ["delay"] = Math.Round(GuestPuppetSystem.DelayNow * 1000.0, 1), ["dev"] = Math.Round(GuestPuppetSystem.DevNow * 1000.0, 1),
                        ["timeScale"] = UnityEngine.Time.timeScale, ["on"] = Features.On("pausedev") });
            }
            return null;
        }
    }
}
