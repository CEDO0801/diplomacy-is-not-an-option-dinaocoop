using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Components.RawComponents;
using DinaoCoop.Json;
using HarmonyLib;
using Unity.Entities;
using Unity.Transforms;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.1 test commands, group Build (see TestApiExt; feature table rows 59-70, 74, 75). All commands start with "bld"
    /// so they never clash with the other groups. Read only, except "blddeal" (sets the market panel values the way a
    /// player does in the panel before clicking the deal button) and "bldcells snap" (a copy inside this class).
    /// No Harmony patch here: everything is read from existing game or mod state. null = not my command.
    /// </summary>
    internal static unsafe class TestApiBuild
    {
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }
        private static string Err(string s) => TestApiExt.Err(s);
        private static string S(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

        private static Entity Ent(string s)
        {
            var p = s.Split(':');
            var e = new Entity(); e.Index = int.Parse(p[0]); e.Version = int.Parse(p[1]);
            return e;
        }

        private static readonly Dictionary<(Type, string), FieldInfo> _fi = new Dictionary<(Type, string), FieldInfo>();
        private static object Priv(Type t, string name, object inst = null)
        {
            var k = (t, name);
            if (!_fi.TryGetValue(k, out var f)) _fi[k] = f = AccessTools.Field(t, name);
            if (f == null) throw new Exception($"no field {t.Name}.{name}");
            return f.GetValue(inst);
        }

        internal static string Handle(World w, EntityManager em, string[] a)
        {
            if (a.Length == 0 || !a[0].StartsWith("bld")) return null;
            try
            {
                switch (a[0])
                {
                    case "bldstate": return States(em, a);
                    case "bldone": return One(em, a);
                    case "bldquiet": return Quiet();
                    case "bldghost": return Ghosts();
                    case "bldheld": return Held();
                    case "bldcells": return Cells(em, a);
                    case "bldrepair": return Repair(em);
                    case "blddeal": return Deal(a);
                    case "bldmarket": return Market(em);
                    case "bldalerts": return Alerts();
                    case "bldind": return Symbols(em);
                    case "bldindof": return IndOf(em, a);
                    case "bldprefab": return Prefab(em, a);
                    case "bldavail": return Avail(w);
                    case "bldobj": return ObjWith(em, a);
                    case "bldsp": return SelfProducerPrefabs(em, a);
                    // H1/H2 checks (REVIEW-0.4.1 Hoch 1/2): only in test copies (DINAO_COOP_TESTMODE=1)
                    case "bldarm": return Plugin.TestMode ? Arm(a) : null;
                    case "blddefer": return Plugin.TestMode ? DeferState() : null;
                    case "bldhold": return Plugin.TestMode ? Hold(a) : null;
                    default: return null;
                }
            }
            catch (Exception ex) { return Err(a[0] + ": " + ex.GetType().Name + " " + ex.Message); }
        }

        internal static string Menu(string[] a) => null;

        // ---- H1: a host click made N frames after the next guest build or wall replay starts (test mode only)

        private static bool _armReg;
        private static string _armKind;
        private static int _armN, _armBase, _armFired = -1, _armFiredAfter = -1;
        private static int? _armParam;
        private static Unity.Mathematics.float2? _armAt;

        /// <summary>"bldarm N build|rotate|cancel|canceltotal|select [param P] [at X Z] | off": when the next guest
        /// replay (house or wall, not the host's own restore jobs) has started, the command is made N frames later in
        /// the input slot, exactly like a host UI click (it reaches HostInit's DropForeign the next frame). "at" sets
        /// the host's own mouse ground point for that frame (else "umouse" or the real mouse).</summary>
        private static string Arm(string[] a)
        {
            if (a.Length > 1 && a[1] == "off") { _armKind = null; return Ok(new JObject { ["armed"] = false }); }
            if (a.Length < 3) return Err("bldarm N build|rotate|cancel|canceltotal|select [param P] [at X Z] | off");
            _armN = int.Parse(a[1], CultureInfo.InvariantCulture);
            _armKind = a[2];
            if (Array.IndexOf(new[] { "build", "rotate", "cancel", "canceltotal", "select" }, _armKind) < 0) { _armKind = null; return Err("kind: build|rotate|cancel|canceltotal|select"); }
            _armParam = null; _armAt = null;
            for (int i = 3; i < a.Length; i++)
            {
                if (a[i] == "param" && i + 1 < a.Length) _armParam = int.Parse(a[++i], CultureInfo.InvariantCulture);
                else if (a[i] == "at" && i + 2 < a.Length) { _armAt = new Unity.Mathematics.float2(TestApiExt.F(a[i + 1]), TestApiExt.F(a[i + 2])); i += 2; }
            }
            _armBase = HostInitCommandSystem.ReplayStarts;
            _armFired = -1; _armFiredAfter = -1;
            if (!_armReg) { _armReg = true; Driver.On(Slot.AfterInput, 96, "TestApiBuild.Arm", ArmTick); }
            return Ok(new JObject { ["armed"] = true, ["n"] = _armN, ["kind"] = _armKind, ["base"] = _armBase });
        }

        private static void ArmTick(World w)
        {
            if (_armKind == null || w == null || w.Pointer != Runner.GameWorld || Plugin.Role != Role.Host) return;
            if (HostInitCommandSystem.ReplayStarts <= _armBase) return;
            int after = UnityEngine.Time.frameCount - HostInitCommandSystem.ReplayStartFrame;
            if (after < _armN) return;
            var em = w.EntityManager;
            if (_armAt.HasValue) GroundOverridePatch.RealGround = _armAt.Value;
            switch (_armKind)
            {
                case "build": GuestCaptureSystem.LocalCmd<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(em, _armParam, null); break;
                case "rotate": GuestCaptureSystem.LocalCmd<Components.Commands.ConstructionCommands.ConstructionRotateCommand>(em, _armParam ?? 1, null); break;
                case "cancel": GuestCaptureSystem.LocalCmd<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(em, _armParam, null); break;
                case "canceltotal": GuestCaptureSystem.LocalCmd<Components.Commands.ConstructionCommands.ConstructionCancelTotalCommand>(em, _armParam, null); break;
                case "select": GuestCaptureSystem.LocalCmd<Components.Commands.ConstructionCommands.ConstructionSelectCommand>(em, _armParam, null); break;
            }
            _armFired = UnityEngine.Time.frameCount;
            _armFiredAfter = after;
            Plugin.Write($"test: armed host click {_armKind} injected {after} frames after replay start (frame {HostInitCommandSystem.ReplayStartFrame}), ground {GroundOverridePatch.RealGround}, replay running {HostInitCommandSystem.ReplayActive}");
            _armKind = null;
        }

        /// <summary>"blddefer": H1 counters (deferred, replayed, dropped host clicks) and H2 session state.</summary>
        private static string DeferState() => Ok(new JObject
        {
            ["role"] = Plugin.Role.ToString(),
            ["frame"] = UnityEngine.Time.frameCount,
            ["deferred"] = HostInitCommandSystem.Deferred,
            ["replayed"] = HostInitCommandSystem.DeferredReplayed,
            ["dropped"] = HostInitCommandSystem.DeferredDropped,
            ["waiting"] = HostInitCommandSystem.PendingDeferred,
            ["clickRunning"] = HostInitCommandSystem.ClickActive,
            ["replayRunning"] = HostInitCommandSystem.ReplayActive,
            ["replayStarts"] = HostInitCommandSystem.ReplayStarts,
            ["replayStartFrame"] = HostInitCommandSystem.ReplayStartFrame,
            ["lastDeferred"] = HostInitCommandSystem.LastDeferred,
            ["lastReplayed"] = HostInitCommandSystem.LastReplayed,
            ["armed"] = _armKind != null,
            ["armFiredFrame"] = _armFired,
            ["armFiredAfter"] = _armFiredAfter,
            ["builds"] = HostInitCommandSystem.Builds.Count,
            ["walls"] = HostInitCommandSystem.Walls.Count,
            ["pending"] = Replay.Pending.Count,
            ["saved"] = Replay.SavedSelection?.Count ?? -1,
            ["held"] = Replay.Held != null,
            ["override"] = Replay.GroundOverride.HasValue,
            ["wallReplaying"] = HostWall.Replaying,
            ["wallPts"] = HostWall.Points.Count,
            ["worldSeq"] = ReplaySession.WorldSeq,
            ["worldGen"] = ReplaySession.WorldGen,
            ["loadGen"] = ReplaySession.LoadGen,
            ["conn"] = ReplaySession.Conn,
            ["worldDrops"] = ReplaySession.WorldDrops,
            ["connDrops"] = ReplaySession.ConnDrops,
            ["staleDropped"] = ReplaySession.StaleDropped,
            ["lastDrop"] = ReplaySession.LastDrop,
            ["hold"] = HostInitCommandSystem.TestHold,
            ["freeze"] = HostInitCommandSystem.TestFreeze,
        });

        /// <summary>"bldhold on|freeze|off": on = the host starts no new guest replay (guest buildings stay queued);
        /// freeze = also stop a running replay where it is (its ground override stays). Both end at a world change.</summary>
        private static string Hold(string[] a)
        {
            string m = a.Length > 1 ? a[1] : "";
            if (m == "on") { HostInitCommandSystem.TestHold = true; HostInitCommandSystem.TestFreeze = false; }
            else if (m == "freeze") { HostInitCommandSystem.TestHold = true; HostInitCommandSystem.TestFreeze = true; }
            else if (m == "off") { HostInitCommandSystem.TestHold = false; HostInitCommandSystem.TestFreeze = false; }
            else return Err("bldhold on|freeze|off");
            Plugin.Write($"test: bldhold {m}");
            return Ok(new JObject { ["hold"] = HostInitCommandSystem.TestHold, ["freeze"] = HostInitCommandSystem.TestFreeze });
        }

        // ---- buildings: state record (BuildingState.cs), bars (Mirror.cs Bars), construction

        private static Ecs.Query _bq;
        private static TypeIndex _inCons;
        private static bool _inConsKnown, _inConsLooked;

        private static JObject Building(EntityManager em, Entity e)
        {
            if (!_inConsLooked) { _inConsLooked = true; _inConsKnown = Ecs.TryTi("Components.RawComponents.InConstruction", out _inCons); }
            var p = Ecs.Get<LocalTransform>(em, e).Position;
            var o = new JObject { ["id"] = $"{e.Index}:{e.Version}", ["hid"] = Commands.OutId(e), ["obj"] = Ecs.Get<ObjectId>(em, e).value,
                ["x"] = Math.Round(p.x, 2), ["z"] = Math.Round(p.z, 2), ["con"] = _inConsKnown && Ecs.Has(em, e, _inCons) };
            var r = BuildingStateRecord.Read(em, e);
            // f(ushort) limit radius radiusMax flag.x flag.y (int int int float float), then local ids (not compared)
            o["f"] = (int)BitConverter.ToUInt16(r, 0);
            o["limit"] = BitConverter.ToInt32(r, 2);
            o["radius"] = BitConverter.ToInt32(r, 6);
            o["rmax"] = BitConverter.ToInt32(r, 10);
            o["fx"] = Math.Round(BitConverter.ToSingle(r, 14), 2);
            o["fz"] = Math.Round(BitConverter.ToSingle(r, 18), 2);
            var b = Bars.Read(em, e); // 255 = no bar / no value
            o["hpFill"] = b[0]; o["hpShow"] = b[1]; o["prFill"] = b[4]; o["prShow"] = b[5];
            o["sel"] = Ecs.Has<Selected>(em, e);
            if (Ecs.TryGet<Components.ProgressBarReference>(em, e, out var pr) && !Mirror.IsNull(pr.Bar)) o["prBar"] = $"{pr.Bar.Index}:{pr.Bar.Version}";
            return o;
        }

        /// <summary>"bldstate [obj] [max]": every placed building (no preview) with its mirrored state and bars.</summary>
        private static string States(EntityManager em, string[] a)
        {
            int obj = a.Length > 1 ? int.Parse(a[1]) : -1;
            int max = a.Length > 2 ? int.Parse(a[2]) : 150;
            _bq ??= new Ecs.Query(Ecs.RO<BuildingBaseM>(), Ecs.RO<ObjectId>(), Ecs.RO<LocalTransform>(), Ecs.Excl<CurrentBuildingForConstruction>());
            var list = new JArray();
            int n = 0;
            foreach (var e in _bq.Entities(em))
            {
                if (obj >= 0 && Ecs.Get<ObjectId>(em, e).value != obj) continue;
                n++;
                if (list.Count < max) list.Add(Building(em, e));
            }
            return Ok(new JObject { ["count"] = n, ["b"] = list });
        }

        private static string One(EntityManager em, string[] a)
        {
            var e = Ent(a[1]);
            if (!Ecs.Exists(em, e) || !Ecs.Has<ObjectId>(em, e) || !Ecs.Has<LocalTransform>(em, e)) return Err("no building " + a[1]);
            return Ok(new JObject { ["b"] = Building(em, e) });
        }

        // ---- host: replay quietness (UiQuiet.cs, Systems.cs Replay/HostWall)

        private static string Quiet()
        {
            int sel = -1;
            try { var s = Il2CppSystems.GameStateSystems.GameState.SelectedEntities; sel = s.IsCreated ? s.Length : 0; } catch { }
            return Ok(new JObject
            {
                ["role"] = Plugin.Role.ToString(),
                ["leaks"] = (int)Priv(typeof(UiQuietPatch), "_leaks"),
                ["quiet"] = (int)Priv(typeof(UiQuietPatch), "_quiet"),
                ["skipped"] = QuietBuildOverlayPatch.Skipped,
                ["ran"] = QuietBuildOverlayPatch.Ran,
                ["applied"] = Replay.Applied,
                ["holding"] = Replay.Holding,
                ["held"] = Replay.Held != null,
                ["replaying"] = HostWall.Replaying,
                ["wallPts"] = HostWall.Points.Count,
                ["wallObj"] = HostWall.Obj,
                ["quietFor"] = S(HostWall.QuietUntil - UnityEngine.Time.realtimeSinceStartup),
                ["saved"] = Replay.SavedSelection?.Count ?? -1,
                ["gameSel"] = sel,
            });
        }

        // ---- guest: build ghosts (GhostBuild.cs)

        private static string Ghosts()
        {
            var list = (IList)Priv(typeof(GhostBuild), "Ghosts");
            var arr = new JArray();
            float now = UnityEngine.Time.realtimeSinceStartup;
            foreach (var g in list.Cast<object>().ToArray())
            {
                var t = g.GetType();
                arr.Add(new JArray((int)Priv(t, "Obj", g), S(now - (float)Priv(t, "At", g))));
            }
            return Ok(new JObject { ["count"] = arr.Count, ["g"] = arr });
        }

        // ---- host: held preview (HeldView.cs)

        private static string Held()
        {
            var parts = (IList)Priv(typeof(HeldView), "Parts");
            return Ok(new JObject
            {
                ["parts"] = parts.Count,
                ["for"] = S((float)Priv(typeof(HeldView), "_until") - UnityEngine.Time.realtimeSinceStartup),
                ["off"] = (bool)Priv(typeof(HeldView), "_off"),
                ["logged"] = (int)Priv(typeof(HeldView), "_logged"),
            });
        }

        // ---- cell flags (CellSync.cs): the game's own buffer, read through CellSync's private reader

        private static MethodInfo _cellsMI;
        private static int[] _snap;

        private static int* CellPtr(EntityManager em, out int n)
        {
            _cellsMI ??= AccessTools.Method(typeof(CellSync), "Cells");
            if (_cellsMI == null) throw new Exception("no CellSync.Cells");
            Ecs.CompleteAllJobs(em);
            var args = new object[] { em, 0 };
            var r = _cellsMI.Invoke(null, args);
            n = (int)args[1];
            return r == null ? null : (int*)Pointer.Unbox(r);
        }

        /// <summary>"bldcells hash" | "bldcells snap" | "bldcells diff [max]" | "bldcells at i,j,k"</summary>
        private static string Cells(EntityManager em, string[] a)
        {
            var c = CellPtr(em, out int n);
            if (c == null || n <= 0) return Err("no cell map");
            string mode = a.Length > 1 ? a[1] : "hash";
            switch (mode)
            {
                case "hash":
                {
                    ulong h = 1469598103934665603UL;
                    int nz = 0, orAll = 0;
                    for (int i = 0; i < n; i++) { int v = c[i]; if (v != 0) nz++; orAll |= v; h = (h ^ (uint)v) * 1099511628211UL; }
                    return Ok(new JObject { ["n"] = n, ["hash"] = h.ToString("x16"), ["nonzero"] = nz, ["bits"] = orAll });
                }
                case "snap":
                    _snap = new int[n];
                    for (int i = 0; i < n; i++) _snap[i] = c[i];
                    return Ok(new JObject { ["n"] = n });
                case "diff":
                {
                    if (_snap == null || _snap.Length != n) return Err("no snapshot of this map (bldcells snap first)");
                    int max = a.Length > 2 ? int.Parse(a[2]) : 400, cnt = 0;
                    var d = new JArray();
                    for (int i = 0; i < n; i++)
                    {
                        if (c[i] == _snap[i]) continue;
                        cnt++;
                        if (d.Count < max) d.Add(new JArray(i, _snap[i], c[i]));
                    }
                    return Ok(new JObject { ["n"] = n, ["changed"] = cnt, ["d"] = d });
                }
                case "at":
                {
                    var v = new JArray();
                    if (a.Length > 2)
                        foreach (var s in a[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            int i = int.Parse(s);
                            v.Add((uint)i < (uint)n ? c[i] : int.MinValue);
                        }
                    return Ok(new JObject { ["n"] = n, ["v"] = v });
                }
                case "dump":
                {
                    // the whole map, raw deflate + base64 like CellSync's own "cells" message (python: zlib wbits -15)
                    var raw = new byte[n * 4];
                    fixed (byte* dst = raw) Buffer.MemoryCopy(c, dst, raw.Length, raw.Length);
                    var ms = new System.IO.MemoryStream();
                    using (var z = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(raw, 0, raw.Length);
                    return Ok(new JObject { ["n"] = n, ["z"] = Convert.ToBase64String(ms.ToArray()) });
                }
                case "flags":
                {
                    // the flag names (GlobalMapCellFlags) and how many cells carry each bit
                    var o = new JObject { ["n"] = n };
                    var cnt = new int[32];
                    for (int i = 0; i < n; i++) { int v = c[i]; for (int b = 0; b < 32; b++) if ((v & (1 << b)) != 0) cnt[b]++; }
                    var names = new JObject();
                    foreach (var v in Enum.GetValues(typeof(Utility.EnumsStorage.GlobalMapCellFlags)))
                    {
                        int iv = Convert.ToInt32(v);
                        int bit = -1;
                        for (int b = 0; b < 32; b++) if (iv == 1 << b) bit = b;
                        names[v.ToString()] = new JArray(iv, bit >= 0 ? cnt[bit] : -1);
                    }
                    o["flags"] = names;
                    return Ok(o);
                }
                case "find":
                {
                    // "bldcells find <mask> [max]": cell indices that carry any bit of the mask
                    int mask = int.Parse(a[2]), max = a.Length > 3 ? int.Parse(a[3]) : 200, cnt = 0;
                    var d = new JArray();
                    for (int i = 0; i < n; i++)
                        if ((c[i] & mask) != 0) { cnt++; if (d.Count < max) d.Add(i); }
                    return Ok(new JObject { ["n"] = n, ["count"] = cnt, ["i"] = d });
                }
                default: return Err("bldcells hash|snap|diff [max]|at i,j,k|flags|find mask [max]");
            }
        }

        // ---- global auto repair (CommonState + GlobalRepairSingleton, mirrored with feature "globalrepair")

        private static string Repair(EntityManager em)
        {
            var o = new JObject();
            object cs = Il2CppSystems.GameStateSystems.GameState.CommonState;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (var f in cs.GetType().GetFields(bf))
                if (f.Name.IndexOf("epair", StringComparison.OrdinalIgnoreCase) >= 0) { try { o["cs." + f.Name] = f.GetValue(cs)?.ToString(); } catch { } }
            foreach (var p in cs.GetType().GetProperties(bf))
                if (p.Name.IndexOf("epair", StringComparison.OrdinalIgnoreCase) >= 0 && p.GetIndexParameters().Length == 0) { try { o["cs." + p.Name] = p.GetValue(cs)?.ToString(); } catch { } }
            Ecs.TryTi("-", out _); // loads the type table
            var key = Ecs.ByName.Keys.FirstOrDefault(k => k.EndsWith(".GlobalRepairSingleton") || k == "GlobalRepairSingleton");
            if (key == null) o["single"] = "no type";
            else
            {
                var ti = Ecs.ByName[key];
                var e = new Ecs.Query(Ecs.RO(ti)).Single(em);
                if (e.m_RawData == 0) o["single"] = "none";
                else
                {
                    int size = Ecs.Size(ti);
                    var sb = new StringBuilder();
                    if (size > 0) { var p = (byte*)Ecs.PtrRO(em, e, ti); for (int i = 0; i < size && i < 64; i++) sb.Append(p[i].ToString("x2")); }
                    o["single"] = sb.Length > 0 ? sb.ToString() : "tag";
                }
            }
            return Ok(o);
        }

        // ---- market (Commands.ApplyDeal does the same on the host for a guest deal)

        /// <summary>"blddeal" shows the market panel's deal; "blddeal sellType sellValue buyType buyValue" sets the panel
        /// values first (what a player does in the market panel before the deal button).</summary>
        private static string Deal(string[] a)
        {
            var ui = Il2CppSystems.GameStateSystems.GameState.UIState;
            if (a.Length >= 5)
            {
                var j = (JObject)Commands.WriteStruct(ui.marketPanelDeal, 0);
                string[] names = { "TypeToSell", "ValueToSell", "TypeToBuy", "ValueToBuy" };
                for (int i = 0; i < 4; i++)
                {
                    if (j[names[i]] == null) return Err($"market deal has no field {names[i]}: {j.ToString(Formatting.None)}");
                    j[names[i]] = double.Parse(a[i + 1], CultureInfo.InvariantCulture);
                }
                ui.marketPanelDeal = (Components.Structs.MarketDeal)Commands.ReadStruct(typeof(Components.Structs.MarketDeal), j, 0);
                Il2CppSystems.GameStateSystems.GameState.UIState = ui;
                Plugin.Write($"test api: market panel deal set to {a[1]}:{a[2]} -> {a[3]}:{a[4]}");
                ui = Il2CppSystems.GameStateSystems.GameState.UIState;
            }
            return Ok(new JObject { ["deal"] = Commands.WriteStruct(ui.marketPanelDeal, 0), ["window"] = ui.marketWindowOpened });
        }

        private static string Market(EntityManager em)
        {
            var o = new JObject();
            foreach (var n in new[] { "Market", "Airship", "AirshipFlight", "AirshipUnloading" })
            {
                var key = Ecs.TryTi("Components." + n, out var ti) ? "Components." + n : Ecs.ByName.Keys.FirstOrDefault(k => k.EndsWith("." + n));
                o[n] = key == null ? -1 : new Ecs.Query(Ecs.RO(Ecs.ByName[key])).Count(em);
            }
            o["window"] = Il2CppSystems.GameStateSystems.GameState.UIState.marketWindowOpened;
            return Ok(o);
        }

        // ---- symbols over buildings and screen-edge alerts (Indicators.cs)

        private static MethodInfo _shownMI;

        /// <summary>0.4.1 #74: "bldindof <e>": a building's own indicator (IndicatorReference -> entity -> linked parts with
        /// IndicatorViewType), its SelfProducer.paused and the global counts, including disabled entities.</summary>
        private static string IndOf(EntityManager em, string[] a)
        {
            var p = a[1].Split(':');
            var e = new Entity { Index = int.Parse(p[0]), Version = int.Parse(p[1]) };
            var o = new JObject { ["id"] = a[1] };
            if (!Ecs.Exists(em, e)) { o["error"] = "no entity"; return Ok(o); }
            string Names(Entity x) => string.Join(",", Ecs.Types(em, x).Select(t => { var nn = Ecs.Name(t); return nn.Substring(nn.LastIndexOf('.') + 1); }));
            try
            {
                if (Ecs.Has<Components.SelfProducer>(em, e)) o["paused"] = Ecs.Get<Components.SelfProducer>(em, e).paused.ToString();
                if (!Ecs.Has<Components.IndicatorReference>(em, e)) { o["ref"] = "none"; o["comps"] = Names(e); return Ok(o); }
                var ie = Ecs.Get<Components.IndicatorReference>(em, e).IndicatorEntity;
                o["ref"] = ie == Entity.Null ? "null" : $"{ie.Index}:{ie.Version}";
                if (ie != Entity.Null && Ecs.Exists(em, ie))
                {
                    o["refComps"] = Names(ie);
                    if (Ecs.Has<LinkedEntityGroup>(em, ie))
                    {
                        var parts = new JArray();
                        foreach (var part in Ecs.Buf<LinkedEntityGroup>(em, ie))
                        {
                            if (part.Value == ie || !Ecs.Exists(em, part.Value)) continue;
                            var jp = new JObject { ["c"] = Names(part.Value) };
                            if (Ecs.Has<Components.IndicatorViewType>(em, part.Value)) jp["vt"] = Ecs.Get<Components.IndicatorViewType>(em, part.Value).Value.ToString();
                            if (Ecs.Has<Components.ActiveIndicator>(em, part.Value)) { var v = Ecs.Get<Components.ActiveIndicator>(em, part.Value).Value; jp["act"] = $"{v.x:F2} {v.y:F2} {v.z:F2} {v.w:F2}"; }
                            parts.Add(jp);
                            if (parts.Count >= 8) break;
                        }
                        o["parts"] = parts;
                    }
                }
            }
            catch (Exception ex) { o["err"] = ex.GetBaseException().Message; }
            return Ok(o);
        }

        /// <summary>"bldind": the symbols shown over targets (IndicatorSync.Shown), with the target's host id, object and place.</summary>
        private static string Symbols(EntityManager em)
        {
            _shownMI ??= AccessTools.Method(typeof(IndicatorSync), "Shown");
            if (_shownMI == null) return Err("no IndicatorSync.Shown");
            var d = (Dictionary<(Entity, int), bool>)_shownMI.Invoke(null, new object[] { em });
            var arr = new JArray();
            foreach (var k in d.Keys)
            {
                var t = k.Item1;
                int obj = Ecs.Has<ObjectId>(em, t) ? Ecs.Get<ObjectId>(em, t).value : -1;
                double x = 0, z = 0;
                if (Ecs.Has<LocalTransform>(em, t)) { var p = Ecs.Get<LocalTransform>(em, t).Position; x = Math.Round(p.x, 1); z = Math.Round(p.z, 1); }
                arr.Add(new JArray(Commands.OutId(t), k.Item2, obj, x, z));
                if (arr.Count >= 300) break;
            }
            var o = new JObject { ["count"] = d.Count, ["s"] = arr };
            // 0.4.1 #74 diagnosis: what indicator entities look like in this game build
            try
            {
                var qi = new Ecs.Query(Ecs.RO<Components.Indicator>());
                var ents = qi.Entities(em);
                o["indicators"] = ents.Length;
                if (ents.Length > 0)
                {
                    var e0 = ents[0];
                    o["ind0"] = string.Join(",", Ecs.Types(em, e0).Select(t => { var nn = Ecs.Name(t); return nn.Substring(nn.LastIndexOf('.') + 1); }));
                    var tr = Ecs.Get<Components.Indicator>(em, e0).TrackableReference;
                    o["ind0target"] = tr == Entity.Null ? "null" : (Ecs.Exists(em, tr) ? "alive" : "dead");
                    if (Ecs.Has<LinkedEntityGroup>(em, e0))
                    {
                        var sb = new List<string>();
                        foreach (var part in Ecs.Buf<LinkedEntityGroup>(em, e0))
                            if (part.Value != e0 && Ecs.Exists(em, part.Value))
                                sb.Add(string.Join("+", Ecs.Types(em, part.Value).Select(t => { var nn = Ecs.Name(t); return nn.Substring(nn.LastIndexOf('.') + 1); }).Where(nn => nn.Contains("Indicator") || nn.Contains("View"))));
                        o["ind0parts"] = string.Join(" | ", sb.Take(6));
                    }
                }
                var qv = new Ecs.Query(Ecs.RO<Components.IndicatorViewType>());
                o["viewTypes"] = qv.Entities(em).Length;
            }
            catch (Exception ex) { o["diagErr"] = ex.GetBaseException().Message; }
            return Ok(o);
        }

        /// <summary>"bldalerts": the screen-edge alerts (GameState.IndicatorsState.uiIndicators) as type:targets.</summary>
        private static string Alerts()
        {
            var list = Il2CppSystems.GameStateSystems.GameState.IndicatorsState.uiIndicators;
            var arr = new JArray();
            if (list.IsCreated)
                for (int i = 0; i < list.Length; i++)
                {
                    var u = list[i];
                    if (u.visible || u.references.Length > 0) arr.Add($"{u.uiIndicatorType}={(int)u.uiIndicatorType}:{u.references.Length}{(u.visible ? "" : "(hidden)")}");
                }
            return Ok(new JObject { ["alerts"] = arr });
        }

        // ---- availability diagnosis (#59 obelisk)

        /// <summary>"bldprefab obj": does the game have a prefab for the object, and its component names.</summary>
        private static string Prefab(EntityManager em, string[] a)
        {
            var id = new ObjectId { value = int.Parse(a[1]) };
            if (!Il2CppSystems.GameStateSystems.GameState.PrefabsMap.TryGetValue(id, out var prefab)) return Err("no prefab for object " + a[1]);
            var names = Ecs.Types(em, prefab).Select(t => Ecs.Name(t)).OrderBy(s => s, StringComparer.Ordinal);
            return Ok(new JObject { ["id"] = $"{prefab.Index}:{prefab.Version}", ["comps"] = string.Join(" ", names) });
        }

        /// <summary>"bldobj CompName [from to]": object ids (prefabs) that carry a component whose name ends with CompName.</summary>
        private static string ObjWith(EntityManager em, string[] a)
        {
            int from = a.Length > 2 ? int.Parse(a[2]) : 0, to = a.Length > 3 ? int.Parse(a[3]) : 600;
            var hits = new JArray();
            var map = Il2CppSystems.GameStateSystems.GameState.PrefabsMap;
            for (int i = from; i <= to; i++)
            {
                if (!map.TryGetValue(new ObjectId { value = i }, out var prefab) || !Ecs.Exists(em, prefab)) continue;
                foreach (var t in Ecs.Types(em, prefab))
                {
                    var n = Ecs.Name(t);
                    if (n == a[1] || n.EndsWith("." + a[1])) { hits.Add(i); break; }
                }
            }
            return Ok(new JObject { ["objs"] = hits });
        }

        /// <summary>0.4.1 #74 (Review ANALYSE-74): "bldsp [comp] [to]": object ids whose prefab or any LinkedEntityGroup member
        /// carries the component (default SelfProducer), scanning ids 0..to (default 20000). Test mode only (TestApi).</summary>
        private static string SelfProducerPrefabs(EntityManager em, string[] a)
        {
            string want = a.Length > 1 ? a[1] : "SelfProducer";
            int to = a.Length > 2 ? int.Parse(a[2]) : 20000, seen = 0;
            var hits = new JArray();
            var map = Il2CppSystems.GameStateSystems.GameState.PrefabsMap;
            bool Has(Entity e) => Ecs.Exists(em, e) && Ecs.Types(em, e).Any(t => { var n = Ecs.Name(t); return n == want || n.EndsWith("." + want); });
            for (int i = 0; i <= to; i++)
            {
                if (!map.TryGetValue(new ObjectId { value = i }, out var prefab) || !Ecs.Exists(em, prefab)) continue;
                seen++;
                if (Has(prefab)) { hits.Add($"{i}:root"); continue; }
                if (!Ecs.Has<LinkedEntityGroup>(em, prefab)) continue;
                int k = 0;
                foreach (var l in Ecs.Buf<LinkedEntityGroup>(em, prefab))
                {
                    if (k++ > 0 && Has(l.Value)) { hits.Add($"{i}:child{k - 1}"); break; }
                }
            }
            return Ok(new JObject { ["objs"] = hits, ["prefabs"] = seen });
        }

        /// <summary>"bldavail": town hall / obelisk level and what the construction system says right now.</summary>
        private static string Avail(World w)
        {
            var cs = Il2CppSystems.GameStateSystems.GameState.CommonState;
            bool allowed = BuildState.Allowed(w);
            return Ok(new JObject { ["townHallLevel"] = cs.townHallLevel, ["obeliskLevel"] = cs.obeliskLevel, ["placing"] = BuildState.CurrentObject(w),
                ["allowed"] = allowed, ["why"] = BuildState.Last });
        }
    }
}
