using System;
using System.Collections.Generic;
using System.Diagnostics;
using DinaoCoop.Json;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// Owner's wish 2026-12-09: a small list at the top right with both players and the delay to the partner in ms,
    /// like other co-op mods show it. Each side sends {"t":"rt"} once a second; the other side answers at once with
    /// {"t":"rt2"} and the same stamp, so the sender measures the full round trip (network plus up to a frame on each
    /// side, which is the delay a player feels). Drawing only, no game state.
    /// F10 steps through: off, short list, details (connection, who did what, sync), off.
    /// </summary>
    public class NetList : MonoBehaviour
    {
        public NetList(IntPtr p) : base(p) { }
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static double Now => Clock.Elapsed.TotalMilliseconds;
        /// <summary>Smoothed round trip in ms, -1 until the first answer.</summary>
        public static double Rtt = -1;
        public static double LastRtt = -1;
        private static double _lastAnswer = -1, _nextSend;
        private static string _partner = "";
        /// <summary>Test only (driver "echodelay"): hold our answers back this long, to fake a slow line.</summary>
        public static double EchoDelay;
        /// <summary>Owner: off by default; F10 shows the list, again shows the details, a third time hides it.</summary>
        public static KeyCode ToggleKey = KeyCode.F10;
        public static int Mode;
        public static bool Visible => Mode > 0;
        public static Func<KeyCode, bool> Key = Inp.GetKey; // 0.4.0: Input System (legacy Input throws); // the test driver puts its virtual keys here
        private bool _keyWas;
        private static readonly List<(double at, JObject msg)> Held = new List<(double, JObject)>();
        private GUIStyle _head, _row, _small, _right, _mid;
        private Texture2D _bg;
        private double _nextLog;

        // connection, this session
        private static readonly List<(double at, double rtt)> Samples = new List<(double, double)>();
        public static int Spikes, Drops;
        private static bool _inSpike, _wasOn;
        public static double UpKBs, DownKBs;
        private static long _lastSent = -1, _lastRecv = -1;
        private static double _lastRate;

        /// <summary>Own actions this session: buildings placed, train orders, spells, pings. Partner's from its "rt".</summary>
        public static readonly int[] Mine = new int[4];
        public static readonly int[] Theirs = new int[4];

        // sync: guest compares the host's sim time with its own; the offset at the start is the baseline
        private static double _beatAt = -1, _drift, _diff0 = double.NaN;
        private static double _pFresh = -1, _pDrift, _pQueue; // partner's values, from its "rt"

        private static bool On() => Plugin.Role != Role.Off && Plugin.Net != null && Plugin.Net.Connected && Features.On("netlist");

        /// <summary>Guest: a host heartbeat arrived (Replay.Drain, main thread).</summary>
        public static void HostBeat(JObject hb)
        {
            try
            {
                _beatAt = Now;
                var w = PingView.GameWorld();
                if (w == null || hb["time"] == null || UI.LoadingProgressBar.inProgress) { _diff0 = double.NaN; return; }
                // playtest 0.3.7 #14: the worlds' own clocks are not kept equal in co-op (the guest's loading and
                // stalls showed "58 s behind" while the units were exact); what counts is how far the units the
                // guest sees trail the host's newest state
                _drift = GuestPuppetSystem.Lag < 0 ? 0 : -GuestPuppetSystem.Lag;
            }
            catch (Exception ex) { Guard.Report("NetList.HostBeat", ex); }
        }

        /// <summary>The partner asks: answer at once (Replay.Drain, main thread).</summary>
        public static void Echo(JObject m)
        {
            if (!On()) return;
            if (m["n"] != null) _partner = (string)m["n"];
            if (m["a"] is JArray a) for (int i = 0; i < Theirs.Length && i < a.Count; i++) Theirs[i] = (int)a[i];
            if (m["f"] != null) _pFresh = (double)m["f"];
            if (m["d"] != null) _pDrift = (double)m["d"];
            if (m["q"] != null) _pQueue = (double)m["q"];
            var r = new JObject { ["t"] = "rt2", ["s"] = m["s"], ["n"] = PartnerView.MyName() };
            if (EchoDelay > 0) { lock (Held) Held.Add((Now + EchoDelay, r)); return; }
            Plugin.Net.Send(Replay.Line(r));
        }

        /// <summary>Our question came back.</summary>
        public static void Answer(JObject m)
        {
            double sent = (double)m["s"], rtt = Math.Max(0, Now - sent);
            LastRtt = rtt;
            Rtt = Rtt < 0 ? rtt : Rtt * 0.7 + rtt * 0.3;
            _lastAnswer = Now;
            if (m["n"] != null) _partner = (string)m["n"];
            Samples.Add((_lastAnswer, rtt));
            if (rtt >= 250 && !_inSpike) Spikes++;
            _inSpike = rtt >= 250;
        }

        /// <summary>Average and highest round trip of the last minute.</summary>
        public static void Minute(out double avg, out double max)
        {
            double cut = Now - 60000, sum = 0; int n = 0; max = 0;
            Samples.RemoveAll(s => s.at < cut);
            foreach (var s in Samples) { sum += s.rtt; n++; if (s.rtt > max) max = s.rtt; }
            avg = n > 0 ? sum / n : -1;
        }

        /// <summary>Guest: seconds since the last host heartbeat, -1 before the first.</summary>
        private static double Fresh() => _beatAt < 0 ? -1 : (Now - _beatAt) / 1000.0;

        /// <summary>Sync line: host-side send backlog, guest's last host data, guest's clock drift from the start.</summary>
        public static string SyncText(out Color c, bool german = false)
        {
            bool host = Plugin.Role == Role.Host;
            double fresh = host ? _pFresh : Fresh(), drift = host ? _pDrift : _drift;
            double queue = host ? (Plugin.Net?.QueuedSeconds ?? 0) : _pQueue;
            c = new Color(0.45f, 0.85f, 0.4f);
            if (fresh < 0) { c = new Color(0.8f, 0.8f, 0.75f); return "Sync: ..."; }
            bool de = german || Loc.German;
            if (fresh > 3) { c = new Color(0.9f, 0.4f, 0.3f); return Fmt(Txt.SyncNoData, de, fresh); }
            if (queue > 1) { c = new Color(0.95f, 0.55f, 0.2f); return Fmt(Txt.SyncBacklog, de, queue); }
            double ms = Math.Abs(drift) * 1000;
            if (ms > 1000) { c = new Color(0.95f, 0.55f, 0.2f); return Fmt(Txt.SyncBehind, de, ms / 1000); }
            return Fmt(Txt.SyncEqual, de, ms);
        }

        private static string Fmt(L t, bool de, params object[] a) => string.Format(System.Globalization.CultureInfo.InvariantCulture, de ? t.De : t.En, a);

        private void Update()
        {
            try
            {
                bool on = On();
                if (_wasOn && !on) { Drops++; Plugin.Write($"net list: connection lost ({Drops} this session)"); }
                _wasOn = on;
                if (!on) { Rtt = LastRtt = -1; _lastAnswer = -1; _beatAt = -1; _diff0 = double.NaN; _pFresh = -1; lock (Held) Held.Clear(); return; }
                bool k = Key(ToggleKey);
                if (k && !_keyWas && InGame()) { Mode = (Mode + 1) % 3; Plugin.Write($"net list {(Mode == 0 ? "hidden" : Mode == 1 ? "shown" : "details")}"); }
                _keyWas = k;
                double now = Now;
                lock (Held)
                    for (int i = Held.Count - 1; i >= 0; i--)
                        if (Held[i].at <= now) { Plugin.Net.Send(Replay.Line(Held[i].msg)); Held.RemoveAt(i); }
                if (now >= _nextSend)
                {
                    _nextSend = now + 1000;
                    var rt = new JObject { ["t"] = "rt", ["s"] = Math.Round(now, 1), ["n"] = PartnerView.MyName(), ["a"] = new JArray(Mine[0], Mine[1], Mine[2], Mine[3]) };
                    if (Plugin.Role == Role.Host) rt["q"] = Math.Round(Plugin.Net.QueuedSeconds, 2);
                    else { rt["f"] = Math.Round(Fresh(), 2); rt["d"] = Math.Round(_drift, 2); }
                    Plugin.Net.Send(Replay.Line(rt));
                }
                if (now - _lastRate >= 1000)
                {
                    long s = Plugin.Net.BytesSent, r = Plugin.Net.BytesReceived;
                    double secs = (now - _lastRate) / 1000.0;
                    if (_lastSent >= 0 && s >= _lastSent && r >= _lastRecv) { UpKBs = (s - _lastSent) / 1024.0 / secs; DownKBs = (r - _lastRecv) / 1024.0 / secs; }
                    _lastSent = s; _lastRecv = r; _lastRate = now;
                }
                if (now >= _nextLog && Rtt >= 0)
                {
                    _nextLog = now + 15000;
                    Minute(out var avg, out var max);
                    Plugin.Write($"rtt {Rtt:0} ms (last {LastRtt:0}, minute avg {avg:0} max {max:0}, spikes {Spikes}, drops {Drops}), up {UpKBs:0.0} down {DownKBs:0.0} KB/s, " +
                        $"mine [{string.Join(",", Mine)}] theirs [{string.Join(",", Theirs)}], {SyncText(out _, true)} (drift {(Plugin.Role == Role.Host ? _pDrift : _drift):0.00})");
                    if (Plugin.Role == Role.Host) Plugin.Write("traffic " + Traffic.Report(false));
                }
            }
            catch (Exception ex) { Guard.Report("NetList", ex); }
        }

        private static bool InGame() => !UI.LoadingProgressBar.inProgress && PingView.GameWorld() != null;

        /// <summary>The ms text and its colour, also read by the test driver.</summary>
        public static string Text(out Color c)
        {
            c = new Color(0.45f, 0.85f, 0.4f);
            if (Rtt < 0 || Now - _lastAnswer > 4000) { c = new Color(0.9f, 0.4f, 0.3f); return Rtt < 0 ? "..." : Txt.NoAnswer.S; }
            if (Rtt >= 250) { c = new Color(0.95f, 0.55f, 0.2f); return Txt.MsSlow.F(Rtt); }
            if (Rtt >= 120) c = new Color(0.95f, 0.8f, 0.3f);
            return $"{Rtt:0} ms";
        }

        /// <summary>The detail lines (also read by the test driver).</summary>
        public static List<string> Details()
        {
            Minute(out var avg, out var max);
            var l = new List<string>
            {
                avg < 0 ? "Minute: ..." : Txt.Minute.F(avg, max),
                Txt.Spikes.F(Spikes, Drops),
                Txt.Data.F(UpKBs, DownKBs),
            };
            return l;
        }

        private static string[] ActNames => new[] { Txt.ActBuild.S, Txt.ActTrain.S, Txt.ActSpells.S, Txt.ActPings.S };

        /// <summary>One table row: name on the left, four numbers in fixed columns.</summary>
        private void ActRow(float x, float y, float w, string name, string[] cells, GUIStyle left, GUIStyle mid)
        {
            GUI.Label(new Rect(x + 10, y, 100, 18), name, left);
            float cw = (w - 120) / 4f; // 45 at the full width of 300
            for (int i = 0; i < 4; i++) GUI.Label(new Rect(x + 110 + i * cw, y, cw, 18), cells[i], mid);
        }

        private static string[] Cells(int[] a) => new[] { a[0].ToString(), a[1].ToString(), a[2].ToString(), a[3].ToString() };

        private static RectTransform _bar;
        private static float _barCheck;
        private static string _whyLogged;
        private static int _placeLogs;
        private static string _barMiss = "not looked yet";
        private static float _barMissLogAt = 30f;

        /// <summary>0.4.6 (playtest 2026-12-21, item 5): where the list was drawn last and why (test API "panel").</summary>
        public static Rect LastRect, LastBar;
        public static string LastPlace = "";
        public static string BarMiss => _barMiss;

        /// <summary>The game's resource bar (top centre) in GUI pixels (y down), width 0 when not found.</summary>
        // 0.4.6: the owner's 0.4.5 game never found it (no "net list: resource bar" line in a whole session) and the list
        // sat on the game's info area top right. Now: every panel instance is tried, the bar's own background image is
        // measured (the panel object can be larger), the transform is cast the IL2CPP way, and a miss is logged once.
        private static Rect BarRect()
        {
            if ((_bar == null || !_bar.gameObject.activeInHierarchy) && Time.realtimeSinceStartup > _barCheck)
            {
                _barCheck = Time.realtimeSinceStartup + 1f;
                _bar = null;
                var all = UnityEngine.Object.FindObjectsOfType<UI.New.ResourcesPanel>();
                if (all == null || all.Length == 0) _barMiss = "no ResourcesPanel";
                else
                {
                    _barMiss = $"{all.Length} panels, none active";
                    foreach (var p in all)
                    {
                        if (p == null || !p.gameObject.activeInHierarchy) continue;
                        RectTransform rt = null;
                        try { var img = p._background; if (img != null && img.gameObject.activeInHierarchy) rt = img.rectTransform; } catch { }
                        if (rt == null) rt = p.GetComponent<RectTransform>();
                        if (rt != null) { _bar = rt; _barMiss = ""; break; }
                        _barMiss = "panel without RectTransform";
                    }
                }
                if (_bar == null && Time.realtimeSinceStartup > _barMissLogAt)
                {
                    _barMissLogAt = Time.realtimeSinceStartup + 600f;
                    Plugin.Write($"net list: resource bar not found ({_barMiss}), list uses the fallback place");
                }
            }
            if (_bar == null || !_bar.gameObject.activeInHierarchy) return new Rect(0, 0, 0, 0);
            var br = ScreenRectOf(_bar);
            if (br.width <= 0 || br.xMax <= 0 || br.xMin >= Screen.width) { _barMiss = $"bar off screen ({br.xMin:0}..{br.xMax:0})"; return new Rect(0, 0, 0, 0); }
            return br;
        }

        /// <summary>Screen rect of a UI element in GUI pixels (y down).</summary>
        internal static Rect ScreenRectOf(RectTransform rt)
        {
            var cv = rt.GetComponentInParent<Canvas>();
            if (cv != null) cv = cv.rootCanvas;
            var cam = cv != null && cv.renderMode != RenderMode.ScreenSpaceOverlay ? cv.worldCamera : null;
            // an Il2Cpp array: a managed Vector3[] is copied in and the corners never come back (all 0, run r2)
            var c = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
            rt.GetWorldCorners(c);
            float l = float.MaxValue, r = float.MinValue, lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                var sp = RectTransformUtility.WorldToScreenPoint(cam, c[i]);
                l = Mathf.Min(l, sp.x); r = Mathf.Max(r, sp.x); lo = Mathf.Min(lo, sp.y); hi = Mathf.Max(hi, sp.y);
            }
            if (r <= l) return new Rect(0, 0, 0, 0);
            return Rect.MinMaxRect(l, Screen.height - hi, r, Screen.height - lo);
        }

        /// <summary>Drawn on screen right now: active, not see-through, no hidden canvas or faded canvas group above it.</summary>
        internal static bool Shown(UnityEngine.UI.Graphic g)
        {
            try
            {
                if (g == null || !g.isActiveAndEnabled || g.color.a < 0.05f) return false;
                var cr = g.canvasRenderer;
                if (cr == null || cr.cull || cr.GetInheritedAlpha() < 0.05f) return false;
                foreach (var cv in g.GetComponentsInParent<Canvas>()) if (cv != null && !cv.enabled) return false;
                foreach (var cg in g.GetComponentsInParent<CanvasGroup>())
                {
                    if (cg == null || !cg.enabled) continue;
                    if (cg.alpha < 0.05f) return false;
                    if (cg.ignoreParentGroups) break;
                }
                return true;
            }
            catch { return false; }
        }

        private static bool InBand(Rect r, float x0, float band) =>
            r.width >= 4 && r.height >= 4 && r.width <= Screen.width * 0.5f && r.xMin >= x0 && r.yMin <= band && r.yMax >= 0 && r.xMin < Screen.width;

        /// <summary>The game's own UI pieces on screen (no full-width backgrounds) that start at x0 or later and reach into the
        /// top band (y down) of this height (test API "panel": what the list lies on).</summary>
        internal static List<(string name, Rect r)> GameUiIn(float x0, float band)
        {
            var list = new List<(string, Rect)>();
            foreach (var g in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Graphic>())
            {
                if (!Shown(g)) continue;
                var r = ScreenRectOf(g.rectTransform);
                if (InBand(r, x0, band)) list.Add((g.gameObject.name, r));
            }
            return list;
        }

        // 0.4.6 item 5 (runs r3, r4): the room right of the bar ran to the screen edge, so the list could lie on the game's
        // top right info (wave banner, playtest screenshot 2026-12-21), and the bar's end ornament sticks out of its
        // background rect. Now: the bar ends where its ornament ends, the room ends where the game's own UI right of it
        // starts. A full search (all UI pieces, hidden ones too) runs after a load or size change; every second only the pieces
        // that full search found near the band are looked at again (shown or hidden, moved).
        private static List<UnityEngine.UI.Graphic> _cands;
        private static float _limit, _barEnd, _limitAt = -1f, _scanAt = -1f, _limitBand;
        private static int _limitW, _limitH, _limitLogs, _scanGen = -1;
        public static string LimitBy = "";
        public static float LimitMs, LastLimit, LastBarEnd;
        public static int FullScans;

        private static void Measure(Rect bar, float h)
        {
            float now = Time.realtimeSinceStartup;
            bool sized = Screen.width != _limitW || Screen.height != _limitH || h != _limitBand;
            if (!sized && now < _limitAt) return;
            _limitAt = now + 1f;
            var sw = Stopwatch.StartNew();
            float x0 = bar.xMax - 60, band = 4 + h;
            bool loading = UI.LoadingProgressBar.inProgress;
            bool fresh = sized || _cands == null || (ReplaySession.LoadGen != _scanGen && !loading);
            bool full = fresh || now > _scanAt;
            if (full)
            {
                // r6: the 30 s rescan cost 18-59 ms each time (a frame hitch in play). Hidden UI is now taken in too, so
                // one search after a load or resize (plus one 5 s later, for UI built after the loading screen) is enough.
                _scanAt = fresh ? now + 5f : float.MaxValue; _scanGen = loading ? -1 : ReplaySession.LoadGen; FullScans++;
                _cands = new List<UnityEngine.UI.Graphic>();
                foreach (var g in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Graphic>(true))
                {
                    if (g == null) continue;
                    try { if (InBand(ScreenRectOf(g.rectTransform), x0, band + 40)) _cands.Add(g); } catch { }
                }
            }
            _limitW = Screen.width; _limitH = Screen.height; _limitBand = h;
            float end = bar.xMax, lim = Screen.width - 8; string by = "";
            foreach (var g in _cands)
            {
                if (!Shown(g)) continue;
                Rect r;
                try { r = ScreenRectOf(g.rectTransform); } catch { continue; }
                if (!InBand(r, x0, band)) continue;
                if (r.xMin < bar.xMax + 2) { if (r.width < 120) end = Mathf.Max(end, r.xMax); continue; } // the bar's end ornament
                if (r.xMin - 8 < lim) { lim = r.xMin - 8; by = g.gameObject.name; }
            }
            LimitMs = (float)sw.Elapsed.TotalMilliseconds;
            if ((by != LimitBy || Mathf.Abs(lim - _limit) > 1 || Mathf.Abs(end - _barEnd) > 1) && _limitLogs < 20)
            {
                _limitLogs++;
                Plugin.Write($"net list: resource bar ends at x {end:0}, game UI right of it from x {lim + 8:0} ({(by == "" ? "none, screen edge" : by)}) of {Screen.width}, {LimitMs:F1} ms{(full ? " (full search)" : "")}");
            }
            _limit = lim; _barEnd = end; LimitBy = by;
        }

        /// <summary>Where the list goes: right of the resource bar's end; when that room is too small, under the bar's
        /// right end; without a bar, right of where the bar ends in the game's layout (76 % of the width). Never the
        /// top right corner (the game's info area, notifications).</summary>
        internal static Rect Place(float w, float h, out string why)
        {
            var bar = BarRect();
            LastBar = bar;
            float min = Mode == 2 ? 250 : 200;
            if (bar.width > 0)
            {
                Measure(bar, h);
                LastLimit = _limit; LastBarEnd = _barEnd;
                float room = _limit - (_barEnd + 8);
                if (room >= min) { why = "right of bar"; return new Rect(_barEnd + 8, 4, Mathf.Min(w, room), h); }
                why = "under bar";
                float x = Mathf.Clamp(bar.xMax - w, 4, Screen.width - w - 4);
                return new Rect(x, bar.yMax + 4, w, h);
            }
            why = "fallback";
            float fx = Mathf.Round(Screen.width * 0.765f) + 8;
            float fw = Mathf.Min(w, Screen.width - 8 - fx);
            if (fw >= min) return new Rect(fx, 4, fw, h);
            return new Rect(Mathf.Max(4, Screen.width * 0.5f - w / 2f), Mathf.Round(Screen.height * 0.11f), w, h);
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            try
            {
                if (!Visible || !On() || !InGame() || PartnerView.WindowOpen()) return;
                if (_head == null)
                {
                    _head = GuiCompat.Make(GUI.skin.label, fontSize: 15, fontStyle: FontStyle.Bold, textColor: new Color(0.95f, 0.8f, 0.45f));
                    _row = GuiCompat.Make(GUI.skin.label, fontSize: 14);
                    _right = GuiCompat.Make(_row, alignment: TextAnchor.UpperRight);
                    _small = GuiCompat.Make(GUI.skin.label, fontSize: 12, clipping: TextClipping.Clip);
                    _mid = GuiCompat.Make(_small, alignment: TextAnchor.UpperCenter);
                    _bg = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave }; _bg.SetPixel(0, 0, new Color(0.1f, 0.08f, 0.06f, 0.75f)); _bg.Apply();
                }
                // playtest 0.3.7 #14 and 0.4.6 item 5: never the top right corner (the game's info area)
                var pr = Place(Mode == 2 ? 300 : 250, Mode == 2 ? 214 : 70, out string why);
                float x = pr.x, y = pr.y, w = pr.width;
                LastRect = pr; LastPlace = why;
                if (why != _whyLogged && _placeLogs < 20) { _whyLogged = why; _placeLogs++; Plugin.Write($"net list: {why}, resource bar x {LastBar.xMin:0}..{LastBar.xMax:0} y {LastBar.yMax:0} of {Screen.width}x{Screen.height}, list at x {x:0} y {y:0}, width {w:0}{(why == "fallback" ? " (" + _barMiss + ")" : "")}"); }
                GuiCompat.DrawTex(pr, _bg);
                GUI.Label(new Rect(x + 10, y + 4, w - 20, 22), "Co-op", _head);
                string me = PartnerView.MyName() + (Plugin.Role == Role.Host ? " (Host)" : "");
                string other = (_partner == "" ? (Plugin.Role == Role.Host ? Txt.Guest.S : "Host") : _partner) + (Plugin.Role == Role.Host ? "" : " (Host)");
                var plain = new Color(0.9f, 0.88f, 0.8f);
                _row.normal.textColor = plain;
                GUI.Label(new Rect(x + 10, y + 26, w - 20, 20), me + Txt.YouTag.S, _row);
                var t = Text(out var c);
                _row.normal.textColor = c; _right.normal.textColor = c;
                GUI.Label(new Rect(x + 10, y + 46, w - 20, 20), other, _row);
                GUI.Label(new Rect(x + 10, y + 46, w - 20, 20), t, _right);
                if (Mode != 2) return;
                float yy = y + 72;
                _small.normal.textColor = plain;
                foreach (var line in Details()) { GUI.Label(new Rect(x + 10, yy, w - 20, 18), line, _small); yy += 18; }
                yy += 4;
                _small.normal.textColor = _mid.normal.textColor = new Color(0.95f, 0.8f, 0.45f);
                ActRow(x, yy, w, Txt.WhoDidWhat.S, ActNames, _small, _mid); yy += 18;
                _small.normal.textColor = _mid.normal.textColor = plain;
                ActRow(x, yy, w, Txt.You.S, Cells(Mine), _small, _mid); yy += 18;
                ActRow(x, yy, w, _partner == "" ? Txt.Partner.S : _partner, Cells(Theirs), _small, _mid); yy += 22;
                var st = SyncText(out var sc);
                _small.normal.textColor = sc;
                GUI.Label(new Rect(x + 10, yy, w - 20, 18), st, _small);
            }
            catch (Exception ex) { Guard.Report("NetList.OnGUI", ex); }
        }
    }

    /// <summary>
    /// Counts the local player's own commands. Every build, train and spell command that exists at the end of the
    /// initialization group (the host's replays of guest commands are made there or later in HostApplySystem) is
    /// old; the new ones seen right after the game's input handler are this player's clicks.
    /// </summary>
    internal static class ActionCount
    {
        private static IntPtr _world; // em.m_EntityDataAccess: World wrappers are new objects each time (0.4.0)
        private static Ecs.QueryAny _q;
        private static readonly HashSet<Entity> Old = new HashSet<Entity>();

        private static void Init(EntityManager em)
        {
            if (_world == em.m_EntityDataAccess) return;
            _world = em.m_EntityDataAccess;
            _q = new Ecs.QueryAny(new[] {
                Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(),
                Ecs.Ti<Components.Commands.UnitTrainCommand>(),
                Ecs.Ti<Components.Commands.SpellCommands.SpellCastCommand>() });
        }

        public static void Snapshot(EntityManager em)
        {
            Init(em);
            Old.Clear();
            foreach (var e in _q.Entities(em)) Old.Add(e);
        }

        public static void Count(EntityManager em)
        {
            try
            {
                Init(em);
                    foreach (var e in _q.Entities(em))
                    {
                        if (Old.Contains(e)) continue;
                        Old.Add(e);
                        int i = Ecs.Has<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(em, e) ? 0
                            : Ecs.Has<Components.Commands.UnitTrainCommand>(em, e) ? 1 : 2;
                        NetList.Mine[i]++;
                        Plugin.Write($"own action {(i == 0 ? "build" : i == 1 ? "train" : "spell")} counted");
                    }
            }
            catch (Exception ex) { Guard.Report("ActionCount", ex); }
        }
    }
    public class ActionSnapshotSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        protected override void OnUpdate()
        {
            try { ActionCount.Snapshot(EntityManager); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }
    }
}
