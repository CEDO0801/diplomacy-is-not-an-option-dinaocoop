using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using DinaoCoop.Json;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// Owner's wish (playtest 2026-11-30 #10): Alt + left click (or a short middle click, 2026-12-09) on the ground or the minimap pings the place for both
    /// players. Rings pulse at the place, the minimap flashes (the game's own alert), and when the place is off screen
    /// a marker at the screen edge points there; a click on it moves the camera there. Drawing only, no game state.
    /// </summary>
    public class PingView : MonoBehaviour
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        public static Func<int, bool> Button = Inp.GetMouseButton; // the test driver puts its virtual mouse here
        public static Func<bool> Alt = () => Inp.GetKey(KeyCode.LeftAlt) || Inp.GetKey(KeyCode.RightAlt);
        public static Func<Vector3> Position = () => Inp.mousePosition;

        private class Ping { public float2 Pos; public float At; public string Name; public bool Mine; public int Flashes; }

        private static readonly List<Ping> Pings = new List<Ping>();
        private const float Life = 7f;
        private static bool _down, _mineHeld;
        private static float _blockUntil, _lastSent;
        private static Rect? _marker;
        private Texture2D _ring;
        private GUIStyle _text;
        private Minimap _map;
        public static int Shown; // test: pings received or made

        public PingView(IntPtr p) : base(p) { } // IL2CPP: injected MonoBehaviour needs the IntPtr constructor

        public static void Reset() => Pings.Clear();

        /// <summary>A click that belongs to a ping (or its marker) is none for the game.</summary>
        public static bool Blocks => Plugin.Role != Role.Off && (_mineHeld || Time.realtimeSinceStartup < _blockUntil || OverMarker());

        private static bool OverMarker()
        {
            if (_marker == null) return false;
            var m = Position();
            return _marker.Value.Contains(new Vector2(m.x, Screen.height - m.y));
        }

        private static bool InGame() => Plugin.Role != Role.Off && Plugin.Net != null && Plugin.Net.Connected && !UI.LoadingProgressBar.inProgress
            && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "GameWorld";

        /// <summary>Right after the game's input system, before anything reads a click.</summary>
        public static void AfterInput(float2 ground, bool overGui, bool overMinimap)
        {
            if (!InGame() || !Features.On("ping")) { _down = _mineHeld = false; return; }
            bool down = Button(0);
            if (down && !_down)
            {
                if (OverMarker())
                {
                    _mineHeld = true;
                    var last = Pings.LastOrDefault(p => !p.Mine);
                    var w = World.All.Count > 0 ? GameWorld() : null;
                    if (last != null && w != null) CameraDragPatch.JumpTo(w, last.Pos);
                }
                else if (Alt() && (!overGui || overMinimap) && !PartnerView.WindowOpen())
                {
                    _mineHeld = true;
                    Send(ground, overMinimap);
                }
            }
            if (!down && _mineHeld) { _mineHeld = false; _blockUntil = Time.realtimeSinceStartup + 0.15f; } // also the release
            _down = down;
            MiddleClick(ground, overGui, overMinimap);
        }

        // owner's wish 2026-12-09: a short middle click (no drag) pings too. Holding and dragging the middle button stays
        // the game's camera control (PlayerInputState.isMiddleMousePress), so the game keeps getting the button.
        private static bool _mDown, _mValid;
        private static float _mAt;
        private static Vector3 _mPos;
        private static float2 _mGround;
        private static bool _mMinimap;
        private static void MiddleClick(float2 ground, bool overGui, bool overMinimap)
        {
            bool down = Button(2);
            float now = Time.realtimeSinceStartup;
            if (down && !_mDown)
            {
                _mAt = now; _mPos = Position(); _mGround = ground; _mMinimap = overMinimap;
                _mValid = (!overGui || overMinimap) && !PartnerView.WindowOpen();
            }
            else if (!down && _mDown && _mValid && now - _mAt < 0.35f && (Position() - _mPos).magnitude < 8f)
                Send(_mGround, _mMinimap);
            _mDown = down;
        }

        private static void Send(float2 ground, bool overMinimap)
        {
            if (Time.realtimeSinceStartup - _lastSent <= 0.25f) return;
            _lastSent = Time.realtimeSinceStartup;
            Add(ground, "", true);
            Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "ping", ["x"] = Math.Round(ground.x, 2), ["z"] = Math.Round(ground.y, 2), ["n"] = PartnerView.MyName() }));
            Plugin.Write($"ping sent {ground}{(overMinimap ? " (minimap)" : "")}");
            NetList.Mine[3]++;
        }

        internal static World GameWorld()
        {
            // 0.4.0: GetExistingSystem<T> returns a SystemHandle (a struct), `!= null` was always true and the first world
            // won; the managed system comes from GetExistingSystemManaged (same way as Mirror.cs)
            var ui = Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.GameStateSystems.UIInputHandler>();
            foreach (var w in World.All) if (w.IsCreated && w.GetExistingSystemManaged(ui) != null) return w;
            return null;
        }

        private static void Add(float2 pos, string name, bool mine)
        {
            Pings.RemoveAll(p => p.Mine == mine && math.distance(p.Pos, pos) < 3f);
            Pings.Add(new Ping { Pos = pos, At = Time.realtimeSinceStartup, Name = name, Mine = mine });
            while (Pings.Count > 8) Pings.RemoveAt(0);
            Shown++;
        }

        private void Update()
        {
            try
            {
                while (Incoming.TryDequeue(out var m))
                {
                    if (!InGame()) continue;
                    Add(new float2((float)m["x"], (float)m["z"]), (string)m["n"] ?? "", false);
                    Plugin.Write($"ping received {m["x"]},{m["z"]}");
                }
                if (Pings.Count == 0) return;
                if (!InGame()) { Pings.Clear(); return; }
                float now = Time.realtimeSinceStartup;
                Pings.RemoveAll(p => now - p.At > Life);
                foreach (var p in Pings)
                    if (p.Flashes < 4 && now - p.At >= p.Flashes * 1.4f)
                    {
                        p.Flashes++;
                        if (_map == null) _map = FindObjectOfType<Minimap>();
                        if (_map != null) _map.AddAlertIndicator(p.Pos);
                    }
            }
            catch (Exception ex) { Guard.Report("PingView", ex); }
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            _marker = null;
            if (Pings.Count == 0) return;
            try
            {
                if (!InGame() || PartnerView.WindowOpen()) return;
                var cam = Camera.main;
                if (cam == null) return;
                if (_ring == null) _ring = MakeRing();
                // 0.4.0: GUIStyle setters are stripped, the style comes from GuiCompat (once)
                if (_text == null) _text = GuiCompat.Make(GUI.skin.label, fontSize: 16, fontStyle: FontStyle.Bold, alignment: TextAnchor.MiddleCenter);
                float now = Time.realtimeSinceStartup;
                var old = GUI.color;
                foreach (var p in Pings)
                {
                    float age = now - p.At, fade = Mathf.Clamp01((Life - age) / 1.5f);
                    var col = p.Mine ? new Color(0.35f, 0.85f, 1f) : new Color(1f, 0.8f, 0.15f);
                    var at = new Vector3(p.Pos.x, 0, p.Pos.y);
                    var s = cam.WorldToScreenPoint(at);
                    bool on = s.z > 0 && s.x > 0 && s.x < Screen.width && s.y > 0 && s.y < Screen.height;
                    if (on)
                    {
                        // ring size in pixels from the world, but never tiny: visible when zoomed out too
                        var side = cam.WorldToScreenPoint(at + cam.transform.right * 6f);
                        float unit = Mathf.Max(34f, Mathf.Abs(side.x - s.x));
                        for (int k = 0; k < 3; k++)
                        {
                            float t = Mathf.Repeat(age * 0.9f + k / 3f, 1f);
                            float r = unit * (0.25f + t);
                            GUI.color = new Color(col.r, col.g, col.b, fade * (1f - t));
                            GuiCompat.DrawTex(new Rect(s.x - r, Screen.height - s.y - r * 0.6f, r * 2, r * 1.2f), _ring);
                        }
                        float bob = Mathf.Abs(Mathf.Sin(age * 5f)) * 10f;
                        Label(new Rect(s.x - 120, Screen.height - s.y - 46 - bob, 240, 40), p.Name + "\n▼", col, fade);
                    }
                    else if (!p.Mine)
                    {
                        // off screen: a marker at the edge that blinks and points there
                        var c = new Vector2(Screen.width / 2f, Screen.height / 2f);
                        var d = new Vector2(s.x - c.x, s.y - c.y);
                        if (s.z <= 0) d = -d;
                        if (d.sqrMagnitude < 1f) d = Vector2.up;
                        d.Normalize();
                        float mx = Screen.width / 2f - 90f, my = Screen.height / 2f - 110f;
                        float scale = Mathf.Min(Mathf.Abs(d.x) > 0.001f ? mx / Mathf.Abs(d.x) : 1e9f, Mathf.Abs(d.y) > 0.001f ? my / Mathf.Abs(d.y) : 1e9f);
                        var e = c + d * scale;
                        var box = new Rect(e.x - 70, Screen.height - e.y - 24, 140, 48);
                        _marker = box;
                        GUI.color = new Color(0, 0, 0, 0.55f * fade);
                        GuiCompat.DrawTex(box, Texture2D.whiteTexture);
                        string arrow = Mathf.Abs(d.x) > Mathf.Abs(d.y) ? (d.x > 0 ? "►" : "◄") : (d.y > 0 ? "▲" : "▼");
                        float blink = 0.55f + 0.45f * Mathf.Sin(age * 8f);
                        Label(box, $"{arrow} {p.Name}\nPing", col, fade * blink);
                    }
                }
                GUI.color = old;
            }
            catch (Exception ex) { Guard.Report("PingView.OnGUI", ex); }
        }

        private void Label(Rect r, string text, Color c, float a)
        {
            GUI.color = new Color(0, 0, 0, a);
            GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), text, _text);
            GUI.color = new Color(c.r, c.g, c.b, a);
            GUI.Label(r, text, _text);
        }

        private static Texture2D MakeRing()
        {
            const int n = 128;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Mathf.Sqrt((x - 63.5f) * (x - 63.5f) + (y - 63.5f) * (y - 63.5f));
                    float a = Mathf.Clamp01(1f - Mathf.Abs(d - 54f) / 7f);
                    t.SetPixel(x, y, new Color(1, 1, 1, a));
                }
            t.Apply();
            return t;
        }
    }

    /// <summary>A ping click on the minimap does not move the camera.</summary>
    [HarmonyPatch(typeof(Minimap), "MinimapHandle")]
    internal static class PingMinimapPatch
    {
        private static bool Prefix() => !PingView.Blocks;
    }
}
