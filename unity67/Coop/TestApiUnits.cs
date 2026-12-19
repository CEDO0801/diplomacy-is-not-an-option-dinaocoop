using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Components;
using Components.RawComponents;
using DinaoCoop.Json;
using HarmonyLib;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.1 test commands, group Units (see TestApiExt). null = not my command. Read-only views of unit, selection,
    /// formation, health bar, effect, grave, tower, fog and ray state, plus three test inputs that go the same way as a
    /// player's input: ushift (train command made right after the UI input handler with the shift key state set, like a
    /// shift click), udrag (the right-button drag preview: one move command per frame with the view tag, then the final
    /// one) and umouse (a virtual mouse ground point that the partner view sends, so the host's guest ray follows it).
    /// The passive patches at the end only count (warnings shown); they never change the game.
    /// Commands: ushift, ucommon, uarmy, uwire, usel, usquad, udrag, ufv, uhp, uwarn, uflag, ufx, utomb, unear, uray,
    /// umouse, utower, ufog, udump, uhold.
    /// </summary>
    internal static unsafe class TestApiUnits
    {
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }
        private static string Err(string e) => TestApiExt.Err(e);
        private static float F(string s) => TestApiExt.F(s);
        private static string W(Entity e) => $"{e.Index}:{e.Version}";
        private static Entity Ent(string s) { var p = s.Split(':'); var e = new Entity(); e.Index = int.Parse(p[0]); e.Version = int.Parse(p[1]); return e; }
        private static double R(float v) => Math.Round(v, 2);
        private static float Now => UnityEngine.Time.realtimeSinceStartup;

        // ---- cached reflection (private state of the mod's own classes)
        private static readonly FieldInfo FmPool = AccessTools.Field(typeof(FormationMirror), "_pool");
        private static readonly FieldInfo FmDragUpdates = AccessTools.Field(typeof(FormationMirror), "_dragUpdates");
        private static readonly FieldInfo FmLastFv = AccessTools.Field(typeof(FormationMirror), "_lastFv");
        private static readonly FieldInfo VxIds = AccessTools.Field(typeof(VfxMirror), "_ids");
        private static readonly FieldInfo VxSent = AccessTools.Field(typeof(VfxMirror), "_sent");
        private static readonly FieldInfo VxShown = AccessTools.Field(typeof(VfxMirror), "_shown");
        private static readonly FieldInfo VxFlySent = AccessTools.Field(typeof(VfxMirror), "_flySent");
        private static readonly FieldInfo VxFlying = AccessTools.Field(typeof(VfxMirror), "_flying");
        private static readonly FieldInfo GrRay = AccessTools.Field(typeof(GuestRay), "_ray");
        private static readonly FieldInfo GrFixed = AccessTools.Field(typeof(GuestRay), "_fixed");

        internal static string Handle(World w, EntityManager em, string[] a)
        {
            switch (a[0])
            {
                case "ushift": return Shift(a);
                case "utrack":
                {
                    int obj = a.Length > 1 ? int.Parse(a[1]) : 347, max = a.Length > 2 ? int.Parse(a[2]) : 60;
                    var g = GuestPuppetSystem.DebugTrack(em, obj, max);
                    g["host"] = HostSnapshotSystem.DebugSlots(em, obj, max);
                    return Ok(g);
                }
                // a real click makes the game recompute the selected trainers; a test selection by tag does not (0.4.1:
                // a host ushift without it trained with trainer type "Non", the game threw every frame, then crashed)
                case "selupd":
                    GuestCaptureSystem.Inject.Enqueue(em2 =>
                    {
                        try
                        {
                            var ui = new Il2CppSystems.GameStateSystems.GameStateArchetypesStorage(em2);
                            ui.UpdateGameState(em2, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Selection);
                            ui.UpdateGameState(em2, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings);
                            Plugin.Write("test api: selection state updated");
                        }
                        catch (Exception ex) { Guard.Report("TestApiUnits.selupd", ex); }
                    });
                    return Ok(new JObject { ["queued"] = true });
                case "ucommon": return Common();
                case "uarmy": return Army(em, a);
                case "uwire": return Wire(a);
                case "usel": return Sel(em);
                case "usquad": return Squads(em);
                case "udrag": return Drag(a);
                case "ufv": return a.Length > 1 && a[1] == "raw" ? FvRaw(em) : Fv(em);
                case "uhp": return Hp(em, a);
                case "uwarn": ScreenScan.On = true; return Ok(new JObject { ["price"] = ScreenScan.WarnCount, ["msg"] = ScreenScan.WarnCount, ["last"] = ScreenScan.LastWarn, ["lastAt"] = R(ScreenScan.LastWarnAt), ["now"] = R(Now), ["via"] = "screen: new warning controls" });
                case "uflag": return Flag(em, a);
                case "ufx": return Fx(em);
                case "utomb": return Tomb(em, a);
                case "unear": return Near(em, a);
                case "uray": return Ray(em);
                case "umouse": return Mouse(a);
                case "utower": return Tower(em);
                case "ufog": return Fog(em, a);
                case "udump": return DumpCmd(em, a);
                case "ucs": return Ucs(a);
                // 0.4.1 #52: where do the units walk? position + UnitQueueCommand buffer (type, point, direction) per entity
                case "uq":
                {
                    var arr = new JArray();
                    var qti = Ecs.Ti<Components.RawComponents.FightComponents.UnitQueueCommand>();
                    int oP = Mirror.FieldOffset<Components.RawComponents.FightComponents.UnitQueueCommand>("point"), oD = Mirror.FieldOffset<Components.RawComponents.FightComponents.UnitQueueCommand>("direction"),
                        oT = Mirror.FieldOffset<Components.RawComponents.FightComponents.UnitQueueCommand>("commandType"), sz = Ecs.Size(qti);
                    for (int i = 1; i < a.Length; i++)
                    {
                        var e = Ent(a[i]);
                        var o = new JObject { ["id"] = a[i] };
                        if (Pos(em, e, out var p)) { o["x"] = Math.Round(p.x, 1); o["z"] = Math.Round(p.z, 1); }
                        if (Ecs.Exists(em, e) && Ecs.Has(em, e, qti))
                        {
                            int n = Ecs.BufLen(em, e, qti);
                            var q = new JArray();
                            unsafe
                            {
                                byte* b = n > 0 ? (byte*)Ecs.BufRO(em, e, qti) : null;
                                for (int k = 0; k < n && k < 4; k++)
                                {
                                    byte* el = b + k * sz;
                                    var jq = new JObject { ["t"] = oT >= 0 ? (int)*(el + oT) : -1 };
                                    if (oP >= 0) jq["p"] = new JArray(Math.Round(*(float*)(el + oP), 1), Math.Round(*(float*)(el + oP + 4), 1));
                                    if (oD >= 0) jq["d"] = new JArray(Math.Round(*(float*)(el + oD), 1), Math.Round(*(float*)(el + oD + 4), 1));
                                    q.Add(jq);
                                }
                            }
                            o["n"] = n; o["q"] = q;
                        }
                        arr.Add(o);
                    }
                    return Ok(new JObject { ["units"] = arr, ["offs"] = $"{oP} {oD} {oT} {sz}" });
                }
                case "uhold": return Ok(new JObject { ["holding"] = Replay.Holding, ["flag"] = Replay.HoldingFlag });
                default: return null;
            }
        }

        internal static string Menu(string[] a) => null;

        // ------------------------------------------------------------------ type helpers

        private static bool TryT(string name, out TypeIndex ti)
        {
            if (Ecs.TryTi(name, out ti)) return true;
            var hits = Ecs.ByName.Keys.Where(n => n.EndsWith("." + name, StringComparison.Ordinal) || n.EndsWith("+" + name, StringComparison.Ordinal)).ToList();
            if (hits.Count == 0) return false;
            ti = Ecs.Ti(hits.OrderBy(n => n.StartsWith("Components.", StringComparison.Ordinal) ? 0 : 1).ThenBy(n => n.Length).First());
            return true;
        }

        private static TypeIndex T(string name) => TryT(name, out var ti) ? ti : throw new KeyNotFoundException("no ECS type " + name);

        private static string CmdType(string shortName)
        {
            string full = "Components.Commands." + shortName;
            if (Ecs.TryTi(full, out _)) return full;
            return Ecs.ByName.Keys.FirstOrDefault(n => n.StartsWith("Components.Commands.", StringComparison.Ordinal) && n.EndsWith("." + shortName, StringComparison.Ordinal));
        }

        private static bool Pos(EntityManager em, Entity e, out float3 p)
        {
            p = default;
            if (!Ecs.TryGet<LocalTransform>(em, e, out var lt)) return false;
            p = lt.Position; return true;
        }

        private static int Obj(EntityManager em, Entity e) => Ecs.TryGet<ObjectId>(em, e, out var o) ? o.value : -1;

        /// <summary>One component as JSON (tags: "tag"; non-plain types: "?").</summary>
        private static JToken Dump(EntityManager em, Entity e, TypeIndex ti)
        {
            if (!Ecs.Has(em, e, ti)) return null;
            if (Ecs.Size(ti) == 0) return "tag";
            var t = Ecs.ManagedType(Ecs.Name(ti));
            if (t == null || !Ecs.IsPlainStruct(t)) return "?";
            try { var v = Ecs.GetBoxed(em, e, ti, t); return v == null ? "tag" : Commands.WriteStruct(v, 3); }
            catch (Exception ex) { return "err " + ex.GetType().Name; }
        }

        /// <summary>A field or property of a boxed component (by name, case-insensitive), or null.</summary>
        private static object Member(object box, string name)
        {
            if (box == null) return null;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase;
            var t = box.GetType();
            var f = t.GetField(name, bf);
            if (f != null) return f.GetValue(box);
            var p = t.GetProperty(name, bf);
            return p != null && p.GetIndexParameters().Length == 0 ? p.GetValue(box) : null;
        }

        private static object Boxed(EntityManager em, Entity e, string typeName)
        {
            if (!TryT(typeName, out var ti) || !Ecs.Has(em, e, ti) || Ecs.Size(ti) == 0) return null;
            var t = Ecs.ManagedType(Ecs.Name(ti));
            if (t == null || !Ecs.IsPlainStruct(t)) return null;
            try { return Ecs.GetBoxed(em, e, ti, t); } catch (Exception) { return null; }
        }

        private static float Num(object v, float dflt = float.NaN)
        {
            try { return v == null ? dflt : Convert.ToSingle(v, IC); } catch (Exception) { return dflt; }
        }

        // ------------------------------------------------------------------ #49 shift + click (train 5)

        /// <summary>"ushift param [noshift] [type UnitTrainCommand]": right after the UI input handler (the co-op capture
        /// queue, where the game's own clicks make their commands) the shift state is set as if the key were held and the
        /// train command of the selected building is made. On the guest it is forwarded with "shift"; on the host the
        /// game's training reads the same shift state (host control). noshift: same without the key (+1 control).</summary>
        private static string Shift(string[] a)
        {
            if (a.Length < 2) return Err("ushift param [noshift] [type T]");
            int param = (int)F(a[1]);
            bool shift = !a.Contains("noshift");
            int ti = Array.IndexOf(a, "type");
            string type = CmdType(ti > 0 && ti + 1 < a.Length ? a[ti + 1] : "UnitTrainCommand");
            if (type == null) return Err("no command type");
            if (shift) UnfocusedBorderPatch.FakeShiftUntil = Math.Max(UnfocusedBorderPatch.FakeShiftUntil, UnityEngine.Time.realtimeSinceStartup + 1f);
            else UnfocusedBorderPatch.FakeShiftUntil = -1f; // REVIEW-041: the negative control must not inherit an earlier Shift deadline
            if (a.Contains("hold"))
            {
                // only press Shift (3 s), no command: a player holds Shift frames before the click, as the guest path does
                UnfocusedBorderPatch.FakeShiftUntil = UnityEngine.Time.realtimeSinceStartup + 3f;
                Plugin.Write("test api: ushift hold: Shift held 3 s");
                return Ok(new JObject { ["hold"] = 3 });
            }
            GuestCaptureSystem.Inject.Enqueue(em =>
            {
                try
                {
                    {
                        var st = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState;
                        st.isShiftPress = shift; // noshift: clear a simulated Shift too
                        Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState = st;
                    }
                    if (a.Contains("upd"))
                    {
                        // like the guest path (Replay.Hold): the game recomputes the selected trainers with Shift already
                        // held, right before the command (units4: selupd 0.7 s earlier without Shift -> host trained 1)
                        var ui = new Il2CppSystems.GameStateSystems.GameStateArchetypesStorage(em);
                        ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Selection);
                        ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings);
                    }
                    var tiTag = Ecs.Ti("Components.Commands.CommandDataTag");
                    var tiCmd = Ecs.Ti(type);
                    var tiPar = Ecs.Ti("Components.Commands.CommandParameterData");
                    var e = Ecs.Create(em, Ecs.RW(tiTag), Ecs.RW(tiCmd), Ecs.RW(tiPar));
                    int v = param; Ecs.SetRaw(em, e, tiPar, &v, 4);
                    Plugin.Write($"test api: ushift {Commands.ShortName(type)} param {param} shift {shift} as {W(e)}");
                }
                catch (Exception ex) { Guard.Report("TestApiUnits.ushift", ex); }
            });
            return Ok(new JObject { ["type"] = type, ["shift"] = shift });
        }

        private static string Common()
        {
            var cs = Il2CppSystems.GameStateSystems.GameState.CommonState;
            return Ok(new JObject { ["unemp"] = cs.unemployedValue, ["workers"] = cs.workerCount });
        }

        // ------------------------------------------------------------------ units

        /// <summary>"uarmy [max] [near x z r]": own living non-citizen units (UnitBase + Health, not Enemy/EnemyCitizen/
        /// Citizen/animal), with ObjectId and position.</summary>
        private static string Army(EntityManager em, string[] a)
        {
            int max = a.Length > 1 && char.IsDigit(a[1][0]) ? int.Parse(a[1]) : 60;
            int ni = Array.IndexOf(a, "near");
            float2? c = null; float r = 0;
            if (ni > 0 && ni + 3 < a.Length) { c = new float2(F(a[ni + 1]), F(a[ni + 2])); r = F(a[ni + 3]); }
            var not = new List<TypeIndex>();
            foreach (var n in new[] { "Enemy", "EnemyCitizen", "AnimalBase" }) if (TryT(n, out var t)) not.Add(t);
            // 6.7 beta: trained soldiers keep Citizen (units5 2026-12-15: 12 melee + 5 archers with Citizen+Unit), so Citizen
            // only excludes when the entity is not a Unit (workers, unemployed).
            TryT("Citizen", out var tiCit); TryT("Unit", out var tiUnit);
            var q = new Ecs.Query(Ecs.RO(T("UnitBase")), Ecs.RO<Health>(), Ecs.RO<LocalTransform>());
            var list = new JArray(); int count = 0;
            foreach (var e in q.Entities(em))
            {
                if (not.Any(t => Ecs.Has(em, e, t))) continue;
                if (tiCit.Value != 0 && Ecs.Has(em, e, tiCit) && !(tiUnit.Value != 0 && Ecs.Has(em, e, tiUnit))) continue;
                var h = Ecs.Get<Health>(em, e);
                if (!(h.currentHealth > 0)) continue;
                Pos(em, e, out var p);
                if (c.HasValue && math.distance(p.xz, c.Value) > r) continue;
                count++;
                if (list.Count < max) list.Add(new JObject { ["id"] = W(e), ["obj"] = Obj(em, e), ["x"] = R(p.x), ["z"] = R(p.z), ["hp"] = R(h.currentHealth) });
            }
            return Ok(new JObject { ["count"] = count, ["units"] = list });
        }

        /// <summary>"uwire out id..." (my entity -> wire id the partner knows) | "uwire in wire..." (partner's wire id -> mine).</summary>
        private static string Wire(string[] a)
        {
            if (a.Length < 3) return Err("uwire out|in ids...");
            var res = new JArray();
            for (int i = 2; i < a.Length; i++)
            {
                try
                {
                    if (a[1] == "out") res.Add(Commands.OutId(Ent(a[i])));
                    else { var e = Commands.InMapper != null ? Commands.InMapper(a[i]) : Commands.FromWire(a[i]); res.Add(e == Entity.Null ? "null" : W(e)); }
                }
                catch (Exception) { res.Add("null"); }
            }
            return Ok(new JObject { ["ids"] = res });
        }

        /// <summary>"usel": my selection (ids and wire ids) and the handoff counters.</summary>
        private static string Sel(EntityManager em)
        {
            var ids = new JArray(); var wires = new JArray(); int n = 0;
            foreach (var e in Commands.Selected.Entities(em))
            {
                n++;
                if (ids.Count < 200) { ids.Add(W(e)); wires.Add(Commands.OutId(e)); }
            }
            return Ok(new JObject { ["count"] = n, ["ids"] = ids, ["wire"] = wires, ["sent"] = SelectionHandoff.Sent, ["dropped"] = SelectionHandoff.Dropped, ["incoming"] = SelectionHandoff.Incoming.Count });
        }

        /// <summary>"usquad": SquadMarker entities (control groups) with their data, plus the selection size.</summary>
        private static string Squads(EntityManager em)
        {
            var list = new JArray(); int n = 0;
            if (TryT("SquadMarker", out var ti))
                foreach (var e in new Ecs.Query(Ecs.RO(ti)).Entities(em))
                {
                    n++;
                    if (list.Count < 100) list.Add(new JObject { ["id"] = W(e), ["wire"] = Commands.OutId(e), ["d"] = Dump(em, e, ti) });
                }
            return Ok(new JObject { ["count"] = n, ["markers"] = list, ["selected"] = Commands.Selected.Count(em) });
        }

        // ------------------------------------------------------------------ #52/#53 formation drag

        private static bool _dragReg, _dragOn, _dragFinish;
        private static int _dragFrame, _dragFrames, _dragMade, _dragErr;
        private static float2 _dragFrom, _dragTo;
        private static string _dragType, _dragLastErr = "";
        private static float _dragStartAt, _dragEndAt;
        private static bool _dragNoView, _dragNoDir;
        private static int _dragParam;

        /// <summary>"udrag start x z ex ez [frames N] [type T] [noview] [nodir] | stop | state". A right-button drag
        /// from (x,z): each frame right after the UI input handler one move command with the view tag (the preview the
        /// game draws as circles) whose direction point sweeps half a circle around (ex,ez) over N frames; "stop" (or the
        /// end of the sweep plus 600 frames) makes the final command without the view tag. Like a player's drag, the guest
        /// forwards these commands to the host.</summary>
        private static string Drag(string[] a)
        {
            string sub = a.Length > 1 ? a[1] : "state";
            if (sub == "start")
            {
                if (a.Length < 6) return Err("udrag start x z ex ez [frames N] [type T] [noview] [nodir]");
                int fi = Array.IndexOf(a, "frames"), ti = Array.IndexOf(a, "type");
                string type = CmdType(ti > 0 && ti + 1 < a.Length ? a[ti + 1] : "UnitMoveCommand");
                if (type == null) return Err("no command type");
                if (!Ecs.TryTi("Components.Commands.CommandViewUpdateTag", out _) && !TryT("CommandViewUpdateTag", out _)) return Err("no CommandViewUpdateTag");
                _dragFrom = new float2(F(a[2]), F(a[3])); _dragTo = new float2(F(a[4]), F(a[5]));
                _dragFrames = fi > 0 && fi + 1 < a.Length ? Math.Max(2, int.Parse(a[fi + 1])) : 120;
                _dragType = type; _dragNoView = a.Contains("noview"); _dragNoDir = a.Contains("nodir");
                int pi = Array.IndexOf(a, "param"); _dragParam = pi > 0 && pi + 1 < a.Length ? int.Parse(a[pi + 1]) : 0;
                _dragFrame = 0; _dragMade = 0; _dragErr = 0; _dragLastErr = ""; _dragFinish = false; _dragStartAt = Now; _dragEndAt = 0;
                if (!_dragReg) { _dragReg = true; Driver.On(Slot.AfterInput, 90, "TestApiUnits.Drag", DragTick); }
                _dragOn = true;
                return Ok(new JObject { ["type"] = type, ["frames"] = _dragFrames });
            }
            if (sub == "stop") { if (_dragOn) _dragFinish = true; return Ok(new JObject { ["on"] = _dragOn }); }
            return Ok(new JObject { ["on"] = _dragOn, ["frame"] = _dragFrame, ["made"] = _dragMade, ["errors"] = _dragErr, ["lastErr"] = _dragLastErr, ["secs"] = R((_dragEndAt > 0 ? _dragEndAt : Now) - _dragStartAt) });
        }

        private static void DragTick(World w)
        {
            if (!_dragOn || w == null || w.Pointer != Runner.GameWorld) return;
            var em = w.EntityManager;
            bool last = _dragFinish || _dragFrame >= _dragFrames + 600;
            float k = math.min(1f, _dragFrame / (float)_dragFrames);
            float ang = ((float)System.Math.PI) * k, rad = math.max(4f, math.distance(_dragFrom, _dragTo) * 0.25f);
            // 0.4.1 z14 (Review ANALYSE-gast-befehle): the game's direction is normalize(ground - boundGround), length 1
            // (PlayerInputSystem.OnUpdate). Before z14 the bot wrote a world point here (units15 queues: (10.8,-20.5),
            // length 23). Preview: the sweep point around _dragTo seen from _dragFrom; final: straight from -> to.
            float2 sweep = _dragTo + new float2(math.cos(ang), math.sin(ang)) * rad;
            float2 dir = math.normalizesafe((last ? _dragTo : sweep) - _dragFrom);
            try
            {
                // 6.7 IL: UnitCommandSystem.ProcessFormationCommand reads CommandParameterData of the command entity
                // unconditionally (lookup throws without it -> no formation view); a player's command carries it (param 0).
                var tiPar = Ecs.Ti("Components.Commands.CommandParameterData");
                var types = new List<TypeIndex> { Ecs.Ti("Components.Commands.CommandDataTag"), Ecs.Ti(_dragType), T("CommandGroundPositionData"), tiPar };
                TypeIndex tiDir = default; bool hasDir = !_dragNoDir && math.lengthsq(dir) > 1e-6f && TryT("CommandGroundDirectionData", out tiDir);
                if (hasDir) types.Add(tiDir);
                if (!last && !_dragNoView) types.Add(T("CommandViewUpdateTag"));
                var e = Ecs.Create(em, types.Select(t => Ecs.RW(t)).ToArray());
                float2 from = _dragFrom; Ecs.SetRaw(em, e, T("CommandGroundPositionData"), &from, 8);
                int par = _dragParam; Ecs.SetRaw(em, e, tiPar, &par, 4);
                if (hasDir)
                {
                    int sz = Ecs.Size(tiDir);
                    if (sz == 8) { float2 v = dir; Ecs.SetRaw(em, e, tiDir, &v, 8); }
                    else if (sz == 12) { float3 v = new float3(dir.x, 0, dir.y); Ecs.SetRaw(em, e, tiDir, &v, 12); }
                    else if (sz == 16) { float4 v = new float4(dir.x, 0, dir.y, 0); Ecs.SetRaw(em, e, tiDir, &v, 16); }
                }
                _dragMade++;
                if (_dragMade == 1 || last) Plugin.Write($"test api: udrag {(last ? "final" : "first")} {Commands.ShortName(_dragType)} from {_dragFrom} dir {dir} as {W(e)} (frame {_dragFrame})");
            }
            catch (Exception ex) { _dragErr++; _dragLastErr = ex.GetType().Name + ": " + ex.Message; if (_dragErr > 5) last = true; }
            _dragFrame++;
            if (last) { _dragOn = false; _dragEndAt = Now; }
        }

        // ------------------------------------------------------------------ #52 probe: host UnitCommandSystem
        /// <summary>"ucs [on [reset]]" (0.4.1 #52): patches UnitCommandSystem.OnUpdateSimulation with a recording
        /// prefix (test runs only) and counts, per run with a move command present: with the view tag, with a selection,
        /// and whether the host applied a guest command in the same frame before the system ran.</summary>
        private static bool _ucsPatched; private static string _ucsErr;
        internal static int UcsRuns, UcsMove, UcsView, UcsSel, UcsNoSel, UcsSame, UcsEarlier, UcsBorrowed;
        internal static string UcsLast = "";
        private static Ecs.Query _ucsMoveQ, _ucsViewQ;

        private static string Ucs(string[] a)
        {
            if (a.Length > 1 && a[1] == "on")
            {
                if (!_ucsPatched && _ucsErr == null)
                {
                    try
                    {
                        var m = AccessTools.Method(typeof(Il2CppSystems.FightSystems.UnitCommandSystem), "OnUpdateSimulation");
                        if (m == null) _ucsErr = "no OnUpdateSimulation";
                        else
                        {
                            new Harmony(Plugin.Guid + ".ucstest").Patch(m, prefix: new HarmonyMethod(AccessTools.Method(typeof(UcsRec), nameof(UcsRec.Prefix))));
                            _ucsPatched = true;
                            Plugin.Write("test: UnitCommandSystem recorder patched (test runs only)");
                        }
                    }
                    catch (Exception ex) { _ucsErr = ex.GetBaseException().Message; }
                }
                if (a.Length > 2 && a[2] == "reset") { UcsRuns = UcsMove = UcsView = UcsSel = UcsNoSel = UcsSame = UcsEarlier = UcsBorrowed = 0; UcsLast = ""; }
            }
            return Ok(new JObject { ["patched"] = _ucsPatched, ["err"] = _ucsErr, ["runs"] = UcsRuns, ["move"] = UcsMove, ["view"] = UcsView, ["sel"] = UcsSel, ["nosel"] = UcsNoSel, ["appliedSameFrame"] = UcsSame, ["appliedEarlier"] = UcsEarlier, ["borrowed"] = UcsBorrowed, ["last"] = UcsLast, ["frame"] = UnityEngine.Time.frameCount, ["appliedFrame"] = Replay.AppliedFrame, ["kept"] = Replay.UcsKept, ["dragSkipped"] = Replay.DragSkipped });
        }

        /// <summary>Not a [HarmonyPatch]: applied only by "ucs on". Records, never changes.</summary>
        internal static class UcsRec
        {
            internal static void Prefix(Il2CppSystems.FightSystems.UnitCommandSystem __instance)
            {
                try
                {
                    var em = __instance.EntityManager;
                    UcsRuns++;
                    _ucsMoveQ ??= new Ecs.Query(Ecs.RO(Ecs.Ti("Components.Commands.UnitCommands.UnitMoveCommand")));
                    _ucsViewQ ??= new Ecs.Query(Ecs.RO(Ecs.Ti("Components.Commands.UnitCommands.UnitMoveCommand")), Ecs.RO(Ecs.Ti("Components.Commands.CommandViewUpdateTag")));
                    if (!_ucsMoveQ.Any(em)) return;
                    UcsMove++;
                    bool view = _ucsViewQ.Any(em);
                    if (view) UcsView++;
                    int sel = Commands.Selected.Count(em);
                    if (sel > 0) UcsSel++; else UcsNoSel++;
                    int f = UnityEngine.Time.frameCount;
                    if (Replay.AppliedFrame == f) UcsSame++; else UcsEarlier++;
                    if (Replay.SavedSelection != null) UcsBorrowed++;
                    UcsLast = $"frame {f} applied {Replay.AppliedFrame} view {view} sel {sel} borrowed {Replay.SavedSelection != null}";
                }
                catch (Exception) { }
            }
        }

        /// <summary>"ufv": visible formation views (FormationViewPriority with scale > 0), their centre, and the guest
        /// mirror's counters.</summary>
        /// <summary>"ufv raw" (0.4.1 #52): per view LocalTransform scale and position, PostTransformMatrix diagonal and the
        /// LocalToWorld x/z scale and position, histogrammed, so it shows how 6.7 hides the pool (all Scale 1 in units6).</summary>
        private static string FvRaw(EntityManager em)
        {
            var hist = new SortedDictionary<string, int>(); var ex = new JArray(); int n = 0;
            foreach (var e in new Ecs.Query(Ecs.RO<Components.FormationViewPriority>(), Ecs.RO<LocalTransform>()).Entities(em))
            {
                n++;
                var lt = Ecs.Get<LocalTransform>(em, e);
                string ptm = "-";
                if (Ecs.Has<PostTransformMatrix>(em, e)) { var m = Ecs.Get<PostTransformMatrix>(em, e).Value; ptm = $"{R(m.c0.x)},{R(m.c1.y)},{R(m.c2.z)}"; }
                string l2w = "-";
                if (Ecs.Has<LocalToWorld>(em, e)) { var w = Ecs.Get<LocalToWorld>(em, e).Value; l2w = $"{R(math.length(w.c0.xyz))},{R(math.length(w.c2.xyz))} at {R(w.c3.x)},{R(w.c3.z)}"; }
                // 0.4.1 units7: also whether the game moved the view or filled its parameters (the 6.7 job writes LocalTransform)
                bool moved = math.lengthsq(lt.Position.xz) > 1e-4f;
                var vp = Ecs.Get<Components.FormationViewParameters>(em, e).Value;
                bool vpSet = math.lengthsq(vp) > 1e-8f;
                string k = $"lt {R(lt.Scale)} ptm {ptm} {(moved ? "moved" : "pos0")} {(vpSet ? "vp" : "vp0")}";
                hist[k] = hist.TryGetValue(k, out var c) ? c + 1 : 1;
                if (ex.Count < 4 || ((moved || vpSet || (ptm != "0,0,0" && ptm != "-")) && ex.Count < 8))
                    ex.Add($"{W(e)} lt {R(lt.Scale)} pos {R(lt.Position.x)},{R(lt.Position.z)} ptm {ptm} l2w {l2w} vp {R(vp.x)},{R(vp.y)},{R(vp.z)},{R(vp.w)} alpha {R(Ecs.Get<Components.FormationViewAlphaMul>(em, e).Value)}");
            }
            var h = new JObject(); foreach (var kv in hist) h[kv.Key] = kv.Value;
            return Ok(new JObject { ["all"] = n, ["hist"] = h, ["ex"] = ex });
        }

        private static string Fv(EntityManager em)
        {
            int n = 0, all = 0, unused = 0, near0 = 0; float2 sum = 0;
            foreach (var e in new Ecs.Query(Ecs.RO<Components.FormationViewPriority>(), Ecs.RO<LocalTransform>()).Entities(em))
            {
                all++;
                var lt = Ecs.Get<LocalTransform>(em, e);
                if (!(lt.Scale > 1e-4f)) continue;
                // 0.4.1 fvp2: 6.7 hides the pool with PostTransformMatrix 0 (LocalTransform.Scale stays 1)
                if (Ecs.Has<PostTransformMatrix>(em, e) && !(math.abs(Ecs.Get<PostTransformMatrix>(em, e).Value.c0.x) > 1e-4f)) continue;
                // 6.7 InitializeFormationViewJob: a fresh pool view keeps the prefab's PTM (identity) with colour 0 until the
                // cursor job first runs; colour 0 draws nothing, so it is not counted as visible
                if (Ecs.Has<Components.FormationViewMainColor>(em, e) && Ecs.Get<Components.FormationViewMainColor>(em, e).Value is var mc0 && mc0.x == 0 && mc0.y == 0 && mc0.z == 0 && mc0.w == 0) { unused++; continue; }
                n++; sum += lt.Position.xz;
                if (math.length(lt.Position.xz) < 3f) near0++;
            }
            int pool = -1, upd = -1;
            try { pool = (FmPool?.GetValue(null) as System.Collections.ICollection)?.Count ?? -1; } catch (Exception) { }
            try { upd = FmDragUpdates != null ? (int)FmDragUpdates.GetValue(null) : -1; } catch (Exception) { }
            string lastFv = null; try { lastFv = FmLastFv?.GetValue(null) as string; } catch (Exception) { }
            return Ok(new JObject { ["visible"] = n, ["all"] = all, ["unused"] = unused, ["near0"] = near0, ["cx"] = n > 0 ? R(sum.x / n) : 0, ["cz"] = n > 0 ? R(sum.y / n) : 0, ["pool"] = pool, ["dragUpdates"] = upd, ["lastFvLen"] = lastFv?.Length ?? 0, ["fvfast"] = Features.On("fvfast") });
        }

        // ------------------------------------------------------------------ #71 health bars

        /// <summary>"uhp [id...]": living units with a health bar: how many are hurt (Damaged tag), how many bars show a
        /// fill below 99 %, how many bars are shown; with ids: per unit hp, damaged, bar fill, bar shown.</summary>
        private static string Hp(EntityManager em, string[] a)
        {
            TryT("Damaged", out var tiDmg);
            var q = new Ecs.Query(Ecs.RO<Health>(), Ecs.RO<Components.HealthBarReference>());
            int alive = 0, damaged = 0, low = 0, shown = 0, lowDamaged = 0;
            var per = new JArray();
            var want = new HashSet<string>(a.Skip(1));
            foreach (var e in q.Entities(em))
            {
                var h = Ecs.Get<Health>(em, e);
                if (!(h.currentHealth > 0)) continue;
                alive++;
                bool dmg = tiDmg.Value != 0 && Ecs.Has(em, e, tiDmg);
                var bar = Ecs.Get<Components.HealthBarReference>(em, e).Bar;
                float fill = float.NaN, show = float.NaN;
                if (bar != Entity.Null && Ecs.Exists(em, bar))
                {
                    fill = Num(Member(Boxed(em, bar, "BarFillPercent"), "Value"));
                    show = Num(Member(Boxed(em, bar, "BarShowState"), "Value"));
                }
                if (dmg) damaged++;
                if (fill < 0.99f) { low++; if (dmg) lowDamaged++; }
                if (show > 0) shown++;
                if (want.Contains(W(e)))
                    per.Add(new JObject { ["id"] = W(e), ["hp"] = R(h.currentHealth), ["dmg"] = dmg, ["fill"] = float.IsNaN(fill) ? (JToken)"-" : R(fill), ["show"] = float.IsNaN(show) ? (JToken)"-" : R(show) });
            }
            return Ok(new JObject { ["alive"] = alive, ["damaged"] = damaged, ["low"] = low, ["shown"] = shown, ["lowDamaged"] = lowDamaged, ["units"] = per });
        }

        // ------------------------------------------------------------------ #77 rally flag (host does not flash it)

        private static bool _flagReg, _flagOn;
        private static int _flagFrames, _flagHoldFrames;
        private static readonly Dictionary<string, (int min, int max, int first)> _flagStats = new();
        private static string[] _flagTypes = { "UnitTrainerFlag" }; // the flag part of a trainer's LinkedEntityGroup (BuildingState.MoveFlag)

        /// <summary>"uflag start [Type...] | stop | state": per frame (end of simulation) the number of entities with each
        /// trainer flag type, and how many of them carry DisableRendering, as min/max over the window; plus the frames in
        /// which the host held a guest command (Replay.Holding). A flag that flashes up changes a count in the window.</summary>
        private static string Flag(EntityManager em, string[] a)
        {
            string sub = a.Length > 1 ? a[1] : "state";
            if (sub == "start")
            {
                if (a.Length > 2) _flagTypes = a.Skip(2).ToArray();
                _flagStats.Clear(); _flagFrames = 0; _flagHoldFrames = 0; _flagOn = true;
                if (!_flagReg) { _flagReg = true; Driver.On(Slot.SimLast, 955, "TestApiUnits.Flag", FlagTick); }
                return Ok(new JObject { ["types"] = string.Join(" ", _flagTypes) });
            }
            if (sub == "stop") _flagOn = false;
            var o = new JObject { ["on"] = _flagOn, ["frames"] = _flagFrames, ["holdFrames"] = _flagHoldFrames };
            var s = new JObject();
            foreach (var kv in _flagStats) s[kv.Key] = new JArray(kv.Value.first, kv.Value.min, kv.Value.max);
            o["stats"] = s;
            if (sub == "now" || sub == "state") o["now"] = FlagCounts(em, null);
            return Ok(o);
        }

        private static JObject FlagCounts(EntityManager em, Dictionary<string, int> into)
        {
            var o = new JObject();
            try
            {
                TryT("Unity.Rendering.DisableRendering", out var tiOff);
                foreach (var n in _flagTypes)
                {
                    if (!TryT(n, out var ti)) { o[n] = "none"; continue; }
                    var ents = new Ecs.Query(Ecs.RO(ti)).Entities(em);
                    int off = tiOff.Value == 0 ? 0 : ents.Count(e => Ecs.Has(em, e, tiOff));
                    // drawn: no DisableRendering and a real size (hidden by scale, by a zero PostTransformMatrix (6.7) or by rendering all count as not drawn)
                    // 6.7 IL (UnitTrainerFlagSystem.HideUnselectedTrainerFlagsJob): a hidden flag gets UnitTrainerFlagHidden and
                    // is moved 999 down (LocalTransform position + (0,-999,0)), scale unchanged
                    TryT("UnitTrainerFlagHidden", out var tiHid);
                    int vis = ents.Count(e => (tiOff.Value == 0 || !Ecs.Has(em, e, tiOff)) && (tiHid.Value == 0 || !Ecs.Has(em, e, tiHid))
                        && (!Ecs.TryGet<LocalTransform>(em, e, out var lt) || (lt.Scale > 1e-3f && lt.Position.y > -500f))
                        && (!Ecs.Has<PostTransformMatrix>(em, e) || math.abs(Ecs.Get<PostTransformMatrix>(em, e).Value.c0.x) > 1e-4f));
                    if (tiHid.Value != 0) { int hid = ents.Count(e => Ecs.Has(em, e, tiHid)); o[n + ".hidden"] = hid; if (into != null) into[n + ".hidden"] = hid; }
                    o[n] = ents.Length; o[n + ".off"] = off; o[n + ".vis"] = vis;
                    if (into != null) { into[n] = ents.Length; into[n + ".off"] = off; into[n + ".vis"] = vis; }
                }
            }
            catch (Exception ex) { o["error"] = ex.GetType().Name; }
            return o;
        }

        private static readonly Dictionary<string, int> _flagNow = new();
        private static void FlagTick(World w)
        {
            if (w == null || w.Pointer != Runner.GameWorld) return;
            if (!_flagOn) return;
            _flagFrames++;
            if (Replay.Holding) _flagHoldFrames++;
            _flagNow.Clear();
            FlagCounts(w.EntityManager, _flagNow);
            foreach (var kv in _flagNow)
                _flagStats[kv.Key] = _flagStats.TryGetValue(kv.Key, out var s)
                    ? (Math.Min(s.min, kv.Value), Math.Max(s.max, kv.Value), s.first)
                    : (kv.Value, kv.Value, kv.Value);
            if (_flagFrames > 20000) _flagOn = false;
        }

        // ------------------------------------------------------------------ #84 effects

        /// <summary>"ufx": entities whose ObjectId is one of the mirrored effect ids (per id), the mirror's sent/shown
        /// tables, pickable resources and flying trees.</summary>
        private static string Fx(EntityManager em)
        {
            HashSet<int> ids = null;
            try { ids = VxIds?.GetValue(null) as HashSet<int>; } catch (Exception) { }
            // 0.4.1 units6: only the host fills VfxMirror._ids, so the guest counted 0 effects. Read the same ids from the
            // game settings here and put the mirror's field back as it was (no side effect on the guest).
            if (ids == null || ids.Count == 0)
                try
                {
                    var prev = VxIds?.GetValue(null);
                    ids = new HashSet<int>((AccessTools.Method(typeof(VfxMirror), "Ids")?.Invoke(null, null) as HashSet<int>) ?? new HashSet<int>());
                    VxIds?.SetValue(null, prev);
                }
                catch (Exception) { }
            var per = new Dictionary<int, int>();
            if (ids != null && ids.Count > 0)
                foreach (var e in new Ecs.Query(Ecs.RO<ObjectId>()).Entities(em))
                {
                    int o = Obj(em, e);
                    if (ids.Contains(o)) per[o] = per.TryGetValue(o, out var c) ? c + 1 : 1;
                }
            int Cnt(FieldInfo f) { try { return (f?.GetValue(null) as System.Collections.ICollection)?.Count ?? -1; } catch (Exception) { return -1; } }
            int pick = -1, fly = -1;
            try { if (TryT("PickableResource", out var tp)) pick = new Ecs.Query(Ecs.RO(tp)).Count(em); } catch (Exception) { }
            try { if (TryT("Exploded", out var tx) && TryT("Tree", out var tt)) fly = new Ecs.Query(Ecs.RO(tx), Ecs.RO(tt)).Count(em); } catch (Exception) { }
            return Ok(new JObject
            {
                ["ids"] = ids?.Count ?? -1, ["effects"] = per.Values.Sum(), ["per"] = string.Join(" ", per.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}")),
                ["sent"] = Cnt(VxSent), ["shown"] = Cnt(VxShown), ["flySent"] = Cnt(VxFlySent), ["flying"] = Cnt(VxFlying),
                ["pickables"] = pick, ["exploded"] = fly
            });
        }

        // ------------------------------------------------------------------ #85 graves

        /// <summary>"utomb [max]": TombstoneTracker entities with position and data.</summary>
        private static string Tomb(EntityManager em, string[] a)
        {
            int max = a.Length > 1 ? int.Parse(a[1]) : 20;
            var list = new JArray(); int n = 0;
            foreach (var name in new[] { "TombstoneTracker", "Tombstones" })
            {
                if (!TryT(name, out var ti)) continue;
                foreach (var e in new Ecs.Query(Ecs.RO(ti)).Entities(em))
                {
                    n++;
                    if (list.Count >= max) continue;
                    Pos(em, e, out var p);
                    list.Add(new JObject { ["t"] = name, ["id"] = W(e), ["obj"] = Obj(em, e), ["x"] = R(p.x), ["z"] = R(p.z), ["d"] = Dump(em, e, ti) });
                }
            }
            return Ok(new JObject { ["count"] = n, ["list"] = list });
        }

        /// <summary>"unear x z r [units]": ObjectId histogram of entities with a position within r (units excluded
        /// unless "units"); graves and their visuals show up here as new ids.</summary>
        private static string Near(EntityManager em, string[] a)
        {
            if (a.Length < 4) return Err("unear x z r [units]");
            var c = new float2(F(a[1]), F(a[2])); float r = F(a[3]);
            bool units = a.Contains("units");
            TryT("UnitBase", out var tiU);
            var hist = new SortedDictionary<int, int>(); int n = 0;
            foreach (var e in new Ecs.Query(Ecs.RO<ObjectId>(), Ecs.RO<LocalTransform>()).Entities(em))
            {
                var p = Ecs.Get<LocalTransform>(em, e).Position;
                if (math.distance(p.xz, c) > r) continue;
                if (!units && tiU.Value != 0 && Ecs.Has(em, e, tiU)) continue;
                int o = Obj(em, e);
                hist[o] = hist.TryGetValue(o, out var k) ? k + 1 : 1; n++;
            }
            var h = new JObject(); foreach (var kv in hist) h[kv.Key.ToString(IC)] = kv.Value;
            return Ok(new JObject { ["count"] = n, ["hist"] = h });
        }

        // ------------------------------------------------------------------ #83 guest ray

        private static string Ray(EntityManager em)
        {
            var o = new JObject { ["active"] = GuestRay.Active, ["myRay"] = SpellSync.MyRay, ["myFixed"] = SpellSync.MyRayFixed, ["role"] = Plugin.Role.ToString() };
            try { o["fixed"] = GrFixed != null && (bool)GrFixed.GetValue(null); } catch (Exception) { }
            try
            {
                var e = GrRay != null ? (Entity)GrRay.GetValue(null) : Entity.Null;
                if (e != Entity.Null && Ecs.Exists(em, e) && Pos(em, e, out var p)) { o["x"] = R(p.x); o["z"] = R(p.z); }
                o["ray"] = e == Entity.Null ? "null" : W(e);
            }
            catch (Exception ex) { o["rayErr"] = ex.GetType().Name; }
            var pg = PartnerView.PartnerGround;
            if (pg.HasValue) { o["pgx"] = R(pg.Value.x); o["pgz"] = R(pg.Value.y); }
            var g = GroundOverridePatch.RealGround; o["gx"] = R(g.x); o["gz"] = R(g.y);
            if (_mouse.HasValue) { o["mx"] = R(_mouse.Value.x); o["mz"] = R(_mouse.Value.y); }
            return Ok(o);
        }

        private static bool _mouseReg;
        private static float2? _mouse;

        /// <summary>"umouse x z | off": a virtual mouse on the ground. Each frame after the input handler the player's own
        /// mouse ground point (GroundOverridePatch.RealGround, what the partner view sends) is set to (x,z). Test copies
        /// only: TestApi "vin mouse" does not reach the game's ground point; see the proposed diff in the report.</summary>
        private static string Mouse(string[] a)
        {
            if (a.Length > 1 && a[1] == "off") { _mouse = null; return Ok(new JObject { ["mouse"] = "off" }); }
            if (a.Length < 3) return Err("umouse x z | off");
            _mouse = new float2(F(a[1]), F(a[2]));
            if (!_mouseReg) { _mouseReg = true; Driver.On(Slot.AfterInput, 95, "TestApiUnits.Mouse", w => { if (_mouse.HasValue && w != null && w.Pointer == Runner.GameWorld) GroundOverridePatch.RealGround = _mouse.Value; }); }
            return Ok(new JObject { ["x"] = R(_mouse.Value.x), ["z"] = R(_mouse.Value.y) });
        }

        // ------------------------------------------------------------------ #87 towers, #105 fog

        private static string Tower(EntityManager em)
        {
            int n = -1;
            var ids = new JArray();
            if (TryT("UnitOnTower", out var ti))
            {
                var ents = new Ecs.Query(Ecs.RO(ti)).Entities(em);
                n = ents.Length;
                foreach (var e in ents.Take(40)) ids.Add(W(e));
            }
            return Ok(new JObject { ["onTower"] = n, ["ids"] = ids });
        }

        /// <summary>"ufog [id...]": HideUnitInFog per entity (1 = hidden), or without ids: counts over all enemies.</summary>
        private static string Fog(EntityManager em, string[] a)
        {
            if (a.Length > 1)
            {
                var list = new JArray();
                for (int i = 1; i < a.Length; i++)
                {
                    var e = Ent(a[i]);
                    if (!Ecs.Exists(em, e) || !Ecs.Has<HideUnitInFog>(em, e)) { list.Add(new JObject { ["id"] = a[i], ["v"] = "-" }); continue; }
                    Pos(em, e, out var p);
                    list.Add(new JObject { ["id"] = a[i], ["v"] = R(Ecs.Get<HideUnitInFog>(em, e).Value), ["x"] = R(p.x), ["z"] = R(p.z) });
                }
                return Ok(new JObject { ["list"] = list });
            }
            int hidden = 0, visible = 0;
            var tiE = T("Enemy");
            foreach (var e in new Ecs.Query(Ecs.RO<HideUnitInFog>(), Ecs.RO(tiE)).Entities(em))
                if (Ecs.Get<HideUnitInFog>(em, e).Value > 0.5f) hidden++; else visible++;
            return Ok(new JObject { ["hidden"] = hidden, ["visible"] = visible });
        }

        private static string DumpCmd(EntityManager em, string[] a)
        {
            if (a.Length < 3) return Err("udump id Type");
            var e = Ent(a[1]);
            if (!Ecs.Exists(em, e)) return Err("no entity");
            if (!TryT(a[2], out var ti)) return Err("no ECS type " + a[2]);
            Pos(em, e, out var p);
            return Ok(new JObject { ["type"] = Ecs.Name(ti), ["d"] = Dump(em, e, ti), ["obj"] = Obj(em, e), ["x"] = R(p.x), ["z"] = R(p.z) });
        }

        // ------------------------------------------------------------------ passive counters (ship in the DLL: count only)

        internal static int Price, Message;
        internal static string LastWarn = "";
        internal static float LastWarnAt = -1;

        // 0.4.1: PriceWarnCount/WarnMessageCount (patches on ShowPriceWarnings/ShowWarningMessage) removed, see TestApi.ScreenScan.
    }
}
