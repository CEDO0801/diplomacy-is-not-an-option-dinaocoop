using System;
using System.Collections.Generic;
using HarmonyLib;
using DinaoCoop.Json;

namespace DinaoCoop
{
    /// <summary>
    /// Boss health bar (UI BossHp). Found 2026-12-13 (run m9xb, mission 9bx): the host's mission script shows the bar
    /// when the boss is hurt, the guest's does not (the guest's boss HP comes from the mirror, not from damage events).
    /// Host: Show/SetHP/Hide are forwarded ("bossbar"). Guest: the same calls on its own BossHp. Owner: port chat.
    /// </summary>
    internal static class BossBarSync
    {
        private static bool Host => Plugin.Role == Role.Host && Features.On("bossbar") && (Plugin.Net?.Connected ?? false);
        private static bool Guest => Plugin.Role == Role.Guest && Features.On("bossbar");
        private static int _logged, _lastHp = int.MinValue;
        private static float _hpAt, _stateAt;
        // host: what the bar shows now (resent every 3 s while shown: a guest that was loading or joined late gets it,
        // and the last value the 0.25 s throttle skipped arrives too)
        private static bool _shown;
        private static string _icon = "", _name = "";
        private static int _a, _b, _cur = int.MinValue;
        private static Dictionary<string, UnityEngine.Sprite> _sprites;
        private static void Log(string s) { if (_logged++ < 40) Plugin.Write("bossbar: " + s); }
        /// <summary>Tests (any role, also "-coop solo"): how often the game itself called Show/SetHP/Hide, and the last Show.</summary>
        internal static int ShowCalls, HpCalls, HideCalls;
        internal static string LastShow = "";

        private static void Send(JObject j)
        {
            try { j["t"] = "bossbar"; Plugin.Net.Send(Replay.Line(j)); }
            catch (Exception ex) { Log("send: " + ex.Message); }
        }

        [HarmonyPatch(typeof(BossHp), "Show")]
        private static class ShowPatch
        {
            // Show(icon, name, max, current) (m9xe log: "show Emperor Deer 500 250"); the script calls SetHP only sometimes,
            // so the current value of Show is the bar value until the next SetHP
            private static void Postfix(UnityEngine.Sprite __0, string __1, int __2, int __3)
            {
                if (ShowCalls++ == 0 || Plugin.SoloTest && ShowCalls % 300 == 1) Plugin.Write($"bossbar: game Show {__1} {__2} {__3} (call {ShowCalls})");
                LastShow = $"{__1} {__2} {__3}";
                if (!Host) return;
                string icon = "";
                try { icon = __0 != null ? __0.name : ""; } catch (Exception) { }
                // the mission script calls Show every frame during the fight (m9xd): forward only a change
                if (_shown && icon == _icon && (__1 ?? "") == _name && __2 == _a && __3 == _b) return;
                _lastHp = int.MinValue;
                _shown = true; _icon = icon; _name = __1 ?? ""; _a = __2; _b = __3; _cur = __3; _stateAt = UnityEngine.Time.realtimeSinceStartup;
                Send(new JObject { ["op"] = "show", ["icon"] = icon, ["n"] = __1 ?? "", ["a"] = __2, ["b"] = __3 });
                Log($"host show {__1} {__2} {__3} icon {icon}");
            }
        }

        [HarmonyPatch(typeof(BossHp), "SetHP")]
        private static class HpPatch
        {
            private static void Postfix(int __0)
            {
                HpCalls++;
                if (!Host) return;
                _cur = __0;
                if (__0 == _lastHp) return;
                float now = UnityEngine.Time.realtimeSinceStartup;
                if (__0 > 0 && now - _hpAt < 0.25f) return; // during a fight the script sets it every frame
                _lastHp = __0; _hpAt = now;
                Send(new JObject { ["op"] = "hp", ["v"] = __0 });
            }
        }

        [HarmonyPatch(typeof(BossHp), "Hide")]
        private static class HidePatch
        {
            private static void Postfix()
            {
                HideCalls++;
                if (!Host || !_shown) return; // and Hide every frame while the boss waits (m9xd)
                _shown = false;
                Send(new JObject { ["op"] = "hide" });
                Log("host hide");
            }
        }

        /// <summary>Host, main thread (HostApplySystem): every 3 s while the bar is shown, its full state.</summary>
        public static void HostTick()
        {
            if (!Host || !_shown) return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now - _stateAt < 3f) return;
            _stateAt = now;
            if (_cur != int.MinValue) _lastHp = _cur;
            Send(new JObject { ["op"] = "state", ["icon"] = _icon, ["n"] = _name, ["a"] = _a, ["b"] = _b, ["v"] = _cur == int.MinValue ? _b : _cur });
        }

        private static BossHp Bar()
        {
            foreach (var o in UnityEngine.Object.FindObjectsOfType<BossHp>(true)) if (o != null) return o;
            return null;
        }

        private static UnityEngine.Sprite Sprite(string name, BossHp bar)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (_sprites == null)
            {
                _sprites = new Dictionary<string, UnityEngine.Sprite>();
                try
                {
                    foreach (var s in UnityEngine.Resources.FindObjectsOfTypeAll<UnityEngine.Sprite>())
                        if (s != null && !_sprites.ContainsKey(s.name)) _sprites[s.name] = s;
                }
                catch (Exception ex) { Log("sprites: " + ex.Message); }
            }
            if (_sprites.TryGetValue(name, out var sp)) return sp;
            try { return bar._icon != null ? bar._icon.sprite : null; } catch (Exception) { return null; }
        }

        /// <summary>Guest, main thread (message dispatch in GuestApplySystem).</summary>
        public static void Received(JObject m)
        {
            if (!Guest) return;
            var bar = Bar();
            if (bar == null) { if ((string)m["op"] != "state") Log("guest: no BossHp"); return; }
            try
            {
                switch ((string)m["op"])
                {
                    case "show":
                        bar.Show(Sprite((string)m["icon"], bar), (string)m["n"], (int)m["a"], (int)m["b"]);
                        Log($"guest show {(string)m["n"]} {(int)m["a"]} {(int)m["b"]}");
                        break;
                    case "hp": bar.SetHP((int)m["v"]); break;
                    case "hide": bar.Hide(); Log("guest hide"); break;
                    case "state":
                        if (!bar.gameObject.activeInHierarchy)
                        {
                            bar.Show(Sprite((string)m["icon"], bar), (string)m["n"], (int)m["a"], (int)m["b"]);
                            Log($"guest show from state {(string)m["n"]}");
                        }
                        bar.SetHP((int)m["v"]);
                        break;
                }
            }
            catch (Exception ex) { Log("guest " + (string)m["op"] + ": " + ex.GetBaseException().Message); }
        }
    }
}
