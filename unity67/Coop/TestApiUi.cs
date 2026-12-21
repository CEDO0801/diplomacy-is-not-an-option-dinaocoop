using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using DinaoCoop.Json;
using HarmonyLib;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.1 test commands, group Ui (see TestApiExt). null = not my command. Read-only views of what the mod's
    /// overlays hold or drew (pings, partner cursor, net list, co-op menu, notices), plus the research item click a
    /// player makes. The few patches below only record (last N texts, counters); they never change the game.
    /// Commands (game world): uiping, uipv [track on|off], uimodel obj, uinet [delay ms], uiresearch list|click id|marks,
    /// uicursor x z [map|gui]|off (test cursor, runtime patch), and in every scene: uimenu, uitext needle, uinotes,
    /// uirec on|off|get [needle] (IMGUI label recorder, runtime patch).
    /// </summary>
    internal static class TestApiUi
    {
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        // ---- cached reflection (private fields of the mod's overlay classes)
        private static readonly FieldInfo PingsF = AccessTools.Field(typeof(PingView), "Pings");
        private static readonly FieldInfo MarkerF = AccessTools.Field(typeof(PingView), "_marker");
        private static readonly Type PingT = AccessTools.Inner(typeof(PingView), "Ping");
        private static readonly FieldInfo PPos = PingT == null ? null : AccessTools.Field(PingT, "Pos");
        private static readonly FieldInfo PAt = PingT == null ? null : AccessTools.Field(PingT, "At");
        private static readonly FieldInfo PName = PingT == null ? null : AccessTools.Field(PingT, "Name");
        private static readonly FieldInfo PMine = PingT == null ? null : AccessTools.Field(PingT, "Mine");
        private static readonly FieldInfo PFlashes = PingT == null ? null : AccessTools.Field(PingT, "Flashes");

        private static readonly FieldInfo PvMe = AccessTools.Field(typeof(PartnerView), "_me");
        private static readonly FieldInfo PvLatest = AccessTools.Field(typeof(PartnerView), "_latest");
        private static readonly FieldInfo PvLatestAt = AccessTools.Field(typeof(PartnerView), "_latestAt");
        private static readonly FieldInfo PvShown = AccessTools.Field(typeof(PartnerView), "_shown");
        private static readonly FieldInfo PvHasShown = AccessTools.Field(typeof(PartnerView), "_hasShown");
        private static readonly FieldInfo PvModels = AccessTools.Field(typeof(PartnerView), "_models");
        private static readonly FieldInfo PvPrefabs = AccessTools.Field(typeof(PartnerView), "_prefabs");
        private static readonly FieldInfo PvRmaTi = AccessTools.Field(typeof(PartnerView), "_rmaTi");
        private static readonly FieldInfo PvModelsOff = AccessTools.Field(typeof(PartnerView), "_modelsOff");
        private static readonly FieldInfo PvRmaKnown = AccessTools.Field(typeof(PartnerView), "_rmaKnown");

        private static readonly FieldInfo NlPartner = AccessTools.Field(typeof(NetList), "_partner");
        private static readonly FieldInfo NlBarLogged = AccessTools.Field(typeof(NetList), "_barLogged");
        private static readonly MethodInfo NlBarRight = AccessTools.Method(typeof(NetList), "BarRight");
        private static readonly MethodInfo NlOn = AccessTools.Method(typeof(NetList), "On");
        private static readonly MethodInfo NlInGame = AccessTools.Method(typeof(NetList), "InGame");
        private static readonly MethodInfo PingInGame = AccessTools.Method(typeof(PingView), "InGame");

        private static readonly FieldInfo CmDrawn = AccessTools.Field(typeof(CoopMenu), "Drawn");
        private static readonly FieldInfo CmButtons = AccessTools.Field(typeof(CoopMenu), "_buttons");
        private static readonly FieldInfo CmNotice = AccessTools.Field(typeof(CoopMenu), "_notice");
        private static readonly FieldInfo CmNoticeUntil = AccessTools.Field(typeof(CoopMenu), "_noticeUntil");

        // test-only patches, applied at runtime by the first "uicursor" / "uirec on" (never in a normal game)
        private static HarmonyLib.Harmony _testHarmony;
        private static string _cursorErr, _recErr;
        private static bool _cursorPatched, _recPatched;

        // ---- records filled by the passive patches below
        internal static readonly List<(int frame, float t, string text, Rect r)> PingLabels = new();
        internal static readonly List<(float t, string text)> Warnings = new();
        internal static readonly List<(float t, string text)> MapMessages = new();
        internal static int Alerts;
        internal static float2 LastAlert;
        internal static float LastAlertAt = -1;
        internal static bool Track;
        internal static readonly List<string> Samples = new();

        internal static void Keep<T>(List<T> l, T item, int max) { l.Add(item); if (l.Count > max) l.RemoveAt(0); }

        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }
        private static string N(float v) => v.ToString("0.00", IC);
        private static float Now => Time.realtimeSinceStartup;

        internal static string Handle(World w, EntityManager em, string[] a)
        {
            switch (a[0])
            {
                case "uiping": return Ping(a);
                case "uipv": return Pv(a);
                case "uimodel": return Model(w, em, int.Parse(a[1]));
                case "uinet": return Net(a);
                case "uiresearch": return Research(a);
                case "uicursor": return Cursor(a);
                default: return Menu(a);
            }
        }

        internal static string Menu(string[] a)
        {
            switch (a[0])
            {
                case "uimenu": return MenuState();
                case "uitext": return Text(a.Length > 1 ? string.Join(" ", a.Skip(1)) : "");
                case "uinotes": return Notes();
                case "uirec": return Rec(a);
                case "lang": return Lang(a);
                default: return null;
            }
        }

        // ------------------------------------------------------------------ pings (#39 #40 #41)
        private static string Ping(string[] a)
        {
            var o = new JObject();
            var list = new JArray();
            float now = Now;
            if (PingsF?.GetValue(null) is IList pings)
                foreach (var p in pings)
                {
                    var pos = (float2)PPos.GetValue(p);
                    list.Add(new JObject { ["x"] = pos.x, ["z"] = pos.y, ["mine"] = (bool)PMine.GetValue(p), ["name"] = (string)PName.GetValue(p) ?? "",
                        ["age"] = now - (float)PAt.GetValue(p), ["flashes"] = (int)PFlashes.GetValue(p) });
                }
            o["pings"] = list;
            o["shown"] = PingView.Shown;
            var mk = MarkerF?.GetValue(null) as Rect?;
            o["marker"] = mk.HasValue ? new JObject { ["x"] = mk.Value.x, ["y"] = mk.Value.y, ["w"] = mk.Value.width, ["h"] = mk.Value.height } : null;
            // labels PingView drew in its newest repaint (rings + "name\n▼" on screen, "arrow name\nPing" at the edge)
            var labels = new JArray();
            int last = PingLabels.Count > 0 ? PingLabels[PingLabels.Count - 1].frame : -1;
            float lastAt = PingLabels.Count > 0 ? PingLabels[PingLabels.Count - 1].t : -1;
            foreach (var l in PingLabels)
                if (l.frame == last) labels.Add(new JObject { ["text"] = l.text, ["x"] = l.r.x, ["y"] = l.r.y, ["w"] = l.r.width, ["h"] = l.r.height });
            o["labels"] = labels;
            o["labelAge"] = lastAt < 0 ? -1 : now - lastAt;
            var ps = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState;
            o["realGround"] = N(GroundOverridePatch.RealGround.x) + " " + N(GroundOverridePatch.RealGround.y);
            o["overGui"] = ps.isOverGui; o["overMinimap"] = ps.isOverMinimap;
            o["windowOpen"] = PartnerView.WindowOpen();
            o["inGame"] = PingInGame != null && (bool)PingInGame.Invoke(null, null);
            o["pingOn"] = Features.On("ping");
            ScreenScan.On = true;
            if (a.Length >= 3)
            {   // "uiping x z": where the game's minimap puts world point (x, z), and the nearest alert seen in the last 8 s
                var map = UnityEngine.Object.FindObjectOfType<Minimap>();
                if (map != null)
                {
                    var want = map.WorldToMinimap(new float2(float.Parse(a[1], IC), float.Parse(a[2], IC)));
                    o["pingUi"] = N(want.x) + " " + N(want.y);
                    float best = -1; var arr = new JArray();
                    foreach (var r in ScreenScan.Recent)
                    {
                        if (now - r.t > 8f) continue;
                        float d = UnityEngine.Vector2.Distance(r.pos, new UnityEngine.Vector2(want.x, want.y));
                        arr.Add(N(r.pos.x) + " " + N(r.pos.y) + " age " + N(now - r.t));
                        if (best < 0 || d < best) best = d;
                    }
                    o["alertsUi"] = arr; o["alertDist"] = best;
                }
                else o["pingUi"] = "no minimap";
            }
            o["alerts"] = ScreenScan.AlertCount; o["lastAlert"] = N(ScreenScan.LastAlert.x) + " " + N(ScreenScan.LastAlert.y) + " (minimap ui)"; o["alertAge"] = ScreenScan.LastAlertAt < 0 ? -1 : now - ScreenScan.LastAlertAt;
            o["sw"] = Screen.width; o["sh"] = Screen.height;
            o["cam"] = CamGround();
            o["cursor"] = TestCursor.At.HasValue ? N(TestCursor.At.Value.x) + " " + N(TestCursor.At.Value.y) + (TestCursor.Map ? " map" : TestCursor.Gui ? " gui" : "") : "off";
            return Ok(o);
        }

        private static string CamGround()
        {
            var cam = Camera.main;
            if (cam == null) return "";
            var f = cam.transform.forward; var p0 = cam.transform.position;
            if (f.y > -0.01f) return "";
            float k = -p0.y / f.y;
            return N(p0.x + f.x * k) + " " + N(p0.z + f.z * k);
        }

        // ------------------------------------------------------------------ partner cursor and preview (#42 #43)
        private static string Pv(string[] a)
        {
            if (a.Length > 2 && a[1] == "track")
            {
                if (a[2] == "on") { Samples.Clear(); Track = true; }
                else Track = false;
                var sa = new JArray(); foreach (var s in Samples) sa.Add(s);
                return Ok(new JObject { ["track"] = Track, ["n"] = Samples.Count, ["samples"] = a[2] == "on" ? new JArray() : sa });
            }
            var me = PvMe?.GetValue(null) as PartnerView;
            var o = new JObject { ["view"] = me != null };
            o["realGround"] = N(GroundOverridePatch.RealGround.x) + " " + N(GroundOverridePatch.RealGround.y);
            o["windowOpen"] = PartnerView.WindowOpen();
            o["pvdraw"] = Features.On("pvdraw");
            if (me == null) return Ok(o);
            var latest = PvLatest.GetValue(me) as JObject;
            float at = (float)PvLatestAt.GetValue(me);
            var shown = (Vector2)PvShown.GetValue(me);
            o["latest"] = latest != null;
            o["age"] = latest == null ? -1 : Now - at;
            if (latest?["g"] is JArray g && g.Count >= 2) o["target"] = N((float)g[0]) + " " + N((float)g[1]);
            o["shown"] = N(shown.x) + " " + N(shown.y);
            o["hasShown"] = (bool)PvHasShown.GetValue(me);
            o["name"] = latest == null ? "" : (string)latest["n"] ?? "";
            var objs = new JArray();
            if (latest?["b"] is JArray b) foreach (var x in b) if (x is JArray xa && xa.Count > 0) objs.Add((int)xa[0]);
            o["previews"] = objs;
            var models = new JObject();
            if (PvModels.GetValue(me) is IDictionary md)
                foreach (DictionaryEntry kv in md) models[Convert.ToString(kv.Key, IC)] = kv.Value is ICollection c ? c.Count : -1;
            o["models"] = models; // obj -> parts, -1 = no model
            o["modelsOff"] = (bool)PvModelsOff.GetValue(me);
            o["rmaKnown"] = (bool)PvRmaKnown.GetValue(me);
            o["tagGate"] = latest != null && Now - at <= 3f && !PartnerView.WindowOpen();
            var pg = PartnerView.PartnerGround;
            o["partnerGround"] = pg.HasValue ? N(pg.Value.x) + " " + N(pg.Value.y) : "";
            return Ok(o);
        }

        /// <summary>Why PartnerView finds no model: the building's prefab, its LinkedEntityGroup members, what each has
        /// (MaterialMeshInfo raw values, RenderMeshArray sizes) and what the static and the runtime lookups return.</summary>
        private static string Model(World w, EntityManager em, int obj)
        {
            var me = PvMe?.GetValue(null) as PartnerView;
            var o = new JObject { ["obj"] = obj };
            var q = new Ecs.Query(Ecs.RO<Door407.DOTS.Core.Runtime.Components.ObjectId>(), Ecs.RO<Prefab>());
            Entity prefab = Entity.Null; int n = 0;
            foreach (var p in q.Entities(em))
            {
                if (Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, p).value != obj) continue;
                if (n++ == 0) prefab = p;
            }
            o["prefabs"] = n;
            if (n == 0) return Ok(o);
            o["prefab"] = prefab.Index + ":" + prefab.Version;
            bool known = Ecs.TryTi("Unity.Rendering.RenderMeshArray", out var rmaTi);
            o["rmaType"] = known;
            var members = new List<Entity> { prefab };
            if (Ecs.Has<LinkedEntityGroup>(em, prefab)) { members.Clear(); foreach (var l in Ecs.Buf<LinkedEntityGroup>(em, prefab)) members.Add(l.Value); }
            o["members"] = members.Count;
            object egs = null; MethodInfo egsMesh = null, egsMat = null;
            try
            {
                egs = w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<EntitiesGraphicsSystem>())?.TryCast<EntitiesGraphicsSystem>();
                egsMesh = typeof(EntitiesGraphicsSystem).GetMethods().FirstOrDefault(m => m.Name == "GetMesh" && m.GetParameters().Length == 1);
                egsMat = typeof(EntitiesGraphicsSystem).GetMethods().FirstOrDefault(m => m.Name == "GetMaterial" && m.GetParameters().Length == 1);
            }
            catch (Exception ex) { o["egsError"] = ex.GetBaseException().Message; }
            o["egs"] = egs != null;
            var arr = new JArray();
            int withMmi = 0, withRma = 0;
            foreach (var m in members.Take(24))
            {
                var r = new JObject { ["e"] = m.Index + ":" + m.Version };
                bool hm = Ecs.Exists(em, m) && Ecs.Has<MaterialMeshInfo>(em, m), hr = known && Ecs.Exists(em, m) && Ecs.Has(em, m, rmaTi);
                r["mmi"] = hm; r["rma"] = hr;
                if (hm) withMmi++;
                if (hr) withRma++;
                if (hm)
                {
                    var mmi = Ecs.Get<MaterialMeshInfo>(em, m);
                    object boxed = mmi;
                    var raw = new List<string>();
                    foreach (var f in typeof(MaterialMeshInfo).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                        try { raw.Add(f.Name + "=" + f.GetValue(boxed)); } catch (Exception) { }
                    r["raw"] = string.Join(" ", raw);
                    try { r["range"] = mmi.HasMaterialMeshIndexRange; } catch (Exception ex) { r["rangeErr"] = ex.GetBaseException().Message; }
                    if (hr)
                    {
                        try
                        {
                            var rma = new RenderMeshArray(em.GetSharedComponentData(m, rmaTi).Pointer);
                            r["meshes"] = rma.Meshes?.Length ?? -1; r["mats"] = rma.Materials?.Length ?? -1;
                            var sm = rma.GetMesh(mmi); var sa = rma.GetMaterial(mmi);
                            r["static"] = (sm == null ? "null" : sm.name) + " / " + (sa == null ? "null" : sa.name);
                        }
                        catch (Exception ex) { r["staticErr"] = ex.GetBaseException().Message; }
                    }
                    if (egs != null && egsMesh != null && egsMat != null)
                    {
                        try
                        {
                            // runtime ids: the MaterialMeshInfo of a registered entity holds BRG ids instead of array indices
                            object id1 = Activator.CreateInstance(egsMesh.GetParameters()[0].ParameterType);
                            object id2 = Activator.CreateInstance(egsMat.GetParameters()[0].ParameterType);
                            var vf1 = id1.GetType().GetField("value", Any); var vf2 = id2.GetType().GetField("value", Any);
                            var mf = typeof(MaterialMeshInfo).GetField("Mesh", Any); var af = typeof(MaterialMeshInfo).GetField("Material", Any);
                            if (vf1 != null && vf2 != null && mf != null && af != null)
                            {
                                vf1.SetValue(id1, Convert.ChangeType(Convert.ToInt64(mf.GetValue(boxed)), vf1.FieldType, IC));
                                vf2.SetValue(id2, Convert.ChangeType(Convert.ToInt64(af.GetValue(boxed)), vf2.FieldType, IC));
                                var rm = egsMesh.Invoke(egs, new[] { id1 }) as Mesh; var ra = egsMat.Invoke(egs, new[] { id2 }) as Material;
                                r["runtime"] = (rm == null ? "null" : rm.name) + " / " + (ra == null ? "null" : ra.name);
                            }
                            else r["runtime"] = "no id fields";
                        }
                        catch (Exception ex) { r["runtimeErr"] = ex.GetBaseException().Message; }
                    }
                }
                arr.Add(r);
            }
            o["withMmi"] = withMmi; o["withRma"] = withRma; o["list"] = arr;
            // 0.4.1 #43 diagnosis: component names of the drawn members of the prefab and of a live (non-prefab) copy
            o["prefabComps"] = MemberComps(em, members);
            var lq = new Ecs.Query(Ecs.RO<Door407.DOTS.Core.Runtime.Components.ObjectId>());
            foreach (var le in lq.Entities(em))
            {
                if (Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, le).value != obj) continue;
                var lm = new List<Entity> { le };
                if (Ecs.Has<LinkedEntityGroup>(em, le)) { lm.Clear(); foreach (var l in Ecs.Buf<LinkedEntityGroup>(em, le)) lm.Add(l.Value); }
                o["live"] = le.Index + ":" + le.Version + " members " + lm.Count;
                o["liveComps"] = MemberComps(em, lm);
                break;
            }
            if (me != null && PvModels.GetValue(me) is IDictionary md && md.Contains(obj)) o["cached"] = md[obj] is ICollection c ? c.Count : -1;
            return Ok(o);
        }

        private static string MemberComps(EntityManager em, List<Entity> members)
        {
            var sb = new System.Text.StringBuilder(); int shown = 0;
            foreach (var m in members)
            {
                if (!Ecs.Exists(em, m)) continue;
                var names = Ecs.Types(em, m).Select(t => Ecs.Name(t)).ToList();
                if (!names.Any(n => n.Contains("Render") || n.Contains("MaterialMesh") || n.Contains("Mesh"))) continue;
                if (shown++ >= 3) break;
                string raw = "";
                if (Ecs.Has<MaterialMeshInfo>(em, m)) { var mmi = Ecs.Get<MaterialMeshInfo>(em, m); raw = " mmi(mesh " + mmi.Mesh + " mat " + mmi.Material + " sub " + mmi.SubMesh + ")"; }
                sb.Append("[" + m.Index + raw + ": " + string.Join(",", names.Select(n => n.Substring(n.LastIndexOf('.') + 1))) + "] ");
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ net list (#32-#36)
        private static string Net(string[] a)
        {
            if (a.Length > 2 && a[1] == "delay") NetList.EchoDelay = double.Parse(a[2], IC);
            var o = new JObject { ["mode"] = NetList.Mode, ["visible"] = NetList.Visible };
            o["text"] = NetList.Text(out _);
            o["details"] = string.Join("|", NetList.Details());
            o["sync"] = NetList.SyncText(out _);
            o["rtt"] = NetList.Rtt; o["last"] = NetList.LastRtt; o["spikes"] = NetList.Spikes; o["drops"] = NetList.Drops;
            o["up"] = NetList.UpKBs; o["down"] = NetList.DownKBs; o["delay"] = NetList.EchoDelay;
            o["mine"] = string.Join(",", NetList.Mine); o["theirs"] = string.Join(",", NetList.Theirs);
            o["partner"] = (string)NlPartner.GetValue(null) ?? "";
            o["me"] = PartnerView.MyName(); o["role"] = Plugin.Role.ToString();
            float bar = -1; try { bar = (float)NlBarRight.Invoke(null, null); } catch (Exception) { }
            o["bar"] = bar; o["sw"] = Screen.width;
            o["barLogged"] = NlBarLogged != null && (bool)NlBarLogged.GetValue(null); // _barLogged left NetList in 0.4.6 (941ab4f)
            bool on = NlOn != null && (bool)NlOn.Invoke(null, null), ig = NlInGame != null && (bool)NlInGame.Invoke(null, null);
            o["gate"] = NetList.Visible && on && ig && !PartnerView.WindowOpen(); // OnGUI draws only then
            return Ok(o);
        }

        // ------------------------------------------------------------------ research marks (#48)
        private static string Research(string[] a)
        {
            var items = UnityEngine.Object.FindObjectsOfType<UI.Research.ResearchItemBehaviour>();
            string op = a.Length > 1 ? a[1] : "list";
            var o = new JObject { ["window"] = Il2CppSystems.GameStateSystems.GameState.UIState.researchWindowOpened, ["items"] = items.Length };
            if (op == "click")
            {
                int id = int.Parse(a[2], IC);
                var it = items.FirstOrDefault(x => x != null && Convert.ToInt32(x.researchId) == id);
                if (it == null) return TestApiExt.Err("no research item " + id + " on screen");
                // a player's click on the item: the UI button's pointer click (interactable check), else the item's handler
                var btn = it.GetComponentInChildren<UnityEngine.UI.Button>();
                if (btn != null && btn.IsActive() && btn.IsInteractable())
                {
                    var ev = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current) { button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
                    btn.OnPointerClick(ev);
                    o["via"] = "button";
                }
                else { it.OnClickCallback(); o["via"] = btn == null ? "handler (no button)" : "handler (button inactive)"; }
                o["clicked"] = id;
            }
            var ids = new JArray();
            foreach (var it in items) if (it != null) ids.Add(Convert.ToInt32(it.researchId));
            o["ids"] = ids;
            o["marked"] = string.Join(",", ResearchMark.Marked.OrderBy(x => x));
            o["visible"] = string.Join(",", ResearchMark.Visible());
            return Ok(o);
        }

        // ------------------------------------------------------------------ test cursor (#39 #40 #41 #42)
        // "uicursor x z [map|gui] | off": the mouse's ground point as if the player's cursor stood there, written into
        // PlayerInputState right after the game's input system and BEFORE GroundOverridePatch (Spells.cs) reads it. So
        // GroundOverridePatch.RealGround (what PartnerView sends) and PingView.AfterInput (where an Alt / middle click
        // pings) both see it, exactly as with a real mouse. map = over the minimap (isOverMinimap + isOverGui, as the
        // game reports a minimap cursor), gui = over a window (isOverGui only: a ping must NOT be sent). The click
        // itself comes from the mod's virtual mouse ("vin"). Patched at runtime on first use, so it never runs in a
        // normal game.
        private static string Cursor(string[] a)
        {
            if (!EnsureCursorPatch()) return TestApiExt.Err("test cursor patch failed: " + _cursorErr);
            if (a.Length > 1 && a[1] == "off") { TestCursor.At = null; TestCursor.Map = TestCursor.Gui = false; }
            else
            {
                TestCursor.At = new float2(TestApiExt.F(a[1]), TestApiExt.F(a[2]));
                TestCursor.Map = a.Length > 3 && a[3] == "map";
                TestCursor.Gui = a.Length > 3 && a[3] == "gui";
            }
            return Ok(new JObject
            {
                ["cursor"] = TestCursor.At.HasValue ? N(TestCursor.At.Value.x) + " " + N(TestCursor.At.Value.y) : "off",
                ["map"] = TestCursor.Map, ["gui"] = TestCursor.Gui, ["frames"] = TestCursor.Frames,
                ["realGround"] = N(GroundOverridePatch.RealGround.x) + " " + N(GroundOverridePatch.RealGround.y),
            });
        }

        private static HarmonyLib.Harmony TestHarmony() => _testHarmony ??= new HarmonyLib.Harmony(Plugin.Guid + ".uitest");

        private static bool EnsureCursorPatch()
        {
            if (_cursorPatched) return true;
            if (_cursorErr != null) return false;
            try
            {
                var orig = AccessTools.Method(typeof(Il2CppSystems.InputSystems.PlayerInputSystem), "OnUpdate");
                if (orig == null) { _cursorErr = "no PlayerInputSystem.OnUpdate"; return false; }
                // HigherThanNormal: after the game's own OnUpdate, before GroundOverridePatch (normal priority)
                TestHarmony().Patch(orig, postfix: new HarmonyMethod(AccessTools.Method(typeof(TestCursor), nameof(TestCursor.Postfix))) { priority = Priority.HigherThanNormal });
                _cursorPatched = true;
                Plugin.Write("test: ui test cursor patched (test runs only)");
                return true;
            }
            catch (Exception ex) { _cursorErr = ex.GetBaseException().Message; return false; }
        }

        /// <summary>Not a [HarmonyPatch]: applied only by EnsureCursorPatch (test command).</summary>
        internal static class TestCursor
        {
            internal static float2? At;
            internal static bool Map, Gui;
            internal static int Frames;

            internal static void Postfix()
            {
                if (!At.HasValue) return;
                try
                {
                    var st = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState;
                    st.groundPosition = At.Value;
                    st.isOverMinimap = Map;
                    st.isOverGui = Map || Gui;
                    Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState = st;
                    Frames++;
                }
                catch (Exception) { At = null; }
            }
        }

        // ------------------------------------------------------------------ IMGUI label recorder (#19-#25 #32-#36)
        // "uirec on|off|get [needle]": every GUI.Label text and rect the mod's overlays draw (net list, co-op menu, status
        // line, notice box), recorded per repaint frame. get = the labels of the newest recorded frame (optionally only
        // those containing the needle). Patched at runtime on the first "uirec on"; it only records.
        private static bool _rec;
        private static readonly List<(int frame, string text, Rect r)> Labels = new();

        private static string Rec(string[] a)
        {
            string op = a.Length > 1 ? a[1] : "get";
            if (op == "on")
            {
                if (!EnsureRecPatch()) return TestApiExt.Err("label recorder patch failed: " + _recErr);
                lock (Labels) Labels.Clear();
                _rec = true;
            }
            else if (op == "off") _rec = false;
            string needle = op == "get" && a.Length > 2 ? string.Join(" ", a.Skip(2)) : "";
            var arr = new JArray();
            int last = -1, n = 0;
            lock (Labels)
            {
                if (Labels.Count > 0) last = Labels[Labels.Count - 1].frame;
                foreach (var l in Labels)
                {
                    if (l.frame != last) continue;
                    n++;
                    if (needle != "" && l.text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (arr.Count < 200) arr.Add(new JObject { ["t"] = l.text.Length > 160 ? l.text.Substring(0, 160) : l.text, ["x"] = l.r.x, ["y"] = l.r.y, ["w"] = l.r.width, ["h"] = l.r.height });
                }
            }
            return Ok(new JObject { ["rec"] = _rec, ["patched"] = _recPatched, ["frame"] = last, ["age"] = last < 0 ? -1 : Time.frameCount - last, ["n"] = n, ["labels"] = arr });
        }

        private static bool EnsureRecPatch()
        {
            if (_recPatched) return true;
            if (_recErr != null) return false;
            try
            {
                var h = TestHarmony();
                int k = 0;
                foreach (var m in typeof(GUI).GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name != "Label") continue;
                    var ps = m.GetParameters();
                    if (ps.Length < 2 || ps[0].ParameterType != typeof(Rect)) continue;
                    string post = ps[1].ParameterType == typeof(string) ? nameof(LabelRec.WithString)
                        : ps[1].ParameterType == typeof(GUIContent) ? nameof(LabelRec.WithContent) : null;
                    if (post == null) continue;
                    h.Patch(m, postfix: new HarmonyMethod(AccessTools.Method(typeof(LabelRec), post)));
                    k++;
                }
                if (k == 0) { _recErr = "no GUI.Label overloads"; return false; }
                _recPatched = true;
                Plugin.Write($"test: ui label recorder patched ({k} overloads, test runs only)");
                return true;
            }
            catch (Exception ex) { _recErr = ex.GetBaseException().Message; return false; }
        }

        /// <summary>Not a [HarmonyPatch]: applied only by EnsureRecPatch (test command). Records, never changes.</summary>
        internal static class LabelRec
        {
            internal static void WithString(Rect __0, string __1) => Add(__0, __1);
            internal static void WithContent(Rect __0, GUIContent __1) { try { Add(__0, __1?.text); } catch (Exception) { } }

            private static void Add(Rect r, string text)
            {
                if (!_rec || string.IsNullOrEmpty(text)) return;
                try
                {
                    if (Event.current == null || Event.current.type != EventType.Repaint) return;
                    int f = Time.frameCount;
                    lock (Labels)
                    {
                        // a string overload that calls the content overload inside would record twice
                        for (int i = Labels.Count - 1; i >= 0 && Labels[i].frame == f; i--)
                            if (Labels[i].text == text && Labels[i].r == r) return;
                        Labels.Add((f, text, r));
                        if (Labels.Count > 600) Labels.RemoveRange(0, 100);
                    }
                }
                catch (Exception) { }
            }
        }

        // ------------------------------------------------------------------ menu, texts, notices (#19-#30)
        private static string MenuState()
        {
            var o = new JObject { ["scene"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name, ["label"] = Plugin.Label, ["me"] = PartnerView.MyName() };
            var drawn = CmDrawn?.GetValue(null) as List<string>;
            o["drawn"] = drawn == null ? "" : string.Join("|", drawn);
            o["buttons"] = (string)CmButtons?.GetValue(null) ?? "";
            o["page"] = CoopMenu.PageOpen;
            o["status"] = CoopMenu.Status;
            o["state"] = CoopMenu.State();
            o["role"] = Plugin.Role.ToString();
            o["connected"] = Plugin.Net?.Connected ?? false;
            float until = CmNoticeUntil == null ? 0 : (float)CmNoticeUntil.GetValue(null);
            o["notice"] = until > Now ? (string)CmNotice.GetValue(null) ?? "" : "";
            return Ok(o);
        }

        /// <summary>Texts the player sees: every active TextMeshPro text that contains the needle (case-insensitive).</summary>
        private static string Text(string needle)
        {
            var arr = new JArray(); int n = 0;
            foreach (var t in UnityEngine.Object.FindObjectsOfType<TMPro.TMP_Text>())
            {
                if (t == null || !t.isActiveAndEnabled) continue;
                n++;
                string s = t.text ?? "";
                if (needle != "" && s.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (arr.Count < 12) arr.Add(s.Length > 160 ? s.Substring(0, 160) : s);
            }
            return Ok(new JObject { ["active"] = n, ["hits"] = arr.Count, ["texts"] = arr });
        }

        /// <summary>0.4.4 test: the game's language as the mod reads it; "lang set <code start>" switches the game's locale
        /// the way its options menu does (SelectedLocale + UpdateTables), not saved to the settings file. Works in menus.</summary>
        private static string Lang(string[] a)
        {
            var locs = Unity.Localization.LocalizationSettings.Instance.m_AvailableLocales;
            var codes = new JArray();
            for (int i = 0; i < locs.Count; i++) codes.Add(locs[i].Identifier.Code);
            if (a.Length > 2 && a[1] == "set")
            {
                int idx = -1;
                for (int i = 0; i < locs.Count && idx < 0; i++) if (locs[i].Identifier.Code.StartsWith(a[2], StringComparison.OrdinalIgnoreCase)) idx = i;
                if (idx < 0) return "{\"ok\":false,\"error\":\"no locale " + a[2] + "\"}";
                Unity.Localization.LocalizationSettings.SelectedLocale = locs[idx];
                UI.LocalizationStrings.UpdateTables(null);
                Plugin.Write($"test api: game language set to {locs[idx].Identifier.Code}");
            }
            return Ok(new JObject { ["code"] = Loc.Code, ["german"] = Loc.German, ["locales"] = codes });
        }

        private static string Notes()
        {
            float now = Now;
            ScreenScan.On = true;
            var w = new JArray(); foreach (var x in ScreenScan.Warnings) w.Add(new JObject { ["age"] = now - x.t, ["text"] = x.text });
            var m = new JArray(); foreach (var x in ScreenScan.Texts) m.Add(new JObject { ["age"] = now - x.t, ["text"] = x.text });
            float until = CmNoticeUntil == null ? 0 : (float)CmNoticeUntil.GetValue(null);
            return Ok(new JObject { ["warnings"] = w, ["map"] = m, ["menuNotice"] = until > now ? (string)CmNotice.GetValue(null) ?? "" : "" });
        }

        // ------------------------------------------------------------------ passive recorders (ship in the DLL: record only)

        /// <summary>What PingView drew: each Label call (rings + name on screen, or the edge marker).</summary>
        [HarmonyPatch(typeof(PingView), "Label")]
        private static class PingLabelRec
        {
            private static void Postfix(Rect r, string text)
            {
                try { Keep(PingLabels, (Time.frameCount, Time.realtimeSinceStartup, text ?? "", r), 32); } catch (Exception) { }
            }
        }

        /// <summary>The partner's name tag position per repaint, only while a test asked for it (uipv track on).</summary>
        [HarmonyPatch(typeof(PartnerView), "OnGUI")]
        private static class PartnerTagRec
        {
            private static void Postfix(PartnerView __instance)
            {
                if (!Track) return;
                try
                {
                    if (Event.current == null || Event.current.type != EventType.Repaint || Samples.Count >= 4000) return;
                    var latest = PvLatest.GetValue(__instance) as JObject;
                    var s = (Vector2)PvShown.GetValue(__instance);
                    string tg = latest?["g"] is JArray g && g.Count >= 2 ? N((float)g[0]) + " " + N((float)g[1]) : "- -";
                    bool gate = latest != null && Time.realtimeSinceStartup - (float)PvLatestAt.GetValue(__instance) <= 3f && !PartnerView.WindowOpen();
                    Samples.Add(Time.realtimeSinceStartup.ToString("0.000", IC) + " " + N(s.x) + " " + N(s.y) + " " + tg + " " + (gate ? 1 : 0));
                }
                catch (Exception) { Track = false; }
            }
        }

        // 0.4.1: the recorders on ShowWarningMessage, CampaignMap/CustomCampaignMap.ShowMessage and Minimap.AddAlertIndicator
        // are gone (host crash in the join save while they were patched); TestApi.ScreenScan reads the screen instead.
    }
}
