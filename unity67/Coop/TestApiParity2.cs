/*
 * Coop/TestApiExt.cs:16 append before ';'  ?? TestApiParity2.Handle(w, em, a)
 * Coop/TestApiExt.cs:19 append before ';'  ?? TestApiParity2.Menu(a)
 * No startup registration. Only DINAO_COOP_TESTMODE=1. Use isolated TCP pairs.
 * Optional field-input adapter for p2edit is in REVIEW-testapiparity2.md.
 */
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Components.RawComponents;
using Components.SingletonComponents;
using DinaoCoop.Json;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.EventSystems;
using Time = UnityEngine.Time;
using GameState = Il2CppSystems.GameStateSystems.GameState;
using SaveSystem = Il2CppSystems.SaveLoadSystem;
using EndSystem = Il2CppSystems.MissionEventsSystems.EventTriggersSystem;
using InputSystem = Il2CppSystems.InputSystems.PlayerInputSystem;
using Formation = Components.SharedContainerSingletons.FormationEnvironmentSingleton;
using Container = Utility.NativeContainers.FormationEnvironmentContainer;
using SaveEnded = Components.RawComponents.UIComponents.UIBridgeCommandSaveEnded;
using FixedName = Unity.Collections.FixedString128Bytes;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;
using Click = Components.Commands.SelectionCommands.ObjectSelectCommand;
using Cmd = Components.Commands;
using MissionType = ScriptableObjectDefinitions.MissionConfiguration.MissionType;
using RawMem = System.Runtime.InteropServices.Marshal;
using SettingsRef = Components.SingletonComponents.CurrentSettingsSingletonManagedWrapper;

namespace DinaoCoop
{
    internal static class TestApiParity2
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private static float Now => Time.realtimeSinceStartup;
        private static void Need(bool b, string s) { if (!b) throw new InvalidOperationException(s); }
        private static FieldInfo F(Type t, string key) => t.GetField(key, Flags) ?? throw new MissingFieldException(t.FullName, key);
        private static T Read<T>(Type t, string key, object inst = null) => (T)F(t, key).GetValue(inst);
        private static void Pair(Role role) => Need(Plugin.Role == role && Plugin.Net?.GetType() == typeof(Transport)
            && Plugin.Net.Connected, "need connected TCP " + role);
        private static JObject Block(string why) => new JObject { ["blocked"] = why };
        private static class Q<T>
        {
            private static Ecs.Query _q;
            public static Ecs.Query All => _q ??= new Ecs.Query(Ecs.RO(Ecs.TiOf<T>()));
        }

        internal static string Handle(World w, EntityManager em, string[] a) =>
            Plugin.TestMode ? Dispatch(w, em, a) : null;
        internal static string Menu(string[] a) =>
            Plugin.TestMode ? Dispatch(null, default(EntityManager), a) : null;

        private static string Dispatch(World w, EntityManager em, string[] a)
        {
            if (a.Length == 0 || !a[0].StartsWith("p2", StringComparison.Ordinal)) return null;
            string op = a.Length > 1 ? a[1] : "state";
            try
            {
                JObject o;
                switch (a[0])
                {
                    case "p2menu": o = MenuTrial(op); break;
                    case "p2edit": o = Edit(); break;
                    case "p2skip": o = Skip(op, a); break;
                    case "p2end": o = Ending(w, em, op); break;
                    default:
                        if (w == null) return TestApiExt.Err("game world required");
                        switch (a[0])
                        {
                            case "p2build": o = Building(w, em, op); break;
                            case "p2formation": o = op == "restore" ? RestorePresets() : FormationState(em, op); break;
                            case "p2save": o = Save(w, em, a, op); break;
                            case "p2join": o = JoinTrial(w, em, a, op); break;
                            case "p2cast": o = Spell(w, op); break;
                            case "p2life": o = Life(w, op, a); break;
                            case "p2replace": o = Replacement(w, em, op, a); break;
                            case "p2upgrade": o = Upgrade(em, op, a); break;
                            case "p2cells": o = Cells(w, em); break;
                            default: return null;
                        }
                        break;
                }
                o["ok"] = true;
                o["now"] = Now;
                o["frame"] = Time.frameCount;
                return o.ToString(Formatting.None);
            }
            catch (Exception ex) { return TestApiExt.Err(a[0] + ": " + ex.GetBaseException().Message); }
        }

        private static bool _registered;
        private static void Observe()
        {
            if (_registered || !Plugin.TestMode) return;
            _registered = true;
            // Do not reorder the currently executing SimLast list. Register SimLast observers
            // from the next AfterInput, before the next SimLast pass.
            Driver.On(Slot.AfterInput, 285, "Parity2.Input", w =>
            {
                if (!Plugin.TestMode || w == null || w.Pointer != Runner.GameWorld) return;
                if (!_tail)
                {
                    _tail = true;
                    Driver.On(Slot.SimLast, 105, "Parity2.Sent", Sent);
                    Driver.On(Slot.SimLast, 280, "Parity2.Save", Hold);
                }
                if (_spell != null) CastTick(w);
                if (_replacement != null) ClickTick(w);
            });
            Driver.On(Slot.BeforeTransforms, 95, "Parity2.Receive", BeforeReceive);
            Driver.On(Slot.BeforeTransforms, 105, "Parity2.Applied", AfterReceive);
            Driver.On(Slot.BeforeTransforms, 210, "Parity2.Hide", HideTick);
        }
        private static bool _tail;

        // #118. Same rotate command consumed by ConstructionSystem.ProcessRotateCommand.
        // Test the two command directions, not the physical keyboard binding.
        private static JObject Pose(EntityManager em, Entity e)
        {
            if (!Ecs.TryGet<LocalTransform>(em, e, out var lt)) return null;
            var o = new JObject { ["id"] = Commands.OutId(e), ["local"] = Commands.ToWire(e),
                ["x"] = Math.Round(lt.Position.x, 2), ["z"] = Math.Round(lt.Position.z, 2) };
            if (Ecs.TryGet<Orientation>(em, e, out var r)) o["angle"] = r.value.ToString();
            var q = lt.Rotation.value;
            o["rot"] = new JArray(q.x, q.y, q.z, q.w);
            if (Ecs.TryGet<ObjectId>(em, e, out var id)) o["obj"] = id.value;
            return o;
        }

        private static JObject Building(World w, EntityManager em, string op)
        {
            var cur = BuildState.CurrentEntity(w);
            var o = new JObject { ["cursor"] = Pose(em, cur), ["busy"] = HostWall.Replaying };
            if (op == "q" || op == "e")
            {
                Need(!HostWall.Replaying && Ecs.TryGet<Orientation>(em, cur, out _), "no rotatable preview");
                int param = op == "q" ? 0 : 1;
                string id = Commands.ToWire(cur);
                GuestCaptureSystem.Inject.Enqueue(manager =>
                {
                    if (!Plugin.TestMode || HostWall.Replaying || !Ecs.Exists(manager, cur) ||
                        Commands.ToWire(BuildState.CurrentEntity(w)) != id ||
                        Q<Cmd.ConstructionCommands.ConstructionRotateCommand>.All.Any(manager)) return;
                    GuestCaptureSystem.LocalCmd<Cmd.ConstructionCommands.ConstructionRotateCommand>(manager, param, null);
                });
                o["param"] = param;
            }
            if (op == "placed")
            {
                var placed = new JArray();
                foreach (var e in Q<BuildingBaseM>.All.Entities(em))
                {
                    if (Ecs.Has<CurrentBuildingForConstruction>(em, e)) continue;
                    bool farm = Ecs.Has<FarmM>(em, e);
                    if (!farm && (!Ecs.TryGet<ObjectId>(em, e, out var id) || id.value != 91)) continue;
                    var item = Pose(em, e);
                    if (item == null) continue;
                    if (farm)
                    {
                        var fields = new JArray();
                        if (Ecs.Has<Components.FarmFieldElement>(em, e))
                            foreach (var fe in Ecs.Buf<Components.FarmFieldElement>(em, e)) fields.Add(Pose(em, fe.farmField));
                        item["fields"] = fields;
                    }
                    placed.Add(item);
                }
                o["placed"] = placed;
            }
            return o;
        }

        // #124. The wrapper is not blittable. Box just the live Container, as in ResearchSync.Container.
        // ANALYSE-par2a "124 Preset": two temporary in-memory presets (0 = live order, 1 = one swapped priority), restored after the test
        private static UI.ProfileData _seedOwner;
        private static Il2CppSystem.Collections.Generic.List<UI.ProfileData.FormationPresetData> _savedPresets, _trialPresets;
        private static void SeedPresets(Container c)
        {
            Need(Plugin.TestMode && _seedOwner == null, "test mode / seed already active");
            Pair(Plugin.Role);
            var profile = UI.Profiles.CurrentProfileData;
            var p = c.PriorityMap;
            var map = c.UnitMap;
            var align = c.AlignUnitHashSet;
            Need(profile != null && map.IsCreated && align.IsCreated && map.Count() == p.Length, "need complete live formation");
            var baseRow = new UI.ProfileData.FormationPresetData { presetIndex = 0 };
            var changed = new UI.ProfileData.FormationPresetData { presetIndex = 1 };
            var seen = new HashSet<int>();
            var first = new Dictionary<int,int>();
            var aligned = new Dictionary<int,bool>();
            bool swapped = false;
            for (int i = 0; i < p.Length; i++)
            {
                var id = p[i];
                if (!seen.Add(id.value) || !map.TryGetValue(id, out var item))
                    throw new InvalidOperationException("duplicate or unknown formation id");
                int g = item.groupId, pr = item.priority;
                baseRow.unitItemMap.Add(new UI.ProfileData.FormationGroupData(g,id,pr));
                changed.unitItemMap.Add(new UI.ProfileData.FormationGroupData(g,id,pr));
                bool on = align.Contains(id);
                Need(!aligned.TryGetValue(g,out var was) || was == on, "mixed group alignment");
                aligned[g] = on;
                if (id.value <= 0 || swapped) continue;
                if (!first.TryGetValue(g,out int j)) { first[g] = i; continue; }
                var earlier = changed.unitItemMap[j];
                if (earlier.priority == pr) continue;
                var later = changed.unitItemMap[i];
                later.priority = earlier.priority;
                earlier.priority = pr;
                swapped = true;
            }
            Need(swapped, "no two distinct priorities in one group");
            baseRow.isAlignOn = changed.isAlignOn = aligned.Values.Any(x => x);
            foreach (var kv in aligned) if (!kv.Value) { baseRow.disableAlignGroups.Add(kv.Key); changed.disableAlignGroups.Add(kv.Key); }
            var tmp = new Il2CppSystem.Collections.Generic.List<UI.ProfileData.FormationPresetData>();
            tmp.Add(baseRow);
            tmp.Add(changed);
            _savedPresets = profile.formationPresets;
            _seedOwner = profile;
            _trialPresets = tmp;
            profile.formationPresets = tmp;
        }
        private static JObject RestorePresets()
        {
            if (_seedOwner == null) return new JObject();
            var live = _seedOwner.formationPresets;
            bool same = live != null && live.Pointer == _trialPresets.Pointer;
            if (same) _seedOwner.formationPresets = _savedPresets;
            _seedOwner = null;
            _trialPresets = _savedPresets = null;
            return same ? new JObject() : Block("profile list changed externally");
        }

        private static unsafe JObject FormationState(EntityManager em, string op = "state")
        {
            Ecs.CompleteAllJobs(em);
            var e = Q<Formation>.All.Single(em);
            if (!Ecs.Exists(em, e)) return Block("no unique formation environment");
            int off = Mirror.FieldOffset<Formation>("Container");
            var ti = Ecs.TiOf<Formation>();
            var cls = Il2CppClassPointerStore<Container>.NativeClassPtr;
            uint align = 0;
            if (off < 0 || cls == IntPtr.Zero) return Block("unknown formation container layout");
            int size = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(cls, ref align);
            if (size <= 0 || off > Ecs.Size(ti)-size) return Block("formation container outside ECS component");
            var ptr = Ecs.PtrRO(em, e, ti);
            if (ptr == null) return Block("no formation container data");
            var box = Il2CppInterop.Runtime.IL2CPP.il2cpp_value_box(cls, (IntPtr)((byte*)ptr + off));
            if (box == IntPtr.Zero) return Block("formation box failed");
            var c = new Container(box);
            var p = c.PriorityMap;
            var f = c.FormationFactor;
            var d = c.FormationDensity;
            if (!p.IsCreated || !f.IsCreated || !d.IsCreated || p.Length > 4096) return Block("uninitialized formation data");
            if (op == "seed") SeedPresets(c); // ANALYSE-par2a "124 Preset"
            var ids = new JArray();
            for (int i = 0; i < p.Length; i++) ids.Add(p[i].value);
            var presets = new JArray();
            var profile = UI.Profiles.CurrentProfileData;
            var list = profile?.formationPresets;
            if (list != null)
                for (int i = 0; i < list.Count && i < 32; i++)
                {
                    var item = list[i];
                    var map = item?.unitItemMap;
                    if (map == null || map.Count == 0 || map.Count > p.Length) continue;
                    var entries = new List<(int group,int priority,int id)>();
                    for (int j = 0; j < map.Count; j++)
                    {
                        var entry = map[j];
                        if (entry == null) return Block("incomplete formation preset");
                        entries.Add((entry.groupId,entry.priority,entry.objectId.value));
                    }
                    // ApplyPresetJob.Execute sorts with FormationGroupObject.CompareTo.
                    entries.Sort();
                    var order = new JArray(entries.Select(v => v.id));
                    presets.Add(new JObject { ["index"] = item.presetIndex, ["order"] = order });
                }
            var factor = f.Value;
            return new JObject { ["order"] = ids, ["factor"] = new JArray(factor.x, factor.y),
                ["density"] = d.Value, ["step"] = GameState.Settings.globalSettings.data.armyMoveSettings.formationDensityStep,
                ["presets"] = presets };
        }

        // #130. Hold only the two unique incoming test names, immediately before HostJoinSystem.
        private static string _name;
        private static string _dir;
        private sealed class SaveTrace : IDisposable
        {
            private readonly FileSystemWatcher _watch;
            public volatile bool Written, Lost;
            public SaveTrace(string dir, string prefix)
            {
                _watch = new FileSystemWatcher(dir, prefix+"*");
                _watch.Created += (_,__) => Written = true;
                _watch.Changed += (_,__) => Written = true;
                _watch.Renamed += (_,__) => Written = true;
                _watch.Error += (_,__) => Lost = true;
                try { _watch.EnableRaisingEvents = true; }
                catch { _watch.Dispose(); throw; }
            }
            public void Dispose() => _watch.Dispose();
        }
        private static SaveTrace _trace;
        private static void StopSave()
        {
            if (Plugin.Role == Role.Host) Release();
            _trace?.Dispose();
            _trace = null;
            _name = null;
        }
        private static readonly List<string> Arrived = new();
        private static float _holdUntil;
        private static bool _released;
        private static long _uiAt, _releaseAt;
        private static long Stamp => System.Diagnostics.Stopwatch.GetTimestamp();
        private static string Fresh(string s)
        {
            Need(s.StartsWith("sesstestp2", StringComparison.Ordinal) && s.Length >= 16 && s.Length < 50 &&
                s.All(ch => ch >= 'a' && ch <= 'z' || ch >= '0' && ch <= '9'), "need fresh sesstestp2 name");
            string dir = Join.ProfileDir();
            Need(Directory.Exists(dir) && !Directory.EnumerateFiles(dir, s+"*").Any(), "save path unavailable or already used");
            return dir;
        }
        private static bool Saved(string dir, string name) =>
            new[] { name, name+".dat" }.All(n => { var f = new FileInfo(Path.Combine(dir,n)); return f.Exists && f.Length > 0; });

        private static void Release()
        {
            if (_released || _name == null) return;
            _released = true;
            _releaseAt = Stamp;
            foreach (var name in Arrived) HostJoinSystem.GuestSaves.Enqueue(name);
        }

        private static void Hold(World w)
        {
            if (!Plugin.TestMode || _name == null || w == null || w.Pointer != Runner.GameWorld) return;
            if (Now > _holdUntil + 60) { StopSave(); return; }
            if (_released || Plugin.Role != Role.Host) return;
            if (Now >= _holdUntil || Plugin.Net?.Connected != true) { Release(); return; }
            var q = HostJoinSystem.GuestSaves;
            while (q.TryPeek(out string key) && (key == _name || key == _name+"auto") && q.TryDequeue(out var name))
                Arrived.Add(name);
        }

        private static SaveSystem Writer(World w) =>
            w.GetExistingSystemManaged(Il2CppType.Of<SaveSystem>())?.TryCast<SaveSystem>();

        private static void Idle(SaveSystem sys, EntityManager em)
        {
            Need(sys != null && !Q<SaveRequest>.All.Any(em) && (!sys._saveStarted || sys._saveFinished)
                && !(sys._processThread?.IsAlive ?? false), "save writer busy");
        }

        private static JObject Save(World w, EntityManager em, string[] a, string op)
        {
            if (op == "arm")
            {
                Pair(Plugin.Role);
                Need(_name == null && _trial == null && HostJoinSystem.GuestSaves.IsEmpty && !Join.HostRequested,
                    "save test already active or join pending");
                Idle(Writer(w), em);
                Observe();
                _dir = Fresh(a[2]);
                _trace = new SaveTrace(_dir,a[2]);
                _name = a[2];
                _uiAt = _releaseAt = 0;
                _holdUntil = Now + 30;
                _released = false;
                Arrived.Clear();
            }
            if (_name == null) return Block("arm p2save first");
            if (op == "auto" || op == "manual")
            {
                Pair(Role.Guest);
                Need(GuestPuppetSystem.Active && Now < _holdUntil, "guest puppet inactive or trial expired");
                var sys = Writer(w);
                Idle(sys, em);
                bool auto = op == "auto";
                string id = auto ? _name+"auto" : _name;
                var prefix = typeof(GuestSavePatch).GetMethod("Prefix", Flags);
                Need(prefix != null && !Q<SaveEnded>.All.Entities(em).Any(e => Ecs.Get<SaveEnded>(em,e).saveName.ToString()==id),
                    "no unique save-ended baseline");
                // Same guest prefix as the normal save. Run in this slot to see the short-lived UI command.
                Entity created = default;
                try
                {
                    if (auto)
                    {
                        created = Ecs.Create(em, Ecs.RW<SaveRequest>());
                        Ecs.Set(em, created, new SaveRequest { SaveName = new FixedName(id), IsAutoSave = true });
                    }
                    else
                    {
                        string result = TestApiSession.Handle(w, em, new[] { "sesssave", id });
                        var pending = Q<SaveRequest>.All.Entities(em);
                        Need(pending.Length == 1, "SavedGames.SaveGame did not create one request: " + result);
                        created = pending[0];
                        Need(Ecs.Get<SaveRequest>(em,created).SaveName.ToString()==id, "different pending save");
                    }
                    Need(!(bool)prefix.Invoke(null, new object[] { sys }) && !Ecs.Exists(em,created), "guest request not consumed");
                    int n = Q<SaveEnded>.All.Entities(em).Count(e => Ecs.Get<SaveEnded>(em,e).saveName.ToString()==id);
                    Need(n == (auto ? 0 : 1), "unexpected UI end count " + n);
                    if (!auto) _uiAt = Stamp;
                }
                finally
                {
                    if (Ecs.Exists(em,created) && Ecs.Get<SaveRequest>(em,created).SaveName.ToString()==id) Ecs.Destroy(em,created);
                }
            }
            if (op == "release") { Pair(Role.Host); Release(); }
            if (op == "off")
            {
                StopSave();
                return new JObject();
            }
            Need(!_trace.Lost, "save file watcher lost events");
            var files = new JArray();
            foreach (var id in new[] { _name, _name+"auto" }) if (Saved(_dir,id)) files.Add(id);
            return new JObject { ["ready"] = _tail, ["name"] = _name, ["sent"] = new JArray(Arrived),
                ["uiEnded"] = _uiAt, ["released"] = _releaseAt, ["files"] = files,
                ["writes"] = Math.Max(_trace.Written ? 1 : 0, Directory.EnumerateFiles(_dir, _name+"*").Count()) };
        }

        // #132. Separate, unregistered HostJoinSystem. Each synthetic condition exists only
        // inside a synchronous main-thread call. Never leave a session request for the writer.
        private static HostJoinSystem _trial, _stallTrial;
        private static float _requestAt, _unstickAt, _retry, _unlock;
        private static int _requests;
        private static string _trialName, _trialDir;
        private static IntPtr _trialWorld;
        private static JObject JoinTrial(World w, EntityManager em, string[] a, string op)
        {
            Pair(Role.Host);
            if (op == "off") { _trial = _stallTrial = null; return new JObject(); }
            if (op == "state" && _trial != null)
                return new JObject { ["requests"] = _requests, ["retry"] = _retry, ["unstick"] = _unlock,
                    ["saved"] = Saved(_trialDir,_trialName), ["since"] = Now-_requestAt };
            Need(op == "begin" || op == "retry" || op == "unstick", "invalid join phase");
            var sys = Writer(w);
            Idle(sys, em);
            Need(_name == null && !Join.HostRequested && HostJoinSystem.GuestSaves.IsEmpty &&
                !Read<bool>(typeof(HostJoinSystem), "_saving", Registered<HostJoinSystem>(Slot.SimLast))
                && Snapshot.HasClock(em) && Snapshot.Now(em) >= 1f, "busy host or clock unavailable");
            if (op == "begin")
            {
                Need(_trial == null, "finish previous join trial");
                _trialDir = Fresh(a[2]); _trialName = a[2]; _trialWorld = w.Pointer;
                if (Join.Files.Any(f => File.GetLastWriteTime(Path.Combine(_trialDir,f)) >= DateTime.Now.AddSeconds(-2)))
                    return Block("session save too recent for isolated join trial");
                _trial = new HostJoinSystem();
                _stallTrial = new HostJoinSystem { Enabled = false };
                ((CoopSystem)_stallTrial).Tick(w);
                _requests = 0; _retry = _unlock = -1;
                _requestAt = _unstickAt = Now;
            }
            Need(_trial != null && _trialWorld == w.Pointer, "no join trial in this world");
            if (op == "retry")
            {
                var cutoff = Read<DateTime>(typeof(HostJoinSystem), "_requested", _trial);
                Need(Join.Files.All(f => File.GetLastWriteTime(Path.Combine(_trialDir,f)) < cutoff),
                    "session files changed during isolated join trial");
            }
            var clock = Snapshot.GetClock(em);
            Entity foreign = default;
            bool keepTestSave = false;
            try
            {
                if (op == "begin")
                {
                    var early = clock;
                    early.elapsedTime = 0;
                    Join.HostRequested = true;
                    try { Snapshot.SetClock(em, early); ((CoopSystem)_trial).Tick(w); }
                    finally { Snapshot.SetClock(em, clock); }
                    Need(Join.HostRequested && !Q<SaveRequest>.All.Any(em), "join ignored the stopped clock");
                    foreign = Ecs.Create(em, Ecs.RW<SaveRequest>());
                    Ecs.Set(em, foreign, new SaveRequest { SaveName = new FixedName(_trialName+"foreign"), IsAutoSave = false });
                    ((CoopSystem)_trial).Tick(w);
                    Need(Join.HostRequested && Ecs.Exists(em,foreign) && Q<SaveRequest>.All.Count(em)==1, "foreign request ignored");
                    Ecs.Destroy(em,foreign);
                }
                if (op == "begin" || op == "retry")
                {
                    Need(_requests == (op=="begin" ? 0 : 1), "invalid retry phase");
                    ((CoopSystem)_trial).Tick(w);
                    var req = Q<SaveRequest>.All.Entities(em);
                    if (req.Length == 0 && op=="retry") return new JObject { ["requests"] = _requests };
                    Need(req.Length == 1 && Ecs.Get<SaveRequest>(em,req[0]).SaveName.ToString()==Join.SaveName &&
                        Read<bool>(typeof(HostJoinSystem), "_saving", _trial), "no unique join request");
                    _requests++;
                    if (op == "begin") Ecs.Destroy(em,req[0]); // missing first session save
                    else
                    {
                        _retry = Now-_requestAt;
                        Fresh(_trialName);
                        Ecs.Set(em,req[0],new SaveRequest { SaveName = new FixedName(_trialName), IsAutoSave = false });
                        keepTestSave = true;
                    }
                }
                if (op == "begin" || op == "unstick")
                {
                    bool started = sys._saveStarted, finished = sys._saveFinished;
                    try
                    {
                        // No running writer. The production guard only recovers a dead thread.
                        sys._saveStarted = true;
                        sys._saveFinished = false;
                        typeof(HostJoinSystem).GetMethod("Unstick", Flags).Invoke(_stallTrial,null);
                        if (!sys._saveStarted) _unlock = Now-_unstickAt;
                    }
                    finally { sys._saveFinished = finished; sys._saveStarted = started; }
                }
                return new JObject { ["clock"] = clock.elapsedTime, ["foreignPending"] = Ecs.Exists(em,foreign) ? 1 : 0,
                    ["requests"] = _requests, ["retry"] = _retry, ["unstick"] = _unlock };
            }
            finally
            {
                Join.HostRequested = false;
                if (Ecs.Exists(em,foreign)) Ecs.Destroy(em,foreign);
                if (!keepTestSave)
                    foreach (var e in Q<SaveRequest>.All.Entities(em))
                        if (Ecs.Get<SaveRequest>(em,e).SaveName.ToString()==Join.SaveName) Ecs.Destroy(em,e);
            }
        }

        // #138. Let the guest select a heal and click normally. Change only the free flag
        // inside the host's synchronous consumption of that single network message.
        private sealed class Cost
        {
            public IntPtr World;
            public float Until;
            public bool Free;
            public JObject Result;
        }
        private static Cost _spell;
        private static JObject Spell(World w, string op)
        {
            Pair(Role.Host);
            if (op == "off") { _spell = null; return new JObject(); }
            if (op == "paid" || op == "free")
            {
                // ANALYSE-par2a #138: an empty sandbox override is the valid paid case; check the real mission type only
                var mode = GameState.Settings.missionConfiguration.type;
                if (mode != MissionType.Sandbox) return Block("expected Sandbox, got " + mode);
                Need(SpellSync.Incoming.IsEmpty && (_spell == null || _spell.Result != null), "cast pending");
                Observe();
                _spell = new Cost { World = w.Pointer, Until = Now+10, Free = op=="free" };
            }
            return _spell?.Result ?? new JObject { ["pending"] = _spell != null };
        }

        private static void CastTick(World w)
        {
            var t = _spell;
            if (t.Result != null) return;
            try
            {
                Pair(Role.Host);
                Need(w.Pointer == t.World && Now < t.Until, "no matching heal within 10 seconds");
                Replay.Drain();
                if (!SpellSync.Incoming.TryPeek(out var m)) return;
                Need(SpellSync.Incoming.Count == 1 && (int)m["type"] == (int)Utility.EnumsStorage.SpellType.Heal, "unexpected spell");
                var em = w.EntityManager;
                var e = Q<CurrentSouls>.All.Single(em);
                Need(Ecs.Exists(em,e), "no unique soul counter");
                int Souls() => Ecs.Get<CurrentSouls>(em,e).CurrentAmount();
                var settings = GameState.Settings;
                Need(settings.missionConfiguration.type == MissionType.Sandbox, "sandbox ended");
                var undo = SetTrial(settings, t.Free, false, false);
                try
                {
                    int before = Souls();
                    GuestCast.HostTick(em);
                    t.Result = new JObject { ["pending"] = false, ["free"] = t.Free, ["cost"] = before-Souls(),
                        ["price"] = settings.globalSettings.data.healSpellData.healCost, ["x"] = m["x"], ["z"] = m["z"] };
                }
                finally { undo(); }
            }
            catch (Exception e) { var tr = e.ToString(); t.Result = new JObject { ["failure"] = e.GetBaseException().Message, ["trace"] = tr.Length > 2000 ? tr.Substring(0,2000) : tr }; }
        }

        private static T Registered<T>(Slot slot) where T : CoopSystem
        {
            var slots = Read<Array>(typeof(Driver), "_slots");
            foreach (var h in (IEnumerable)slots.GetValue((int)slot))
            {
                if (Read<string>(h.GetType(),"Name",h) != typeof(T).Name) continue;
                var target = Read<Action<World>>(h.GetType(),"Fn",h).Target;
                if (target == null) continue;
                foreach (var field in target.GetType().GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic))
                    if (field.GetValue(target) is T system) return system;
            }
            throw new InvalidOperationException("missing " + typeof(T).Name);
        }

        // #139. Compare the same snapshot at both ends without changing a byte on the wire.
        // On a TCP burst let the normal guest system consume one packet per pass, returning
        // the untouched tail immediately afterwards. No frame goes through a test decoder.
        private sealed class Capture
        {
            public IntPtr World;
            public int Connection, Last, Max, ApplyErrors;
            public GuestPuppetSystem Guest;
            public float Until;
            public bool Done;
            public string Error;
            public HostSnapshotSystem Host;
            public List<JObject> Frames = new();
            public List<byte[]> Tail = new();
            public string Pending;
            public string Mode, ProbeId; // ANALYSE-par2a "139 Stuck"
        }
        private static Capture _capture;
        private static readonly string[] Tags = { "DeadInProgress","Dead","DeadProcessed","ProjectileFlyData","ProjectileStuckData" };
        private static readonly Ecs.Query[] StateQueries = new Ecs.Query[5];
        private static JObject Life(World w, string op, string[] a)
        {
            if (op == "start")
            {
                Pair(Plugin.Role);
                Need(_capture == null && (Plugin.Role == Role.Host ? HostSnapshotSystem.GuestReady : GuestPuppetSystem.Active),
                    "need a fresh trial after the pair is ready");
                if (Read<int[]>(typeof(GuestPuppetSystem),"NetJitter") != null) return Block("disable artificial jitter");
                Observe();
                var cap = new Capture { World = w.Pointer, Until = Now+45, Connection = Plugin.Net.Connection,
                    Max = Math.Clamp(int.Parse(a[2]), 10, 600) };
                if (Plugin.Role == Role.Host)
                {
                    cap.Host = Registered<HostSnapshotSystem>(Slot.SimLast);
                    cap.Last = Read<int>(typeof(HostSnapshotSystem),"_frameNo",cap.Host);
                }
                else
                {
                    cap.Guest = Registered<GuestPuppetSystem>(Slot.BeforeTransforms);
                    cap.ApplyErrors = Read<int>(typeof(GuestPuppetSystem),"_errors",cap.Guest);
                }
                if (Plugin.TestMode && Plugin.Role == Role.Host && a.Length > 3 && (a[3] == "contact" || a[3] == "fixture")) cap.Mode = a[3];
                _capture = cap;
            }
            if (op == "off") { _capture = null; return new JObject(); }
            var t = _capture;
            Need(t != null, "start p2life first");
            if (op == "stop") t.Done = true;
            var o = new JObject { ["count"] = t.Frames.Count, ["done"] = t.Done, ["failure"] = t.Error ?? "", ["probeId"] = t.ProbeId ?? "", ["mode"] = t.Mode ?? "" };
            if (op == "read") o["frames"] = new JArray(t.Frames.Skip(Math.Max(0,int.Parse(a[2]))).Take(8).Select(x=>x.DeepClone()));
            return o;
        }
        private static bool Recording(World w, Role role)
        {
            var t = _capture;
            if (!Plugin.TestMode || t == null || t.Done || Plugin.Role != role || w == null || w.Pointer != Runner.GameWorld) return false;
            if (t.World != w.Pointer || Plugin.Net?.Connected != true || t.Connection != Plugin.Net.Connection)
                t.Error = "connection or world changed";
            if (t.Error != null || Now > t.Until || t.Frames.Count >= t.Max) t.Done = true;
            return !t.Done;
        }
        private static void Record(World w, string id)
        {
            var em = w.EntityManager;
            var o = new JObject { ["hash"] = id };
            var raw = new JObject(); o["raw"] = raw; // ANALYSE-par2a #139: unfiltered counts per state type
            var reverse = Plugin.Role == Role.Guest ? Read<Dictionary<Entity,long>>(typeof(GuestPuppetSystem),"_reverse") : null;
            for (int i=0; i<Tags.Length; i++)
            {
                if (StateQueries[i] == null)
                {
                    int slot = Array.FindIndex(Snapshot.StateTypes, type => type.Name == Tags[i]);
                    Need(slot >= 0, "missing snapshot component " + Tags[i]);
                    StateQueries[i] = new Ecs.Query(Ecs.RO(Snapshot.StateTi[slot]));
                }
                var ids = new List<string>();
                var entities = StateQueries[i].Entities(em);
                raw[Tags[i]] = entities.Length;
                foreach (var e in entities)
                {
                    if (reverse != null)
                    {
                        if (reverse.TryGetValue(e,out long k)) ids.Add($"{(int)(k>>32)}:{(int)k}");
                    }
                    else if (Snapshot.IsMover(em,e)) ids.Add(Commands.ToWire(e));
                }
                ids.Sort(StringComparer.Ordinal);
                Need(ids.Count <= 4096, "state capture too large");
                o[Tags[i]] = new JArray(ids);
            }
            _capture.Frames.Add(o);
        }
        private static void Sent(World w)
        {
            if (!Recording(w,Role.Host)) return;
            var t = _capture;
            try
            {
                int n = Read<int>(typeof(HostSnapshotSystem),"_frameNo",t.Host);
                if (n==t.Last) return;
                var buf = Read<MemoryStream>(typeof(HostSnapshotSystem),"_buf",t.Host);
                t.Last = n;
                Record(w, Convert.ToHexString(SHA256.HashData(buf.GetBuffer().AsSpan(1,(int)buf.Length-1))));
                if (t.Mode != null && t.ProbeId == null && ((JArray)t.Frames.Last()["ProjectileStuckData"]).Count == 0)
                {
                    var ids = (JArray)t.Frames.Last()["ProjectileFlyData"];
                    if (ids.Count > 0) GuestCaptureSystem.Inject.Enqueue(em => {
                        if (_capture != t || t.ProbeId != null || !Recording(w, Role.Host)) return;
                        try
                        {
                            Ecs.CompleteAllJobs(em);
                            foreach (var id in ids)
                                if (TryContact(em, Commands.FromWire((string)id), t.Mode == "fixture")) { t.ProbeId = (string)id; break; }
                        }
                        catch (Exception ex) { t.Error = ex.Message; t.Done = true; }
                    });
                }
            }
            catch (Exception e) { t.Error = e.Message; t.Done = true; }
        }
        // ANALYSE-par2a "139 Stuck": test only, move a recorded host flight in front of a checked obstacle (contact)
        // or set a synthetic Stuck state (fixture, transfer check only)
        private static unsafe bool TryContact(EntityManager em, Entity e, bool fixture)
        {
            if (!Plugin.TestMode || Plugin.Role != Role.Host || !Ecs.Exists(em,e)
                || !Ecs.TryGet<ProjectileFlyData>(em,e,out var f)
                || !Ecs.TryGet<LocalTransform>(em,e,out var tr)
                || Ecs.Has<ProjectileStuckData>(em,e) || Ecs.Has<DelayedDestroy>(em,e)
                || (!fixture && f.unitSkillType != Utility.EnumsStorage.UnitSkillType.None)) return false;
            var ti = Ecs.TiOf<global::ProjectileObstacleBase>();
            var cls = Il2CppClassPointerStore<global::ProjectileObstacleBase>.NativeClassPtr;
            uint align = 0;
            if (cls == IntPtr.Zero || Ecs.Size(ti) <= 0 ||
                Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(cls,ref align) != Ecs.Size(ti)) return false;
            foreach (var child in Q<global::ProjectileObstacleBase>.All.Entities(em))
            {
                if (!Ecs.TryGet<Parent>(em,child,out var parent) ||
                    !Ecs.TryGet<LocalToWorld>(em,child,out var world) ||
                    !Ecs.Has<LocalTransform>(em,child) || !Ecs.Exists(em,parent.Value) ||
                    !Ecs.Has<BuildingBaseM>(em,parent.Value) ||
                    Ecs.Has<ConstructionWorkCollector>(em,parent.Value) ||
                    Ecs.Has<InConstruction>(em,parent.Value) ||
                    Ecs.Has<BuildingDestroyRequest>(em,child) || Ecs.Has<DelayedDestroy>(em,child) ||
                    Ecs.Has<BuildingDestroyRequest>(em,parent.Value) || Ecs.Has<DelayedDestroy>(em,parent.Value)) continue;
                var ptr = Ecs.PtrRO(em,child,ti);
                if (ptr == null) continue;
                var box = Il2CppInterop.Runtime.IL2CPP.il2cpp_value_box(cls,(IntPtr)ptr);
                if (box == IntPtr.Zero) continue;
                var ob = new global::ProjectileObstacleBase(box);
                if (!ob.enabled || !ob.value.IsCreated) continue;
                var b = ob.worldSpaceGroundAABB;
                float z = (b.y+b.w)*.5f;
                foreach (float h in new[] { 3f, 1.5f, .5f })
                {
                    float y = world.Value.c3.y+h;
                    var a0 = new float3(b.x-1f,y,z);
                    var end = new float3(b.z+1f,y,z);
                    if (y <= 0 || !Utility.UtilityMethods.IntersectFrustum(ob,world,a0,end,out var hit,out _,false,1f)) continue;
                    var start = hit-new float3(.25f,0,0);
                    if (!Utility.UtilityMethods.IntersectFrustum(ob,world,start,hit+new float3(.25f,0,0),out _,out _,false,1f)) continue;
                    tr.Position = fixture ? hit : start;
                    Ecs.Set(em,e,tr);
                    if (fixture)
                    {
                        Ecs.Remove<ProjectileFlyData>(em,e);
                        Ecs.Add(em,e,new ProjectileStuckData { Target=child, TargetRotation=tr.Rotation, TimeLeft=2f, DropVelocity=0f });
                    }
                    else
                    {
                        f.velocity = new float3(30f,0,0);
                        f.gravity = 0f;
                        Ecs.Set(em,e,f);
                    }
                    return true;
                }
            }
            return false;
        }
        private static void BeforeReceive(World w)
        {
            if (!Recording(w,Role.Guest)) return;
            var t = _capture;
            var q = GuestPuppetSystem.Incoming;
            try
            {
                if (!q.TryPeek(out var data)) return;
                Need(q.Count < 32 && GuestPuppetSystem.Active, "guest backlog or inactive puppet");
                using var raw = Snapshot.Unpack(data);
                t.Pending = Convert.ToHexString(SHA256.HashData(raw.ToArray()));
                if (q.Count <= 1) return;
                // Replay.Drain is the sole producer, also on the main thread.
                if (!q.TryDequeue(out var first)) return;
                try { while (q.TryDequeue(out var rest)) t.Tail.Add(rest); }
                finally { q.Enqueue(first); }
            }
            catch (Exception e) { t.Error=e.Message; t.Done=true; }
        }
        private static void AfterReceive(World w)
        {
            var t = _capture;
            if (!Plugin.TestMode || t?.Pending == null || w == null || w.Pointer != t.World) return;
            try
            {
                Need(GuestPuppetSystem.Incoming.IsEmpty, "packet not consumed");
                Need(t.ApplyErrors == Read<int>(typeof(GuestPuppetSystem),"_errors",t.Guest), "snapshot apply error");
                Record(w,t.Pending);
            }
            catch (Exception e) { t.Error=e.Message; t.Done=true; }
            finally
            {
                foreach (var frame in t.Tail) GuestPuppetSystem.Incoming.Enqueue(frame);
                t.Tail.Clear(); t.Pending=null;
            }
        }

        // #140. Cast through the game's own obstacle query. Never substitute the desired
        // entity for a miss. Observe removal and Disabled independently of the expected delay.
        private sealed class Watch
        {
            public IntPtr World;
            public Entity Old;
            public float3 Pos;
            public Entity[] Parts;
            public float Until;
            public int Started = -1, Hidden = -1, Clicks;
            public string Hit = "null", Error;
            public int[] Initial;
            public long Expected;
            public int Tries, Busy, FirstHit = -1;
        }
        private static Watch _replacement;
        private static int[] Caches(EntityManager em, Entity[] parts)
        {
            var names = new[] { "RayObstacleCacheState", "NavObstacleCacheState", "BuildingCacheState" };
            return names.Select(n => parts.Count(e => Ecs.Exists(em,e) && Mirror.Has(em,e,"Components.SystemStateComponents."+n))).ToArray();
        }
        private static Action _undoFast;
        private static IntPtr _fastWrapper;

        // ANALYSE-par2a z14s Rest: raw byte writes into the embedded Nullable<SandboxOverride>, test adapter only.
        private static Action SetTrial(SettingsRef s, bool? spell, bool fast, bool freeBuild)
        {
            Need(Plugin.TestMode && Plugin.Role == Role.Host && s.missionConfiguration.type == MissionType.Sandbox, "host sandbox only");
            var p = SandboxRaw.SandboxPtr(s);
            byte had = RawMem.ReadByte(p,0);
            Need(had <= 1, "invalid nullable");
            var saved = new Dictionary<int,byte>();
            void Set(int i, bool yes) { if (!saved.ContainsKey(i)) saved[i] = RawMem.ReadByte(p,i); RawMem.WriteByte(p,i,(byte)(yes ? 1 : 0)); }
            void Undo()
            {
                var q = SandboxRaw.SandboxPtr(s);
                if (had == 0) RawMem.WriteByte(q,0,0);
                foreach (var kv in saved) RawMem.WriteByte(q,kv.Key,kv.Value);
                Need(RawMem.ReadByte(q,0) == had && saved.All(kv => RawMem.ReadByte(q,kv.Key) == kv.Value), "restore failed");
            }
            try
            {
                if (had == 0 && (fast || spell == true))
                    for (int i = 8; i < SandboxRaw.Size; ++i) Need(RawMem.ReadByte(p,i) == 0, "inactive payload not empty");
                if (spell.HasValue && (had != 0 || spell.Value)) Set(SandboxRaw.FreeSpells, spell.Value);
                if (fast) { Set(SandboxRaw.Immediate, true); if (freeBuild) Set(SandboxRaw.FreeBuild, true); }
                if (had == 0 && (fast || spell == true)) RawMem.WriteByte(p,0,1);
                var q = SandboxRaw.SandboxPtr(GameState.Settings);
                Need(q == p && (!fast || (RawMem.ReadByte(q,0) == 1 && RawMem.ReadByte(q,9) == 1 && (!freeBuild || RawMem.ReadByte(q,11) == 1))) &&
                     (!spell.HasValue || SandboxRaw.SpellsFree(s) == spell.Value), "raw override rejected");
                Plugin.Write($"test api: sandbox trial had={had} spell={spell} fast={fast} free={freeBuild}");
                return Undo;
            }
            catch { Undo(); throw; }
        }

        private static JObject FastOff()
        {
            if (_undoFast == null) return new JObject { ["fast"] = false };
            var u = _undoFast; _undoFast = null;
            var cur = GameState.Settings;
            // no restore into a new world: only while the original wrapper is still the live one
            if (cur == null || cur.Pointer != _fastWrapper) return new JObject { ["fast"] = false, ["restored"] = false };
            u();
            return new JObject { ["fast"] = false, ["restored"] = true };
        }

        // Host only: #140 upgrade readiness (AllowedUpgradeBuildings + SelectedBuildingsState) and a
        // restorable sandbox immediateConstruction switch held over several frames.
        private static JObject Upgrade(EntityManager em, string op, string[] a)
        {
            if (op == "fast" && !(a.Length > 2 && a[2] == "on")) return FastOff();   // cleanup before Pair
            Pair(Role.Host);
            var settings = GameState.Settings;
            if (op == "refresh")
            {
                Il2CppSystems.GameStateSystems.GameStateUpdateTasksUtility.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Resources);
                return new JObject { ["refreshed"] = true };
            }
            if (op == "fast")
            {
                bool free = a.Length > 3 && a[3] == "free";
                if (settings.missionConfiguration.type != MissionType.Sandbox) return Block("expected Sandbox, got " + settings.missionConfiguration.type);
                Need(_undoFast == null, "fast already on");
                _undoFast = SetTrial(settings, null, true, free);
                _fastWrapper = settings.Pointer;
                var q = SandboxRaw.SandboxPtr(settings);
                return new JObject { ["fast"] = true, ["free"] = RawMem.ReadByte(q,11) != 0, ["immediate"] = RawMem.ReadByte(q,9) != 0 };
            }
            Need(a.Length > 2, "usage: p2upgrade state <id>");
            var hall = Commands.FromWire(a[2]);
            var list = GameState.AllowedUpgradeBuildings;
            var s = GameState.SelectedBuildingsState;
            var ids = new JArray();
            if (list.IsCreated) for (int i = 0; i < list.Length; i++) ids.Add(Commands.ToWire(list[i]));
            var have = GameState.ResourceState.AsResourcesContainer;
            var need = s.totalUpgradePrice;
            var lack = new JObject();
            void Test(string id, int n, int h) { if (n > h) lack[id] = n-h; }
            Test("wood",need.woodPrice,have.Wood); Test("stone",need.stonePrice,have.Stone);
            Test("iron",need.ironPrice,have.Iron); Test("food",need.foodPrice,have.Food);
            Test("money",need.moneyPrice,have.Money); Test("souls",need.soulsPrice,have.Souls);
            Test("bones",need.bonesPrice,have.Bones); Test("spirit",need.spiritPrice,have.Spirit);
            Test("deathMetal",need.deathMetalPrice,have.DeathMetal);
            Test("people",need.peoplePrice,have.UnemployedCitizens);
            return new JObject {
                ["exists"] = Ecs.Exists(em, hall),
                ["ready"] = list.IsCreated && list.Length == 1 && list[0] == hall,
                ["allowed"] = ids,
                ["next"] = s.nextLevelCount, ["disabled"] = s.disabledNextLevelCount,
                ["affordable"] = s.currentUpgradeCount, ["upgrading"] = s.inUpgradeCount,
                ["lack"] = lack, ["enough"] = have.Enough(need),
                ["wood"] = have.Wood, ["stone"] = have.Stone, ["people"] = have.UnemployedCitizens
            };
        }

        // #118: cells of the active construction preview that miss ConstructionAvailable (4) or are in fog (1).
        private static JObject Cells(World w, EntityManager em)
        {
            var sys = w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.ConstructionSystems.ConstructionSystem>())
                ?.TryCast<Il2CppSystems.ConstructionSystems.ConstructionSystem>();
            if (sys == null) return Block("no construction system");
            Ecs.CompleteAllJobs(em);
            var it = new Utility.Uniform.UniformSpaceIterator(sys._currentLocalBound);
            var space = sys._space;
            var flags = sys._cellFlags;
            var bad = new JArray();
            int total = 0;
            while (it.Next(out var cell))
            {
                if (!space.IsInSpace(cell)) continue;
                total++;
                int i = space.LocalToIndex(cell);
                bool fog = flags.HasFlag(i,1), ok = flags.HasFlag(i,4), walk = flags.HasFlag(i,4096);
                if ((fog || !ok) && bad.Count < 40) bad.Add(new JObject { ["x"]=cell.x, ["z"]=cell.y, ["fog"]=fog, ["available"]=ok, ["walkable"]=walk });
            }
            return new JObject { ["cells"] = total, ["bad"] = bad };
        }

        private static JObject Replacement(World w, EntityManager em, string op, string[] a)
        {
            if (op == "off") { _replacement = null; return new JObject(); }
            Pair(Role.Guest);
            if (op == "arm")
            {
                Observe();
                var old = Q<BuildingBaseM>.All.Entities(em).SingleOrDefault(e => Commands.OutId(e) == a[2]);
                if (!Ecs.Exists(em,old) || !GuestMirrorSystem.HostKey(old,out _))
                    return Block("house not mapped to host");
                var mirror = Registered<GuestMirrorSystem>(Slot.BeforeTransforms);
                if (Read<HashSet<Entity>>(typeof(GuestMirrorSystem),"_spawnedHere",mirror).Contains(old))
                    return Block("mirror-spawned house would be destroyed immediately");
                var parts = new List<Entity> { old };
                if (Ecs.Has<LinkedEntityGroup>(em,old))
                    foreach (var link in Ecs.Buf<LinkedEntityGroup>(em,old))
                        if (!parts.Any(p=>Commands.ToWire(p)==Commands.ToWire(link.Value))) parts.Add(link.Value);
                var t = new Watch { World = w.Pointer, Old = old, Pos = Ecs.Get<LocalTransform>(em,old).Position,
                    Parts = parts.ToArray(), Until = Now+90 };
                t.Initial = Caches(em,t.Parts);
                // ANALYSE-par2a #140: the click case needs prior ray coverage; the three caches may come from several runs
                if (t.Initial[0] == 0) return Block("no prior ray coverage: " + string.Join(",", t.Initial));
                // ANALYSE-par2a "140 Raycast": the same camera ray must hit the old hall before the upgrade
                var rs = w.GetExistingSystemManaged(Il2CppType.Of<InputSystem>())?.TryCast<InputSystem>();
                Need(rs != null, "no player ray system");
                if (!PickHall(rs, t.Pos, old, out var oh)) return Block("camera ray misses the old hall (hit " + Commands.OutId(oh) + ")");
                _replacement = t;
            }
            var s = _replacement;
            Need(s != null && s.World == w.Pointer, "no replacement watch");
            if (op == "target")
            {
                var id = a[2].Split(':');
                s.Expected = Mirror.WireKey(int.Parse(id[0]), int.Parse(id[1]));
            }
            var nx = s.Expected == 0 ? new Entity() : GuestMirrorSystem.Local(s.Expected);
            bool nxOk = !Mirror.IsNull(nx) && Ecs.Exists(em,nx);
            var nParts = new List<Entity>();
            if (nxOk) { nParts.Add(nx); if (Ecs.Has<LinkedEntityGroup>(em,nx)) foreach (var link in Ecs.Buf<LinkedEntityGroup>(em,nx)) if (link.Value != nx) nParts.Add(link.Value); }
            return new JObject { ["tries"] = s.Tries, ["busy"] = s.Busy, ["firstHit"] = s.FirstHit, ["frame"] = Time.frameCount,
                ["newLocal"] = nxOk ? Commands.OutId(nx) : "null", ["newSelectable"] = nxOk && Mirror.Has(em,nx,"Components.Selectable"),
                ["newCaches"] = new JArray(Caches(em,nParts.ToArray())),
                ["initial"] = new JArray(s.Initial), ["oldCacheHits"] = new JArray(Caches(em,s.Parts)),
                ["oldExists"] = Ecs.Exists(em,s.Old), ["replaceFrame"] = s.Started, ["hiddenFrame"] = s.Hidden,
                ["hit"] = s.Hit, ["clicks"] = s.Clicks, ["failure"] = s.Error ?? "",
                ["selected"] = new JArray(Commands.Selected.Entities(em).Select(Commands.OutId)) };
        }

        private static void HideTick(World w)
        {
            var s = _replacement;
            if (!Plugin.TestMode || s == null || w == null || w.Pointer != s.World || Now > s.Until || s.Hidden >= 0) return;
            var em = w.EntityManager;
            if (s.Started < 0 && s.Parts.Any(p=>Ecs.Exists(em,p) && Ecs.Has<InternalDisable>(em,p))) s.Started = Time.frameCount;
            if (Ecs.Exists(em,s.Old) && Ecs.Has<Disabled>(em,s.Old)) s.Hidden = Time.frameCount;
        }
        // ANALYSE-par2a "140 Raycast": the game's own ray, camera eye to the ground point under five pixel offsets
        // (old test_th.py), units first as in PlayerInputSystem. A hit must be the wanted entity.
        private static bool PickHall(InputSystem sys, float3 p, Entity want, out Entity hit)
        {
            hit = Entity.Null;
            var cam = sys._currentCamera;
            if (cam == null || Mirror.IsNull(want)) return false;
            var eye = cam.transform.position;
            var from = new float3(eye.x, eye.y, eye.z);
            var center = cam.WorldToScreenPoint(new UnityEngine.Vector3(p.x, 0f, p.z));
            if (center.z <= 0) return false;
            foreach (var (dx,dy) in new[] { (0,0), (0,30), (0,60), (-30,10), (30,10) })
            {
                var pixel = new UnityEngine.Vector3(center.x+dx, center.y+dy, 0f);
                if (!cam.pixelRect.Contains(new UnityEngine.Vector2(pixel.x, pixel.y))) continue;
                var ray = cam.ScreenPointToRay(pixel);
                var o = ray.origin; var dir = ray.direction;
                if (dir.y >= -0.0001f) continue;
                float k = -o.y / dir.y;
                if (k <= 0) continue;
                var to = new float3(o.x+k*dir.x, 0f, o.z+k*dir.z);
                if (!Mirror.IsNull(sys.RunUnitRayCastJob(sys,from,to))) continue;
                var seen = sys.RunBuildingRayCastJob(sys,from,to);
                if (seen != want) { if (Mirror.IsNull(hit)) hit = seen; continue; }
                hit = seen;
                return true;
            }
            return false;
        }

        private static void ClickTick(World w)
        {
            var s = _replacement;
            if (s == null || w.Pointer != s.World || s.Started < 0 || s.Error != null || Now > s.Until) return;
            try
            {
                var em = w.EntityManager;
                if (s.Expected == 0 || s.Clicks != 0) return;
                var next = GuestMirrorSystem.Local(s.Expected);
                if (Mirror.IsNull(next) || !Ecs.Exists(em,next)) return;
                var sys = w.GetExistingSystemManaged(Il2CppType.Of<InputSystem>())?.TryCast<InputSystem>();
                Need(sys != null, "no player ray system");
                s.Tries++;
                if (!PickHall(sys,s.Pos,next,out var hit)) return;
                if (s.FirstHit < 0) s.FirstHit = Time.frameCount;
                s.Hit = Commands.OutId(hit);
                if (s.Hidden < 0) return;
                if (Q<Click>.All.Any(em)) { s.Busy++; return; }
                Need(Mirror.Has(em,hit,"Components.Selectable"), "successor not selectable");
                var e = Ecs.Create(em,Ecs.RW<Cmd.CommandDataTag>(),Ecs.RW<Click>(),Ecs.RW<Cmd.CommandParameterData>(),Ecs.RW<Cmd.CommandTargetData>());
                Ecs.Set(em,e,Cmd.CommandParameterData.Get(0));
                Ecs.Set(em,e,new Cmd.CommandTargetData { value = hit });
                s.Clicks++;
            }
            catch (Exception ex) { s.Error = ex.GetBaseException().Message; }
        }

        // Game methods only. Never patch a method of the co-op assembly.
        private static HarmonyLib.Harmony _hooks;
        private static readonly HashSet<MethodInfo> Patched = new();
        private static void Hook(Type t, string name, string handler, bool before = false)
        {
            Need(Plugin.TestMode && t.Assembly != typeof(Plugin).Assembly, "not a game observer");
            var method = t.GetMethod(name,Flags) ?? throw new MissingMethodException(t.Name,name);
            if (Patched.Contains(method)) return;
            _hooks ??= new HarmonyLib.Harmony(Plugin.Guid+".parity2");
            var h = new HarmonyMethod(typeof(TestApiParity2).GetMethod(handler,Flags));
            if (before) _hooks.Patch(method,prefix:h); else _hooks.Patch(method,postfix:h);
            Patched.Add(method);
        }

        // #133. A detached UI button has no graphic or raycaster. Only a real Update
        // of the watched EventSystem can deliver the synthetic click to this test button.
        private static EventSystem _events;
        private static UnityEngine.GameObject _fixture;
        private static UnityEngine.UI.Button _button;
        private static int _delivered, _lastClickFrame, _baselineEsc;
        private static float _menuUntil;
        private static readonly Dictionary<int,(bool enabled,int delta)> Samples = new();
        private static bool _clockRegistered;
        private static void EventTick(EventSystem __instance)
        {
            if (!Plugin.TestMode || _fixture == null || __instance == null || _events == null ||
                __instance.Pointer != _events.Pointer || Now > _menuUntil || _lastClickFrame == Time.frameCount) return;
            _lastClickFrame = Time.frameCount;
            try
            {
                _button.OnPointerClick(new PointerEventData(__instance) { button = PointerEventData.InputButton.Left });
            }
            catch (Exception ex) { Guard.Report("Parity2.Button",ex); }
        }
        internal static void Late()
        {
            if (!Plugin.TestMode || _fixture == null) return;
            if (_events == null || Now > _menuUntil) { CloseMenu(); return; }
            int frame = Time.frameCount;
            Samples[frame] = (_events.enabled,_delivered);
            _delivered = 0;
            Samples.Remove(frame-180);
        }
        private static void CloseMenu()
        {
            if (_fixture != null) UnityEngine.Object.Destroy(_fixture);
            _fixture = null; _button = null; _events = null;
        }
        private static JObject MenuTrial(string op)
        {
            if (op=="off") { CloseMenu(); return new JObject(); }
            if (op=="arm")
            {
                Need(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name=="MainMenu" &&
                    !CoopMenu.PageOpen && EventSystem.current != null && _fixture == null, "need idle menu");
                Hook(typeof(EventSystem),"Update",nameof(EventTick));
                if (!_clockRegistered)
                {
                    Il2CppInterop.Runtime.Injection.ClassInjector.RegisterTypeInIl2Cpp<ParityLateObserver>();
                    _clockRegistered = true;
                }
                _events = EventSystem.current;
                _baselineEsc = CoopMenu.EscFrame;
                _lastClickFrame = -1; _delivered = 0; _menuUntil = Now+25;
                Samples.Clear();
                try
                {
                    _fixture = new UnityEngine.GameObject("CoopParityClick");
                    _button = _fixture.AddComponent<UnityEngine.UI.Button>();
                    _button.onClick.AddListener((UnityEngine.Events.UnityAction)new Action(()=>_delivered++));
                    _fixture.AddComponent<ParityLateObserver>();
                }
                catch { CloseMenu(); throw; }
            }
            int frame = op=="esc" && CoopMenu.EscFrame > _baselineEsc ? CoopMenu.EscFrame+1 : Time.frameCount-1;
            var o = new JObject { ["sampleFrame"] = frame, ["esc"] = CoopMenu.EscFrame };
            if (_fixture == null) return Block("menu fixture ended");
            if ((op!="esc" || CoopMenu.EscFrame > _baselineEsc) && Samples.TryGetValue(frame,out var point))
            { o["enabled"] = point.enabled; o["delta"] = point.delta; }
            return o;
        }

        // #135. The stripped Event wrapper has getters but no character/keyCode setters.
        // Discover the optional direct field adapter without an assembly dependency on it.
        private static JObject Edit()
        {
            var method = typeof(CoopMenu).GetMethod("ParityEdit",Flags);
            if (method == null) return Block("needs the isolated GuiCompat/CoopMenu adapter in REVIEW-testapiparity2.md");
            return new JObject { ["texts"] = new JArray((string[])method.Invoke(null,null)) };
        }

        // #137. The beta's leaderboard saves a profile JSON file. Count the call and
        // suppress that write only within this explicitly armed offline endless trial.
        private static int _endCalls, _boardCalls, _fileCalls, _kills;
        private static float _endUntil;
        private static bool WatchingEnd => Plugin.TestMode && _endUntil > Now && Plugin.Net?.GetType()==typeof(Transport);
        private static void Lose() { if (WatchingEnd) _endCalls++; }
        private static void Board() { if (WatchingEnd) _boardCalls++; }
        private static bool BoardFile()
        {
            if (!WatchingEnd) return true;
            _fileCalls++;
            return false;
        }
        private static JObject Ending(World w, EntityManager em, string op)
        {
            if (op=="off") { _endUntil = 0; return new JObject(); }
            if (op=="targets")
            {
                Pair(Role.Host);
                Need(w != null && WatchingEnd && GameState.Settings.missionConfiguration.type == MissionType.Endless,
                    "arm an endless trial first");
                var ids = new JArray();
                var unit = Ecs.TiOf<Components.UnitBase>();
                foreach (var e in Q<Components.Enemy>.All.Entities(em))
                {
                    if (!Ecs.Has(em,e,unit) || Ecs.Has<Dead>(em,e) || Ecs.Has<DeadInProgress>(em,e) ||
                        Ecs.Has<DeadProcessed>(em,e) || !Ecs.TryGet<Components.Health>(em,e,out var hp) ||
                        !(hp.currentHealth > 0)) continue;
                    ids.Add(Commands.ToWire(e));
                    if (ids.Count == 3) break;
                }
                return new JObject { ["ids"] = ids };
            }
            if (op=="arm")
            {
                Pair(Plugin.Role);
                if (w == null || GameState.Settings.missionConfiguration.type != MissionType.Endless) return Block("requires offline Endless");
                Need(!Q<WinLoseSingleton>.All.Any(em), "mission already ended");
                Hook(typeof(UI.EndlessGameLeaderboard),"SaveCurrentData",nameof(BoardFile),true);
                Hook(typeof(UI.EndlessGameLeaderboard),"UpdateData",nameof(Board));
                Hook(typeof(EndSystem),"ProcessLoseEndOfMission",nameof(Lose));
                _endCalls = _boardCalls = _fileCalls = 0;
                _endUntil = Now+90;
            }
            if (w != null && Q<KilledEnemiesCounterSingleton>.All.Count(em)==1)
                _kills = Ecs.Get<KilledEnemiesCounterSingleton>(em,Q<KilledEnemiesCounterSingleton>.All.Single(em)).value;
            else if (op=="arm") return Block("no kill counter");
            return new JObject { ["kills"] = _kills, ["endCalls"] = _endCalls, ["endlessCalls"] = _boardCalls,
                ["sinkCalls"] = _fileCalls, ["armed"] = WatchingEnd };
        }

        // #142. Real campaign job, including ContentSession, real ShowWithContent and Skip.
        private static float _filmUntil, _showAt, _sentAt;
        private static int _shown, _skips, _mission;
        private static bool _activeOnShow, _queued;
        private static string _guid, _skipId;
        private static void Shown()
        {
            if (!Plugin.TestMode || Now >= _filmUntil || Plugin.Role != Role.Guest) return;
            _shown++; _showAt = Now;
            try
            {
                var asset = CutScene._data.timelineAssetReference;
                _activeOnShow = CutScene.InPlay && asset != null && asset.LoadableObjectId.ToString() == _guid;
            }
            catch (Exception ex) { _activeOnShow = false; Guard.Report("Parity2.Show",ex); }
        }
        private static void Skipped()
        {
            if (Plugin.TestMode && Now < _filmUntil && Plugin.Role == Role.Guest) _skips++;
        }
        private static JObject Skip(string op, string[] a)
        {
            Pair(Role.Guest);
            if (op=="arm")
            {
                Need(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name=="MainMenu" &&
                    !CutScene.InPlay && Read<object>(typeof(CampaignFlow),"_job")==null &&
                    Read<string>(typeof(CutSkipSync),"_pending")==null && CutSkipSync.Incoming.IsEmpty,
                    "need guest campaign menu without film or pending skip");
                Need(Features.On("cutskip") && Features.On("campstart"), "cutscene sync disabled");
                Hook(typeof(CutScene),"ShowWithContent",nameof(Shown));
                Hook(typeof(CutScene),"Skip",nameof(Skipped));
                _mission = int.Parse(a[2]);
                var map = (CampaignMap)typeof(CampaignFlow).GetMethod("Map",Flags).Invoke(null,null);
                if (map == null) return Block("guest campaign map missing");
                var tree = (ScriptableObjectDefinitions.CampaignTree)typeof(CampaignFlow)
                    .GetMethod("Tree",Flags).Invoke(null,new object[] { map });
                var cfg = tree.GetNodeByMissionId(_mission)?.config;
                if (cfg == null || cfg.difficulties == null || cfg.difficulties.Length == 0)
                    return Block("mission missing in guest campaign");
                var cs = cfg.difficulties[0].cutScenesConfig;
                if (cs == null || !cs.startScene.Exist || cs.startScene.timelineAssetReference == null)
                    return Block("no start timeline at difficulty 0");
                _guid = cs.startScene.timelineAssetReference.LoadableObjectId.ToString();
                _skipId = a[3];
                _queued = false;
                _shown = _skips = 0; _activeOnShow = false; _showAt = 0; _sentAt = Now; _filmUntil = Now+60;
                CutSkipSync.Incoming.Enqueue(new JObject { ["t"]="cskip", ["m"]=_skipId });
            }
            if (!_queued && Now < _filmUntil && Read<string>(typeof(CutSkipSync),"_pending")==_skipId)
            {
                _sentAt = Read<float>(typeof(CutSkipSync),"_pendingUntil")-20f;
                _queued = true;
            }
            if (op=="start")
            {
                Need(_queued && Now < _filmUntil && _shown==0 && !CutScene.InPlay && Read<object>(typeof(CampaignFlow),"_job")==null,
                    "not armed or busy");
                CampaignFlow.Incoming.Enqueue(new JObject { ["t"]="cplay", ["m"]=_mission, ["d"]=0, ["g"]=_guid });
            }
            if (op=="finish")
            {
                _filmUntil=0;
                if (_shown==1 && CutScene.InPlay && !CutScene.SkipBlocked)
                    CutSkipSync.Incoming.Enqueue(new JObject { ["t"]="cskip", ["m"]=_mission.ToString() });
            }
            return new JObject { ["shown"] = _shown, ["playing"] = CutScene.InPlay, ["activeOnShow"] = _activeOnShow,
                ["skipCalls"] = _skips, ["age"] = Now-_sentAt, ["showAge"] = _showAt-_sentAt,
                ["job"] = Read<object>(typeof(CampaignFlow),"_job") != null,
                ["pending"] = Read<string>(typeof(CutSkipSync),"_pending") ?? "",
                ["until"] = Read<float>(typeof(CutSkipSync),"_pendingUntil") };
        }
    }

    internal class ParityLateObserver : UnityEngine.MonoBehaviour
    {
        public ParityLateObserver(IntPtr p) : base(p) { }
        private void LateUpdate() { if (Plugin.TestMode) TestApiParity2.Late(); }
    }
}
