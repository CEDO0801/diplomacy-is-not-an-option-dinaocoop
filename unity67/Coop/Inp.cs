using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DinaoCoop
{
    /// <summary>0.4.0: the 6.7 build switched active input handling to the Input System package, so
    /// UnityEngine.Input throws (InvalidOperationException). Same calls as the old Input class, read from
    /// Mouse.current / Keyboard.current. Screen coordinates as before (origin bottom left). Owner: port chat.</summary>
    internal static class Inp
    {
        private static bool _errLogged;

        // test driver only (TestApi "vin"): a virtual mouse and keyboard that replaces the real one for the mod's own
        // readers (camera drag, ping). The game itself keeps reading the real devices.
        public static bool Virtual;
        public static Vector3 VPos;
        public static readonly bool[] VBtn = new bool[3];
        public static readonly System.Collections.Generic.HashSet<KeyCode> VKeys = new System.Collections.Generic.HashSet<KeyCode>();

        public static bool GetMouseButton(int button)
        {
            if (Virtual) return button >= 0 && button < 3 && VBtn[button];
            try
            {
                var m = Mouse.current;
                if (m == null) return false;
                switch (button)
                {
                    case 0: return m.leftButton.isPressed;
                    case 1: return m.rightButton.isPressed;
                    case 2: return m.middleButton.isPressed;
                    default: return false;
                }
            }
            catch (Exception e) { Once(e); return false; }
        }

        public static Vector3 mousePosition
        {
            get
            {
                if (Virtual) return VPos;
                try
                {
                    var m = Mouse.current;
                    if (m == null) return Vector3.zero;
                    Vector2 p = m.position.ReadValue();
                    return new Vector3(p.x, p.y, 0f);
                }
                catch (Exception e) { Once(e); return Vector3.zero; }
            }
        }

        public static bool GetKey(KeyCode code)
        {
            if (Virtual) return VKeys.Contains(code);
            try
            {
                var k = Keyboard.current;
                if (k == null) return false;
                var key = Map(code);
                return key != Key.None && k[key].isPressed;
            }
            catch (Exception e) { Once(e); return false; }
        }

        // 0.4.1 (#19): a key went down this frame. Stable within one frame (OnGUI asks several times per frame).
        // Virtual mode (test bots): edge from VKeys between frames.
        private static readonly Dictionary<KeyCode, (int frame, bool down, bool was)> _edge = new Dictionary<KeyCode, (int, bool, bool)>();
        public static bool GetKeyDown(KeyCode code)
        {
            int f = UnityEngine.Time.frameCount;
            if (_edge.TryGetValue(code, out var e) && e.frame == f) return e.down;
            bool now, down;
            if (Virtual) { now = VKeys.Contains(code); down = now && !e.was; }
            else
            {
                now = GetKey(code);
                try { var k = Keyboard.current; var key = Map(code); down = k != null && key != Key.None && k[key].wasPressedThisFrame; }
                catch (Exception ex) { Once(ex); down = false; }
            }
            _edge[code] = (f, down, now);
            return down;
        }

        private static Key Map(KeyCode c)
        {
            switch (c)
            {
                case KeyCode.LeftControl: return Key.LeftCtrl;
                case KeyCode.RightControl: return Key.RightCtrl;
                case KeyCode.Return: return Key.Enter;
                case KeyCode.KeypadEnter: return Key.NumpadEnter;
                case KeyCode.LeftCommand: return Key.LeftMeta;
                case KeyCode.RightCommand: return Key.RightMeta;
            }
            string n = c.ToString();
            if (n.StartsWith("Alpha")) n = "Digit" + n.Substring(5);
            else if (n.StartsWith("Keypad")) n = "Numpad" + n.Substring(6);
            return Enum.TryParse(n, out Key k) ? k : Key.None;
        }

        private static void Once(Exception e)
        {
            if (_errLogged) return;
            _errLogged = true;
            Plugin.Write("input: Input System read failed (logged once): " + (e.InnerException ?? e).Message);
        }
    }
}

namespace DinaoCoop
{
    /// <summary>0.4.0 (port chat): runs after GroundOverridePatch (Spells.cs). While a ground override is active
    /// (host replays a guest build, or the test api points the guest), the cursor flags must describe the override
    /// point, not this player's real mouse: the 6.7 construction check rejects the place when the real mouse is
    /// outside the playable world or in fog (accept2: place False at every spot). The guest already checked fog
    /// on its own screen; fog is shared, so the point counts as visible.</summary>
    [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.InputSystems.PlayerInputSystem), "OnUpdate")]
    [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.Last)]
    internal static class GroundOverrideFlagsPatch
    {
        private static Unity.Mathematics.float2? _last;

        private static void Postfix()
        {
            if (Replay.GroundOverride == null) { _last = null; return; }
            var st = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState;
            bool moved = !_last.HasValue || !_last.Value.Equals(Replay.GroundOverride.Value);
            _last = Replay.GroundOverride;
            if (!moved && st.isInsidePlayableWorld && st.notInFog && !st.isOverGui) return;
            if (moved) st.hasGroundChange = true; // the place check reruns only on a ground change
            st.isInsidePlayableWorld = true;
            st.notInFog = true;
            st.isOverGui = false;
            Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState = st;
        }
    }

    /// <summary>0.4.1 guest camera in the map corner (rejoin run rj2, join 16): while the game window has no focus
    /// (the player waits for the join in another window), the game still reads the cursor and scrolls the camera at
    /// the screen border (PlayerActionConvertJob: border move when the mouse is inside 0..screen size). With a long
    /// join frame the camera flew to (500,500) in one step. 0.4.1: without focus the game setting screenMoveBorders is off
    /// (restored on focus), so the border move never starts; the cursor is not touched. Switch: DINAO_COOP_OFF=focusscroll.</summary>
    [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.InputSystems.PlayerInputSystem), "OnUpdate")]
    [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
    internal static class UnfocusedBorderPatch
    {
        internal static int Blocked;
        internal static float RealX, RealY; // the cursor the game saw before the guard (camera trace)
        internal static float? FakeX; internal static float FakeY;
        internal static float FakeShiftUntil = -1f;

        private static void Postfix()
        {
            if (FakeX.HasValue)
            {
                // test only (TestApi "fakemouse"): the cursor the game reads, as if the player's mouse rested there
                var sf = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState;
                var mf = sf.mousePosition; mf.x = FakeX.Value; mf.y = FakeY;
                sf.mousePosition = mf;
                Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState = sf;
            }
            if (UnityEngine.Time.realtimeSinceStartup < FakeShiftUntil)
            {
                // test only (TestApi "ushift"): Shift held for a moment, as a player holds it while clicking
                var ss = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState;
                ss.isShiftPress = true;
                Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState = ss;
            }
            var m0 = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState.mousePosition;
            RealX = m0.x; RealY = m0.y;
            // 0.4.1 guard 2: the cursor stays untouched (writing -1,-1 crashed the host in bd1); instead the game's own
            // border-scroll setting is switched off while the window has no focus and restored when focus returns.
            try
            {
                var data = Il2CppSystems.GameStateSystems.GameState.Settings?.globalSettings?.data;
                if (data == null) return;
                if (TestNoBorder) { if (data.screenMoveBorders) { data.screenMoveBorders = false; _off = false; Plugin.Write("focus guard: border scroll off for the test run (DINAO_COOP_TESTNOBORDER=1)"); } return; }
                // also during the join: the keyframe frame is long, a cursor resting at the window edge scrolled the camera
                // ~490 m in that one frame (rj5, focused window, cursor 0,30). HoldUntil = keyframe/new world + 3 s.
                bool hold = UnityEngine.Time.realtimeSinceStartup < HoldUntil;
                bool guard = (!UnityEngine.Application.isFocused || hold) && Features.On("focusscroll");
                if (guard)
                {
                    if (!_off && data.screenMoveBorders) { _off = true; data.screenMoveBorders = false; Plugin.Write($"focus guard: border scroll off ({(hold ? "join hold" : "window unfocused")})"); }
                    if (_off)
                    {
                        var b = data.screenMoveBordersSize; float w = UnityEngine.Screen.width, h = UnityEngine.Screen.height;
                        if (m0.x >= 0 && m0.y >= 0 && m0.x <= w && m0.y <= h && (m0.x < b.x || m0.y < b.y || m0.x > w - b.x || m0.y > h - b.y)) Blocked++;
                    }
                }
                else if (_off) { _off = false; data.screenMoveBorders = !TestNoBorder; Plugin.Write("focus guard: border scroll restored"); }
            }
            catch (System.Exception ex) { if (!_err) { _err = true; Plugin.Write("focus guard: " + ex.Message); } }
        }
        private static bool _off, _err;
        internal static float HoldUntil = -1f;
        internal static void Hold(float secs) => HoldUntil = System.Math.Max(HoldUntil, UnityEngine.Time.realtimeSinceStartup + secs);
        internal static bool Off => _off;
        // test only (env DINAO_COOP_TESTNOBORDER=1 or TestApi "noborder"): border scroll stays off, the PC's real cursor
        // resting at a window edge must not scroll a focused test copy (fui2 2026-12-14: guest camera to the map corner)
        internal static bool TestNoBorder = Plugin.TestMode && System.Environment.GetEnvironmentVariable("DINAO_COOP_TESTNOBORDER") == "1";
    }
}
