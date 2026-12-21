using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using DinaoCoop.Json;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>0.4.7: what a ping means. 0 is the plain ping of before (no kind on the wire).</summary>
    public enum PingKind { Ping = 0, Attack = 1, Retreat = 2, Move = 3, Help = 4, Upgrade = 5 }

    /// <summary>
    /// Owner's wish (playtest 2026-11-30 #10): Alt + left click (or a short middle click, 2026-12-09) on the ground or the minimap pings the place for both
    /// players. Rings pulse at the place, the minimap flashes (the game's own alert), and when the place is off screen
    /// a marker at the screen edge points there; a click on it moves the camera there. Drawing only, no game state.
    /// 0.4.7 (owner's idea, ideen.md): the ping wheel. Holding Alt + left (0.35 s or a small move) or holding the middle
    /// button still (0.35 s) opens a wheel at the mouse; the direction picks attack, retreat, go here, help or "upgrade this
    /// next", the release sends it, a release in the middle cancels. The other player sees the kind as text and colour
    /// and hears a game sound. A quick Alt click or short middle click stays the plain ping. Moving the held middle
    /// button early stays the game's camera rotation; while the wheel is open the camera does not turn (Spells.cs).
    /// </summary>
    public class PingView : MonoBehaviour
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        public static Func<int, bool> Button = Inp.GetMouseButton; // the test driver puts its virtual mouse here
        public static Func<bool> Alt = () => Inp.GetKey(KeyCode.LeftAlt) || Inp.GetKey(KeyCode.RightAlt);
        public static Func<Vector3> Position = () => Inp.mousePosition;

        private class Ping { public float2 Pos; public float At; public string Name; public bool Mine; public int Flashes; public int Kind; }

        private static readonly List<Ping> Pings = new List<Ping>();
        private const float Life = 7f;
        private static bool _down, _mineHeld;
        private static float _blockUntil, _lastSent;
        private static Rect? _marker;
        private Texture2D _ring, _disc;
        private GUIStyle _text, _wheelText;
        private Minimap _map;
        public static int Shown; // test: pings received or made

        // wheel: thresholds and layout (screen pixels, y up like Input.mousePosition)
        internal const float AltHold = 0.35f, AltMove = 14f, MidHold = 0.35f, MidMove = 8f, Dead = 30f, Radius = 130f, LabelR = 92f;
        /// <summary>Sector order clockwise from the top, 72 degrees each.</summary>
        internal static readonly PingKind[] Sectors = { PingKind.Attack, PingKind.Move, PingKind.Upgrade, PingKind.Help, PingKind.Retreat };
        public static int WheelBtn = -1;         // -1 closed, 0 left (Alt), 2 middle
        public static Vector3 WheelCentre;       // mouse position when the press began
        private static float2 _wGround;
        private static bool _wMinimap;
        private static Entity _wRay;
        public static int WheelOpens, WheelCancels, WheelSent; // test counters
        public static readonly List<string> SoundLog = new List<string>(); // test: sounds this mod played, newest last
        public static bool WheelOpen => WheelBtn >= 0;

        public PingView(IntPtr p) : base(p) { } // IL2CPP: injected MonoBehaviour needs the IntPtr constructor

        public static void Reset() { Pings.Clear(); WheelBtn = -1; }

        /// <summary>A click that belongs to a ping (or its marker, or the open wheel) is none for the game.</summary>
        public static bool Blocks => Plugin.Role != Role.Off && (_mineHeld || WheelOpen || Time.realtimeSinceStartup < _blockUntil || OverMarker());

        private static bool OverMarker()
        {
            if (_marker == null) return false;
            var m = Position();
            return _marker.Value.Contains(new Vector2(m.x, Screen.height - m.y));
        }

        private static bool InGame() => Plugin.Role != Role.Off && Plugin.Net != null && Plugin.Net.Connected && !UI.LoadingProgressBar.inProgress
            && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "GameWorld";

        // Alt + left press waiting for click or wheel
        private static bool _lPending, _lMinimap;
        private static float _lAt;
        private static Vector3 _lPos;
        private static float2 _lGround;
        private static Entity _lRay;

        /// <summary>Right after the game's input system, before anything reads a click.</summary>
        public static void AfterInput(float2 ground, bool overGui, bool overMinimap)
        {
            if (!InGame() || !Features.On("ping")) { _down = _mineHeld = _lPending = false; WheelBtn = -1; return; }
            bool wheel = Features.On("pingwheel");
            if (!wheel && WheelOpen) WheelBtn = -1;
            float now = Time.realtimeSinceStartup;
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
                    if (!wheel || WheelOpen) Send(ground, overMinimap); // before 0.4.7 (and "pingwheel" off): the ping goes on the press
                    else { _lPending = true; _lAt = now; _lPos = Position(); _lGround = ground; _lMinimap = overMinimap; _lRay = RayNow(); }
                }
            }
            if (down && _lPending && !WheelOpen && (now - _lAt >= AltHold || (Position() - _lPos).magnitude >= AltMove))
                OpenWheel(0, _lPos, _lGround, _lMinimap, _lRay);
            if (!down && _mineHeld)
            {
                _mineHeld = false; _blockUntil = now + 0.15f; // also the release
                if (_lPending)
                {
                    _lPending = false;
                    if (WheelBtn == 0) FinishWheel();
                    else Send(_lGround, _lMinimap);
                }
            }
            _down = down;
            MiddleClick(ground, overGui, overMinimap, wheel && Features.On("pingwheelmid"));
        }

        // owner's wish 2026-12-09: a short middle click (no drag) pings too. Holding and dragging the middle button stays
        // the game's camera control (camera rotation by mouse delta), so the game keeps getting the button.
        // 0.4.7: held still for 0.35 s it opens the wheel; moved 8 px first it stays the camera rotation.
        private static bool _mDown, _mValid;
        private static float _mAt;
        private static Vector3 _mPos;
        private static float2 _mGround;
        private static bool _mMinimap;
        private static Entity _mRay;
        private static void MiddleClick(float2 ground, bool overGui, bool overMinimap, bool wheel)
        {
            bool down = Button(2);
            float now = Time.realtimeSinceStartup;
            if (down && !_mDown)
            {
                _mAt = now; _mPos = Position(); _mGround = ground; _mMinimap = overMinimap;
                _mValid = (!overGui || overMinimap) && !PartnerView.WindowOpen();
                _mRay = _mValid && wheel ? RayNow() : Entity.Null;
            }
            else if (down && _mDown && _mValid && wheel && !WheelOpen)
            {
                if ((Position() - _mPos).magnitude >= MidMove) _mValid = false; // a camera rotation: the game's
                else if (now - _mAt >= MidHold) OpenWheel(2, _mPos, _mGround, _mMinimap, _mRay);
            }
            else if (!down && _mDown)
            {
                if (WheelBtn == 2) { FinishWheel(); _blockUntil = now + 0.15f; }
                else if (_mValid && now - _mAt < 0.35f && (Position() - _mPos).magnitude < MidMove) Send(_mGround, _mMinimap);
            }
            _mDown = down;
        }

        internal static Entity? TestRay; // test: the game's ray follows the real mouse, the bot's mouse is virtual

        private static Entity RayNow()
        {
            if (TestRay != null) return TestRay.Value;
            try { return Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState.rayObject; }
            catch (Exception) { return Entity.Null; }
        }

        private static void OpenWheel(int btn, Vector3 centre, float2 ground, bool minimap, Entity ray)
        {
            WheelBtn = btn; WheelCentre = centre; _wGround = ground; _wMinimap = minimap; _wRay = ray;
            WheelOpens++;
            Plugin.Write($"ping wheel open ({(btn == 0 ? "alt" : "middle")})");
            Sound(ui: Audio.UIAudioEvent.Highlight);
        }

        /// <summary>The kind under the mouse, or null in the middle (cancel).</summary>
        internal static PingKind? PickAt(Vector3 mouse)
        {
            var d = new Vector2(mouse.x - WheelCentre.x, mouse.y - WheelCentre.y);
            if (d.magnitude < Dead) return null;
            float deg = math.degrees(math.atan2(d.y, d.x));
            int i = Mathf.RoundToInt((90f - deg) / 72f);
            i = ((i % 5) + 5) % 5;
            return Sectors[i];
        }

        public static PingKind? WheelPick => WheelOpen ? PickAt(Position()) : null;

        private static void FinishWheel()
        {
            var pick = PickAt(Position());
            WheelBtn = -1;
            if (pick == null)
            {
                WheelCancels++;
                Plugin.Write("ping wheel cancel");
                Sound(ui: Audio.UIAudioEvent.CloseClick);
                return;
            }
            var ground = _wGround;
            bool snapped = false;
            if (pick == PingKind.Upgrade) snapped = SnapToBuilding(_wRay, ref ground);
            Send(ground, _wMinimap, pick.Value, snapped);
        }

        /// <summary>"Upgrade this next" sits on the building that was under the mouse (its middle, so both see the same spot).</summary>
        private static bool SnapToBuilding(Entity e, ref float2 ground)
        {
            try
            {
                if (e == Entity.Null) return false;
                var w = GameWorld();
                if (w == null) return false;
                var em = w.EntityManager;
                if (!Safe.Alive(em, e) || !Ecs.Has<BuildingBaseM>(em, e) || !Ecs.Has<LocalTransform>(em, e)) return false;
                var p = Ecs.Get<LocalTransform>(em, e).Position;
                var at = new float2(p.x, p.z);
                if (math.distance(at, ground) > 12f) return false;
                ground = at;
                return true;
            }
            catch (Exception ex) { Plugin.Write("ping snap: " + ex.Message); return false; }
        }

        private static void Send(float2 ground, bool overMinimap, PingKind kind = PingKind.Ping, bool building = false)
        {
            if (Time.realtimeSinceStartup - _lastSent <= 0.25f) return;
            _lastSent = Time.realtimeSinceStartup;
            Add(ground, "", true, (int)kind);
            var msg = new JObject { ["t"] = "ping", ["x"] = Math.Round(ground.x, 2), ["z"] = Math.Round(ground.y, 2), ["n"] = PartnerView.MyName() };
            if (kind != PingKind.Ping) msg["k"] = (int)kind;
            Plugin.Net.Send(Replay.Line(msg));
            Plugin.Write($"ping sent {ground}{(overMinimap ? " (minimap)" : "")}{(kind != PingKind.Ping ? " kind " + kind : "")}{(building ? " (building)" : "")}");
            NetList.Mine[3]++;
            if (kind != PingKind.Ping) { WheelSent++; Sound(ui: Audio.UIAudioEvent.Click); }
        }

        /// <summary>The receiver's sound per kind (2D, the game's own UI and action sounds). The plain ping stays silent.</summary>
        private static void KindSound(int kind)
        {
            switch ((PingKind)kind)
            {
                case PingKind.Attack: Sound(act: Audio.ActionAudioEventType.SetFlag); break;
                case PingKind.Retreat: Sound(ui: Audio.UIAudioEvent.ScrollClose); break;
                case PingKind.Move: Sound(ui: Audio.UIAudioEvent.ScrollOpen); break;
                case PingKind.Help: Sound(ui: Audio.UIAudioEvent.DisabledClick); break;
                case PingKind.Upgrade: Sound(act: Audio.ActionAudioEventType.BuildingUpgrade); break;
            }
        }

        // direct static calls: no ECS audio task, so AudioSync neither drops nor forwards them
        private static void Sound(Audio.UIAudioEvent? ui = null, Audio.ActionAudioEventType? act = null)
        {
            if (!Features.On("pingsound")) return;
            try
            {
                if (ui != null) Audio.AudioManager.PlayUISound(ui.Value);
                if (act != null) Audio.AudioManager.PlayActionSound(act.Value);
                SoundLog.Add(ui != null ? "ui " + ui.Value : "action " + act.Value);
                while (SoundLog.Count > 20) SoundLog.RemoveAt(0);
            }
            catch (Exception ex) { Plugin.Write("ping sound: " + ex.Message); }
        }

        internal static World GameWorld()
        {
            // 0.4.0: GetExistingSystem<T> returns a SystemHandle (a struct), `!= null` was always true and the first world
            // won; the managed system comes from GetExistingSystemManaged (same way as Mirror.cs)
            var ui = Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.GameStateSystems.UIInputHandler>();
            foreach (var w in World.All) if (w.IsCreated && w.GetExistingSystemManaged(ui) != null) return w;
            return null;
        }

        private static void Add(float2 pos, string name, bool mine, int kind = 0)
        {
            Pings.RemoveAll(p => p.Mine == mine && math.distance(p.Pos, pos) < 3f);
            Pings.Add(new Ping { Pos = pos, At = Time.realtimeSinceStartup, Name = name, Mine = mine, Kind = kind });
            while (Pings.Count > 8) Pings.RemoveAt(0);
            Shown++;
        }

        /// <summary>Test: the pings shown now.</summary>
        internal static JArray TestPings()
        {
            var a = new JArray();
            float now = Time.realtimeSinceStartup;
            foreach (var p in Pings)
                a.Add(new JObject { ["x"] = Math.Round(p.Pos.x, 2), ["z"] = Math.Round(p.Pos.y, 2), ["mine"] = p.Mine, ["name"] = p.Name, ["kind"] = p.Kind, ["kindName"] = ((PingKind)p.Kind).ToString(), ["age"] = Math.Round(now - p.At, 2) });
            return a;
        }

        internal static string Icon(int kind)
        {
            switch ((PingKind)kind)
            {
                case PingKind.Attack: return "X";
                case PingKind.Retreat: return "◄◄";
                case PingKind.Move: return "▼";
                case PingKind.Help: return "!";
                case PingKind.Upgrade: return "▲";
                default: return "";
            }
        }

        internal static string Text(int kind)
        {
            switch ((PingKind)kind)
            {
                case PingKind.Attack: return Txt.PingAttack.S;
                case PingKind.Retreat: return Txt.PingRetreat.S;
                case PingKind.Move: return Txt.PingMove.S;
                case PingKind.Help: return Txt.PingHelp.S;
                case PingKind.Upgrade: return Txt.PingUpgrade.S;
                default: return "";
            }
        }

        private static Color KindColor(int kind, bool mine)
        {
            switch ((PingKind)kind)
            {
                case PingKind.Attack: return new Color(1f, 0.32f, 0.25f);
                case PingKind.Retreat: return new Color(0.72f, 0.62f, 1f);
                case PingKind.Move: return new Color(0.4f, 1f, 0.45f);
                case PingKind.Help: return new Color(1f, 0.55f, 0.15f);
                case PingKind.Upgrade: return new Color(1f, 0.92f, 0.35f);
                default: return mine ? new Color(0.35f, 0.85f, 1f) : new Color(1f, 0.8f, 0.15f);
            }
        }

        private void Update()
        {
            try
            {
                while (Incoming.TryDequeue(out var m))
                {
                    if (!InGame()) continue;
                    var kt = m["k"];
                    int kind = kt == null ? 0 : (int)kt;
                    if (kind < 0 || kind > 5) kind = 0;
                    Add(new float2((float)m["x"], (float)m["z"]), (string)m["n"] ?? "", false, kind);
                    Plugin.Write($"ping received {m["x"]},{m["z"]}{(kind != 0 ? " kind " + (PingKind)kind : "")}");
                    if (kind != 0) KindSound(kind);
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
            if (Pings.Count == 0 && !WheelOpen) return;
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
                    var col = KindColor(p.Kind, p.Mine);
                    var at = new Vector3(p.Pos.x, 0, p.Pos.y);
                    var s = cam.WorldToScreenPoint(at);
                    bool on = s.z > 0 && s.x > 0 && s.x < Screen.width && s.y > 0 && s.y < Screen.height;
                    string head = p.Kind != 0 ? $"{Icon(p.Kind)} {Text(p.Kind)}" : "";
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
                        if (p.Kind == 0) Label(new Rect(s.x - 120, Screen.height - s.y - 46 - bob, 240, 40), p.Name + "\n▼", col, fade);
                        else
                        {
                            string text = head + "\n" + (p.Name.Length > 0 ? p.Name + "\n" : "") + "▼";
                            float h = p.Name.Length > 0 ? 60 : 40;
                            Label(new Rect(s.x - 140, Screen.height - s.y - h - 6 - bob, 280, h), text, col, fade);
                        }
                    }
                    else if (!p.Mine)
                    {
                        // off screen: a marker at the edge that blinks and points there
                        var c = new Vector2(Screen.width / 2f, Screen.height / 2f);
                        var d = new Vector2(s.x - c.x, s.y - c.y);
                        if (s.z <= 0) d = -d;
                        if (d.sqrMagnitude < 1f) d = Vector2.up;
                        d.Normalize();
                        float half = p.Kind == 0 ? 70f : 120f;
                        float mx = Screen.width / 2f - half - 20f, my = Screen.height / 2f - 110f;
                        float scale = Mathf.Min(Mathf.Abs(d.x) > 0.001f ? mx / Mathf.Abs(d.x) : 1e9f, Mathf.Abs(d.y) > 0.001f ? my / Mathf.Abs(d.y) : 1e9f);
                        var e = c + d * scale;
                        var box = new Rect(e.x - half, Screen.height - e.y - 24, half * 2, 48);
                        _marker = box;
                        GUI.color = new Color(0, 0, 0, 0.55f * fade);
                        GuiCompat.DrawTex(box, Texture2D.whiteTexture);
                        string arrow = Mathf.Abs(d.x) > Mathf.Abs(d.y) ? (d.x > 0 ? "►" : "◄") : (d.y > 0 ? "▲" : "▼");
                        float blink = 0.55f + 0.45f * Mathf.Sin(age * 8f);
                        Label(box, p.Kind == 0 ? $"{arrow} {p.Name}\nPing" : $"{arrow} {p.Name}\n{head}", col, fade * blink);
                    }
                }
                if (WheelOpen) DrawWheel();
                GUI.color = old;
            }
            catch (Exception ex) { Guard.Report("PingView.OnGUI", ex); }
        }

        private void DrawWheel()
        {
            if (_disc == null) _disc = MakeDisc();
            if (_wheelText == null) _wheelText = GuiCompat.Make(GUI.skin.label, fontSize: 14, fontStyle: FontStyle.Bold, alignment: TextAnchor.MiddleCenter);
            float cx = WheelCentre.x, cy = Screen.height - WheelCentre.y; // GUI: y down
            GUI.color = new Color(0, 0, 0, 0.5f);
            GuiCompat.DrawTex(new Rect(cx - Radius, cy - Radius, Radius * 2, Radius * 2), _disc);
            GUI.color = new Color(1, 1, 1, 0.55f);
            GuiCompat.DrawTex(new Rect(cx - Radius, cy - Radius, Radius * 2, Radius * 2), _ring);
            GuiCompat.DrawTex(new Rect(cx - Dead, cy - Dead, Dead * 2, Dead * 2), _ring);
            var pick = WheelPick;
            for (int i = 0; i < Sectors.Length; i++)
            {
                int kind = (int)Sectors[i];
                float rad = math.radians(90f - 72f * i);
                float x = cx + Mathf.Cos(rad) * LabelR, y = cy - Mathf.Sin(rad) * LabelR;
                var r = new Rect(x - 95, y - 20, 190, 40);
                bool hot = pick == Sectors[i];
                var col = KindColor(kind, true);
                if (hot)
                {
                    GUI.color = new Color(col.r, col.g, col.b, 0.35f);
                    GuiCompat.DrawTex(new Rect(x - 70, y - 20, 140, 40), Texture2D.whiteTexture);
                }
                WheelLabel(r, Icon(kind) + "\n" + Text(kind), col, hot ? 1f : 0.75f);
            }
            if (pick == null) WheelLabel(new Rect(cx - 60, cy - 12, 120, 24), Txt.PingCancel.S, Color.white, 0.8f);
        }

        private void WheelLabel(Rect r, string text, Color c, float a)
        {
            GUI.color = new Color(0, 0, 0, a);
            GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), text, _wheelText);
            GUI.color = new Color(c.r, c.g, c.b, a);
            GUI.Label(r, text, _wheelText);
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

        private static Texture2D MakeDisc()
        {
            const int n = 128;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Mathf.Sqrt((x - 63.5f) * (x - 63.5f) + (y - 63.5f) * (y - 63.5f));
                    t.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp01((56f - d) / 3f)));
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
