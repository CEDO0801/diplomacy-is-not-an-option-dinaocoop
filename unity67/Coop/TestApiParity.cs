/*
 * Registration (port owner, append before the semicolon in each expression):
 * Coop/TestApiExt.cs:16  Handle  ?? TestApiParity.Handle(w, em, a)
 * Coop/TestApiExt.cs:19  Menu    ?? TestApiParity.Menu(a)
 * No startup hook. Both entry points require DINAO_COOP_TESTMODE=1.
 * Bot controls the two processes. Values here are observations, never verdicts.
 */
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Components.RawComponents;
using Components.SingletonComponents;
using DinaoCoop.Json;
using Unity.Entities;
using Unity.Transforms;
using GameState = Il2CppSystems.GameStateSystems.GameState;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;
using Time = UnityEngine.Time;

namespace DinaoCoop
{
    internal static class TestApiParity
    {
        internal static string Handle(World w, EntityManager em, string[] a)
            => Plugin.TestMode ? Dispatch(w, em, a) : null;

        internal static string Menu(string[] a)
            => Plugin.TestMode ? Dispatch(null, default(EntityManager), a) : null;

        private static string Dispatch(World w, EntityManager em, string[] a)
        {
            if (a.Length == 0 || !a[0].StartsWith("p", StringComparison.Ordinal)) return null;
            string op = a.Length > 1 ? a[1] : "state";
            try
            {
                JObject o;
                switch (a[0])
                {
                    case "pmenu": o = MenuState(); break;
                    case "pfriends": o = Friends(); break;
                    case "pedit": o = Edit(); break;
                    case "psteam": o = Steam(op, a); break;
                    case "pskip": o = Skip(); break;
                    default:
                        if (w == null) return null;
                        switch (a[0])
                        {
                            case "pbuild": o = Build(w, em, op); break;
                            case "pqueue": o = QueueState(em); break;
                            case "pformation": o = Formation(w, em); break;
                            case "pcast": o = Cast(em, op); break;
                            case "pmarks": o = Marks(a, op); break;
                            case "prwin": o = Window(em, a, op); break;
                            case "psave": o = Saves(w, em); break;
                            case "pend": o = End(em); break;
                            case "plife": o = Life(em); break;
                            case "preplace": o = Replacement(em, a); break;
                            default: return null;
                        }
                        break;
                }
                o["ok"] = true;
                o["frame"] = Time.frameCount;
                o["now"] = Time.realtimeSinceStartup;
                o["role"] = Plugin.Role.ToString();
                return o.ToString(Formatting.None);
            }
            catch (Exception ex) { return TestApiExt.Err(a[0] + ": " + (ex.InnerException ?? ex).Message); }
        }

        // Reflection below is for managed mod state only. Missing observations must fail visibly.
        private const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private static FieldInfo Field(Type t, string name) =>
            t.GetField(name, Fields) ?? throw new MissingFieldException(t.FullName, name);
        private static T Read<T>(Type t, string name, object instance = null) => (T)Field(t, name).GetValue(instance);
        private static void Require(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
        private static void LocalPair()
        {
            Require(Plugin.Net?.GetType() == typeof(Transport) && Plugin.Net.Connected &&
                    (Plugin.Role == Role.Host || Plugin.Role == Role.Guest), "connected TCP test pair required");
        }

        // Runner.Add<T> captures the CoopSystem in the registered Driver delegate.
        // Look up that instance instead of constructing a second, empty system.
        private static T SystemInstance<T>(Slot slot) where T : CoopSystem
        {
            var slots = Read<Array>(typeof(Driver), "_slots");
            foreach (var h in (IEnumerable)slots.GetValue((int)slot))
            {
                if (Read<string>(h.GetType(), "Name", h) != typeof(T).Name) continue;
                var target = Read<Action<World>>(h.GetType(), "Fn", h).Target;
                if (target == null) continue;
                foreach (var f in target.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    if (f.GetValue(target) is T system) return system;
            }
            throw new InvalidOperationException("no registered " + typeof(T).Name);
        }

        // Ecs.Query refreshes its native query when the world's data access changes.
        private static class All<T>
        {
            private static Ecs.Query _q;
            internal static Entity[] In(EntityManager em) =>
                (_q ??= new Ecs.Query(Ecs.RO(Ecs.TiOf<T>()))).Entities(em);
        }

        private static JObject Pose(EntityManager em, Entity e)
        {
            if (!Ecs.TryGet<LocalTransform>(em, e, out var lt)) return null;
            var p = lt.Position;
            var o = new JObject { ["x"] = Math.Round(p.x, 3), ["z"] = Math.Round(p.z, 3) };
            if (Ecs.TryGet<Orientation>(em, e, out var orientation)) o["angle"] = orientation.value.ToString();
            if (Ecs.TryGet<ObjectId>(em, e, out var id)) o["obj"] = id.value;
            return o;
        }

        private static JObject Build(World w, EntityManager em, string op)
        {
            var cursor = BuildState.CurrentEntity(w);
            var farm = BuildState.FarmEntity(w);
            var o = new JObject { ["obj"] = BuildState.CurrentObject(w), ["cursor"] = Pose(em, cursor),
                ["preview"] = All<CurrentBuildingForConstruction>.In(em).Length, ["replaying"] = HostWall.Replaying };
            if (op == "wall")
            {
                var pts = Plugin.Role == Role.Guest
                    ? Read<List<Unity.Mathematics.float2>>(typeof(GuestCaptureSystem), "_wallPoints",
                        SystemInstance<GuestCaptureSystem>(Slot.AfterInput)) : HostWall.Points;
                var points = new JArray();
                foreach (var p in pts) points.Add(new JArray(p.x, p.y));
                o["points"] = points;
                o["corners"] = pts.Count;
                o["dropLine"] = GuestInitCommandSystem.DropLine;
                if (Plugin.Role == Role.Host) o["pieces"] = new JArray(All<SectionBuildingM>.In(em)
                    .Where(e => !Ecs.Has<CurrentBuildingForConstruction>(em, e)).Select(Commands.OutId));
            }
            if (op == "farm" || op == "rotate")
            {
                if (op == "rotate") o["blocked"] = "no verified Q/E input path into the game's action map";
                o["farms"] = new JArray(All<FarmM>.In(em)
                    .Where(e => !Ecs.Has<CurrentBuildingForConstruction>(em, e)).Select(Commands.OutId));
                if (Ecs.Exists(em, farm) && Ecs.Has<FarmM>(em, farm))
                {
                    var fields = new JArray();
                    if (Ecs.Has<Components.FarmFieldElement>(em, farm))
                        foreach (var f in Ecs.Buf<Components.FarmFieldElement>(em, farm)) fields.Add(Pose(em, f.farmField));
                    o["farm"] = new JObject { ["anchor"] = Pose(em, farm), ["fields"] = fields,
                        ["placingFields"] = Ecs.Exists(em, cursor) && Commands.ToWire(cursor) != Commands.ToWire(farm) };
                }
            }
            return o;
        }

        private static JObject QueueState(EntityManager em)
        {
            var q = All<ConstructionQueueBuffer>.In(em);
            Require(q.Length <= 1, "multiple construction queues");
            var ids = new JArray();
            var local = new JArray();
            if (q.Length == 1)
                foreach (var item in Ecs.Buf<ConstructionQueueBuffer>(em, q[0]))
                {
                    local.Add(Commands.ToWire(item.constructionEntity));
                    ids.Add(Commands.OutId(item.constructionEntity));
                }
            return new JObject { ["queues"] = q.Length, ["ids"] = ids, ["local"] = local };
        }

        private static JObject Formation(World w, EntityManager em)
        {
            // FormationEnvironmentSingleton is a non-blittable wrapper in the interop.
            var o = new JObject { ["selected"] = new JArray(Commands.Selected.Entities(em).Select(Commands.OutId)),
                ["environments"] = All<Components.SharedContainerSingletons.FormationEnvironmentSingleton>.In(em).Length,
                ["order"] = All<Components.Commands.ApplyFormationOrderCommand>.In(em).Length,
                ["preset"] = All<Components.Commands.ApplyFormationPresetCommand>.In(em).Length,
                ["density"] = All<Components.Commands.UpdateFormationDensityCommand>.In(em).Length,
                ["factor"] = All<Components.Commands.UpdateFormationFactorCommand>.In(em).Length,
                ["blocked"] = "UI choice and last input settings do not prove applied order, factor and density" };
            var view = UI.New.UIViewManager._instance;
            if (view != null && view.formationOrderPanel != null)
                o["panelPreset"] = view.formationOrderPanel._currentPreset;
            var sys = w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.FightSystems.UnitCommandSystem>())
                ?.TryCast<Il2CppSystems.FightSystems.UnitCommandSystem>();
            var utility = sys?._formationUtility;
            if (utility != null)
            {
                var input = utility.CurrentSettings;
                o["densityChangeStep"] = input.densityChangeStep;
                o["updateDensity"] = input.updateFormationDensity;
                o["updateFactor"] = input.updateFormationFactor;
                o["factorDirection"] = (int)input.formationFactorDirection;
            }
            return o;
        }

        private static JObject Cast(EntityManager em, string op)
        {
            var o = new JObject { ["active"] = (int)GameState.CommonState.activeSpellType };
            if (op == "rays")
            {
                var rays = All<DeathRay>.In(em);
                var traces = All<DeathRayTrace>.In(em).Where(e => !Ecs.Has<DelayedDestroy>(em, e)).ToArray();
                o["rays"] = rays.Length;
                o["guestRay"] = GuestRay.Active;
                o["guestTimer"] = Read<float>(typeof(GuestRay), "_toEffect");
                var gt = Read<Entity>(typeof(GuestRay), "_trace");
                o["guestTrace"] = Ecs.Exists(em, gt) ? Commands.ToWire(gt) : "null";
                o["hostTraces"] = new JArray(traces.Where(e => !GuestRay.IsMine(e)).Select(Commands.ToWire));
                if (rays.Length == 1) o["hostTimer"] = Ecs.Get<DeathRay>(em, rays[0]).timeToEffect;
                return o;
            }
            var souls = All<CurrentSouls>.In(em);
            if (souls.Length == 1) o["souls"] = Ecs.Get<CurrentSouls>(em, souls[0]).CurrentAmount();
            if (op == "cost")
            {
                o["free"] = (bool)typeof(GuestCast).GetMethod("Free", Fields).Invoke(null, null);
                o["blocked"] = "no isolated paid/free sandbox pair or debit event";
            }
            // Final target is instantiated after the host accepts and pays for a heal.
            // Compare the host entity to the actual spawned guest copy, never to the aim cursor.
            int target = GameState.Settings.globalSettings.data.healSpellData.healFinalTarget.value;
            var hits = new JArray();
            void Hit(Entity e, string id)
            {
                if (target <= 0 || !Ecs.TryGet<ObjectId>(em, e, out var obj) || obj.value != target) return;
                var p = Pose(em, e);
                if (p != null) { p["id"] = id; hits.Add(p); }
            }
            if (Plugin.Role == Role.Host)
                foreach (var e in Read<Dictionary<Entity, Unity.Mathematics.float3>>(typeof(VfxMirror), "_sent").Keys)
                    Hit(e, Commands.ToWire(e));
            else
                foreach (DictionaryEntry kv in Read<IDictionary>(typeof(VfxMirror), "_shown"))
                    Hit(Read<Entity>(kv.Value.GetType(), "E", kv.Value), (string)kv.Key);
            o["target"] = target;
            o["hits"] = hits;
            return o;
        }

        private static int[] _restoreMarks;
        private static JObject Marks(string[] a, string op)
        {
            var t = typeof(ResearchMark);
            var seq = Field(t, "_seq");
            var resend = Field(t, "_resend");
            var send = t.GetMethod("Send", Fields) ?? throw new MissingMethodException("ResearchMark.Send");
            int n = (int)seq.GetValue(null);
            if (op == "conflict")
            {
                LocalPair();
                Require(Features.On("rmark") && a.Length == 6 && a[5] == "dropFirst", "conflict seq idA idB dropFirst");
                int next = int.Parse(a[2]), x = int.Parse(a[3]), y = int.Parse(a[4]);
                Require(n > 0 && next == n + 1 && next < int.MaxValue && x != y &&
                    !ResearchMark.Marked.Contains(x) && !ResearchMark.Marked.Contains(y), "need fresh sequence and unmarked items");
                if (Plugin.Role == Role.Host)
                {
                    Require(_restoreMarks == null, "restore previous marks first");
                    // Run one normal repeat of the OLD set. Tick schedules its own next deadline.
                    // Omit the immediate broadcast of the new set to simulate losing that packet.
                    resend.SetValue(null, 0f);
                    ResearchMark.Tick();
                    Require((float)resend.GetValue(null) > Time.realtimeSinceStartup, "no repeat scheduled");
                    _restoreMarks = ResearchMark.Marked.ToArray();
                }
                seq.SetValue(null, next);
                ResearchMark.Marked.Add(Plugin.Role == Role.Host ? x : y);
                if (Plugin.Role == Role.Guest) send.Invoke(null, null);
            }
            else if (op == "restore" && Plugin.Role == Role.Host && _restoreMarks != null)
            {
                ResearchMark.Marked.Clear();
                foreach (int id in _restoreMarks) ResearchMark.Marked.Add(id);
                _restoreMarks = null;
                seq.SetValue(null, n + 1);
                send.Invoke(null, null);
            }
            return new JObject { ["seq"] = (int)seq.GetValue(null), ["ids"] = new JArray(ResearchMark.Marked.OrderBy(i => i)),
                ["resend"] = (float)resend.GetValue(null) };
        }

        private static JObject Window(EntityManager em, string[] a, string op)
        {
            var t = typeof(ResearchWindowSync);
            bool own = GameState.UIState.researchWindowOpened;
            if (op == "mute")
            {
                Require(Plugin.Role == Role.Guest && a.Length == 3 && (a[2] == "on" || a[2] == "off"), "guest: mute on|off");
                if (a[2] == "on")
                {
                    LocalPair();
                    Require(own && Read<bool>(t, "_sent") && Features.On("rwin"), "open and report the guest window first");
                }
                // Only delay periodic rwin reports. A close still goes through. Bounded even if the bot exits.
                Field(t, "_resend").SetValue(null, a[2] == "on" ? Time.realtimeSinceStartup + 12f : 0f);
            }
            return new JObject { ["own"] = own, ["guestOpen"] = ResearchWindowSync.GuestOpen,
                ["last"] = Read<float>(t, "_lastMsg"), ["next"] = Read<float>(t, "_resend"),
                ["connected"] = Plugin.Net?.Connected ?? false, ["clock"] = Snapshot.Now(em) };
        }

        private static JObject Saves(World w, EntityManager em)
        {
            var sys = w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.SaveLoadSystem>())
                ?.TryCast<Il2CppSystems.SaveLoadSystem>();
            var req = All<SaveRequest>.In(em).Select(e => Ecs.Get<SaveRequest>(em, e)).ToArray();
            var ends = All<Components.RawComponents.UIComponents.UIBridgeCommandSaveEnded>.In(em);
            var o = new JObject { ["requests"] = req.Length,
                ["autoPending"] = req.Count(r => r.IsAutoSave),
                ["foreignPending"] = req.Count(r => r.SaveName.ToString() != Join.SaveName),
                ["manualTests"] = new JArray(req.Where(r => !r.IsAutoSave).Select(r => r.SaveName.ToString())
                    .Where(s => s.StartsWith("sesstest", StringComparison.Ordinal))),
                ["uiEndedPending"] = ends.Length,
                ["endedTests"] = new JArray(ends.Select(e => Ecs.Get<Components.RawComponents.UIComponents.UIBridgeCommandSaveEnded>(em, e).saveName.ToString())
                    .Where(s => s.StartsWith("sesstest", StringComparison.Ordinal))),
                ["clock"] = Snapshot.Now(em), ["joinRequested"] = Join.HostRequested,
                ["queuedManual"] = HostJoinSystem.GuestSaves.Count, ["writerPresent"] = sys != null,
                ["blocked"] = "no safe writer/foreign request isolation or file observer" };
            if (sys != null) { o["started"] = sys._saveStarted; o["finished"] = sys._saveFinished; }
            if (Plugin.Role == Role.Host)
            {
                var join = SystemInstance<HostJoinSystem>(Slot.SimLast);
                o["sessionSaving"] = Read<bool>(typeof(HostJoinSystem), "_saving", join);
                o["stuckSince"] = Read<float>(typeof(HostJoinSystem), "_stuckSince", join);
            }
            return o;
        }

        private static JObject MenuState()
        {
            var blocked = Read<UnityEngine.EventSystems.EventSystem>(typeof(CoopMenu), "_blocked");
            var es = blocked != null ? blocked : UnityEngine.EventSystems.EventSystem.current;
            return new JObject { ["page"] = CoopMenu.PageOpen, ["blockedSystem"] = blocked != null,
                ["eventEnabled"] = es == null ? (bool?)null : es.enabled,
                ["blocked"] = "no harmless underlying click target and frame-accurate event injection" };
        }

        private static JObject Friends()
        {
            var t = typeof(CoopMenu);
            var list = Read<List<(ulong id, string name)>>(t, "_friends");
            var hosts = Read<Dictionary<ulong, string>>(t, "_hosting");
            return new JObject { ["gameCount"] = list.Count, ["hostFlagsBeforeSort"] = new JArray(list.Select(x => hosts.ContainsKey(x.id))),
                ["refreshDue"] = Read<float>(t, "_nextFriends"),
                ["blocked"] = "no isolated Steam list provider, wheel or rendered order observer" };
        }

        private static JObject Edit() => new JObject {
            ["length"] = Read<string>(typeof(CoopMenu), "_code")?.Length ?? 0,
            ["caret"] = Read<int>(typeof(GuiCompat), "_caret"), ["anchor"] = Read<int>(typeof(GuiCompat), "_anchor"),
            ["focused"] = GuiCompat.TextFieldFocused, ["blocked"] = "no isolated clipboard and IMGUI key events" };

        // Locate ONLY the managed session-failed lambda. It has no captures. Never dispatch to
        // Steam's global registry. Fail closed if Roslyn changes the generated call sequence.
        private static Action<IntPtr> FailureHandler()
        {
            var t = typeof(SteamTransport);
            var fail = t.GetMethod("FailInfo", Fields);
            var write = typeof(Plugin).GetMethod("Write", Fields);
            foreach (var nested in t.GetNestedTypes(BindingFlags.NonPublic))
            {
                if (nested.Name != "<>c") continue;
                foreach (var method in nested.GetMethods(Fields | BindingFlags.DeclaredOnly))
                {
                    var p = method.GetParameters();
                    if (method.IsStatic || method.ReturnType != typeof(void) || p.Length != 1 || p[0].ParameterType != typeof(IntPtr)) continue;
                    byte[] il = method.GetMethodBody()?.GetILAsByteArray();
                    if (il == null) continue;
                    int i = 0;
                    bool Op(byte code) { while (i < il.Length && il[i] == 0) i++; return i < il.Length && il[i++] == code; }
                    int Token() { int token = BitConverter.ToInt32(il, i); i += 4; return token; }
                    // ldstr, ldarg.1, call FailInfo, call string.Concat(string,string), call Plugin.Write, ret
                    if (il.Length < 22 || !Op(0x72) || method.Module.ResolveString(Token()) != "steam transport: session failed " ||
                        !Op(0x03) || !Op(0x28) || Token() != fail.MetadataToken || !Op(0x28) ||
                        !Equals(method.Module.ResolveMethod(Token()), typeof(string).GetMethod("Concat", new[] { typeof(string), typeof(string) })) ||
                        !Op(0x28) || Token() != write.MetadataToken || !Op(0x2a) || i != il.Length) continue;
                    return (Action<IntPtr>)method.CreateDelegate(typeof(Action<IntPtr>), Read<object>(nested, "<>9"));
                }
            }
            return null;
        }

        private static JObject Steam(string op, string[] a)
        {
            if (op == "presence")
                return new JObject { ["connectSet"] = !string.IsNullOrEmpty(Read<string>(typeof(CoopMenu), "_presence")),
                    ["connected"] = Plugin.Net?.Connected ?? false,
                    ["blocked"] = "cached presence only, no local Steam sink through shutdown" };
            Require(op == "failure" && a.Length == 4 && int.TryParse(a[2], out _), "failure reason debug");
            int reason = int.Parse(a[2]);
            Require(reason >= 900000 && reason <= 999999 && a[3].Length <= 100 &&
                a[3].All(ch => ch >= '!' && ch <= '~'), "expected a synthetic reason and short ASCII tag");
            var bytes = new byte[512]; // includes two zero-terminated 128-byte fields
            BitConverter.GetBytes(reason).CopyTo(bytes, 180);
            Encoding.ASCII.GetBytes(a[3]).CopyTo(bytes, 184);
            var callback = FailureHandler();
            var o = new JObject { ["reason"] = reason, ["debug"] = a[3] };
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var ptr = pin.AddrOfPinnedObject();
                if (callback == null)
                {
                    o["decoded"] = SteamTransport.FailInfo(ptr);
                    o["blocked"] = "managed session-failed logger not identified, decoder only";
                }
                else callback(ptr); // bot checks the new log line independently
            }
            finally { pin.Free(); }
            return o;
        }

        private static JObject End(EntityManager em)
        {
            var kills = All<KilledEnemiesCounterSingleton>.In(em);
            var end = All<WinLoseSingleton>.In(em);
            var o = new JObject { ["killCounters"] = kills.Length, ["endStates"] = end.Length,
                ["missionType"] = GameState.Settings.missionConfiguration.type.ToString(),
                ["blocked"] = "no offline leaderboard sink or per-method call counts" };
            if (kills.Length == 1) o["kills"] = Ecs.Get<KilledEnemiesCounterSingleton>(em, kills[0]).value;
            if (end.Length == 1) o["win"] = Ecs.Get<WinLoseSingleton>(em, end[0]).isWin;
            return o;
        }

        private static JObject Life(EntityManager em)
        {
            var o = new JObject { ["clock"] = Snapshot.Now(em), ["blocked"] = "local sample, no unique transmitted tick" };
            void Sample<T>()
            {
                var es = All<T>.In(em);
                o[typeof(T).Name] = new JObject { ["count"] = es.Length,
                    ["ids"] = new JArray(es.Take(64).Select(Commands.OutId)), ["truncated"] = es.Length > 64 };
            }
            Sample<DeadInProgress>(); Sample<Dead>(); Sample<DeadProcessed>();
            Sample<ProjectileFlyData>(); Sample<ProjectileStuckData>();
            return o;
        }

        private static JObject Replacement(EntityManager em, string[] a)
        {
            var o = new JObject { ["selected"] = new JArray(Commands.Selected.Entities(em).Select(Commands.OutId)),
                ["blocked"] = "no frame-aligned hit injection or ray/navigation/build cache probe" };
            if (a.Length == 5 && a[1] == "watch")
            {
                // Compare IDs on queried entities. Never pass an arbitrary bot index to native ECS.
                float x = TestApiExt.F(a[3]), z = TestApiExt.F(a[4]);
                var nearby = new JArray();
                foreach (var e in All<BuildingBaseM>.In(em))
                {
                    if (!Ecs.TryGet<LocalTransform>(em, e, out var lt)) continue;
                    var p = lt.Position;
                    if (Math.Abs(p.x - x) > 1 || Math.Abs(p.z - z) > 1) continue;
                    nearby.Add(new JObject { ["id"] = Commands.OutId(e), ["local"] = Commands.ToWire(e), ["pose"] = Pose(em, e) });
                }
                o["old"] = a[2]; o["nearby"] = nearby;
            }
            return o;
        }

        private static JObject Skip() => new JObject {
            ["inPlay"] = CutScene.InPlay, ["skipBlocked"] = CutScene.SkipBlocked,
            ["pending"] = Read<string>(typeof(CutSkipSync), "_pending") ?? "",
            ["until"] = Read<float>(typeof(CutSkipSync), "_pendingUntil"),
            ["incoming"] = CutSkipSync.Incoming.Count,
            ["blocked"] = "no isolated timeline start and Skip call observer for three trials" };
    }
}
