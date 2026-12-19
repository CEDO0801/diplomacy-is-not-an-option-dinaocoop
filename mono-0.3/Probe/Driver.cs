using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Threading;
using HarmonyLib;
using Unity.Entities;
using UnityEngine;

namespace DinaoCoop.Probe
{
    /// <summary>Virtual mouse and keys for the test bot. Inactive until the bot sends input.</summary>
    public static class VirtualInput
    {
        // Test copies: always virtual, parked in the window centre, so the real cursor (often at the window edge,
        // which edge-scrolls the camera) never reaches the game.
        public static bool Active = true;
        public static Vector3 Mouse = new Vector3(640, 360, 0);

        public static void Park()
        {
            Mouse = new Vector3(Screen.width / 2f, Screen.height / 2f, 0);
            for (int i = 0; i < Buttons.Length; i++) Buttons[i] = false;
            Keys.Clear();
        }
        public static readonly bool[] Buttons = new bool[3];
        public static readonly HashSet<KeyCode> Keys = new HashSet<KeyCode>();
        public static float Scroll;

        public static Vector3 MousePosition() => Active ? Mouse : Input.mousePosition;
        public static bool GetMouseButton(int b) => Active ? (b >= 0 && b < 3 && Buttons[b]) : Input.GetMouseButton(b);
        public static bool GetKey(KeyCode k)
        {
            if (!Active) return Input.GetKey(k);
            if (k >= KeyCode.Mouse0 && k <= KeyCode.Mouse2) return Buttons[k - KeyCode.Mouse0];
            return Keys.Contains(k);
        }
        private static Vector3 _prev, _cur; private static int _frame = -1;
        public static float GetAxis(string name)
        {
            if (!Active) return Input.GetAxis(name);
            if (_frame != Time.frameCount) { _frame = Time.frameCount; _prev = _cur; _cur = Mouse; if (_prev == Vector3.zero) _prev = _cur; }
            return (name == "Mouse X" ? _cur.x - _prev.x : name == "Mouse Y" ? _cur.y - _prev.y : 0f) * 0.05f;
        }
        public static Vector2 MouseScrollDelta()
        {
            if (!Active) return Input.mouseScrollDelta;
            var v = new Vector2(0, Scroll);
            Scroll = 0;
            return v;
        }
    }

    /// <summary>Redirects the Input calls inside PlayerInputSystem to <see cref="VirtualInput"/>.</summary>
    [HarmonyPatch]
    internal static class InputRedirect
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            var t = typeof(Systems.InputSystems.PlayerInputSystem);
            yield return AccessTools.Method(t, "OnUpdate");
            yield return AccessTools.Method(t, "GetKey");
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            var map = new Dictionary<MethodInfo, MethodInfo>
            {
                { AccessTools.PropertyGetter(typeof(Input), nameof(Input.mousePosition)), AccessTools.Method(typeof(VirtualInput), nameof(VirtualInput.MousePosition)) },
                { AccessTools.Method(typeof(Input), nameof(Input.GetMouseButton), new[] { typeof(int) }), AccessTools.Method(typeof(VirtualInput), nameof(VirtualInput.GetMouseButton)) },
                { AccessTools.Method(typeof(Input), nameof(Input.GetKey), new[] { typeof(KeyCode) }), AccessTools.Method(typeof(VirtualInput), nameof(VirtualInput.GetKey)) },
                { AccessTools.Method(typeof(Input), nameof(Input.GetAxis), new[] { typeof(string) }), AccessTools.Method(typeof(VirtualInput), nameof(VirtualInput.GetAxis)) },
                { AccessTools.PropertyGetter(typeof(Input), nameof(Input.mouseScrollDelta)), AccessTools.Method(typeof(VirtualInput), nameof(VirtualInput.MouseScrollDelta)) },
            };
            int replaced = 0;
            foreach (var ins in code)
            {
                if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && ins.operand is MethodInfo mi && map.TryGetValue(mi, out var repl))
                {
                    ins.opcode = OpCodes.Call;
                    ins.operand = repl;
                    replaced++;
                }
                yield return ins;
            }
            Plugin.Write($"input redirect: {original.Name} replaced {replaced} Input calls");
        }
    }

    /// <summary>Line-based control port for the test bot (127.0.0.1 only). One JSON line per reply.</summary>
    internal class Driver : MonoBehaviour
    {
        public static int Port = 47811;
        private readonly ConcurrentQueue<(string line, Action<string> reply)> _inbox = new ConcurrentQueue<(string, Action<string>)>();
        private Thread _thread;
        private TcpListener _listener;

        private void Start()
        {
            Application.runInBackground = true;
            try
            {
                var cd = Type.GetType("DinaoCoop.CameraDragPatch, DinaoCoop");
                cd?.GetField("Button")?.SetValue(null, (Func<int, bool>)VirtualInput.GetMouseButton);
                cd?.GetField("Position")?.SetValue(null, (Func<Vector3>)VirtualInput.MousePosition);
                cd?.GetField("Alt")?.SetValue(null, (Func<bool>)(() => VirtualInput.Keys.Contains(KeyCode.LeftAlt)));
                Type.GetType("DinaoCoop.NetList, DinaoCoop")?.GetField("Key")?.SetValue(null, (Func<KeyCode, bool>)(k => VirtualInput.Keys.Contains(k)));
                var pv = Type.GetType("DinaoCoop.PingView, DinaoCoop");
                pv?.GetField("Button")?.SetValue(null, (Func<int, bool>)VirtualInput.GetMouseButton);
                pv?.GetField("Position")?.SetValue(null, (Func<Vector3>)VirtualInput.MousePosition);
                pv?.GetField("Alt")?.SetValue(null, (Func<bool>)(() => VirtualInput.Keys.Contains(KeyCode.LeftAlt)));
            }
            catch (Exception ex) { Plugin.Write("camera hook: " + ex.Message); }
            try { StoryLog.Install(); } catch (Exception ex) { Plugin.Write("storylog: " + ex); }
            _thread = new Thread(Listen) { IsBackground = true, Name = "dinao-driver" };
            _thread.Start();
        }

        public static readonly List<float> FrameTimes = new List<float>(), CamSteps = new List<float>();
        private static Vector3 _camLast;

        // "jitter": how unevenly the units move on screen. Per unit and frame the second difference of the drawn position
        // |p(t) - 2 p(t-1) + p(t-2)| (mm): 0 for steady motion, a snap or stop shows as a spike. Same measure on host and guest.
        private static bool _jitOn;
        private static readonly Dictionary<Unity.Entities.Entity, (Unity.Mathematics.float3 p1, Unity.Mathematics.float3 p2, int n)> _jit =
            new Dictionary<Unity.Entities.Entity, (Unity.Mathematics.float3, Unity.Mathematics.float3, int)>();
        private static readonly long[] _jitHist = new long[2001]; // 0.1 mm bins up to 200 mm, last = more
        private static long _jitN, _jitFrames, _jitMoving;
        private static float _jitMax, _jitDtPrev;
        private static int _traceLeft; private static Unity.Entities.Entity _traceE; private static readonly System.Text.StringBuilder _trace = new System.Text.StringBuilder();
        private static Unity.Entities.EntityQuery _jitQ;
        private static Unity.Entities.World _jitWorld;

        private void JitterTick()
        {
            var w = GameWorld();
            if (w == null) return;
            var em = w.EntityManager;
            if (_jitWorld != w) { _jitWorld = w; _jitQ = em.CreateEntityQuery(ComponentType.ReadOnly<Unity.Transforms.Translation>(), ComponentType.ReadOnly<Components.RawComponents.MoveHeading>()); _jit.Clear(); }
            _jitQ.CompleteDependency();
            _jitFrames++;
            // frame-time corrected: the previous step is scaled to this frame's length, so an uneven frame rate alone
            // does not count as unit stutter (that is what "frames" measures)
            float dt = Time.unscaledDeltaTime, ratio = _jitDtPrev > 1e-5f ? Math.Min(4f, Math.Max(0.25f, dt / _jitDtPrev)) : 1f;
            _jitDtPrev = dt;
            using (var ents = _jitQ.ToEntityArray(Unity.Collections.Allocator.Temp))
            using (var ts = _jitQ.ToComponentDataArray<Unity.Transforms.Translation>(Unity.Collections.Allocator.Temp))
                for (int i = 0; i < ents.Length; i++)
                {
                    var p = ts[i].Value;
                    if (_traceLeft > 0 && (_traceE == ents[i] || (_traceE == Unity.Entities.Entity.Null && _jit.TryGetValue(ents[i], out var h0) && Unity.Mathematics.math.lengthsq(p - h0.p1) > 1e-6f)))
                    {
                        if (_traceE == Unity.Entities.Entity.Null) _traceE = ents[i];
                        float st = 0f;
                        try { var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.CurrentSessionTimeSingleton>()); if (!q.IsEmpty) st = q.GetSingleton<Components.SingletonComponents.CurrentSessionTimeSingleton>().elapsedTime; } catch { }
                        _trace.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F4} {1:F1} {2:F4} {3:F4};", st, dt * 1000f, p.x, p.z));
                        _traceLeft--;
                    }
                    if (_jit.TryGetValue(ents[i], out var h))
                    {
                        if (h.n >= 2)
                        {
                            var step = p - h.p1; var prev = (h.p1 - h.p2) * ratio;
                            if (Unity.Mathematics.math.lengthsq(step) > 0f || Unity.Mathematics.math.lengthsq(prev) > 0f)
                            {
                                float a = Unity.Mathematics.math.length(step - prev) * 1000f;
                                _jitHist[Math.Min(2000, (int)(a * 10f))]++;
                                _jitN++; _jitMoving++;
                                if (a > _jitMax) _jitMax = a;
                            }
                        }
                        _jit[ents[i]] = (p, h.p1, Math.Min(2, h.n + 1));
                    }
                    else _jit[ents[i]] = (p, p, 1);
                }
        }

        private static string JitterReport()
        {
            string inv(float v) => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            float P(double q)
            {
                long want = (long)(q * _jitN), acc = 0;
                for (int i = 0; i < _jitHist.Length; i++) { acc += _jitHist[i]; if (acc > want) return i / 10f; }
                return 200f;
            }
            long over(float mm) { long c = 0; for (int i = (int)(mm * 10); i < _jitHist.Length; i++) c += _jitHist[i]; return c; }
            return $"frames {_jitFrames} samples {_jitN} p50 {inv(P(.5))} p90 {inv(P(.9))} p99 {inv(P(.99))} p999 {inv(P(.999))} max {inv(_jitMax)} mm" +
                   $" | over5mm {over(5)} over10mm {over(10)} over20mm {over(20)} over50mm {over(50)}";
        }

        private void LateUpdate()
        {
            if (_jitOn) { try { JitterTick(); } catch (Exception ex) { _jitOn = false; Plugin.Write("jitter: " + ex.Message); } }
            if (FrameTimes.Count < 20000) FrameTimes.Add(Time.unscaledDeltaTime * 1000f);
            var c = Camera.main;
            if (c == null) return;
            var p = c.transform.position;
            if (CamSteps.Count < 20000 && Time.unscaledDeltaTime > 0) CamSteps.Add((p - _camLast).magnitude / Time.unscaledDeltaTime);
            _camLast = p;
        }

        private void OnDestroy()
        {
            try { _listener?.Stop(); } catch { }
        }

        private void Listen()
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, Port);
                _listener.Start();
                Plugin.Write($"driver listening on 127.0.0.1:{Port}");
                while (true)
                {
                    var client = _listener.AcceptTcpClient();
                    var t = new Thread(() => Serve(client)) { IsBackground = true };
                    t.Start();
                }
            }
            catch (Exception e) { Plugin.Write($"driver listener stopped: {e.Message}"); }
        }

        private void Serve(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true })
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var done = new ManualResetEventSlim();
                    string answer = null;
                    _inbox.Enqueue((line, a => { answer = a; done.Set(); }));
                    if (!done.Wait(30000)) answer = "{\"ok\":false,\"error\":\"timeout\"}";
                    writer.WriteLine(answer);
                }
            }
        }

        public static float Fps = 60f;

        private void Update()
        {
            if (Time.unscaledDeltaTime > 0f) Fps = Fps * 0.95f + 0.05f / Time.unscaledDeltaTime;
            while (_inbox.TryDequeue(out var item))
            {
                string reply;
                try { reply = Handle(item.line.Trim()); }
                catch (Exception e) { reply = Json.Obj(("ok", false), ("error", e.ToString())); }
                item.reply(reply);
            }
        }

        private static string Handle(string line)
        {
            var a = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) return Json.Obj(("ok", false), ("error", "empty"));
            float F(int i) => float.Parse(a[i], CultureInfo.InvariantCulture);
            switch (a[0])
            {
                case "ping": return Json.Obj(("ok", true), ("frame", Time.frameCount));
                case "status": return Status();
                case "saves": return Saves();
                case "load":
                {
                    string name = line.Substring(5).Trim();
                    var sg = Resources.FindObjectsOfTypeAll<SavedGames>().FirstOrDefault();
                    if (sg == null) return Json.Obj(("ok", false), ("error", "no SavedGames object"));
                    Plugin.Write($"driver: LoadGame('{name}')");
                    sg.LoadGame(name);
                    return Json.Obj(("ok", true));
                }
                case "coopui":
                {
                    // "coopui host|join <code>|openjoin|friends|state|mycode": the co-op menu's actions (bots cannot click IMGUI)
                    var t = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("DinaoCoop.CoopMenu")).FirstOrDefault(x => x != null);
                    if (t == null) return Json.Obj(("ok", false), ("error", "co-op mod not loaded"));
                    string act = a[1].ToLowerInvariant();
                    var names = new Dictionary<string, string> { ["host"] = "Host", ["join"] = "Join", ["openjoin"] = "OpenJoin", ["friends"] = "Friends",
                        ["mycode"] = "MyCode", ["state"] = "State", ["presence"] = "Presence", ["invite"] = "Invite", ["joinrequest"] = "JoinRequest",
                        ["page"] = "OpenPage", ["close"] = "ClosePage", ["press"] = "Press", ["buttons"] = "Buttons", ["traffic"] = "TrafficReport" };
                    if (!names.TryGetValue(act, out var mname)) return Json.Obj(("ok", false), ("error", "unknown coopui action"));
                    var m = t.GetMethod(mname, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public);
                    string arg = a.Length > 2 ? line.Substring(line.IndexOf(a[1]) + a[1].Length).Trim() : "";
                    object r = m.Invoke(null, m.GetParameters().Length == 1 ? new object[] { arg } : null);
                    return Json.Obj(("ok", true), ("result", r?.ToString() ?? ""));
                }
                case "save":
                {
                    // "save <name>": the game's own save request (same as the menu's Save)
                    string name = line.Substring(5).Trim();
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var e = em.CreateEntity(ComponentType.ReadWrite<Components.RawComponents.SaveRequest>());
                    em.SetComponentData(e, new Components.RawComponents.SaveRequest { SaveName = new Unity.Collections.FixedString128Bytes(name), IsAutoSave = false });
                    return Json.Obj(("ok", true));
                }
                case "shot":
                {
                    // in-game framebuffer only (never the desktop): "shot <file.png>"
                    string file = line.Substring(5).Trim();
                    ScreenCapture.CaptureScreenshot(file);
                    return Json.Obj(("ok", true), ("file", file));
                }
                case "fields":
                {
                    // "fields <Type full name> [static]" -> field names and types (reflection)
                    var t = typeof(Systems.GameStateSystems.UIInputHandler).Assembly.GetType(a[1]);
                    if (t == null) return Json.Obj(("ok", false), ("error", "no type"));
                    var fl = BindingFlags.Public | BindingFlags.NonPublic | (a.Length > 2 ? BindingFlags.Static : BindingFlags.Instance);
                    return Json.Obj(("ok", true), ("fields", string.Join("; ", t.GetFields(fl).Select(f => f.Name + ":" + f.FieldType.ToString().Replace("Unity.Collections.", "").Replace("Unity.Entities.", "")))));
                }
                case "set":
                {
                    // "set idx:ver TypeName field value" -> writes one numeric field of a component (test setup only)
                    var w = GameWorld();
                    var p = a[1].Split(':');
                    var e = new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
                    var t = typeof(Systems.GameStateSystems.UIInputHandler).Assembly.GetTypes().FirstOrDefault(x => x.Name == a[2] || x.FullName == a[2])
                        ?? (a[2] == "Translation" ? typeof(Unity.Transforms.Translation) : null); // fog test (#26): put an enemy where the host sees it
                    if (w == null || t == null || !w.EntityManager.Exists(e)) return Json.Obj(("ok", false), ("error", "no world/type/entity"));
                    var em = w.EntityManager;
                    var gm = typeof(EntityManager).GetMethods().First(x => x.Name == "GetComponentData" && x.IsGenericMethodDefinition && x.GetParameters().Length == 1).MakeGenericMethod(t);
                    var sm = typeof(EntityManager).GetMethods().First(x => x.Name == "SetComponentData" && x.IsGenericMethodDefinition && x.GetParameters().Length == 2).MakeGenericMethod(t);
                    object v = gm.Invoke(em, new object[] { e });
                    // "outer.inner": a field of a nested struct (CurrentWood.valueContainer.value)
                    var path = a[3].Split('.');
                    var objs = new List<object> { v }; var fis = new List<FieldInfo>();
                    for (int k = 0; k < path.Length; k++)
                    {
                        var f = objs[k].GetType().GetField(path[k], BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        fis.Add(f);
                        if (k < path.Length - 1) objs.Add(f.GetValue(objs[k]));
                    }
                    object val = Convert.ChangeType(a[4], fis[path.Length - 1].FieldType, System.Globalization.CultureInfo.InvariantCulture);
                    for (int k = path.Length - 1; k >= 0; k--) { fis[k].SetValue(objs[k], val); val = objs[k]; }
                    v = objs[0];
                    sm.Invoke(em, new object[] { e, v });
                    Plugin.Write($"driver: set {e} {t.Name}.{a[3]} = {a[4]}");
                    return Json.Obj(("ok", true));
                }
                case "queue":
                {
                    // "queue idx:ver" -> UnitTrainingProcess buffer of one trainer building (unit id / time left)
                    var w = GameWorld();
                    var p = a[1].Split(':');
                    var e = new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
                    if (w == null || !w.EntityManager.Exists(e) || !w.EntityManager.HasComponent<Components.RawComponents.UnitTrainingProcess>(e)) return Json.Obj(("ok", false), ("error", "no queue"));
                    var buf = w.EntityManager.GetBuffer<Components.RawComponents.UnitTrainingProcess>(e);
                    var sb = new StringBuilder();
                    for (int i = 0; i < buf.Length; i++) sb.Append(buf[i].UnitId).Append('/').Append(buf[i].TimeToTrainingEnd.ToString("F1")).Append(' ');
                    return Json.Obj(("ok", true), ("count", buf.Length), ("queue", sb.ToString().Trim()));
                }
                case "common":
                {
                    var cs = Systems.GameStateSystems.GameState.CommonState;
                    return Json.Obj(("ok", true), ("unemployed", cs.unemployedValue), ("workers", cs.workerCount), ("population", cs.populationValue), ("populationMax", cs.populationMaxValue));
                }
                case "alerts":
                {
                    // screen-edge alerts: "Type:targets" for every visible UI indicator type
                    var list = Systems.GameStateSystems.GameState.IndicatorsState.uiIndicators;
                    var sb = new StringBuilder();
                    if (list.IsCreated)
                        for (int i = 0; i < list.Length; i++)
                        {
                            var u = list[i];
                            if (u.visible || u.references.Length > 0)
                                sb.Append(u.uiIndicatorType).Append(':').Append(u.references.Length).Append(u.visible ? "" : "(hidden)").Append(' ');
                        }
                    return Json.Obj(("ok", true), ("alerts", sb.ToString().Trim()));
                }
                case "camat":
                {
                    var w = GameWorld(); var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.MainCameraRoot>(), ComponentType.ReadOnly<Unity.Transforms.Translation>());
                    var t = q.GetSingleton<Unity.Transforms.Translation>().Value;
                    return Json.Obj(("ok", true), ("x", t.x), ("z", t.z));
                }
                case "spellview":
                {
                    // every spell circle / placed target here (own, copies, effects): object id, scale, place
                    var w = GameWorld(); var em = w.EntityManager;
                    var d = Systems.GameStateSystems.GameState.Settings.globalSettings.data;
                    var ids = new HashSet<int> { d.meteoriteSpellData.meteoriteTarget, d.meteoriteSpellData.meteoriteFinalTarget, d.healSpellData.healTarget, d.healSpellData.healFinalTarget,
                        d.deathRaySpellData.deathRayTarget, d.deathRaySpellData.deathRayFinalTarget, Systems.GameStateSystems.GameState.CurrentSummonSpellData.summonTarget, Systems.GameStateSystems.GameState.CurrentSummonSpellData.summonFinalTarget };
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Unity.Transforms.LocalToWorld>());
                    var l = new List<string>(); var inv = System.Globalization.CultureInfo.InvariantCulture;
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            int o = em.GetComponentData<Components.RawComponents.ObjectId>(e).value;
                            if (!ids.Contains(o)) continue;
                            var m = em.GetComponentData<Unity.Transforms.LocalToWorld>(e).Value;
                            l.Add($"{o} s{Unity.Mathematics.math.length(m.c0.xyz).ToString("F2", inv)} {m.c3.x.ToString("F0", inv)},{m.c3.z.ToString("F0", inv)}{(em.HasComponent<Components.SpellTarget>(e) ? " own" : "")}");
                        }
                    l.Sort(StringComparer.Ordinal);
                    return Json.Obj(("ok", true), ("list", string.Join("|", l)));
                }
                case "jitter":
                {
                    // "jitter on" resets and starts, "jitter" reports, "jitter off" reports and stops
                    string m = a.Length > 1 ? a[1] : "";
                    if (m == "trace") { _trace.Clear(); _traceE = Unity.Entities.Entity.Null; _traceLeft = a.Length > 2 ? int.Parse(a[2]) : 30; _jitOn = true; return Json.Obj(("ok", true)); }
                    if (m == "tracedump") return Json.Obj(("ok", true), ("result", _trace.ToString()));
                    if (m == "on") { Array.Clear(_jitHist, 0, _jitHist.Length); _jitN = _jitFrames = _jitMoving = 0; _jitMax = 0; _jit.Clear(); _jitOn = true; return Json.Obj(("ok", true)); }
                    string rep = JitterReport();
                    if (m == "off") _jitOn = false;
                    return Json.Obj(("ok", true), ("result", rep));
                }
                case "frames":
                {
                    // "frames" frame times since the last call (ms) and the camera root's steps; "frames reset"
                    var l = new List<float>(FrameTimes); FrameTimes.Clear();
                    var st = new List<float>(CamSteps); CamSteps.Clear();
                    if (l.Count == 0) return Json.Obj(("ok", true), ("n", 0));
                    var so = l.OrderBy(x => x).ToList();
                    float P(float q) => so[Math.Min(so.Count - 1, (int)(q * so.Count))];
                    string inv(float v) => v.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
                    // speed of the camera per frame (units per second): how even it is
                    var sp = st.Where(x => x > 0.01f).OrderBy(x => x).ToList();
                    string cam = sp.Count < 5 ? "" : $"n {sp.Count} p10 {inv(sp[sp.Count / 10])} p50 {inv(sp[sp.Count / 2])} p90 {inv(sp[sp.Count * 9 / 10])} max {inv(sp[sp.Count - 1])}";
                    return Json.Obj(("ok", true), ("n", l.Count), ("avg", l.Average()), ("p50", P(.5f)), ("p95", P(.95f)), ("p99", P(.99f)), ("max", so[so.Count - 1]), ("over25", l.Count(x => x > 25)), ("cam", cam));
                }
                case "wavetable": case "waveset":
                {
                    var cfg = Systems.GameStateSystems.GameState.WavesConfig;
                    if (!cfg.IsCreated || !cfg.waves.IsCreated) return Json.Obj(("ok", true), ("n", 0), ("list", ""));
                    var arr = cfg.waves; var inv = System.Globalization.CultureInfo.InvariantCulture;
                    if (a[0] == "waveset") { var v = arr[int.Parse(a[1])]; var d = v.waveDynamicData; d.nextSpawnTime = F(2); d.spawnsCount = int.Parse(a[3]); v.waveDynamicData = d; arr[int.Parse(a[1])] = v; }
                    var sb = new StringBuilder();
                    foreach (var w in arr) sb.Append($"{w.waveId}:{w.waveDynamicData.nextSpawnTime.ToString("F1", inv)}/{w.waveDynamicData.spawnsCount} ");
                    return Json.Obj(("ok", true), ("n", arr.Length), ("list", sb.ToString()));
                }
                case "wavemini":
                {
                    // wave markers on the minimap: n waves, f fronts; t = game time (what nextSpawnTime counts in)
                    var vm = HarmonyLib.AccessTools.Field(typeof(UI.New.UIViewManager), "_instance").GetValue(null);
                    var mm = vm == null ? null : HarmonyLib.AccessTools.Field(typeof(UI.New.UIViewManager), "_minimap").GetValue(vm);
                    int nw = -1, nf = -1;
                    if (mm != null)
                    {
                        nw = ((System.Collections.ICollection)HarmonyLib.AccessTools.Field(mm.GetType(), "_activeWavesIndicators").GetValue(mm)).Count;
                        nf = ((System.Collections.ICollection)HarmonyLib.AccessTools.Field(mm.GetType(), "_activeWaveFronts").GetValue(mm)).Count;
                    }
                    var gw = GameWorld();
                    return Json.Obj(("ok", true), ("n", nw), ("f", nf), ("t", gw == null ? -1 : gw.Time.ElapsedTime));
                }
                case "soulsget": { var w0 = GameWorld(); return Json.Obj(("ok", true), ("v", w0.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.CurrentSouls>()).GetSingleton<Components.RawComponents.CurrentSouls>().CurrentAmount())); }
                case "story":
                {
                    var l = StoryLog.Lines.ToArray(); if (a.Length > 1 && a[1] == "clear") StoryLog.Lines.Clear();
                    return Json.Obj(("ok", true), ("n", l.Length), ("lines", string.Join("~", l)));
                }
                case "endmission":
                {
                    // "endmission win|lose": the game's own end of the mission
                    var w = GameWorld(); var sys = w.GetExistingSystem<Systems.MissionEventsSystems.EventTriggersSystem>();
                    HarmonyLib.AccessTools.Method(typeof(Systems.MissionEventsSystems.EventTriggersSystem), a[1] == "win" ? "ProcessWinEndOfMission" : "ProcessLoseEndOfMission").Invoke(sys, null);
                    return Json.Obj(("ok", true));
                }
                case "hpbars":
                {
                    // living units with a health bar: total, hurt (hp < max), Damaged tag, bar fill < 1, bar shown
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.UnitBase>(), ComponentType.ReadOnly<Components.Health>(),
                        ComponentType.ReadOnly<Components.HealthBase>(), ComponentType.ReadOnly<Components.HealthBarReference>());
                    int total = 0, hurt = 0, tag = 0, low = 0, shown = 0, hurtOk = 0;
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            var hb = em.GetComponentData<Components.HealthBase>(e);
                            float max = hb.value.Value.maxHealth * hb.GetMaxHealthMultiplier();
                            float hp = em.GetComponentData<Components.Health>(e).currentHealth;
                            if (hp <= 0) continue;
                            total++;
                            bool isHurt = hp < max * 0.99f, isTag = em.HasComponent<Components.RawComponents.Damaged>(e), isLow = false;
                            var bar = em.GetComponentData<Components.HealthBarReference>(e).Bar;
                            if (bar != Entity.Null && em.Exists(bar))
                            {
                                if (em.HasComponent<Components.BarFillPercent>(bar)) isLow = em.GetComponentData<Components.BarFillPercent>(bar).Value < 0.99f;
                                if (em.HasComponent<Components.BarShowState>(bar) && em.GetComponentData<Components.BarShowState>(bar).Value > 0) shown++;
                            }
                            if (isHurt) hurt++;
                            if (isTag) tag++;
                            if (isLow) low++;
                            if (isHurt && isTag && isLow) hurtOk++;
                        }
                    return Json.Obj(("ok", true), ("total", total), ("hurt", hurt), ("damagedTag", tag), ("barLow", low), ("shown", shown), ("hurtOk", hurtOk));
                }
                case "skipwinlose":
                {
                    // like the player's click on the win/lose screen (UIViewManager.SkipWinLoseWithCheck)
                    // "skipwinlose check" only reports whether the win/lose screen is open
                    var t = HarmonyLib.AccessTools.TypeByName("UI.New.UIViewManager");
                    // "skipwinlose" = the button (SkipWinLoseWithCheck); "skipwinlose bridge" = the UI command's bridge job body
                    if (a.Length > 1 && a[1] == "bridge")
                    {
                        var ub = GameWorld().GetExistingSystem<Systems.GameStateSystems.UIBridge>();
                        HarmonyLib.AccessTools.Method(typeof(Systems.GameStateSystems.UIBridge), "UIBridge_LambdaJob_1_LambdaBody")
                            .Invoke(ub, new object[] { Entity.Null, new Components.Commands.CommandParameterData { parameter = 0 } });
                    }
                    else if (a.Length < 2 || a[1] != "check") HarmonyLib.AccessTools.Method(t, "SkipWinLoseWithCheck").Invoke(null, null);
                    var inst = HarmonyLib.AccessTools.Field(t, "_instance").GetValue(null);
                    var wp = inst == null ? null : HarmonyLib.AccessTools.Field(t, "_winPanel").GetValue(inst) as Component;
                    return Json.Obj(("ok", true), ("open", Systems.GameStateSystems.GameState.UIState.winLosePanelOpened), ("panel", wp != null && wp.gameObject.activeInHierarchy));
                }
                case "campaign":
                {
                    var cfg = Resources.FindObjectsOfTypeAll<ScriptableObjectDefinitions.CommonConfigurationDefinition>().FirstOrDefault();
                    if (cfg == null) return Json.Obj(("ok", false));
                    var l = new List<string>();
                    foreach (var n in cfg.campaignMissionTree.nodes)
                        l.Add(n.config == null ? n.name + " (no config)" : $"{n.config.missionId} {n.name} [{n.faction}] {(n.config.onlyCutscene ? "ONLYCUTSCENE " : "")}{(n.config.difficulties.Length > 0 && n.config.difficulties[0].HasCutScenes ? "cutscene " : "")}game {n.config.faction} -> {string.Join(",", n.nextMissionsLinks.Select(x => x.nextMission + (x.byTrigger ? "*" : "")))}");
                    return Json.Obj(("ok", true), ("list", string.Join("~", l)));
                }
                case "rmark":
                {
                    // research marks (0.3.9 wish): "rmark" -> marked set, visible frames, item ids; "rmark click <id>" ->
                    // the item's own left-click callback (hold LeftAlt via keydown first to mark)
                    var rm = Type.GetType("DinaoCoop.ResearchMark, DinaoCoop");
                    var items = UnityEngine.Object.FindObjectsOfType<UI.Research.ResearchItemBehaviour>();
                    if (a.Length > 2 && a[1] == "click")
                    {
                        var it = items.FirstOrDefault(x => Convert.ToInt32(x.researchId) == int.Parse(a[2]));
                        if (it == null) return Json.Obj(("ok", false), ("error", "no such item (window open?)"));
                        typeof(UI.Research.ResearchItemBehaviour).GetMethod("OnClickCallback", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(it, null);
                    }
                    var marked = rm?.GetField("Marked")?.GetValue(null) as System.Collections.Generic.HashSet<int>;
                    var vis = rm?.GetMethod("Visible")?.Invoke(null, null) as System.Collections.Generic.List<int>;
                    return Json.Obj(("ok", true), ("marked", marked == null ? "" : string.Join(" ", marked.OrderBy(x => x))),
                        ("visible", vis == null ? "" : string.Join(" ", vis)), ("items", string.Join(" ", items.Select(x => Convert.ToInt32(x.researchId)).OrderBy(x => x))));
                }
                case "campmap":
                {
                    // "campmap open [0|1]" = the menu's campaign button (MainMenu.OpenCampaignMap); "campmap state" = map shown?
                    var mm = Resources.FindObjectsOfTypeAll<UI.MainMenuScripts.MainMenu>().FirstOrDefault(m => m != null && m.gameObject.scene.IsValid());
                    if (mm == null) return Json.Obj(("ok", false), ("error", "no main menu"));
                    if (a.Length > 1 && a[1] == "open") HarmonyLib.AccessTools.Method(typeof(UI.MainMenuScripts.MainMenu), "OpenCampaignMap").Invoke(mm, new object[] { a.Length > 2 ? int.Parse(a[2]) : 0 });
                    var map = HarmonyLib.AccessTools.Field(typeof(UI.MainMenuScripts.MainMenu), "campaignMap").GetValue(mm) as Component;
                    return Json.Obj(("ok", true), ("open", map != null && map.gameObject.activeSelf));
                }
                case "mapstart":
                {
                    // "mapstart <missionId> [difficulty]": like the player's start button on the campaign map (CampaignMap.StartCampaignGame)
                    var map = Resources.FindObjectsOfTypeAll<CampaignMap>().FirstOrDefault(m => m != null && m.gameObject.scene.IsValid());
                    if (map == null) return Json.Obj(("ok", false), ("error", "no map"));
                    HarmonyLib.AccessTools.Field(typeof(CampaignMap), "_chosenMissionIndex").SetValue(map, int.Parse(a[1]));
                    map.StartCampaignGame(a.Length > 2 ? int.Parse(a[2]) : 0, new int[0]);
                    return Json.Obj(("ok", true));
                }
                case "campaignstart":
                {
                    // "campaignstart <missionId>": start a campaign mission from the main menu, without its intro cutscene
                    var cfg = Resources.FindObjectsOfTypeAll<ScriptableObjectDefinitions.CommonConfigurationDefinition>().FirstOrDefault();
                    var menu = Resources.FindObjectsOfTypeAll<UI.MainMenuScripts.MainMenu>().FirstOrDefault();
                    var mission = cfg?.campaignMissionTree.GetConfigByMissionId(int.Parse(a[1]));
                    if (mission == null || menu == null) return Json.Obj(("ok", false), ("error", "no mission or menu"));
                    StoryLog.Lines.Clear();
                    var st = new Components.SingletonComponents.CurrentSettingsSingleton { globalSettings = cfg.globalSettings, missionConfiguration = mission, isNewGame = true, difficultyIndex = 0, activePerks = new int[0] };
                    var sm = HarmonyLib.AccessTools.Method(typeof(UI.MainMenuScripts.MainMenu), "StartNewGame");
                    sm.Invoke(sm.IsStatic ? null : menu, new object[] { st });
                    return Json.Obj(("ok", true), ("name", mission.name));
                }
                case "waveholders":
                {
                    // WaveHolder entities (one per spawned wave): waveId, destroyed, major, fully spawned, units referencing it
                    var w = GameWorld(); if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Components.WaveHolder>() }, Options = EntityQueryOptions.IncludeDisabled });
                    var refs = new Dictionary<Entity, int>();
                    var rq = em.CreateEntityQuery(ComponentType.ReadOnly<Components.WaveHolderReference>());
                    using (var ra = rq.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var r in ra) { var h = (Entity)HarmonyLib.Traverse.Create(em.GetComponentData<Components.WaveHolderReference>(r)).Field("value").GetValue(); refs[h] = refs.TryGetValue(h, out int c) ? c + 1 : 1; }
                    var l = new List<string>();
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            var h = em.GetComponentData<Components.WaveHolder>(e);
                            l.Add($"{e.Index}:{h.waveId}/d{(h.waveDestroyed ? 1 : 0)}/m{(h.major ? 1 : 0)}/f{(h.fullySpawned ? 1 : 0)}/u{(refs.TryGetValue(e, out int n) ? n : 0)}{(em.HasComponent<Disabled>(e) ? "/off" : "")}");
                        }
                    return Json.Obj(("ok", true), ("n", l.Count), ("list", string.Join(" ", l)));
                }
                case "cutscene":
                {
                    // test only: "cutscene play|skip|state". play = the 1a branch cutscene (as the mission script starts it),
                    // skip = CutScene.Skip as when the skip key was held long enough
                    var cs = HarmonyLib.AccessTools.TypeByName("CutScene");
                    string op = a.Length > 1 ? a[1] : "state";
                    if (op == "play")
                    {
                        var ime = typeof(Systems.MissionEventsSystems.InnerMissionEventSystem);
                        var prop = HarmonyLib.AccessTools.Property(ime, "EventSettings");
                        object sysObj = prop.GetGetMethod(true).IsStatic ? null : GameWorld().GetExistingSystem(ime);
                        var def = HarmonyLib.Traverse.Create(prop.GetValue(sysObj)).Field(a.Length > 2 ? a[2] : "mission0ChangeMissionBranchCutsceneStart").GetValue();
                        var data = HarmonyLib.Traverse.Create(def).Field(a.Length > 3 ? a[3] : "startScene").GetValue();
                        // the game preloads a mission's own cutscenes (GameWorldLoaderSystem.PreloadCutscenes); a cutscene
                        // from another mission must be loaded first, or Show throws "invalid operation handle" (2026-12-07)
                        var ar = HarmonyLib.Traverse.Create(data).Field("timelineAssetReference").GetValue();
                        var oh = HarmonyLib.AccessTools.Property(ar.GetType(), "OperationHandle").GetValue(ar);
                        if (!(bool)HarmonyLib.AccessTools.Method(oh.GetType(), "IsValid").Invoke(oh, null))
                        {
                            var tl = HarmonyLib.AccessTools.TypeByName("UnityEngine.Timeline.TimelineAsset");
                            var la = ar.GetType().GetMethods().First(m => m.Name == "LoadAssetAsync" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0).MakeGenericMethod(tl);
                            var h = la.Invoke(ar, null);
                            HarmonyLib.AccessTools.Method(h.GetType(), "WaitForCompletion").Invoke(h, null);
                        }
                        var mi = cs.GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                            .First(m => m.Name == "CreateShowTask" && m.GetParameters().Length == 2);
                        var p2 = mi.GetParameters()[1].ParameterType;
                        object cb = p2 == typeof(Action) ? (object)new Action(() => { }) : null;
                        mi.Invoke(null, new[] { data, cb });
                    }
                    else if (op == "skip") HarmonyLib.AccessTools.Method(cs, "Skip").Invoke(null, null);
                    // pause = the pause key (OnUiUpdate -> TogglePause), fast = a click on the speed toggle
                    var ci = HarmonyLib.AccessTools.Field(cs, "_instance").GetValue(null);
                    if (op == "pause" && ci != null) HarmonyLib.AccessTools.Method(cs, "TogglePause").Invoke(ci, null);
                    else if (op == "fast" && ci != null)
                    {
                        var tg = HarmonyLib.AccessTools.Field(cs, "speedToggle").GetValue(ci);
                        var ip = HarmonyLib.AccessTools.Property(tg.GetType(), "isOn");
                        ip.SetValue(tg, !(bool)ip.GetValue(tg));
                    }
                    bool paused = ci != null && (bool)HarmonyLib.AccessTools.Field(cs, "_isPaused").GetValue(ci);
                    object tgl = ci == null ? null : HarmonyLib.AccessTools.Field(cs, "speedToggle").GetValue(ci);
                    bool fast = tgl != null && (bool)HarmonyLib.AccessTools.Property(tgl.GetType(), "isOn").GetValue(tgl);
                    bool inPlay = (bool)HarmonyLib.AccessTools.Property(cs, "InPlay").GetValue(null);
                    bool blocked = false; try { blocked = (bool)HarmonyLib.AccessTools.Property(cs, "SkipBlocked").GetValue(null); } catch (Exception) { }
                    var cdata = HarmonyLib.AccessTools.Field(cs, "_data").GetValue(null);
                    bool stay = cdata != null && (bool)HarmonyLib.Traverse.Create(cdata).Field("stayOnEnd").GetValue();
                    var csi = HarmonyLib.AccessTools.Field(cs, "_instance").GetValue(null);
                    var vp = csi == null ? null : HarmonyLib.Traverse.Create(csi).Field("_player").GetValue();
                    bool clip = vp != null && HarmonyLib.AccessTools.Property(vp.GetType(), "clip").GetValue(vp) != null;
                    return Json.Obj(("ok", true), ("inPlay", inPlay), ("skipBlocked", blocked), ("stayOnEnd", stay), ("clip", clip), ("paused", paused), ("fast", fast),
                        ("dir", ((Func<UnityEngine.Playables.PlayableDirector, string>)(d => d == null ? "" : $"{d.state} t={d.time:0.0}/{(d.playableAsset == null ? -1 : d.playableAsset.duration):0.0} {d.timeUpdateMode} {d.extrapolationMode} {d.playableAsset?.name}"))
                            (ci == null ? null : HarmonyLib.AccessTools.Field(cs, "_playableDirector").GetValue(ci) as UnityEngine.Playables.PlayableDirector)));
                }
                case "branchpanel":
                {
                    // test only: "branchpanel show|close|left|right|state" = the cutscene's mission-branch panel (1a data):
                    // show = Init + Show as at the cutscene's end, close = the confirmed "stay", left/right = the button clicks
                    var cs = HarmonyLib.AccessTools.TypeByName("CutScene");
                    var inst = HarmonyLib.AccessTools.Field(cs, "_instance").GetValue(null);
                    if (inst == null) return Json.Obj(("ok", false), ("error", "no cutscene"));
                    var panel = HarmonyLib.Traverse.Create(inst).Field("_changeMissionBranchPanel").GetValue();
                    var pt = panel.GetType();
                    object Call(string name, params object[] args)
                    {
                        var mi = HarmonyLib.AccessTools.Method(pt, name);
                        var ps = mi.GetParameters(); var full = new object[ps.Length];
                        for (int i = 0; i < ps.Length; i++) full[i] = i < args.Length ? args[i] : (ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null);
                        return mi.Invoke(panel, full);
                    }
                    string op = a.Length > 1 ? a[1] : "state";
                    if (op == "show")
                    {
                        var ime = typeof(Systems.MissionEventsSystems.InnerMissionEventSystem);
                        var prop = HarmonyLib.AccessTools.Property(ime, "EventSettings");
                        object sysObj = prop.GetGetMethod(true).IsStatic ? null : GameWorld().GetExistingSystem(ime);
                        var settings = prop.GetValue(sysObj);
                        var data = HarmonyLib.Traverse.Create(settings).Field("mission0ChangeMissionBranchData").GetValue();
                        Call("Init", data);
                        if (a.Length > 2) // "branchpanel show <link>": a test link id the game never adds on its own
                        {
                            var df = HarmonyLib.AccessTools.Field(pt, "_data");
                            var boxed = df.GetValue(panel);
                            HarmonyLib.AccessTools.Field(boxed.GetType(), "campaignTreeLinkId").SetValue(boxed, int.Parse(a[2]));
                            df.SetValue(panel, boxed);
                        }
                        Call("Show");
                    }
                    else if (op == "close") Call("Close");
                    else if (op == "left") Call("LeftButtonClick");
                    else if (op == "right") Call("RightButtonCLick");
                    else if (op == "other") Call("GoToOtherBranch"); // the confirmed "other branch"
                    var canvas = HarmonyLib.Traverse.Create(panel).Field("_canvas").GetValue();
                    bool on = canvas != null && (bool)HarmonyLib.AccessTools.Property(canvas.GetType(), "enabled").GetValue(canvas);
                    var cw = HarmonyLib.Traverse.Create(panel).Field("_confirmWindow").GetValue();
                    bool confirm = cw != null && (bool)HarmonyLib.AccessTools.Property(cw.GetType(), "Active").GetValue(cw); // ConfirmWindow.Active reads its canvas
                    return Json.Obj(("ok", true), ("open", on), ("confirm", confirm));
                }
                case "wavekill":
                {
                    // test only: destroys every unit of every spawned wave, so the wave counts as destroyed without waiting for a fight
                    var w = GameWorld(); if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var rq = em.CreateEntityQuery(ComponentType.ReadOnly<Components.WaveHolderReference>());
                    int n = 0;
                    using (var ra = rq.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var r in ra) if (em.Exists(r)) { em.DestroyEntity(r); n++; }
                    Plugin.Write($"driver: wavekill {n}");
                    return Json.Obj(("ok", true), ("n", n));
                }
                case "triggers":
                {
                    var w = GameWorld(); var sys = w.GetExistingSystem<Systems.MissionEventsSystems.EventTriggersSystem>();
                    var d = (System.Collections.IDictionary)HarmonyLib.AccessTools.Field(typeof(Systems.MissionEventsSystems.EventTriggersSystem), "_triggerCounts").GetValue(sys);
                    var l = new List<string>();
                    foreach (System.Collections.DictionaryEntry e in d) { var t = (ScriptableObjectDefinitions.EventTrigger)e.Key; l.Add($"{t.type}/{t.time:F0}/{t.value}/{t.objectCount}/{t.objectTagSetId}={e.Value}"); }
                    l.Sort(StringComparer.Ordinal);
                    var q = Systems.GameStateSystems.GameState.QuestTargets; var m = Systems.GameStateSystems.GameState.missionTargets;
                    string qs = string.Join(" ", q.Select(x => $"{x.data.trigger.type}:{x.currentCount}/{x.data.count}{(x.isCompleted ? "done" : "")}"));
                    string ms = string.Join(" ", m.Select(x => $"{x.data.type}:{x.data.trigger.type}:{x.currentCount}/{x.data.count}"));
                    var mc = (System.Collections.IDictionary)HarmonyLib.AccessTools.Field(typeof(Systems.MissionEventsSystems.EventTriggersSystem), "_messagesCounts").GetValue(sys);
                    var ml = new List<string>();
                    foreach (System.Collections.DictionaryEntry e in mc) ml.Add(e.Value?.ToString());
                    return Json.Obj(("ok", true), ("n", l.Count), ("list", string.Join(" ", l)), ("quests", qs), ("targets", ms), ("msgs", string.Join(",", ml)));
                }
                case "pingmarker":
                {
                    var f = Type.GetType("DinaoCoop.PingView, DinaoCoop")?.GetField("_marker", BindingFlags.Static | BindingFlags.NonPublic);
                    var r = f?.GetValue(null) as Rect?;
                    return r == null ? Json.Obj(("ok", true), ("x", 0)) : Json.Obj(("ok", true), ("x", (int)r.Value.center.x), ("y", (int)(Screen.height - r.Value.center.y)));
                }
                case "rays":
                {
                    // astral rays and trails drawn here, by prefab id (the mod's own copies too); the position of the host's ray
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var d = Systems.GameStateSystems.GameState.Settings.globalSettings.data.deathRaySpellData;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Unity.Transforms.Translation>());
                    int flash = 0, trace = 0; string at = "", mine = "";
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            int o = em.GetComponentData<Components.RawComponents.ObjectId>(e).value;
                            if (o == d.deathRayFlash) { flash++; var t = em.GetComponentData<Unity.Transforms.Translation>(e).Value; if (em.HasComponent<Components.RawComponents.DeathRay>(e)) at = $"{t.x:F1} {t.z:F1}"; else mine += $"{t.x:F1} {t.z:F1};"; }
                            else if (o == d.deathRayTrace) trace++;
                        }
                    return Json.Obj(("ok", true), ("flash", flash), ("trace", trace), ("pos", at), ("other", mine));
                }
                case "gems": case "gemspawn": case "gemkill":
                {
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.PickableResource>(), ComponentType.ReadOnly<Components.RawComponents.ObjectId>());
                    if (a[0] == "gemspawn")
                    {
                        var pq = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Components.PickableResource>(), ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Prefab>() }, Options = EntityQueryOptions.IncludePrefab });
                        var sb = new StringBuilder(); int n = 0;
                        using (var arr = pq.ToEntityArray(Unity.Collections.Allocator.Temp))
                            foreach (var p in arr)
                            {
                                sb.Append(em.GetComponentData<Components.RawComponents.ObjectId>(p).value).Append(' ');
                                if (n >= int.Parse(a[1])) continue;
                                var e = em.Instantiate(p);
                                em.SetComponentData(e, new Unity.Transforms.Translation { Value = new Unity.Mathematics.float3(F(2) + n * 4, 0, F(3)) });
                                n++;
                            }
                        return Json.Obj(("ok", true), ("made", n), ("prefabs", sb.ToString()));
                    }
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                    {
                        if (a[0] == "gemkill") { for (int i = 0; i < arr.Length && i < int.Parse(a[1]); i++) em.DestroyEntity(arr[i]); return Json.Obj(("ok", true)); }
                        var sb = new StringBuilder();
                        foreach (var e in arr) sb.Append(em.GetComponentData<Components.RawComponents.ObjectId>(e).value).Append(' ');
                        return Json.Obj(("ok", true), ("count", arr.Length), ("ids", sb.ToString()));
                    }
                }
                case "input":
                {
                    var st = Systems.InputSystems.PlayerInputSystem.PlayerInputState;
                    return Json.Obj(("ok", true), ("ray", $"{st.rayObject.Index}:{st.rayObject.Version}"), ("ground", st.groundPosition.ToString()), ("gui", st.isOverGui), ("map", st.isOverMinimap));
                }
                case "gs":
                {
                    // "gs <GameState static field>" -> its non-zero numeric/bool fields (one level, lists by length)
                    var f0 = typeof(Systems.GameStateSystems.GameState).GetField(a[1], BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (f0 == null) return Json.Obj(("ok", false), ("error", "no field"));
                    object o = f0.GetValue(null);
                    var sb = new StringBuilder();
                    foreach (var f in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    {
                        object v; try { v = f.GetValue(o); } catch { continue; }
                        if (v is bool bv) { if (bv) sb.Append(f.Name).Append(' '); }
                        else if (v is int || v is float || v is uint || v is short || v is byte) { if (Convert.ToDouble(v) != 0) sb.Append(f.Name).Append('=').Append(v).Append(' '); }
                        else if (v != null && v.GetType().IsEnum) sb.Append(f.Name).Append('=').Append(v).Append(' ');
                        else if (v != null) { var lp = v.GetType().GetProperty("Length") ?? v.GetType().GetProperty("Count"); if (lp != null) { try { sb.Append(f.Name).Append('#').Append(lp.GetValue(v)).Append(' '); } catch { } } }
                    }
                    return Json.Obj(("ok", true), ("state", sb.ToString()));
                }
                case "selstate":
                {
                    // the UI's selection summary (GameState.SelectionCommonState), numeric/bool fields only
                    object o = Systems.GameStateSystems.GameState.SelectionCommonState;
                    var sb = new StringBuilder();
                    foreach (var f in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    {
                        var v = f.GetValue(o);
                        if (v is bool bv) { if (bv) sb.Append(f.Name).Append(' '); }
                        else if (v is int iv) { if (iv != 0) sb.Append(f.Name).Append('=').Append(iv).Append(' '); }
                    }
                    return Json.Obj(("ok", true), ("state", sb.ToString()));
                }
                case "kids":
                {
                    // "kids <id>": entities whose Parent is <id> (resource stacks on a storage yard), with their object ids
                    var em0 = GameWorld().EntityManager;
                    var pp = a[1].Split(':');
                    var parent = new Entity { Index = int.Parse(pp[0]), Version = int.Parse(pp[1]) };
                    var pq = em0.CreateEntityQuery(ComponentType.ReadOnly<Unity.Transforms.Parent>());
                    int n = 0; var objs = new Dictionary<int, int>();
                    using (var arr = pq.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            if (em0.GetComponentData<Unity.Transforms.Parent>(e).Value != parent) continue;
                            n++;
                            int o = em0.HasComponent<Components.RawComponents.ObjectId>(e) ? em0.GetComponentData<Components.RawComponents.ObjectId>(e).value : -1;
                            objs[o] = objs.TryGetValue(o, out var c) ? c + 1 : 1;
                        }
                    return Json.Obj(("ok", true), ("n", n), ("objs", string.Join(" ", objs.Select(kv => kv.Key + "x" + kv.Value))));
                }
                case "cachebad": return Json.Obj(("ok", true), ("n", CacheTrace.Count), ("bad", string.Join(" ~ ", CacheTrace.Bad.ToArray())));
                case "soundcount": return Json.Obj(("ok", true), ("all", SoundLog.Count), ("build", SoundLog.Build), ("last", SoundLog.Last));
                case "warncount": return Json.Obj(("ok", true), ("price", WarnLog.Price), ("msg", WarnLog.Message), ("last", WarnLog.Last));
                case "act":
                {
                    // "act <actionType> <param>": what a UI button does (e.g. the train button: act 71 <unitId>)
                    Systems.GameStateSystems.UIInputHandler.PlayerActionContainer.Add(new Systems.InputSystems.PlayerActionGroups.PlayerActionCallback(
                        (Systems.InputSystems.PlayerActionGroups.PlayerActionType)(int.TryParse(a[1], out var an) ? an : (int)Enum.Parse(typeof(Systems.InputSystems.PlayerActionGroups.PlayerActionType), a[1])), a.Length > 2 ? int.Parse(a[2]) : 0));
                    return Json.Obj(("ok", true));
                }
                case "restr":
                {
                    // the UI's action restrictions (warnings): "restr 71" lists every restriction of action type 71
                    int want = a.Length > 1 ? int.Parse(a[1]) : -1;
                    var r = Systems.GameStateSystems.GameState.PlayerActionState.ActionRestrictions;
                    var sb = new StringBuilder();
                    if (r.IsCreated)
                    {
                        var ks = r.GetKeyArray(Unity.Collections.Allocator.Temp);
                        foreach (var k in ks)
                        {
                            object ko = k; string txt = "";
                            foreach (var f in ko.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                            {
                                var v = f.GetValue(ko);  // ActionId is a nested struct: flatten it (ActionType first)
                                if (v != null && v.GetType().IsValueType && !v.GetType().IsPrimitive && !v.GetType().IsEnum)
                                    foreach (var g in v.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) txt += g.GetValue(v) + "/";
                                else txt += v + "/";
                            }
                            if (want >= 0 && !txt.StartsWith(((Systems.InputSystems.PlayerActionGroups.PlayerActionType)want).ToString() + "/") && !txt.StartsWith(want + "/")) continue;
                            sb.Append(txt).Append('=').Append((int)r[k]).Append(' ');
                        }
                        ks.Dispose();
                    }
                    var rs = Systems.GameStateSystems.GameState.ResourceState.AsResourcesContainer;
                    string rtxt = ""; object rso = rs;
                    foreach (var f in rso.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) rtxt += f.Name + "=" + f.GetValue(rso) + " ";
                    return Json.Obj(("ok", true), ("r", sb.ToString()), ("n", r.IsCreated ? r.Count() : -1), ("res", rtxt.Trim()));
                }
                case "trainstate":
                {
                    // the UI training state the train command reads: trainer type, trainers per unit id, barracks shop keys
                    var gs = typeof(Systems.GameStateSystems.GameState);
                    var sb = new StringBuilder();
                    sb.Append("type=").Append(Systems.GameStateSystems.GameState.SelectedBuildingsState.currentTrainerType).Append(" byUnit=");
                    var m = Systems.GameStateSystems.GameState.EntitiesForTrainByUnitID;
                    if (m.IsCreated)
                    {
                        var keys = m.GetKeyArray(Unity.Collections.Allocator.Temp);
                        foreach (var k in keys.Distinct()) { sb.Append(k).Append('['); foreach (var e in m.GetValuesForKey(k)) sb.Append(e.Index).Append(':').Append(e.Version).Append(' '); sb.Append("] "); }
                        keys.Dispose();
                    }
                    var procs = Systems.GameStateSystems.GameState.SelectedTrainerProcesses;
                    if (procs.IsCreated) { sb.Append(" queue=").Append(procs.Length).Append(':'); for (int i = 0; i < procs.Length; i++) sb.Append(procs[i].UnitId).Append('/').Append(procs[i].TimeToTrainingEnd.ToString("F1")).Append(' '); }
                    var shop = Systems.GameStateSystems.GameState.BarracksShopStates;
                    if (shop.IsCreated) { var ks = shop.GetKeyArray(Unity.Collections.Allocator.Temp); sb.Append(" barracksShop=").Append(string.Join(",", ks.ToArray())); ks.Dispose(); }
                    if (a.Length > 1 && shop.IsCreated && shop.TryGetValue(int.Parse(a[1]), out var st))
                    {
                        object bo = st; sb.Append(" | ").Append(a[1]).Append(": ");
                        foreach (var f in bo.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) sb.Append(f.Name).Append('=').Append(f.GetValue(bo)).Append(' ');
                    }
                    return Json.Obj(("ok", true), ("state", sb.ToString()));
                }
                case "deal":
                {
                    // "deal" -> the market panel deal (GameState.UIState.marketPanelDeal); "deal <sellType> <sellValue> <buyType> <buyValue>" sets it
                    object d = Systems.GameStateSystems.GameState.UIState.marketPanelDeal;
                    if (a.Length >= 5)
                    {
                        var dt = d.GetType();
                        void Set(string f, string v) { var fi = dt.GetField(f); fi.SetValue(d, fi.FieldType.IsEnum ? Enum.ToObject(fi.FieldType, int.Parse(v)) : Convert.ChangeType(v, fi.FieldType, System.Globalization.CultureInfo.InvariantCulture)); }
                        Set("TypeToSell", a[1]); Set("ValueToSell", a[2]); Set("TypeToBuy", a[3]); Set("ValueToBuy", a[4]);
                        Systems.GameStateSystems.GameState.UIState.marketPanelDeal = (Components.Structs.MarketDeal)d;
                    }
                    var cur = Systems.GameStateSystems.GameState.UIState.marketPanelDeal;
                    return Json.Obj(("ok", true), ("deal", $"{cur.TypeToSell}:{cur.ValueToSell} -> {cur.TypeToBuy}:{cur.ValueToBuy}"));
                }
                case "order":
                {
                    // "order" -> update order of the simulation group around the UI input handler (by name)
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false));
                    var sim = w.GetExistingSystem<SimulationSystemGroup>();
                    var names = sim.Systems.Select(x => x.GetType().Name + (x.Enabled ? "" : "(off)")).ToList();
                    int at = names.FindIndex(n => n.StartsWith("UIInputHandler"));
                    int from = Math.Max(0, at - (a.Length > 1 ? int.Parse(a[1]) : 3)), to = Math.Min(names.Count, at + (a.Length > 2 ? int.Parse(a[2]) : 25));
                    return Json.Obj(("ok", true), ("count", names.Count), ("at", at), ("order", string.Join(" ", names.Skip(from).Take(to - from))));
                }
                case "sysq":
                {
                    // "sysq <system short name>": its entity queries (types, with access/None) and whether it would run
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    ComponentSystemBase s = null;
                    foreach (var x in w.Systems) if (x.GetType().Name == a[1]) s = x;
                    if (s == null) return Json.Obj(("ok", false), ("error", "no system"));
                    var sb = new StringBuilder();
                    foreach (var q in s.EntityQueries)
                    {
                        sb.Append("[").Append(q.CalculateEntityCount()).Append("] ");
                        var desc = q.GetEntityQueryDesc();
                        foreach (var t in desc.All) sb.Append(t.GetManagedType()?.Name ?? "?").Append(' ');
                        foreach (var t in desc.Any) sb.Append('?').Append(t.GetManagedType()?.Name ?? "?").Append(' ');
                        foreach (var t in desc.None) sb.Append('!').Append(t.GetManagedType()?.Name ?? "?").Append(' ');
                        sb.Append("; ");
                    }
                    string grp = "";
                    foreach (var x in w.Systems)
                        if (x is ComponentSystemGroup g && g.Systems.Contains(s)) grp += g.GetType().Name + (g.Enabled ? " " : "(off) ");
                    return Json.Obj(("ok", true), ("enabled", s.Enabled), ("should", s.ShouldRunSystem()), ("group", grp.Trim()), ("lastVersion", s.LastSystemVersion), ("queries", sb.ToString()));
                }
                case "tomenu":
                {
                    // back to the main menu, as the pause menu's "quit to menu" does (UIViewManager.QuitToMenu)
                    var t = HarmonyLib.AccessTools.TypeByName("UIViewManager");
                    var m = t == null ? null : HarmonyLib.AccessTools.Method(t, "QuitToMenu");
                    if (m == null) return Json.Obj(("ok", false), ("error", "no UIViewManager.QuitToMenu"));
                    Plugin.Write("driver: QuitToMenu");
                    m.Invoke(null, null);
                    return Json.Obj(("ok", true));
                }
                case "research":
                {
                    // research state from the ResearchContainerSingleton: current id, progress, speed, completed ids
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    em.CompleteAllJobs();
                    var st = HarmonyLib.AccessTools.TypeByName("ResearchContainerSingleton");
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly(st));
                    if (q.CalculateEntityCount() != 1) return Json.Obj(("ok", false), ("error", "no research singleton"));
                    var get = typeof(EntityManagerManagedComponentExtensions).GetMethods().First(m => m.Name == "GetComponentData" && m.IsGenericMethodDefinition).MakeGenericMethod(st);
                    var single = get.Invoke(null, new object[] { em, q.GetSingletonEntity() });
                    var c = HarmonyLib.AccessTools.Field(st, "Container").GetValue(single);
                    object Fld(string n) => c.GetType().GetField(n).GetValue(c);
                    object V(object r) => r.GetType().GetProperty("Value").GetValue(r);
                    string Ids(object set)
                    {
                        var ta = set.GetType().GetMethods().First(m => m.Name == "ToNativeArray" && m.GetParameters().Length == 1);
                        var arr = (Unity.Collections.NativeArray<int>)ta.Invoke(set, new object[] { (Unity.Collections.AllocatorManager.AllocatorHandle)Unity.Collections.Allocator.Temp });
                        var l = arr.ToArray().OrderBy(x => x).ToList(); arr.Dispose();
                        return string.Join(",", l);
                    }
                    return Json.Obj(("ok", true), ("cur", V(Fld("CurrentResearchId"))), ("prog", V(Fld("ResearchProgress"))), ("speed", V(Fld("ResearchSpeed"))), ("done", Ids(Fld("CompleteResearches"))), ("bld", Ids(Fld("CompleteBuildings"))));
                }
                case "sysget":
                {
                    // "sysget <System short name> <field> [value]": read (or set a bool/int/float) instance field of a system
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    ComponentSystemBase sy = null;
                    foreach (var x in w.Systems) if (x.GetType().Name == a[1]) sy = x;
                    if (sy == null) return Json.Obj(("ok", false), ("error", "no system"));
                    var f = HarmonyLib.AccessTools.Field(sy.GetType(), a[2]);
                    if (f == null) return Json.Obj(("ok", false), ("error", "no field"));
                    if (a.Length > 3) f.SetValue(sy, Convert.ChangeType(a[3], f.FieldType, System.Globalization.CultureInfo.InvariantCulture));
                    return Json.Obj(("ok", true), ("value", Convert.ToString(f.GetValue(sy), System.Globalization.CultureInfo.InvariantCulture)));
                }
                case "hostbuild":
                {
                    // "hostbuild obj x z [orientation]" on the HOST: queue a build like a guest's build message
                    var t = Type.GetType("DinaoCoop.HostInitCommandSystem, DinaoCoop");
                    var q = t?.GetField("Builds")?.GetValue(null);
                    if (q == null) return Json.Obj(("ok", false), ("error", "no build queue"));
                    var jt = Type.GetType("Newtonsoft.Json.Linq.JObject, Newtonsoft.Json");
                    var msg = jt.GetMethod("Parse", new[] { typeof(string) }).Invoke(null, new object[] {
                        "{\"t\":\"build\",\"obj\":" + a[1] + ",\"x\":" + a[2] + ",\"z\":" + a[3] + ",\"px\":" + (a.Length > 5 ? a[4] : a[2]) + ",\"pz\":" + (a.Length > 5 ? a[5] : a[3]) + ",\"or\":\"" + (a.Length > 6 ? a[6] : "Bottom") + "\"}" });
                    q.GetType().GetMethod("Enqueue").Invoke(q, new[] { msg });
                    return Json.Obj(("ok", true));
                }
                case "sys":
                {
                    // "sys list" | "sys off <name...>" | "sys on <name...>"  (name = type name, short or full)
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var sb = new StringBuilder();
                    foreach (var s in w.Systems)
                    {
                        string full = s.GetType().FullName, shortName = s.GetType().Name;
                        if (a[1] == "list") { if (!s.Enabled) sb.Append(shortName).Append(' '); continue; }
                        for (int i = 2; i < a.Length; i++)
                            if (a[i] == shortName || a[i] == full)
                            {
                                s.Enabled = a[1] == "on";
                                sb.Append(shortName).Append(a[1] == "on" ? "=on " : "=off ");
                            }
                    }
                    return Json.Obj(("ok", true), ("result", sb.ToString().Trim()));
                }
                case "timecmd":
                {
                    // same entity the speed buttons create: 2 pause, 3 normal, 4 fast, 5 fastest (TimeScaleTaskType).
                    // Created by ProbeAfterInput right after UIInputHandler, where the game creates its own commands
                    // (created from here it was cleaned up before the time system read it).
                    ProbeAfterInput.PendingTimeCommand = int.Parse(a[1]);
                    return Json.Obj(("ok", true));
                }
                case "cmd":
                {
                    // "cmd TypeName [param N] [pos X Z]" -> game command entity, created at the start of initialization
                    var t = typeof(Systems.GameStateSystems.UIInputHandler).Assembly.GetTypes()
                        .FirstOrDefault(x => x.Namespace != null && x.Namespace.StartsWith("Components.Commands") && x.Name == a[1]);
                    if (t == null) return Json.Obj(("ok", false), ("error", "no command type " + a[1]));
                    int? param = null;
                    Unity.Mathematics.float2? pos = null;
                    bool late = false;
                    for (int i = 2; i < a.Length; i++)
                    {
                        if (a[i] == "late") late = true;
                        else if (a[i] == "param") param = int.Parse(a[++i]);
                        else if (a[i] == "target") { var tp = a[++i].Split(':'); TimeCommandSystem.NextTarget = new Entity { Index = int.Parse(tp[0]), Version = int.Parse(tp[1]) }; }
                        else if (a[i] == "pos") { pos = new Unity.Mathematics.float2(F(i + 1), F(i + 2)); i += 2; }
                    }
                    // "late": made right here on the main thread, like the game's UI buttons do (building commands
                    // made inside the systems were used up before the co-op capture saw them)
                    if (late)
                    {
                        // into the co-op guest capture system's inject queue (runs right after the UI input handler)
                        var q = Type.GetType("DinaoCoop.GuestCaptureSystem, DinaoCoop")?.GetField("Inject")?.GetValue(null)
                            as System.Collections.Concurrent.ConcurrentQueue<Action<EntityManager>>;
                        if (q == null) return Json.Obj(("ok", false), ("error", "no co-op mod"));
                        q.Enqueue(em => TimeCommandSystem.Make(em, (t, param, pos), "after input handler"));
                    }
                    else TimeCommandSystem.Pending.Enqueue((t, param, pos));
                    return Json.Obj(("ok", true));
                }
                case "shop":
                {
                    // buildable buildings: Categories[].types[] (BuildingTypeContainer) -> type and buildingUniqueIds
                    var cfg = Resources.FindObjectsOfTypeAll<ScriptableObjectDefinitions.BuildingsShopConfig>().FirstOrDefault();
                    if (cfg == null) return Json.Obj(("ok", false), ("error", "no BuildingsShopConfig"));
                    var sb = new StringBuilder();
                    foreach (var cat in cfg.Categories)
                        foreach (var c in cat.types)
                            foreach (var id in c.buildingUniqueIds)
                                sb.Append($"{id}:{c.type} ");
                    return Json.Obj(("ok", true), ("ids", sb.ToString().Trim()));
                }
                case "missions":
                {
                    var cfg = Resources.FindObjectsOfTypeAll<ScriptableObjectDefinitions.CommonConfigurationDefinition>().FirstOrDefault();
                    if (cfg == null) return Json.Obj(("ok", false), ("error", "no CommonConfigurationDefinition"));
                    var sb = new StringBuilder();
                    foreach (var m in cfg.endlessMissions) sb.Append($"{m.missionId}:{m.name}:{m.faction}:{m.type}; ");
                    return Json.Obj(("ok", true), ("endless", sb.ToString()), ("tutorial", cfg.tutorialMission?.missionId ?? -1));
                }
                case "endless":
                {
                    // "endless <missionId>": start a new endless game on that mission's map (from the main menu)
                    var cfg = Resources.FindObjectsOfTypeAll<ScriptableObjectDefinitions.CommonConfigurationDefinition>().FirstOrDefault();
                    var menu = Resources.FindObjectsOfTypeAll<UI.MainMenuScripts.MainMenu>().FirstOrDefault();
                    if (cfg == null || menu == null) return Json.Obj(("ok", false), ("error", "no config or main menu"));
                    int id = int.Parse(a[1]);
                    var mission = cfg.endlessMissions.FirstOrDefault(m => m.missionId == id) ?? cfg.GetMissionById(id);
                    if (mission == null) return Json.Obj(("ok", false), ("error", "no mission " + id));
                    Plugin.Write($"driver: NewEndlessGame({id} {mission.name})");
                    menu.NewEndlessGame(mission, default(ScriptableObjectDefinitions.ConfigOverrides.EndlessOverride));
                    return Json.Obj(("ok", true), ("name", mission.name));
                }
                case "coopmap":
                {
                    // "coopmap idx:ver" -> the guest puppet the co-op mod maps this host unit to (reflection into DinaoCoop)
                    var t = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("DinaoCoop.GuestPuppetSystem")).FirstOrDefault(x => x != null);
                    if (t == null) return Json.Obj(("ok", false), ("error", "co-op mod not loaded"));
                    var inst = t.GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
                    var map = t.GetField("_map", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(inst) as System.Collections.IDictionary;
                    var p = a[1].Split(':');
                    long key = ((long)int.Parse(p[0]) << 32) | (uint)int.Parse(p[1]);
                    if (map == null) return Json.Obj(("ok", false), ("error", "no map"));
                    if (!map.Contains(key)) return Json.Obj(("ok", true), ("mapped", false));
                    var e = (Entity)map[key];
                    var w = GameWorld();
                    bool exists = w != null && w.EntityManager.Exists(e);
                    string pos = exists && w.EntityManager.HasComponent<Unity.Transforms.Translation>(e) ? w.EntityManager.GetComponentData<Unity.Transforms.Translation>(e).Value.ToString() : "-";
                    string cat = exists ? Category(w.EntityManager, e) ?? "none" : "-";
                    bool disabled = exists && w.EntityManager.HasComponent<Disabled>(e);
                    return Json.Obj(("ok", true), ("mapped", true), ("entity", $"{e.Index}:{e.Version}"), ("exists", exists), ("pos", pos), ("cat", cat), ("disabled", disabled));
                }
                case "economy":
                {
                    // economy totals (Current* .value) and the sum of every storage type's "stored" field
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var sb = new StringBuilder();
                    var asm = typeof(Systems.GameStateSystems.UIInputHandler).Assembly;
                    var getData = typeof(EntityManager).GetMethods().First(x => x.Name == "GetComponentData" && x.IsGenericMethodDefinition && x.GetParameters().Length == 1);
                    foreach (var t in asm.GetTypes().Where(x => x.IsValueType && typeof(IComponentData).IsAssignableFrom(x)
                                                                 && (x.FullName.StartsWith("Components.RawComponents.Current") || x.Name.EndsWith("Storage")))
                                                     .OrderBy(x => x.Name))
                    {
                        var f = t.GetField("value") ?? t.GetField("stored");
                        if (f == null || f.FieldType != typeof(int)) continue;
                        var q = em.CreateEntityQuery(ComponentType.ReadOnly(t));
                        long sum = 0;
                        int n = 0;
                        using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                            foreach (var e in arr) { sum += (int)f.GetValue(getData.MakeGenericMethod(t).Invoke(em, new object[] { e })); n++; }
                        if (n > 0) sb.Append($"{t.Name}={sum}({n}) ");
                    }
                    return Json.Obj(("ok", true), ("economy", sb.ToString().Trim()));
                }
                case "killcat":
                case "disablecat":
                {
                    // "killcat citizen" destroys / "disablecat citizen" adds Disabled to every entity of a census category
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Unity.Transforms.Translation>(), ComponentType.ReadOnly<Components.RawComponents.ObjectId>());
                    int n = 0;
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                            if (Category(em, e) == a[1])
                            {
                                if (a[0] == "killcat") em.DestroyEntity(e); else em.AddComponent<Disabled>(e);
                                n++;
                            }
                    Plugin.Write($"driver: {a[0]} {a[1]}: {n}");
                    return Json.Obj(("ok", true), ("count", n));
                }
                case "spawncat":
                {
                    // "spawncat citizen n" -> instantiate the PREFAB of the first entity of this category n times next to it
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Unity.Transforms.Translation>(), ComponentType.ReadOnly<Components.RawComponents.ObjectId>());
                    var pq = em.CreateEntityQuery(new EntityQueryDesc
                    {
                        All = new[] { ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Prefab>() },
                        Options = EntityQueryOptions.IncludePrefab,
                    });
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                    using (var pre = pq.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            bool wantStatic = a[1] == "enemystatic";
                            if (wantStatic ? !(Category(em, e) == "enemy" && !em.HasComponent<Components.RawComponents.MoveHeading>(e)) : Category(em, e) != a[1]) continue;
                            int obj = em.GetComponentData<Components.RawComponents.ObjectId>(e).value;
                            var prefab = pre.FirstOrDefault(p => em.GetComponentData<Components.RawComponents.ObjectId>(p).value == obj);
                            if (prefab == Entity.Null) return Json.Obj(("ok", false), ("error", "no prefab"));
                            var pos = em.GetComponentData<Unity.Transforms.Translation>(e).Value;
                            for (int i = 0; i < int.Parse(a[2]); i++)
                            {
                                var s = em.Instantiate(prefab);
                                if (em.HasComponent<Unity.Transforms.Translation>(s))
                                    em.SetComponentData(s, new Unity.Transforms.Translation { Value = pos + new Unity.Mathematics.float3(i % 5, 0, i / 5) });
                            }
                            Plugin.Write($"driver: spawncat {a[1]} obj {obj} x {a[2]}");
                            return Json.Obj(("ok", true), ("obj", obj));
                        }
                    return Json.Obj(("ok", false), ("error", "no entity of that category"));
                }
                case "scan":
                {
                    // "scan begin" stores a hash of every game component of every non-unit entity; "scan diff" lists
                    // the component types that changed since (how many entities, example), to find the economy state.
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var now = Scanner.Hash(w.EntityManager);
                    if (a[1] == "begin") { Scanner.Base = now; return Json.Obj(("ok", true), ("entries", now.Count)); }
                    return Json.Obj(("ok", true), ("diff", Scanner.Diff(w.EntityManager, Scanner.Base, now)));
                }
                case "history":
                    History.On = a[1] == "on";
                    if (!History.On) History.Frames.Clear();
                    return Json.Obj(("ok", true), ("frames", History.Frames.Count));
                case "censusat":
                {
                    // host positions at session time T, interpolated between the two recorded frames around T
                    float t = F(1);
                    var fr = History.Frames;
                    if (fr.Count < 2) return Json.Obj(("ok", false), ("error", "no history"));
                    int k = fr.FindIndex(f => f.T >= t);
                    if (k <= 0) return Json.Obj(("ok", false), ("error", $"T {t} outside history {fr[0].T}..{fr[fr.Count - 1].T}"));
                    var f0 = fr[k - 1];
                    var f1 = fr[k];
                    float u = (t - f0.T) / Math.Max(1e-6f, f1.T - f0.T);
                    var sb = new StringBuilder();
                    var counts = new Dictionary<string, int>();
                    foreach (var kv in f1.Map)
                    {
                        var r1 = kv.Value;
                        float x = r1.X, z = r1.Z, x0 = r1.X, z0 = r1.Z;
                        if (f0.Map.TryGetValue(kv.Key, out var r0)) { x = r0.X + (r1.X - r0.X) * u; z = r0.Z + (r1.Z - r0.Z) * u; x0 = r0.X; z0 = r0.Z; }
                        // fields 7-10: the unit's real positions in the two host frames around T (a jump between them
                        // makes the interpolated point a place the unit never was)
                        sb.Append($"{r1.Cat} {r1.Obj} {x:F3} {z:F3} 1 {kv.Key.Index}:{kv.Key.Version} {r1.Hp:F2} {x0:F3} {z0:F3} {r1.X:F3} {r1.Z:F3};");
                        counts.TryGetValue(r1.Cat, out int n);
                        counts[r1.Cat] = n + 1;
                    }
                    return Json.Obj(("ok", true), ("session", t), ("frameGap", f1.T - f0.T),
                        ("counts", string.Join(" ", counts.OrderBy(c => c.Key).Select(c => $"{c.Key}={c.Value}"))), ("list", sb.ToString()));
                }
                case "census":
                {
                    // every entity with Translation + ObjectId, by category: "cat objId x z mover;..."
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Unity.Transforms.Translation>(), ComponentType.ReadOnly<Components.RawComponents.ObjectId>());
                    var sb = new StringBuilder();
                    var counts = new Dictionary<string, int>();
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            string cat = Category(em, e);
                            if (cat == null) continue; // buildings, trees, resources: static
                            bool mover = em.HasComponent<Components.RawComponents.MoveHeading>(e);
                            var t = em.GetComponentData<Unity.Transforms.Translation>(e).Value;
                            int obj = em.GetComponentData<Components.RawComponents.ObjectId>(e).value;
                            float hp = em.HasComponent<Components.Health>(e) ? em.GetComponentData<Components.Health>(e).currentHealth : -1f;
                            sb.Append($"{cat} {obj} {t.x:F3} {t.z:F3} {(mover ? 1 : 0)} {e.Index}:{e.Version} {hp:F2};");
                            string key = cat + (mover ? "" : "(static)");
                            counts.TryGetValue(key, out int n);
                            counts[key] = n + 1;
                        }
                    // projectiles have no ObjectId: count them separately
                    counts["projectileFly"] = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.ProjectileFlyData>()).CalculateEntityCount();
                    counts["projectileStuck"] = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.ProjectileStuckData>()).CalculateEntityCount();
                    float st = -1;
                    var sq = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.CurrentSessionTimeSingleton>());
                    if (sq.CalculateEntityCount() == 1) st = sq.GetSingleton<Components.SingletonComponents.CurrentSessionTimeSingleton>().elapsedTime;
                    // the positions belong to the end of the last frame, not to the clock that already moved on
                    if (History.PositionsTime >= 0) st = History.PositionsTime;
                    float drawn = -1f; try { var gp = Type.GetType("DinaoCoop.GuestPuppetSystem, DinaoCoop"); var fd = gp?.GetField("DrawnAt"); if (fd != null) drawn = (float)fd.GetValue(null); } catch (Exception) { }
                    return Json.Obj(("ok", true), ("session", st), ("drawn", drawn), ("counts", string.Join(" ", counts.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"))), ("list", sb.ToString()));
                }
                case "buildables":
                {
                    // building prefabs the player can place: ObjectId, a mesh name, key components
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(new EntityQueryDesc
                    {
                        All = new[] { ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Prefab>(), ComponentType.ReadOnly<Components.BuildingBase>(), ComponentType.ReadOnly<Components.PriceBase>() },
                        None = new[] { ComponentType.ReadOnly<Components.Enemy>() },
                        Options = EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabled,
                    });
                    var sb = new StringBuilder();
                    var seen = new HashSet<int>();
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            int id = em.GetComponentData<Components.RawComponents.ObjectId>(e).value;
                            if (!seen.Add(id)) continue;
                            string mesh = "-";
                            if (em.HasComponent<LinkedEntityGroup>(e))
                            {
                                var buf = em.GetBuffer<LinkedEntityGroup>(e);
                                for (int i = 0; i < buf.Length && mesh == "-"; i++)
                                    if (em.HasComponent<Unity.Rendering.RenderMesh>(buf[i].Value)) { var rm = em.GetSharedComponentData<Unity.Rendering.RenderMesh>(buf[i].Value); if (rm.mesh != null && !rm.mesh.name.StartsWith("Quad")) mesh = rm.mesh.name; }
                            }
                            sb.Append(id).Append(':').Append(mesh).Append(em.HasComponent<Components.SectionBuilding>(e) ? ":section" : "").Append("; ");
                        }
                    return Json.Obj(("ok", true), ("list", sb.ToString()));
                }
                case "dump":
                {
                    // "dump idx:ver": every component of an entity with its field values (tags by name; buffers: length)
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var pp = a[1].Split(':');
                    var e = new Entity { Index = int.Parse(pp[0]), Version = int.Parse(pp[1]) };
                    if (!em.Exists(e)) return Json.Obj(("ok", false), ("error", "gone"));
                    var gm = typeof(EntityManager).GetMethods().First(x => x.Name == "GetComponentData" && x.IsGenericMethodDefinition && x.GetParameters().Length == 1);
                    var parts = new List<string>();
                    using (var types = em.GetComponentTypes(e, Unity.Collections.Allocator.Temp))
                        foreach (var ct in types)
                        {
                            var t = ct.GetManagedType();
                            if (t == null) continue;
                            string n = t.FullName;
                            try
                            {
                                if (ct.IsBuffer) { parts.Add(n + "=buffer"); continue; }
                                if (ct.IsSharedComponent || ct.IsManagedComponent || !t.IsValueType) { parts.Add(n + "=shared"); continue; }
                                if (TypeManager.GetTypeInfo(ct.TypeIndex).IsZeroSized) { parts.Add(n); continue; }
                                object v = gm.MakeGenericMethod(t).Invoke(em, new object[] { e });
                                var sb = new StringBuilder();
                                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                                {
                                    var fv = f.GetValue(v);
                                    string str = fv is float ff ? ff.ToString("G4", System.Globalization.CultureInfo.InvariantCulture) : Convert.ToString(fv, System.Globalization.CultureInfo.InvariantCulture);
                                    sb.Append(f.Name).Append(':').Append(str).Append(',');
                                }
                                parts.Add(n + "=" + sb);
                            }
                            catch (Exception ex) { parts.Add(n + "=?" + ex.GetType().Name); }
                        }
                    parts.Sort(StringComparer.Ordinal);
                    return Json.Obj(("ok", true), ("comps", string.Join(" ;; ", parts)));
                }
                case "obstacles":
                {
                    // ray/collision obstacles (CollisionObstacleBase): world position (with parent), size; flags odd ones
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.CollisionObstacleBase>(), ComponentType.ReadOnly<Unity.Transforms.Translation>());
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    var sb = new StringBuilder(); int n = 0, odd = 0;
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            n++;
                            var t = em.GetComponentData<Unity.Transforms.Translation>(e).Value;
                            var r = em.HasComponent<Unity.Transforms.Rotation>(e) ? em.GetComponentData<Unity.Transforms.Rotation>(e).Value.value : new Unity.Mathematics.float4(0, 0, 0, 1);
                            string par = "";
                            var pt = Unity.Mathematics.float3.zero;
                            if (em.HasComponent<Unity.Transforms.Parent>(e))
                            {
                                var pe = em.GetComponentData<Unity.Transforms.Parent>(e).Value;
                                par = $"{pe.Index}:{pe.Version}";
                                if (em.Exists(pe) && em.HasComponent<Unity.Transforms.Translation>(pe)) pt = em.GetComponentData<Unity.Transforms.Translation>(pe).Value; else par += "(no translation)";
                            }
                            var cb = em.GetComponentData<Components.CollisionObstacleBase>(e);
                            var data = cb.value.Value;
                            float wdt = data.width, len = data.length;
                            var wp = t + pt;
                            bool bad = float.IsNaN(wp.x) || float.IsNaN(wp.z) || Unity.Mathematics.math.abs(wp.x) > 5000 || Unity.Mathematics.math.abs(wp.z) > 5000 || wdt > 200 || len > 200 || Unity.Mathematics.math.lengthsq(r) < 0.5f || par.Contains("no translation");
                            if (bad || a.Length > 1 && a[1] == "all")
                            {
                                if (bad) odd++;
                                int obj = em.HasComponent<Components.RawComponents.ObjectId>(e) ? em.GetComponentData<Components.RawComponents.ObjectId>(e).value : -1;
                                sb.Append($"{e.Index}:{e.Version} obj {obj} pos {wp.x.ToString("F1", inv)},{wp.z.ToString("F1", inv)} rot {r} size {wdt}x{len} parent {par} dis {em.HasComponent<Disabled>(e)}; ");
                            }
                        }
                    return Json.Obj(("ok", true), ("count", n), ("odd", odd), ("list", sb.ToString()));
                }
                case "raycache":
                {
                    // the ray obstacle cache's native containers: which are created (IsCreated) and their pointers
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    em.CompleteAllJobs();
                    var asm = typeof(Systems.GameStateSystems.UIInputHandler).Assembly;
                    var contType = asm.GetTypes().FirstOrDefault(t => t.Name == "RayObstacleCacheContainer");
                    object cont = null;
                    foreach (var t in asm.GetTypes())
                    {
                        if (!t.IsClass || !typeof(IComponentData).IsAssignableFrom(t)) continue;
                        var f = t.GetField("Container");
                        if (f == null || f.FieldType != contType) continue;
                        var q = em.CreateEntityQuery(ComponentType.ReadOnly(t));
                        if (q.CalculateEntityCount() != 1) continue;
                        var get = typeof(EntityManagerManagedComponentExtensions).GetMethods().First(m => m.Name == "GetComponentData" && m.IsGenericMethodDefinition).MakeGenericMethod(t);
                        cont = f.GetValue(get.Invoke(null, new object[] { em, q.GetSingletonEntity() }));
                    }
                    if (cont == null) return Json.Obj(("ok", false), ("error", "no ray cache container"));
                    var sb = new StringBuilder();
                    void Walk(object o, string path, int depth)
                    {
                        if (o == null || depth > 4) return;
                        foreach (var f in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                        {
                            object v; try { v = f.GetValue(o); } catch { continue; }
                            if (v == null) { sb.Append(path + f.Name + "=null; "); continue; }
                            var ic = v.GetType().GetProperty("IsCreated");
                            if (ic != null) { try { sb.Append(path + f.Name + ".IsCreated=" + ic.GetValue(v) + "; "); } catch { } }
                            var rd = v.GetType().GetMethod("Read", Type.EmptyTypes);
                            if (rd != null) { try { var inner = rd.Invoke(v, null); var iic = inner?.GetType().GetProperty("IsCreated"); sb.Append(path + f.Name + ".Read().IsCreated=" + (iic != null ? iic.GetValue(inner) : "?") + "; "); } catch (Exception ex) { sb.Append(path + f.Name + ".Read()!" + ex.GetType().Name + "; "); } }
                            if (f.FieldType.IsPointer || f.FieldType == typeof(IntPtr)) { sb.Append(path + f.Name + "=" + (f.FieldType == typeof(IntPtr) ? v.ToString() : "ptr") + "; "); continue; }
                            if (v.GetType().IsValueType && !v.GetType().IsPrimitive && !v.GetType().IsEnum && v.GetType().Namespace != "Unity.Mathematics")
                                Walk(v, path + f.Name + ".", depth + 1);
                        }
                    }
                    Walk(Field(cont, "MultiBoundLayout"), "", 0);
                    return Json.Obj(("ok", true), ("state", sb.ToString()));
                }
                case "prefabs":
                {
                    // "prefabs objId" -> prefab entities with this ObjectId and their component count
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    int want = int.Parse(a[1]);
                    var q = em.CreateEntityQuery(new EntityQueryDesc
                    {
                        All = new[] { ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Prefab>() },
                        Options = EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabled,
                    });
                    var sb = new StringBuilder();
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                            if (em.GetComponentData<Components.RawComponents.ObjectId>(e).value == want)
                                using (var types = em.GetComponentTypes(e, Unity.Collections.Allocator.Temp))
                                    sb.Append($"{e.Index}:{e.Version}({types.Length}) ");
                    return Json.Obj(("ok", true), ("prefabs", sb.ToString().Trim()));
                }
                case "fortify":
                {
                    // "fortify value": every own building (BuildingBase, not Enemy) gets this health (Health and HealthBase
                    // float fields), so a bot test does not lose the map to the first wave. Test copies only.
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    float v = F(1);
                    var q = em.CreateEntityQuery(new EntityQueryDesc
                    {
                        All = new[] { ComponentType.ReadOnly<Components.BuildingBase>(), ComponentType.ReadWrite<Components.Health>(), ComponentType.ReadWrite<Components.HealthBase>() },
                        None = new[] { ComponentType.ReadOnly<Components.Enemy>() },
                    });
                    int n = 0;
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            object h = em.GetComponentData<Components.Health>(e), hb = em.GetComponentData<Components.HealthBase>(e);
                            foreach (var f in typeof(Components.Health).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                                if (f.FieldType == typeof(float)) f.SetValue(h, v);
                            foreach (var f in typeof(Components.HealthBase).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                                if (f.FieldType == typeof(float)) f.SetValue(hb, v);
                            em.SetComponentData(e, (Components.Health)h);
                            em.SetComponentData(e, (Components.HealthBase)hb);
                            n++;
                        }
                    return Json.Obj(("ok", true), ("buildings", n));
                }
                case "unitprefabs":
                {
                    // prefab units that are NOT enemies: "objId:idx:ver:melee" (player soldiers, citizens)
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(new EntityQueryDesc
                    {
                        All = new[] { ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Prefab>(), ComponentType.ReadOnly<Components.UnitBase>() },
                        None = new[] { ComponentType.ReadOnly<Components.Enemy>() },
                        Options = EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabled,
                    });
                    var sb = new StringBuilder();
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                            sb.Append($"{em.GetComponentData<Components.RawComponents.ObjectId>(e).value}:{e.Index}:{e.Version}:{(em.HasComponent<Components.MeleeUnit>(e) ? "m" : "-")}{(em.HasComponent<Components.Citizen>(e) ? "c" : "-")} ");
                    return Json.Obj(("ok", true), ("prefabs", sb.ToString().Trim()));
                }
                case "clonemany":
                {
                    // "clonemany idx:ver n spacing" -> n copies of a LIVE (fully initialised) entity in a grid around it
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var p = a[1].Split(':');
                    var src = new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
                    if (!em.Exists(src)) return Json.Obj(("ok", false), ("error", "no source"));
                    int n = int.Parse(a[2]);
                    float sp = F(3);
                    var c = em.GetComponentData<Unity.Transforms.Translation>(src).Value;
                    int side = (int)Math.Ceiling(Math.Sqrt(n));
                    for (int i = 0; i < n; i++)
                    {
                        var e = em.Instantiate(src);
                        em.SetComponentData(e, new Unity.Transforms.Translation
                        {
                            Value = new Unity.Mathematics.float3(c.x + (i % side - side / 2f) * sp, c.y, c.z + (i / side - side / 2f) * sp),
                        });
                    }
                    Plugin.Write($"driver: cloned {src} x {n}");
                    return Json.Obj(("ok", true));
                }
                case "spawnmany":
                {
                    // "spawnmany objId n x z spacing" -> n instances of the first prefab with this ObjectId in a square grid
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    int want = int.Parse(a[1]), n = int.Parse(a[2]);
                    float cx = F(3), cz = F(4), sp = F(5);
                    var q = em.CreateEntityQuery(new EntityQueryDesc
                    {
                        All = new[] { ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Prefab>() },
                        Options = EntityQueryOptions.IncludePrefab,
                    });
                    Entity prefab = Entity.Null;
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                            if (em.GetComponentData<Components.RawComponents.ObjectId>(e).value == want) { prefab = e; break; }
                    if (prefab == Entity.Null) return Json.Obj(("ok", false), ("error", "no prefab"));
                    int side = (int)Math.Ceiling(Math.Sqrt(n));
                    for (int i = 0; i < n; i++)
                    {
                        var e = em.Instantiate(prefab);
                        if (em.HasComponent<Unity.Transforms.Translation>(e))
                            em.SetComponentData(e, new Unity.Transforms.Translation
                            {
                                Value = new Unity.Mathematics.float3(cx + (i % side - side / 2f) * sp, 0f, cz + (i / side - side / 2f) * sp),
                            });
                    }
                    Plugin.Write($"driver: spawned {n} x ObjectId {want} at {cx},{cz}");
                    return Json.Obj(("ok", true), ("prefab", $"{prefab.Index}:{prefab.Version}"));
                }
                case "spawn":
                {
                    // "spawn idx:ver x y z" -> Instantiate this (prefab) entity at a position
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var p = a[1].Split(':');
                    var src = new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
                    var e = em.Instantiate(src);
                    if (em.HasComponent<Unity.Transforms.Translation>(e))
                        em.SetComponentData(e, new Unity.Transforms.Translation { Value = new Unity.Mathematics.float3(F(2), F(3), F(4)) });
                    Plugin.Write($"driver: spawned {e} from {src}");
                    return Json.Obj(("ok", true), ("entity", $"{e.Index}:{e.Version}"));
                }
                case "childcheck":
                {
                    // Child buffers whose entries are dead or not linked back (crash in LocalToParentSystem)
                    var w = GameWorld();
                    var em = w.EntityManager;
                    em.CompleteAllJobs();
                    var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Unity.Transforms.Child>() }, Options = EntityQueryOptions.IncludeDisabled | EntityQueryOptions.IncludePrefab });
                    var sb = new StringBuilder(); int n = 0, dead = 0, nolink = 0;
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            var buf = em.GetBuffer<Unity.Transforms.Child>(e);
                            for (int i = 0; i < buf.Length; i++)
                            {
                                n++;
                                var c = buf[i].Value;
                                bool ex = em.Exists(c);
                                bool ok = ex && em.HasComponent<Unity.Transforms.LocalToParent>(c) && em.HasComponent<Unity.Transforms.Parent>(c) && em.HasComponent<Unity.Transforms.LocalToWorld>(c);
                                if (ok) continue;
                                if (!ex) dead++; else nolink++;
                                if (dead + nolink <= 15)
                                {
                                    int obj = em.HasComponent<Components.RawComponents.ObjectId>(e) ? em.GetComponentData<Components.RawComponents.ObjectId>(e).value : -1;
                                    sb.Append($"parent {e.Index}:{e.Version} obj {obj} disabled {em.HasComponent<Disabled>(e)} alive {em.HasComponent<Unity.Transforms.LocalToWorld>(e)} child {c.Index}:{c.Version} exists {ex}; ");
                                }
                            }
                        }
                    return Json.Obj(("ok", true), ("children", n), ("dead", dead), ("nolink", nolink), ("list", sb.ToString()));
                }
                case "res":
                {
                    // "res N": every Current* resource (what the game really spends) to N
                    var w = GameWorld();
                    var em = w.EntityManager;
                    int n = int.Parse(a[1]); var done = new List<string>();
                    foreach (var t in typeof(Components.RawComponents.CurrentSouls).Assembly.GetTypes())
                    {
                        if (t.Namespace != "Components.RawComponents" || !t.Name.StartsWith("Current")) continue;
                        if (a.Length > 2 && !t.Name.EndsWith(a[2])) continue;  // "res N Wood": only that one
                        var vc = t.GetField("valueContainer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (vc == null) continue;
                        var q = em.CreateEntityQuery(ComponentType.ReadWrite(t));
                        if (q.CalculateEntityCount() != 1) continue;
                        var e = q.GetSingletonEntity();
                        var get = typeof(EntityManager).GetMethods().First(m => m.Name == "GetComponentData" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1).MakeGenericMethod(t);
                        var set = typeof(EntityManager).GetMethods().First(m => m.Name == "SetComponentData" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Entity)).MakeGenericMethod(t);
                        object boxed = get.Invoke(em, new object[] { e });
                        object c = vc.GetValue(boxed);
                        foreach (var g in c.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) if (g.Name == "value") g.SetValue(c, n);
                        vc.SetValue(boxed, c);
                        foreach (var g in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) if (g.FieldType == typeof(int)) g.SetValue(boxed, n);
                        set.Invoke(em, new[] { e, boxed });
                        done.Add(t.Name);
                    }
                    return Json.Obj(("ok", true), ("set", string.Join(",", done)));
                }
                case "conq":
                {
                    var w = GameWorld();
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.ConstructionQueueBuffer>());
                    var sb = new StringBuilder();
                    foreach (var x in em.GetBuffer<Components.SingletonComponents.ConstructionQueueBuffer>(q.GetSingletonEntity()).ToNativeArray(Unity.Collections.Allocator.Temp)) sb.Append($"{x.constructionEntity.Index}:{x.constructionEntity.Version} ");
                    return Json.Obj(("ok", true), ("q", sb.ToString().Trim()));
                }
                case "objcount":
                {
                    // "objcount id [id..]" -> live entities with that ObjectId and their positions
                    var w = GameWorld();
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Unity.Transforms.LocalToWorld>());
                    var sb = new StringBuilder();
                    using (var es = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in es)
                        {
                            int o = em.GetComponentData<Components.RawComponents.ObjectId>(e).value;
                            if (!a.Skip(1).Contains(o.ToString())) continue;
                            var p = em.GetComponentData<Unity.Transforms.LocalToWorld>(e).Position;
                            sb.Append($"{o}@{p.x:F0},{p.z:F0} ");
                        }
                    return Json.Obj(("ok", true), ("list", sb.ToString().Trim()));
                }
                case "breakchild":
                {
                    // crash test: destroy children of symbols/others so that the parent's Child buffer keeps them
                    var w = GameWorld();
                    var em = w.EntityManager;
                    em.CompleteAllJobs();
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Unity.Transforms.Child>(), ComponentType.ReadOnly<Components.BuildingBase>());
                    int n = 0, want = int.Parse(a[1]);
                    var list = new List<Entity>();
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr) { var buf = em.GetBuffer<Unity.Transforms.Child>(e); if (buf.Length > 0) list.Add(buf[0].Value); if (list.Count >= want) break; }
                    foreach (var c in list)
                        if (em.Exists(c) && em.HasComponent<Unity.Transforms.PreviousParent>(c)) { em.RemoveComponent<Unity.Transforms.PreviousParent>(c); em.DestroyEntity(c); n++; }
                    for (int i = 0; i < want; i++) em.CreateEntity(ComponentType.ReadOnly<Components.Enemy>()); // reuse the freed indices
                    return Json.Obj(("ok", true), ("broken", n));
                }
                case "icons":
                {
                    // symbols above objects: "objectId@x,z:type"
                    var w = GameWorld();
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.Indicator>(), ComponentType.ReadOnly<LinkedEntityGroup>());
                    var sb = new StringBuilder();
                    using (var es = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in es)
                        {
                            var t = em.GetComponentData<Components.Indicator>(e).TrackableReference;
                            if (!em.Exists(t) || !em.HasComponent<Unity.Transforms.Translation>(t)) continue;
                            var p = em.GetComponentData<Unity.Transforms.Translation>(t).Value;
                            foreach (var part in em.GetBuffer<LinkedEntityGroup>(e).ToNativeArray(Unity.Collections.Allocator.Temp))
                                if (em.Exists(part.Value) && em.HasComponent<Components.IndicatorViewType>(part.Value))
                                    sb.Append($"{p.x:F0},{p.z:F0}:{em.GetComponentData<Components.IndicatorViewType>(part.Value).Value}|");
                        }
                    return Json.Obj(("ok", true), ("list", sb.ToString()));
                }
                case "bindings":
                {
                    // the game's current key bindings, to pick a free key for the mod
                    var mgr = AccessTools.Property(typeof(Systems.InputSystems.PlayerInputManager), "Instance").GetValue(null);
                    var cur = AccessTools.Field(typeof(Systems.InputSystems.PlayerInputManager), "CurrentKeyCodes").GetValue(mgr);
                    var sb = new System.Text.StringBuilder();
                    void Walk(object o, string path, int depth)
                    {
                        if (o == null || depth > 7) return;
                        var t = o.GetType();
                        if (o is KeyCode kc) { sb.AppendLine(path + " = " + kc); return; }
                        if (t.IsPrimitive || o is string) { if (path.EndsWith("ourceType") || path.EndsWith("uttonId") || path.EndsWith("modifier")) sb.AppendLine(path + " = " + o); return; }
                        if (o is System.Collections.IEnumerable en) { int i = 0; foreach (var x in en) Walk(x, path + "[" + i++ + "]", depth + 1); return; }
                        foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                            Walk(f.GetValue(o), path + "." + f.Name, depth + 1);
                    }
                    Walk(cur, "cur", 0);
                    var js = sb.ToString();
                    File.WriteAllText("D:/coop-test/dinao/logs/bindings.txt", js);
                    return Json.Obj(("ok", true), ("len", js.Length));
                }
                case "netlist":
                {
                    // "netlist": what the top-right list shows; "netlist delay <ms>": hold our echo answers back (fake slow line)
                    var nl = Type.GetType("DinaoCoop.NetList, DinaoCoop");
                    if (a.Length > 2 && a[1] == "delay") nl.GetField("EchoDelay").SetValue(null, double.Parse(a[2], CultureInfo.InvariantCulture));
                    var args = new object[] { null };
                    string text = (string)nl.GetMethod("Text").Invoke(null, args);
                    int mode = (int)nl.GetField("Mode").GetValue(null);
                    string sync = (string)nl.GetMethod("SyncText").Invoke(null, new object[] { null });
                    var det = string.Join(" | ", (System.Collections.Generic.List<string>)nl.GetMethod("Details").Invoke(null, null));
                    return Json.Obj(("ok", true), ("text", text), ("shown", mode > 0), ("mode", mode), ("rtt", Math.Round((double)nl.GetField("Rtt").GetValue(null))),
                        ("last", Math.Round((double)nl.GetField("LastRtt").GetValue(null))), ("sync", sync), ("details", det),
                        ("mine", string.Join(",", (int[])nl.GetField("Mine").GetValue(null))), ("theirs", string.Join(",", (int[])nl.GetField("Theirs").GetValue(null))),
                        ("spikes", (int)nl.GetField("Spikes").GetValue(null)), ("drops", (int)nl.GetField("Drops").GetValue(null)),
                        ("up", Math.Round((double)nl.GetField("UpKBs").GetValue(null), 2)), ("down", Math.Round((double)nl.GetField("DownKBs").GetValue(null), 2)));
                }
                case "camrot":
                {
                    var c = Camera.main; if (c == null) return Json.Obj(("ok", false));
                    var e = c.transform.rotation.eulerAngles;
                    return Json.Obj(("ok", true), ("y", Math.Round(e.y, 1)), ("x", Math.Round(e.x, 1)));
                }
                case "campos":
                {
                    // "campos x z": put the camera root there
                    var w = GameWorld();
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.MainCameraRoot>(), ComponentType.ReadWrite<Unity.Transforms.Translation>());
                    var root = q.GetSingletonEntity();
                    var t = em.GetComponentData<Unity.Transforms.Translation>(root);
                    var cam = w.GetExistingSystem<Systems.CameraControllerSystem>();
                    HarmonyLib.AccessTools.Method(typeof(Systems.CameraControllerSystem), "SetCameraPosition").Invoke(cam, new object[] { new Unity.Mathematics.float3(F(1), t.Value.y, F(2)), root, t, true });
                    return Json.Obj(("ok", true));
                }
                case "netsend":
                {
                    // "netsend <json>": send a raw co-op message to the other side
                    var t = Type.GetType("DinaoCoop.Plugin, DinaoCoop");
                    object net = (object)t.GetField("Net", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) ?? t.GetProperty("Net", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
                    var ok = net.GetType().GetMethod("Send", new[] { typeof(string) }).Invoke(net, new object[] { line.Substring(8).Trim() });
                    return Json.Obj(("ok", true), ("sent", ok.ToString()));
                }
                case "cellat":
                {
                    // "cellat x z x z ...": the map's cell flags there
                    var w = GameWorld();
                    var em = w.EntityManager;
                    em.CompleteAllJobs();
                    var t = AccessTools.TypeByName("Components.SharedContainerSingletons.GlobalMapFriendlySingleton");
                    var q = em.CreateEntityQuery(ComponentType.ReadOnly(t));
                    var get = typeof(EntityManagerManagedComponentExtensions).GetMethods().First(m => m.Name == "GetComponentData" && m.IsGenericMethodDefinition).MakeGenericMethod(t);
                    var map = (Utility.NativeContainers.GlobalMap)AccessTools.Field(t, "Container").GetValue(get.Invoke(null, new object[] { em, q.GetSingletonEntity() }));
                    var sb = new StringBuilder();
                    for (int i = 1; i + 1 < a.Length; i += 2) sb.Append(a[i]).Append(',').Append(a[i + 1]).Append('=').Append(map.GetFullMapCellValueByPos(new Unity.Mathematics.float2(F(i), F(i + 1)))).Append(" | ");
                    return Json.Obj(("ok", true), ("cells", sb.ToString()));
                }
                case "bursthash": return Json.Obj(("ok", true), ("r", BurstMap.Find(a[1])));
                case "souls":
                {
                    var w = GameWorld();
                    var em = w.EntityManager;
                    var q = em.CreateEntityQuery(ComponentType.ReadWrite<Components.RawComponents.CurrentSouls>());
                    object boxed = q.GetSingleton<Components.RawComponents.CurrentSouls>();
                    var vf = boxed.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    foreach (var f in vf)
                        if (f.FieldType == typeof(int)) f.SetValue(boxed, int.Parse(a[1]));
                        else if (f.FieldType == typeof(Components.RawComponents.CurrentResources))
                        {
                            object c = f.GetValue(boxed);
                            foreach (var g in c.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) if (g.Name == "value") g.SetValue(c, int.Parse(a[1]));
                            f.SetValue(boxed, c);
                        }
                    em.SetComponentData(q.GetSingletonEntity(), (Components.RawComponents.CurrentSouls)boxed);
                    return Json.Obj(("ok", true), ("fields", string.Join(",", vf.Select(x => x.Name + ":" + x.FieldType.Name))));
                }
                case "kill":
                case "setenabled":
                {
                    // "kill idx:ver" destroys one entity; "setenabled idx:ver 0|1" like the mod's hiding (with LinkedEntityGroup)
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var p = a[1].Split(':');
                    var e = new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
                    if (!em.Exists(e)) return Json.Obj(("ok", false), ("error", "no entity"));
                    if (a[0] == "kill") em.DestroyEntity(e); else em.SetEnabled(e, a[2] == "1");
                    return Json.Obj(("ok", true));
                }
                case "tag":
                {
                    // "tag idx:ver + TypeName" adds the component (zeroed), "tag idx:ver - TypeName" removes it
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var p = a[1].Split(':');
                    var e = new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
                    var t = typeof(Systems.GameStateSystems.UIInputHandler).Assembly.GetTypes().FirstOrDefault(x => x.Name == a[3] || x.FullName == a[3]);
                    if (t == null || !em.Exists(e)) return Json.Obj(("ok", false), ("error", "no type or entity"));
                    if (a[2] == "+") em.AddComponent(e, ComponentType.ReadWrite(t)); else em.RemoveComponent(e, ComponentType.ReadWrite(t));
                    if (t.Name == "Selected") // like a click: the game's UI recomputes its selection state
                        try
                        {
                            var ui = new Systems.GameStateSystems.GameStateArchetypesStorage(em);
                            ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Selection);
                            ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Buildings);
                            ui.Dispose();
                        }
                        catch (Exception ex) { Plugin.Write("driver: selection UI update failed: " + ex.Message); }
                    Plugin.Write($"driver: tag {e} {a[2]}{t.Name}");
                    return Json.Obj(("ok", true));
                }
                case "find":
                {
                    // "find TypeName [max]" -> ids of entities that have this component (type from DNO.Main by short or full name)
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var asm = typeof(Systems.GameStateSystems.UIInputHandler).Assembly;
                    var t = asm.GetTypes().FirstOrDefault(x => x.FullName == a[1] || x.Name == a[1]);
                    if (t == null) return Json.Obj(("ok", false), ("error", "no type " + a[1]));
                    int max = a.Length > 2 ? int.Parse(a[2]) : 10;
                    var q = w.EntityManager.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly(t) }, Options = EntityQueryOptions.IncludeDisabled });
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        return Json.Obj(("ok", true), ("count", arr.Length), ("ids", string.Join(" ", arr.Take(max).Select(e => $"{e.Index}:{e.Version}"))));
                }
                case "get":
                {
                    // "get idx:ver TypeName" -> field values of one component (type searched by short or full name)
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var p = a[1].Split(':');
                    var e = new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
                    var em = w.EntityManager;
                    if (!em.Exists(e)) return Json.Obj(("ok", false), ("error", "gone"));
                    Type t = null;
                    using (var types = em.GetComponentTypes(e, Unity.Collections.Allocator.Temp))
                        foreach (var ct in types)
                        {
                            var mt = ct.GetManagedType();
                            if (mt != null && (mt.Name == a[2] || mt.FullName == a[2] || mt.FullName.EndsWith("." + a[2]) || mt.FullName.EndsWith("+" + a[2]))) t = mt;
                        }
                    if (t == null) return Json.Obj(("ok", false), ("error", "entity has no " + a[2]));
                    if (TypeManager.GetTypeInfo(TypeManager.GetTypeIndex(t)).IsZeroSized) return Json.Obj(("ok", true), ("value", "(tag)"));
                    var m = typeof(EntityManager).GetMethods().First(x => x.Name == "GetComponentData" && x.IsGenericMethodDefinition && x.GetParameters().Length == 1);
                    object v = m.MakeGenericMethod(t).Invoke(em, new object[] { e });
                    var sb = new StringBuilder();
                    foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                        sb.Append(f.Name).Append('=').Append(f.GetValue(v)).Append("; ");
                    return Json.Obj(("ok", true), ("type", t.FullName), ("value", sb.ToString()));
                }
                case "visuals":
                {
                    // "visuals x z r": what is drawn near a point: every rendered entity (RenderMesh, not disabled, not
                    // DisableRendering) with mesh/material, position, scale and its material property values
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    float cx = float.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture), cz = float.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture), r = float.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture);
                    var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Unity.Rendering.RenderMesh>(), ComponentType.ReadOnly<Unity.Transforms.LocalToWorld>() }, None = new[] { ComponentType.ReadOnly<Unity.Rendering.DisableRendering>() } });
                    var items = new List<string>();
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        foreach (var e in arr)
                        {
                            var m = em.GetComponentData<Unity.Transforms.LocalToWorld>(e).Value;
                            float x = m.c3.x, z = m.c3.z;
                            if ((x - cx) * (x - cx) + (z - cz) * (z - cz) > r * r) continue;
                            var rm = em.GetSharedComponentData<Unity.Rendering.RenderMesh>(e);
                            float sc = Unity.Mathematics.math.length(m.c0.xyz);
                            var sb = new StringBuilder();
                            sb.Append(rm.mesh != null ? rm.mesh.name : "-").Append('|').Append(rm.material != null ? rm.material.name : "-")
                              .Append('|').Append(x.ToString("F1", inv)).Append(',').Append(m.c3.y.ToString("F1", inv)).Append(',').Append(z.ToString("F1", inv))
                              .Append("|s").Append(sc.ToString("F2", inv));
                            using (var types = em.GetComponentTypes(e, Unity.Collections.Allocator.Temp))
                                foreach (var ct in types)
                                {
                                    var t = ct.GetManagedType();
                                    if (t == null || !t.GetCustomAttributes(false).Any(at => at.GetType().Name == "MaterialPropertyAttribute")) continue;
                                    if (TypeManager.GetTypeInfo(ct.TypeIndex).IsZeroSized) continue;
                                    var gm = typeof(EntityManager).GetMethods().First(x2 => x2.Name == "GetComponentData" && x2.IsGenericMethodDefinition && x2.GetParameters().Length == 1);
                                    object v = gm.MakeGenericMethod(t).Invoke(em, new object[] { e });
                                    sb.Append('|').Append(t.Name).Append('=');
                                    foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                                    {
                                        object fv = f.GetValue(v);
                                        sb.Append(fv is float ff ? ff.ToString("F2", inv) : fv?.ToString()).Append(';');
                                    }
                                }
                            sb.Append("|#").Append(e.Index).Append(':').Append(e.Version);
                            items.Add(sb.ToString());
                        }
                    items.Sort(StringComparer.Ordinal);
                    return Json.Obj(("ok", true), ("count", items.Count), ("items", string.Join(" ;; ", items)));
                }
                case "comps":
                {
                    // component types of one entity, with byte sizes: "comps idx:ver"
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var p = a[1].Split(':');
                    var e = new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
                    if (!w.EntityManager.Exists(e)) return Json.Obj(("ok", false), ("error", "gone"));
                    var names = new List<string>();
                    int total = 0;
                    using (var types = w.EntityManager.GetComponentTypes(e, Unity.Collections.Allocator.Temp))
                        foreach (var ct in types)
                        {
                            var info = TypeManager.GetTypeInfo(ct.TypeIndex);
                            int size = info.IsZeroSized ? 0 : info.SizeInChunk;
                            total += size;
                            var t = ct.GetManagedType();
                            names.Add($"{(t == null ? "#" + ct.TypeIndex : t.FullName)}={size}");
                        }
                    names.Sort(StringComparer.Ordinal);
                    return Json.Obj(("ok", true), ("count", names.Count), ("bytes", total), ("comps", string.Join(" ", names)));
                }
                case "virtual":
                    if (a.Length > 1 && a[1] == "real") VirtualInput.Active = false; // hand input to the real mouse
                    else { VirtualInput.Active = true; VirtualInput.Park(); }    // "virtual off" = park in centre
                    return Json.Obj(("ok", true), ("active", VirtualInput.Active));
                case "mouse": VirtualInput.Active = true; VirtualInput.Mouse = new Vector3(F(1), F(2), 0); return Json.Obj(("ok", true));
                case "down": VirtualInput.Active = true; VirtualInput.Buttons[int.Parse(a[1])] = true; return Json.Obj(("ok", true));
                case "up": VirtualInput.Active = true; VirtualInput.Buttons[int.Parse(a[1])] = false; return Json.Obj(("ok", true));
                case "keydown": VirtualInput.Active = true; VirtualInput.Keys.Add((KeyCode)Enum.Parse(typeof(KeyCode), a[1], true)); return Json.Obj(("ok", true));
                case "keyup": VirtualInput.Active = true; VirtualInput.Keys.Remove((KeyCode)Enum.Parse(typeof(KeyCode), a[1], true)); return Json.Obj(("ok", true));
                case "scroll": VirtualInput.Active = true; VirtualInput.Scroll = F(1); return Json.Obj(("ok", true));
                case "toscreen":
                {
                    var cam = Camera.main;
                    if (cam == null) return Json.Obj(("ok", false), ("error", "no camera"));
                    var p = cam.WorldToScreenPoint(new Vector3(F(1), F(2), F(3)));
                    return Json.Obj(("ok", true), ("x", p.x), ("y", p.y), ("z", p.z));
                }
                case "units": return Units(a.Length > 1 ? int.Parse(a[1]) : 20);
                case "continue":
                {
                    var inst = AccessTools.Field(typeof(UI.LoadingProgressBar), "_instance").GetValue(null);
                    if (inst == null) return Json.Obj(("ok", false), ("error", "no loading screen"));
                    var f = AccessTools.Field(typeof(UI.LoadingProgressBar), "_startAction");
                    var act = f.GetValue(inst) as UnityEngine.Events.UnityAction;
                    if (act == null) return Json.Obj(("ok", false), ("error", "start action not set yet"));
                    f.SetValue(inst, null);
                    act.Invoke();
                    return Json.Obj(("ok", true));
                }
                case "selids":
                {
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var q = w.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.Selected>());
                    using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
                        return Json.Obj(("ok", true), ("ids", string.Join(" ", arr.Select(e => $"{e.Index}:{e.Version}"))));
                }
                case "pos":
                {
                    var w = GameWorld();
                    if (w == null) return Json.Obj(("ok", false), ("error", "no world"));
                    var em = w.EntityManager;
                    var sb = new StringBuilder();
                    for (int i = 1; i < a.Length; i++)
                    {
                        var p = a[i].Split(':');
                        var e = new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
                        if (!em.Exists(e) || !em.HasComponent<Unity.Transforms.Translation>(e)) { sb.Append($"{a[i]}=gone "); continue; }
                        var t = em.GetComponentData<Unity.Transforms.Translation>(e).Value;
                        sb.Append($"{a[i]}={t.x:F2},{t.z:F2} ");
                    }
                    return Json.Obj(("ok", true), ("pos", sb.ToString().Trim()));
                }
                case "quit": Application.Quit(); return Json.Obj(("ok", true));
                default: return Json.Obj(("ok", false), ("error", "unknown command " + a[0]));
            }
        }

        /// <summary>Census category of an entity, or null for static things (buildings, trees, resources).</summary>
        public static string Category(EntityManager em, Entity e)
        {
            bool dead = em.HasComponent<Components.RawComponents.Dead>(e) || em.HasComponent<Components.RawComponents.DeadInProgress>(e)
                        || em.HasComponent<Components.RawComponents.DeadProcessed>(e);
            // projectiles first: enemy arrows carry Enemy on the host only (added at runtime), the guest's copy does not
            if (em.HasComponent<Components.RawComponents.ProjectileFlyData>(e) || em.HasComponent<Components.RawComponents.ProjectileStuckData>(e)) return null;
            return dead ? "dead"
                : em.HasComponent<Components.Enemy>(e) ? "enemy"
                : em.HasComponent<Components.EnemyCitizen>(e) ? "enemyCitizen"
                : em.HasComponent<Components.Citizen>(e) ? "citizen"
                : em.HasComponent<Components.AnimalBase>(e) ? "animal"
                : em.HasComponent<Components.RawComponents.MoveHeading>(e) ? "otherMover" : null;
        }

        private static object Field(object o, string n) => o.GetType().GetField(n, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(o);

        private static World GameWorld()
        {
            foreach (var w in World.All)
                if (w.IsCreated && w.GetExistingSystem<Systems.GameStateSystems.UIInputHandler>() != null) return w;
            return null;
        }

        private static string Status()
        {
            var w = GameWorld();
            var parts = new List<(string, object)>
            {
                ("ok", true), ("frame", Time.frameCount), ("scene", UnityEngine.SceneManagement.SceneManager.GetActiveScene().name),
                ("screen", $"{Screen.width}x{Screen.height} {Screen.fullScreenMode}"), ("focused", Application.isFocused),
                ("virtual", VirtualInput.Active), ("timeScale", Time.timeScale), ("fps", (int)Fps), ("rwin", Systems.GameStateSystems.GameState.UIState.researchWindowOpened),
            };
            if (w != null)
            {
                var em = w.EntityManager;
                parts.Add(("selected", em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.Selected>()).CalculateEntityCount()));
                parts.Add(("citizens", em.CreateEntityQuery(ComponentType.ReadOnly<Components.Citizen>()).CalculateEntityCount()));
                var s = Systems.InputSystems.PlayerInputSystem.PlayerInputState;
                parts.Add(("input", $"mouse={s.mousePosition} ground={s.groundPosition} overGui={s.isOverGui} inWorld={s.isInsidePlayableWorld}"));
            }
            return Json.Obj(parts.ToArray());
        }

        private static string Saves()
        {
            var sg = Resources.FindObjectsOfTypeAll<SavedGames>().FirstOrDefault();
            if (sg == null) return Json.Obj(("ok", false), ("error", "no SavedGames object"));
            var cfg = AccessTools.Field(typeof(SavedGames), "_commonConfiguration").GetValue(sg);
            var list = AccessTools.Method(typeof(SavedGames), "GetSaveFilesListOrdered").Invoke(null, new[] { cfg }) as System.Collections.IEnumerable;
            var names = new List<string>();
            if (list != null) foreach (var o in list) names.Add(o is FileSystemInfo fi ? fi.Name : o?.ToString());
            return Json.Obj(("ok", true), ("saves", string.Join(" | ", names)), ("configNull", cfg == null));
        }

        /// <summary>Screen positions of the first N player soldiers (Citizen entities with a translation).</summary>
        private static string Units(int max)
        {
            var w = GameWorld();
            var cam = Camera.main;
            if (w == null || cam == null) return Json.Obj(("ok", false), ("error", "no world or camera"));
            var em = w.EntityManager;
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.Citizen>(), ComponentType.ReadOnly<Unity.Transforms.Translation>());
            var sb = new StringBuilder();
            using (var arr = q.ToEntityArray(Unity.Collections.Allocator.Temp))
            {
                int n = 0;
                foreach (var e in arr)
                {
                    var t = em.GetComponentData<Unity.Transforms.Translation>(e).Value;
                    var p = cam.WorldToScreenPoint(new Vector3(t.x, t.y, t.z));
                    sb.Append($"{e.Index}:{e.Version}@{t.x:F1},{t.z:F1}->{p.x:F0},{p.y:F0}; ");
                    if (++n >= max) break;
                }
                return Json.Obj(("ok", true), ("count", arr.Length), ("units", sb.ToString()));
            }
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
