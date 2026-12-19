using System;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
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
        public static Func<KeyCode, bool> Key = Input.GetKey; // the test driver puts its virtual keys here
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
        public static string SyncText(out Color c)
        {
            bool host = Plugin.Role == Role.Host;
            double fresh = host ? _pFresh : Fresh(), drift = host ? _pDrift : _drift;
            double queue = host ? (Plugin.Net?.QueuedSeconds ?? 0) : _pQueue;
            c = new Color(0.45f, 0.85f, 0.4f);
            if (fresh < 0) { c = new Color(0.8f, 0.8f, 0.75f); return "Sync: ..."; }
            if (fresh > 3) { c = new Color(0.9f, 0.4f, 0.3f); return $"Sync: Gast ohne Host-Daten seit {fresh:0} s"; }
            if (queue > 1) { c = new Color(0.95f, 0.55f, 0.2f); return $"Sync: Host-Stau {queue:0.0} s"; }
            double ms = Math.Abs(drift) * 1000;
            if (ms > 1000) { c = new Color(0.95f, 0.55f, 0.2f); return $"Sync: Gast {ms / 1000:0.0} s hinter dem Host"; }
            return $"Sync: gleich (Gast {ms:0} ms hinter dem Host)";
        }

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
                        $"mine [{string.Join(",", Mine)}] theirs [{string.Join(",", Theirs)}], {SyncText(out _)} (drift {(Plugin.Role == Role.Host ? _pDrift : _drift):0.00})");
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
            if (Rtt < 0 || Now - _lastAnswer > 4000) { c = new Color(0.9f, 0.4f, 0.3f); return Rtt < 0 ? "..." : "keine Antwort"; }
            if (Rtt >= 250) { c = new Color(0.95f, 0.55f, 0.2f); return $"{Rtt:0} ms langsam"; }
            if (Rtt >= 120) c = new Color(0.95f, 0.8f, 0.3f);
            return $"{Rtt:0} ms";
        }

        /// <summary>The detail lines (also read by the test driver).</summary>
        public static List<string> Details()
        {
            Minute(out var avg, out var max);
            var l = new List<string>
            {
                avg < 0 ? "Minute: ..." : $"Minute: Schnitt {avg:0} ms, höchste {max:0} ms",
                $"Spitzen über 250 ms: {Spikes}   Abbrüche: {Drops}",
                $"Daten: hoch {UpKBs:0.0} KB/s, runter {DownKBs:0.0} KB/s",
            };
            return l;
        }

        private static readonly string[] ActNames = { "Bauen", "Ausb.", "Zauber", "Pings" };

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
        private static bool _barLogged;

        /// <summary>Right edge of the game's resource bar (top centre) in GUI pixels, -1 when not found.</summary>
        private static float BarRight()
        {
            if (_bar == null && Time.realtimeSinceStartup > _barCheck)
            {
                _barCheck = Time.realtimeSinceStartup + 2f;
                var p = UnityEngine.Object.FindObjectOfType<UI.New.ResourcesPanel>();
                if (p != null) _bar = p.transform as RectTransform;
            }
            if (_bar == null || !_bar.gameObject.activeInHierarchy) return -1;
            var cv = _bar.GetComponentInParent<Canvas>();
            var cam = cv != null && cv.renderMode != RenderMode.ScreenSpaceOverlay ? cv.worldCamera : null;
            var c = new Vector3[4];
            _bar.GetWorldCorners(c);
            float right = 0;
            foreach (var v in c) right = Mathf.Max(right, RectTransformUtility.WorldToScreenPoint(cam, v).x);
            return right;
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            try
            {
                if (!Visible || !On() || !InGame() || PartnerView.WindowOpen()) return;
                if (_head == null)
                {
                    _head = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold };
                    _head.normal.textColor = new Color(0.95f, 0.8f, 0.45f);
                    _row = new GUIStyle(GUI.skin.label) { fontSize = 14 };
                    _right = new GUIStyle(_row) { alignment = TextAnchor.UpperRight };
                    _small = new GUIStyle(GUI.skin.label) { fontSize = 12, clipping = TextClipping.Clip };
                    _mid = new GUIStyle(_small) { alignment = TextAnchor.UpperCenter };
                    _bg = new Texture2D(1, 1); _bg.SetPixel(0, 0, new Color(0.1f, 0.08f, 0.06f, 0.75f)); _bg.Apply();
                }
                float w = Mode == 2 ? 300 : 250, x = Screen.width - w - 12, y = 12;
                // playtest 0.3.7 #14: top right covered the game's notifications; sit right of the resource bar
                float bar = BarRight();
                float room = Screen.width - 4 - (bar + 10);
                if (bar > 0 && room >= (Mode == 2 ? 280 : 220)) { x = bar + 10; y = 4; w = Mathf.Min(w, room); }
                if (!_barLogged && bar > 0) { _barLogged = true; Plugin.Write($"net list: resource bar ends at x {bar:0} of {Screen.width}, list at x {x:0}, width {w:0}"); }
                GUI.DrawTexture(new Rect(x, y, w, Mode == 2 ? 214 : 70), _bg);
                GUI.Label(new Rect(x + 10, y + 4, w - 20, 22), "Co-op", _head);
                string me = PartnerView.MyName() + (Plugin.Role == Role.Host ? " (Host)" : "");
                string other = (_partner == "" ? (Plugin.Role == Role.Host ? "Gast" : "Host") : _partner) + (Plugin.Role == Role.Host ? "" : " (Host)");
                var plain = new Color(0.9f, 0.88f, 0.8f);
                _row.normal.textColor = plain;
                GUI.Label(new Rect(x + 10, y + 26, w - 20, 20), me + "  (du)", _row);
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
                ActRow(x, yy, w, "Wer hat was", ActNames, _small, _mid); yy += 18;
                _small.normal.textColor = _mid.normal.textColor = plain;
                ActRow(x, yy, w, "du", Cells(Mine), _small, _mid); yy += 18;
                ActRow(x, yy, w, _partner == "" ? "Partner" : _partner, Cells(Theirs), _small, _mid); yy += 22;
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
        private static World _world;
        private static EntityQuery _q;
        private static readonly HashSet<Entity> Old = new HashSet<Entity>();

        private static void Init(EntityManager em)
        {
            if (_world == em.World) return;
            _world = em.World;
            _q = em.CreateEntityQuery(new EntityQueryDesc { Any = new[] {
                ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(),
                ComponentType.ReadOnly<Components.Commands.UnitTrainCommand>(),
                ComponentType.ReadOnly<Components.Commands.SpellCommands.SpellCastCommand>() } });
        }

        public static void Snapshot(EntityManager em)
        {
            Init(em);
            Old.Clear();
            if (_q.IsEmpty) return;
            using (var arr = _q.ToEntityArray(Allocator.Temp)) foreach (var e in arr) Old.Add(e);
        }

        public static void Count(EntityManager em)
        {
            try
            {
                Init(em);
                if (_q.IsEmpty) return;
                using (var arr = _q.ToEntityArray(Allocator.Temp))
                    foreach (var e in arr)
                    {
                        if (Old.Contains(e)) continue;
                        Old.Add(e);
                        int i = em.HasComponent<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(e) ? 0
                            : em.HasComponent<Components.Commands.UnitTrainCommand>(e) ? 1 : 2;
                        NetList.Mine[i]++;
                        Plugin.Write($"own action {(i == 0 ? "build" : i == 1 ? "train" : "spell")} counted");
                    }
            }
            catch (Exception ex) { Guard.Report("ActionCount", ex); }
        }
    }

    [DisableAutoCreation, UpdateInGroup(typeof(InitializationSystemGroup), OrderLast = true)]
    public class ActionSnapshotSystem : SystemBase
    {
        protected override void OnUpdate()
        {
            try { ActionCount.Snapshot(EntityManager); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }
    }
}
