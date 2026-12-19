using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>Applies replicated commands with the sender's selection, one per frame, and puts the local selection back.</summary>
    internal static class Replay
    {
        public static readonly Queue<JObject> Pending = new Queue<JObject>();
        public static List<Entity> SavedSelection;
        public static int Applied;

        // Command entities can live longer than one frame. Each one is sent at most once, and the ones this mod
        // creates are never sent (otherwise host and guest echo them back and forth).
        private static readonly HashSet<Entity> Seen = new HashSet<Entity>();

        /// <summary>Forwarded command entities that appeared since the last call (excluding ones we created).</summary>
        public static List<Entity> Fresh()
        {
            var fresh = new List<Entity>();
            using (var arr = Commands.Forwarded.ToEntityArray(Allocator.Temp))
            {
                var now = new HashSet<Entity>(arr.ToArray());
                Seen.RemoveWhere(e => !now.Contains(e));
                foreach (var e in arr)
                    if (Seen.Add(e)) fresh.Add(e);
            }
            return fresh;
        }

        public static void Drain()
        {
            while (Plugin.Net.Inbox.TryDequeue(out var frame))
            {
                if (frame.type == Transport.MirrorFrame)
                {
                    GuestMirrorSystem.Incoming.Enqueue(frame.data);
                    continue;
                }
                if (frame.type == Transport.Snap)
                {
                    GuestPuppetSystem.Incoming.Enqueue(frame.data); // deltas: every one must be applied, in order
                    continue;
                }
                string line = System.Text.Encoding.UTF8.GetString(frame.data);
                JObject msg;
                try { msg = JObject.Parse(line); }
                catch (Exception e) { Plugin.Write($"bad message: {e.Message}: {line}"); continue; }
                switch ((string)msg["t"])
                {
                    case "cmd": Pending.Enqueue(msg); break;
                    case "hb": Heartbeat.FromHost = msg; NetList.HostBeat(msg); break;
                    case "build": HostInitCommandSystem.Builds.Enqueue(msg); break;
                    case "wall": HostInitCommandSystem.Walls.Enqueue(msg); break;
                    case "spell": SpellSync.Incoming.Enqueue(msg); break;
                    case "ind": IndicatorSync.Incoming.Enqueue(msg); break;
                    case "req": RequestSync.Incoming.Enqueue(msg); break;
                    case "pv": PartnerView.Incoming.Enqueue(msg); break;
                    case "ping": PingView.Incoming.Enqueue(msg); break;
                    case "rt": NetList.Echo(msg); break;
                    case "rt2": NetList.Answer(msg); break;
                    case "raystop": case "rayfix": case "rayend": SpellSync.RayMessages.Enqueue((string)msg["t"]); break;
                    case "fv": FormationMirror.Incoming.Enqueue(msg); break;
                    case "refused": GuestNotice.Pending = true; GhostBuild.Clear(); break;
                    case "iset": IndicatorSync.HostSet = msg; break;
                    case "vfx": VfxMirror.Incoming.Enqueue(msg); break;
                    case "hs": HostState.Incoming.Enqueue(msg); break;
                    case "cells": CellSync.Incoming.Enqueue(msg); break;
                    case "tw": TowerSync.Incoming.Enqueue(msg); break;
                    case "waves": WaveSync.Incoming.Enqueue(msg); break;
                    case "wtrig": WaveTriggerSync.Incoming.Enqueue(msg); break;
                    case "choice": ChoiceSync.Incoming.Enqueue(msg); break;
                    case "cskip": CutSkipSync.Incoming.Enqueue(msg); break;
                    case "cstate": CutSkipSync.States.Enqueue(msg); break;
                    case "cmap": case "cplay": case "winskip": case "cmapopen": CampaignFlow.Incoming.Enqueue(msg); break;
                    case "wind": WaveIndicatorSync.Incoming.Enqueue(msg); break;
                    case "left":
                        // the guest went back to its menu: nothing to stream; it comes along with the next game
                        HostSnapshotSystem.GuestReady = false;
                        Join.GuestLeft = true;
                        Plugin.Write("the guest left its game");
                        break;
                    case "research": ResearchSync.Incoming.Enqueue(msg); break;
                    case "rwin": ResearchWindowSync.Received(msg); break;
                    case "sel": SelectionHandoff.Incoming.Enqueue(msg); break;
                    case "rmark": ResearchMark.Received(msg); break;
                    case "join":
                        // both players need the same mod version: other wire formats crash the guest
                        if ((string)msg["v"] != Plugin.Version)
                        {
                            Plugin.Net.Send(Line(new JObject { ["t"] = "refuse", ["reason"] = $"Der Host hat Co-op-Mod {Plugin.Version}, du {(string)msg["v"] ?? "?"}. Bitte gleiche Version installieren." }));
                            Plugin.Write($"join refused: guest mod version {(string)msg["v"]}, mine {Plugin.Version}");
                        }
                        else Join.HostRequested = true;
                        break;
                    case "refuse": CoopMenu.Status = (string)msg["reason"]; Plugin.Write("host refused: " + (string)msg["reason"]); break;
                    case "save": Join.Pending = msg; break;
                    case "winlose": GuestMirrorSystem.WinLose = msg; break;
                    case "hostsave": HostJoinSystem.GuestSaves.Enqueue((string)msg["name"]); break;
                    case "hostloading":
                        // the host loads another save: stop showing this world, take the save it sends next
                        GuestPuppetSystem.ResetRequested = true; GuestMirrorSystem.ResetRequested = true; Join.ExpectReload = true;
                        Plugin.Write("host is loading another save");
                        break;
                    case "ready": Join.GuestLeft = false; HostSnapshotSystem.GuestReady = true; HostSnapshotSystem.ResetTracking = true; HostMirrorSystem.Reset = true; break;
                    default: Plugin.Write($"unknown message type {(string)msg["t"]}"); break;
                }
            }
        }

        public static void ApplyOne(EntityManager em, JObject msg)
        {
            int sel = Select(em, msg, out int missing);
            Create(em, msg, sel, missing);
        }

        // Training reads the host's UI state (trainers of the selection, trainer type), which the game computes from
        // the selection a frame later: such commands keep the sender's selection for a few frames first.
        public static JObject Held;
        private static int _heldFrames, _heldSel, _heldMissing;
        private static bool _heldRestore;
        private static int _restoreIn;
        // Since 0.2.4 every command on selected buildings: upgrade reads GameState.AllowedUpgradeBuildings, which the
        // game fills from the HOST's selection (the guest could upgrade only while the host had the building selected).
        public static bool NeedsHold(EntityManager em, JObject msg)
        {
            if (Commands.Has((JArray)msg["c"], "UnitTrainCommand") || Commands.Has((JArray)msg["c"], "UnitTrainCancelCommand")) return true;
            if (Commands.Has((JArray)msg["c"], "UnitDisbandCommand")) return true; // reads Selected a frame later (playtest 2026-11-29 #19)
            foreach (var id in (JArray)msg["sel"])
            {
                var e = Commands.FromWire((string)id);
                if (e != Entity.Null && Safe.Alive(em, e) && em.HasComponent<Components.BuildingBase>(e)) return true;
            }
            return false;
        }

        /// <summary>While set, the host's input system reports this ground position, not the host's mouse (guest spells).</summary>
        public static Unity.Mathematics.float2? GroundOverride;
        /// <summary>The guest held Shift with its command (train five at once): the training system reads the host's keys.</summary>
        public static bool ShiftOverride;
        /// <summary>Host: a guest command keeps the guest's selection for a moment.</summary>
        public static bool Holding => Held != null || _restoreIn > 0;
        public static bool HoldingFlag => Held != null && Commands.Has((JArray)Held["c"], "UnitTrainerFlagSetCommand") || _restoreIn > 0 && _lastWasFlag;
        private static bool _lastWasFlag;

        private static Systems.GameStateSystems.GameStateArchetypesStorage _ui;
        private static bool _uiCreated;

        public static void Hold(EntityManager em, JObject msg)
        {
            _heldSel = Select(em, msg, out _heldMissing);
            Held = msg;
            _heldFrames = 4;
            ShiftOverride = (bool?)msg["shift"] ?? false;
            // the game recomputes the selected trainers (GameStateUpdateHandler.UpdateSelectedBuildingsState) only
            // when a selection update task asks for it; a real click makes one, the swapped selection does not
            if (!_uiCreated) { _ui = new Systems.GameStateSystems.GameStateArchetypesStorage(em); _uiCreated = true; }
            _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Selection);
            _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Buildings);
        }

        /// <summary>Host, every frame while a command is held: true when it was created this frame.</summary>
        public static bool TickHeld(EntityManager em)
        {
            if (Held == null) return false;
            if (--_heldFrames > 0) return false;
            var msg = Held;
            Held = null;
            _lastWasFlag = Commands.Has((JArray)msg["c"], "UnitTrainerFlagSetCommand");
            Create(em, msg, _heldSel, _heldMissing);
            _heldRestore = true;
            // some systems read the command only next frame (training cancel, rally flag) and then look for Selected
            // buildings: the sender's selection stays a few frames longer
            _restoreIn = 3;
            HostMirrorSystem.SoonUntil = UnityEngine.Time.realtimeSinceStartup + 0.6f;
            // more commands of the same selection (training spam): next one after two frames, without giving the
            // host's selection back in between
            if (Pending.Count > 0 && NeedsHold(em, Pending.Peek()) && JToken.DeepEquals(Pending.Peek()["sel"], msg["sel"]))
            {
                Held = Pending.Dequeue();
                _heldFrames = 2;
                ShiftOverride = (bool?)Held["shift"] ?? false;
                Plugin.Net.Send(Line(Held)); // echo, as for the first
            }
            return true;
        }

        private static int Select(EntityManager em, JObject msg, out int missing)
        {
            using (var arr = Commands.Selected.ToEntityArray(Allocator.Temp))
                SavedSelection = new List<Entity>(arr.ToArray());
            em.RemoveComponent(Commands.Selected, ComponentType.ReadWrite<Components.RawComponents.Selected>());
            int sel = 0;
            missing = 0;
            foreach (var id in (JArray)msg["sel"])
            {
                var e = Commands.FromWire((string)id);
                if (e != Entity.Null && Safe.Alive(em, e)) { em.AddComponent<Components.RawComponents.Selected>(e); sel++; }
                else missing++;
            }
            return sel;
        }

        private static void Create(EntityManager em, JObject msg, int sel, int missing)
        {
            Commands.ApplyDeal(msg);
            var cmd = Commands.Create(em, (JArray)msg["c"], out string summary);
            Seen.Add(cmd);
            Applied++;
            Plugin.Write($"applied {(string)msg["src"] ?? "?"} command {cmd}: {summary}; selection {sel} (missing {missing}); own selection saved {SavedSelection?.Count ?? 0}");
        }

        /// <summary>Guest in puppet mode: run a host command locally too (market: zeppelin and market window).</summary>
        public static void ApplyLocal(EntityManager em, JObject msg)
        {
            Commands.ApplyDeal(msg);
            var cmd = Commands.Create(em, (JArray)msg["c"], out string summary);
            Seen.Add(cmd);
            Plugin.Write($"ran host command locally too: {summary}");
        }

        public static void Restore(EntityManager em)
        {
            if (SavedSelection == null || Held != null) return; // a held command keeps the sender's selection
            if (_restoreIn > 0) { _restoreIn--; return; }
            ShiftOverride = false;
            bool wasHeld = _heldRestore;
            _heldRestore = false;
            em.RemoveComponent(Commands.Selected, ComponentType.ReadWrite<Components.RawComponents.Selected>());
            foreach (var e in SavedSelection)
                if (em.Exists(e)) em.AddComponent<Components.RawComponents.Selected>(e);
            SavedSelection = null;
            if (wasHeld && _uiCreated) // the host's panels show its own selection again
            {
                _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Selection);
                _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Buildings);
            }
        }

        public static string Line(JObject o) => o.ToString(Formatting.None);
    }

    /// <summary>Host sim time sent to the guest once a second; the guest logs how far apart the two sims are.</summary>
    internal static class Heartbeat
    {
        public static JObject FromHost;
        private static float _next;

        public static void HostTick(World world)
        {
            if (UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 1f;
            var cs = Systems.GameStateSystems.GameState.CommonState;
            Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "hb", ["time"] = world.Time.ElapsedTime, ["ts"] = UnityEngine.Time.timeScale,
                ["unemp"] = cs.unemployedValue, ["workers"] = cs.workerCount }));
        }

        public static void GuestTick(World world)
        {
            if (FromHost == null || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 5f;
            double host = (double)FromHost["time"];
            Plugin.Write($"sim time guest {world.Time.ElapsedTime:F2} host {host:F2} diff {world.Time.ElapsedTime - host:F2}s (host value up to 1 s old), timeScale guest {UnityEngine.Time.timeScale} host {(float)FromHost["ts"]}");
        }
    }

    /// <summary>
    /// Guest: the free-citizen and worker counts in the resource bar come from the host. The guest's own count uses
    /// the employment state of its citizens, which the snapshot does not carry (guest showed 7 free, host 5).
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(Systems.GameStateSystems.GameStateUpdateHandler), "UpdateCommonState")]
    internal static class GuestCommonStatePatch
    {
        private static void Postfix()
        {
            try
            {
                if (Plugin.Role != Role.Guest || !GuestPuppetSystem.Active || Heartbeat.FromHost == null) return;
                var hb = Heartbeat.FromHost;
                if (hb["unemp"] != null) Systems.GameStateSystems.GameState.CommonState.unemployedValue = (int)hb["unemp"];
                if (hb["workers"] != null) Systems.GameStateSystems.GameState.CommonState.workerCount = (int)hb["workers"];
            }
            catch (Exception ex) { Guard.Report("GuestCommonStatePatch", ex); }
        }
    }

    /// <summary>Guest: send each shared-game command to the host instead of running it locally.</summary>
    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup))]
    [UpdateAfter(typeof(Systems.GameStateSystems.UIInputHandler)), UpdateBefore(typeof(Systems.GameStateSystems.UIBridge))]
    public class GuestCaptureSystem : SystemBase
    {
        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private EntityQuery _build, _preview, _current;

        /// <summary>Test driver hook: actions run here, right after the game's UI input handler, where the game's
        /// own clicks create their commands (commands made earlier are cleared by the input handler).</summary>
        public static readonly System.Collections.Concurrent.ConcurrentQueue<Action<EntityManager>> Inject =
            new System.Collections.Concurrent.ConcurrentQueue<Action<EntityManager>>();

        private void Tick()
        {
            while (Inject.TryDequeue(out var act)) act(EntityManager);
            ActionCount.Count(EntityManager); // the guest's own clicks, before they are sent away
            if (Plugin.Net.Connected) { CaptureBuild(); SpellSync.GuestCapture(EntityManager); }
            if (Commands.Forwarded.IsEmpty) return;
            if (!Plugin.Net.Connected) return; // not connected: the guest plays alone, commands run locally
            foreach (var e in Replay.Fresh())
            {
                var msg = Commands.Serialize(EntityManager, e);
                msg["src"] = "guest";
                if (Systems.InputSystems.PlayerInputSystem.PlayerInputState.isShiftPress) msg["shift"] = true;
                bool sent = Plugin.Net.Send(Replay.Line(msg));
                Plugin.Write($"guest -> host {(sent ? "sent" : "FAILED")}: {Replay.Line(msg)}");
                if (!Commands.RunsOnBoth((JArray)msg["c"])) EntityManager.DestroyEntity(e); // market: also runs here
            }
        }

        /// <summary>
        /// The guest's own build click: send building type and preview position to the host and destroy the command,
        /// so the guest does not build locally (the host builds; the mirror then shows it here).
        /// </summary>
        private void CaptureBuild()
        {
            var em = EntityManager;
            if (_build == default)
            {
                _build = em.CreateEntityQuery(ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionBuildCommand>());
                _preview = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.CurrentBuildingForConstruction>(), ComponentType.ReadOnly<Unity.Transforms.Translation>());
                _current = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.CurrentConstructionSingleton>());
            }
            TickReanchor(em);
            if (_cancel == default) _cancel = em.CreateEntityQuery(new EntityQueryDesc { Any = new[] {
                ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(),
                ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionCancelTotalCommand>(),
                ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionSelectCommand>() } });
            // the game's cancel steps back one wall point; a new choice drops the line. A cancelled line stayed in the
            // list and the next wall started at its old point (playtest 2026-11-29 #3)
            if (!_cancel.IsEmpty && _wallPoints.Count > 0)
            {
                using (var cs = _cancel.ToEntityArray(Allocator.Temp))
                    foreach (var c in cs)
                        if (em.HasComponent<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(c)) { if (_wallPoints.Count > 0) _wallPoints.RemoveAt(_wallPoints.Count - 1); }
                        else _wallPoints.Clear();
            }
            if (_build.IsEmpty)
            {
                if (_wallPoints.Count > 0 && !SectionPreview(em)) _wallPoints.Clear(); // left wall mode (cancel)
                return;
            }
            int obj = _current.IsEmpty ? -1 : _current.GetSingleton<Components.SingletonComponents.CurrentConstructionSingleton>().ObjectId;
            if (SectionPreview(em) && CaptureWall(em, obj)) return;
            // not allowed here or too expensive: let the guest's own build command run; the game shows its warning and
            // builds nothing (playtest 2026-11-29 #1: no message for the guest)
            if (Features.On("buildcheck") && !BuildState.Allowed(World))
            {
                Plugin.Write($"guest build click stays local, the game shows its warning ({BuildState.Last})");
                return;
            }
            if (CaptureFarm(em)) return;
            using (var previews = _preview.ToEntityArray(Allocator.Temp))
            {
                // the preview is instantiated from the building's prefab, so it carries the building type. A tower over
                // a wall comes with preview copies of the wall pieces: take the preview that is not a wall piece
                var main = previews.Length > 0 ? previews[0] : Entity.Null;
                foreach (var pv in previews) if (!em.HasComponent<Components.SectionBuilding>(pv)) { main = pv; break; }
                if (main != Entity.Null && em.HasComponent<Components.RawComponents.ObjectId>(main))
                    obj = em.GetComponentData<Components.RawComponents.ObjectId>(main).value;
                if (obj >= 0 && previews.Length > 0)
                {
                    // send the ground CURSOR position: the construction system snaps the preview from it (sending the
                    // preview's own position put the host's building half a building off, 2026-11-25)
                    var p = em.GetComponentData<Unity.Transforms.Translation>(main).Value;
                    var g = Systems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition;
                    var msg = new JObject { ["t"] = "build", ["obj"] = obj, ["x"] = g.x, ["z"] = g.y, ["px"] = p.x, ["pz"] = p.z };
                    if (em.HasComponent<Components.RawComponents.Orientation>(main)) // rotated with Q/E
                        msg["or"] = em.GetComponentData<Components.RawComponents.Orientation>(main).value.ToString();
                    Plugin.Net.Send(Replay.Line(msg));
                    GhostBuild.Capture(em);
                    BuildSound(em, main, "building");
                    Plugin.Write($"guest -> host build: {Replay.Line(msg)}");
                }
                else Plugin.Write($"guest build click ignored (type {obj}, previews {previews.Length})");
            }
            em.DestroyEntity(_build);
        }

        private EntityQuery _cancel;
        private readonly List<JObject> _farm = new List<JObject>();
        private Entity _farmEntity;

        /// <summary>A farm is placed in several clicks: the farm, then its fields. The guest's clicks run here (its own
        /// previews); the last one is not run but sends all places to the host (playtest 2026-11-29 #17: only the host
        /// could place the fields).</summary>
        private bool CaptureFarm(EntityManager em)
        {
            var farm = BuildState.FarmEntity(World);
            var cur = BuildState.CurrentEntity(World);
            if (farm == Entity.Null || cur == Entity.Null || !em.Exists(farm) || !em.HasComponent<Components.Farm>(farm)) return false;
            if (farm != _farmEntity) { _farm.Clear(); _farmEntity = farm; }
            int placed = cur == farm ? 0 : 1 + em.GetBuffer<Components.FarmFieldElement>(farm).Length; // the game's own count
            while (_farm.Count > placed) _farm.RemoveAt(_farm.Count - 1);
            if (_farm.Count < placed) { Plugin.Write($"guest farm: {placed} places already there, {_farm.Count} known: not sent"); return false; }
            var p = em.GetComponentData<Unity.Transforms.Translation>(cur).Value;
            var g = Systems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition;
            var pt = new JObject { ["x"] = g.x, ["z"] = g.y, ["px"] = p.x, ["pz"] = p.z };
            if (em.HasComponent<Components.RawComponents.Orientation>(cur)) pt["or"] = em.GetComponentData<Components.RawComponents.Orientation>(cur).value.ToString();
            _farm.Add(pt);
            // the places already taken: read from the game's own entities and to be met exactly by the host
            // (one field 5 units off overlapped the next and the host dropped the whole farm, playtest 2026-11-30 #4)
            if (placed > 0)
            {
                var at = new List<Entity> { farm };
                var fields = em.GetBuffer<Components.FarmFieldElement>(farm).ToNativeArray(Allocator.Temp);
                foreach (var fe in fields) at.Add(fe.farmField);
                fields.Dispose();
                for (int i = 0; i < placed && i < at.Count; i++)
                {
                    if (!em.Exists(at[i])) continue;
                    var fp = em.GetComponentData<Unity.Transforms.Translation>(at[i]).Value;
                    _farm[i]["px"] = fp.x; _farm[i]["pz"] = fp.z; _farm[i]["x"] = fp.x; _farm[i]["z"] = fp.z; _farm[i]["exact"] = true;
                    if (em.HasComponent<Components.RawComponents.Orientation>(at[i])) _farm[i]["or"] = em.GetComponentData<Components.RawComponents.Orientation>(at[i]).value.ToString();
                }
            }
            int total = 1 + em.GetComponentData<Components.Farm>(farm).farmData.Value.farmFieldCount;
            if (_farm.Count < total) return true; // runs locally: the next field's preview
            var msg = new JObject { ["t"] = "build", ["obj"] = em.GetComponentData<Components.RawComponents.ObjectId>(farm).value, ["pts"] = new JArray(_farm.ToArray()) };
            Plugin.Net.Send(Replay.Line(msg));
            GhostBuild.Capture(em);
            BuildSound(em, farm, "farm");
            Plugin.Write($"guest -> host farm: {Replay.Line(msg)}");
            em.DestroyEntity(_build);
            _farm.Clear();
            GuestInitCommandSystem.Leave = 10;
            return true;
        }

        // ---- walls (section buildings). The game's gesture: click = a point of the wall line (start, middle points),
        // a click at the same place again (double-click) = "finish placing", which builds the line. Before that only
        // preview pieces exist. The guest's point clicks run locally (its own preview of the line); the finishing click
        // is not run here: the points go to the host, which builds the wall; the guest drops its line (cancel).
        private readonly List<Unity.Mathematics.float2> _wallPoints = new List<Unity.Mathematics.float2>();
        private int _wallObj = -1, _dropLine = -1;

        private bool SectionPreview(EntityManager em)
        {
            // wall mode: every preview is a wall piece. A tower over a wall also makes preview copies of the wall
            // pieces it merges with, but the tower preview itself is no section (seen 2026-11-28)
            using (var previews = _preview.ToEntityArray(Allocator.Temp))
            {
                if (previews.Length == 0) return false;
                foreach (var pv in previews) if (!em.HasComponent<Components.SectionBuilding>(pv)) return false;
                return true;
            }
        }

        private float _ignoreUntil;

        private bool CaptureWall(EntityManager em, int obj)
        {
            // the second click of the finishing double-click comes right after: not a new wall
            if (UnityEngine.Time.realtimeSinceStartup < _ignoreUntil) { em.DestroyEntity(_build); return true; }
            var g = Systems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition;
            if (_wallPoints.Count == 0)
            {
                // wall type: the preview's id at the first click (afterwards the preview is the section piece)
                using (var previews = _preview.ToEntityArray(Allocator.Temp))
                    if (previews.Length > 0 && em.HasComponent<Components.RawComponents.ObjectId>(previews[0]))
                        obj = em.GetComponentData<Components.RawComponents.ObjectId>(previews[0]).value;
                _wallObj = obj;
            }
            bool finish = _wallPoints.Count >= 2 && Unity.Mathematics.math.distance(_wallPoints[_wallPoints.Count - 1], g) < 1.0f;
            if (!finish)
            {
                if (_wallPoints.Count == 0 || Unity.Mathematics.math.distance(_wallPoints[_wallPoints.Count - 1], g) >= 1.0f) _wallPoints.Add(g);
                return true; // a point: runs locally (preview only, builds nothing)
            }
            var pts = new JArray();
            foreach (var pt in _wallPoints) pts.Add(new JArray(pt.x, pt.y));
            var msg = new JObject { ["t"] = "wall", ["obj"] = _wallObj, ["p"] = pts };
            Plugin.Net.Send(Replay.Line(msg));
            GhostBuild.Capture(em);
            using (var pv = _preview.ToEntityArray(Allocator.Temp)) BuildSound(em, pv.Length > 0 ? pv[0] : Entity.Null, "wall");
            Plugin.Write($"guest -> host wall: {Replay.Line(msg)}");
            em.DestroyEntity(_build); // not built here: the host builds it, the mirror shows it
            _wallPoints.Clear();
            _ignoreUntil = UnityEngine.Time.realtimeSinceStartup + 0.4f;
            _dropLine = 0;
            return true;
        }

        /// <summary>After sending a wall: the guest's own preview line is cancelled, one point per cancel, until only the
        /// cursor piece is left (it stays in wall mode). The construction system reads commands at the start of the
        /// initialization phase, so they are made there (GuestInitCommandSystem).</summary>
        private void TickReanchor(EntityManager em)
        {
            if (_dropLine < 0 || UnityEngine.Time.realtimeSinceStartup < _ignoreUntil) return;
            GuestInitCommandSystem.DropLine = 8;
            _dropLine = -1;
        }

        /// <summary>#22 (playtest 0.3.0): the game plays the placing sound in its own build step
        /// (ConstructionSystem.ProcessBuildCommand / ConstructionBuildUtility.PlaySound: by building size), which the
        /// guest never runs: its click goes to the host. The guest plays the same sound when it sends the build.</summary>
        private static void BuildSound(EntityManager em, Entity preview, string what)
        {
            if (!Features.On("buildsound")) return;
            var t = Audio.ActionAudioEventType.SmallBuild;
            if (preview != Entity.Null && em.Exists(preview) && em.HasComponent<Components.BuildingBase>(preview))
            {
                var size = em.GetComponentData<Components.BuildingBase>(preview).value.Value.size;
                t = (int)size == 1 ? Audio.ActionAudioEventType.MediumBuild : (int)size == 2 ? Audio.ActionAudioEventType.BigBuild : Audio.ActionAudioEventType.SmallBuild;
            }
            var e = em.CreateEntity();
            em.AddComponentData(e, new Components.RawComponents.PlayActionAudioTask(t));
            Plugin.Write($"guest build sound {t} ({what})");
        }

        internal static void LocalCmd<T>(EntityManager em, int? param, Unity.Mathematics.float2? pos) where T : struct, IComponentData
        {
            var types = new List<ComponentType> { ComponentType.ReadWrite<Components.Commands.CommandDataTag>(), ComponentType.ReadWrite<T>() };
            if (param.HasValue) types.Add(ComponentType.ReadWrite<Components.Commands.CommandParameterData>());
            if (pos.HasValue) types.Add(ComponentType.ReadWrite<Components.Commands.CommandGroundPositionData>());
            var e = em.CreateEntity(types.ToArray());
            if (param.HasValue) em.SetComponentData(e, Components.Commands.CommandParameterData.Get(param.Value));
            if (pos.HasValue) em.SetComponentData(e, Components.Commands.CommandGroundPositionData.Get(pos.Value));
        }
    }

    internal static class BuildCapture { }

    /// <summary>Guest: local construction commands made where the game reads them.</summary>
    [DisableAutoCreation, UpdateInGroup(typeof(InitializationSystemGroup), OrderFirst = true)]
    public class GuestInitCommandSystem : SystemBase
    {
        public static int DropLine, Leave; // cancels left
        private EntityQuery _previews;
        private int _wait;

        protected override void OnUpdate()
        {
            try
            {
                if (Leave > 0 && --_wait <= 0)
                {
                    if (BuildState.CurrentObject(World) < 0) { Leave = 0; return; }
                    GuestCaptureSystem.LocalCmd<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(EntityManager, null, null);
                    Leave--;
                    _wait = 4;
                    return;
                }
                if (DropLine <= 0 || --_wait > 0) return;
                if (_previews == default) _previews = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.CurrentBuildingForConstruction>());
                if (_previews.CalculateEntityCount() <= 1) { DropLine = 0; return; }
                GuestCaptureSystem.LocalCmd<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(EntityManager, null, null);
                DropLine--;
                _wait = 4;
            }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }
    }

    /// <summary>Guest: run the commands the host broadcasts (the host's own and the guest's echoed back).</summary>
    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup))]
    [UpdateAfter(typeof(GuestCaptureSystem)), UpdateBefore(typeof(Systems.GameStateSystems.UIBridge))]
    public class GuestApplySystem : SystemBase
    {
        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private void Tick()
        {
            Replay.Drain();
            Heartbeat.GuestTick(World);
            if (GuestPuppetSystem.Active)
            {
                // the guest shows the host's results instead; only market commands also run here (their effects live
                // in the market system, not in mirrored components)
                while (Replay.Pending.Count > 0)
                {
                    var m = Replay.Pending.Dequeue();
                    if ((string)m["src"] == "host" && Commands.RunsOnBoth((JArray)m["c"])) Replay.ApplyLocal(EntityManager, m);
                }
                return;
            }
            if (Replay.Pending.Count == 0 || Replay.SavedSelection != null) return;
            Replay.ApplyOne(EntityManager, Replay.Pending.Dequeue());
        }
    }

    /// <summary>Host: broadcast the host's own commands; run one guest command per frame and broadcast it too.</summary>
    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup))]
    [UpdateAfter(typeof(Systems.GameStateSystems.UIInputHandler)), UpdateBefore(typeof(Systems.GameStateSystems.UIBridge))]
    public class HostApplySystem : SystemBase
    {
        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private void Tick()
        {
            while (GuestCaptureSystem.Inject.TryDequeue(out var act)) act(EntityManager); // test driver: like a real click
            ActionCount.Count(EntityManager); // the host's own clicks, before the guest's commands are replayed here
            Replay.Drain();
            if (Plugin.Net.Connected) Heartbeat.HostTick(World);
            var own = Commands.Forwarded.IsEmpty ? null : Replay.Fresh();
            if (own != null && own.Count > 0)
            {
                // the host issued its own command this frame: send it to the guest; guest commands wait a frame
                foreach (var e in own)
                {
                    var msg = Commands.Serialize(EntityManager, e);
                    msg["src"] = "host";
                    if (Plugin.Net.Connected) Plugin.Net.Send(Replay.Line(msg));
                    Plugin.Write($"host command broadcast: {Replay.Line(msg)}");
                }
                return;
            }
            HostWall.Tick(EntityManager);
            SpellSync.HostTick(EntityManager);
            if (Replay.Held != null) { Replay.TickHeld(EntityManager); return; }
            if (Replay.Pending.Count == 0 || Replay.SavedSelection != null) return;
            var guestMsg = Replay.Pending.Dequeue();
            if (GuestFlag.Set(EntityManager, guestMsg)) return;
            if (Replay.NeedsHold(EntityManager, guestMsg))
            {
                Replay.Hold(EntityManager, guestMsg);
                Plugin.Net.Send(Replay.Line(guestMsg)); // echo, as below
                return;
            }
            if (guestMsg.ToString().Contains("TimeControlCommand"))
            {
                // speed/pause: made in the initialization phase like the game's own buttons (made here it can be
                // destroyed before the time system reads it, seen 2026-11-25)
                HostInitCommandSystem.Queue.Enqueue(guestMsg);
                return;
            }
            Replay.ApplyOne(EntityManager, guestMsg);
            Plugin.Net.Send(Replay.Line(guestMsg)); // echo: the guest runs it too
        }
    }

    /// <summary>Host: the points of the wall line the host itself is drawing (same rules as the guest's capture). A guest
    /// building takes the construction mode for a moment and the host's line was lost (playtest 2026-11-30 #2).</summary>
    internal static class HostWall
    {
        public static readonly List<Unity.Mathematics.float2> Points = new List<Unity.Mathematics.float2>();
        public static int Obj = -1;
        public static bool Replaying;
        public static float QuietUntil;
        private static World _world;
        private static EntityQuery _build, _cancel, _preview;
        private static float _ignoreUntil;
        private static int _dbg;

        public static void Tick(EntityManager em)
        {
            if (Replaying) return;
            if (_world != em.World)
            {
                _world = em.World;
                Points.Clear();
                _build = em.CreateEntityQuery(ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionBuildCommand>());
                _preview = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.CurrentBuildingForConstruction>());
                _cancel = em.CreateEntityQuery(new EntityQueryDesc { Any = new[] {
                    ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(),
                    ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionCancelTotalCommand>(),
                    ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionSelectCommand>() } });
            }
            if (!_cancel.IsEmpty && Points.Count > 0)
                using (var cs = _cancel.ToEntityArray(Allocator.Temp))
                    foreach (var c in cs)
                        if (em.HasComponent<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(c)) { if (Points.Count > 0) Points.RemoveAt(Points.Count - 1); }
                        else Points.Clear();
            bool section = false;
            int obj = -1;
            using (var ps = _preview.ToEntityArray(Allocator.Temp))
            {
                section = ps.Length > 0;
                foreach (var p in ps) if (!em.HasComponent<Components.SectionBuilding>(p)) { section = false; break; }
                if (section && em.HasComponent<Components.RawComponents.ObjectId>(ps[0])) obj = em.GetComponentData<Components.RawComponents.ObjectId>(ps[0]).value;
            }
            if (!section) { if (!_build.IsEmpty && _dbg++ < 20) { } Points.Clear(); return; }
            if (_build.IsEmpty || UnityEngine.Time.realtimeSinceStartup < _ignoreUntil) return;
            var g = GroundOverridePatch.RealGround;
            if (Points.Count == 0) Obj = obj;
            bool same = Points.Count > 0 && Unity.Mathematics.math.distance(Points[Points.Count - 1], g) < 1f;
            if (Points.Count >= 2 && same) { Points.Clear(); _ignoreUntil = UnityEngine.Time.realtimeSinceStartup + 0.4f; return; } // finished
            if (!same) Points.Add(g);
            Plugin.Write($"host wall point {Points.Count}: {g}");
        }
    }

    /// <summary>Host: create guest time commands (pause, speed) right before the game's time system reads them.</summary>
    [DisableAutoCreation, UpdateInGroup(typeof(InitializationSystemGroup), OrderFirst = true)]
    public class HostInitCommandSystem : SystemBase
    {
        public static readonly Queue<JObject> Queue = new Queue<JObject>();
        public static readonly Queue<JObject> Builds = new Queue<JObject>();
        public static readonly Queue<JObject> Walls = new Queue<JObject>();
        private JObject _build, _wall;
        private int _step, _wallStep, _rotLeft = -1, _rotBack;
        private static readonly string[] OrientationCycle = { "Bottom", "Right", "Top", "Left" }; // rotate param 1 order

        private static int OrientationIndex(string o) => o == null ? -1 : Array.IndexOf(OrientationCycle, o);

        /// <summary>Orientation of the host's construction preview (the main one, not a wall piece copy).</summary>
        private string PreviewOrientation(EntityManager em)
        {
            var e = BuildState.CurrentEntity(World);
            return e != Entity.Null && em.HasComponent<Components.RawComponents.Orientation>(e)
                ? em.GetComponentData<Components.RawComponents.Orientation>(e).value.ToString() : null;
        }

        /// <summary>A guest wall segment: select, click at the start, click at the end, leave build mode (like the
        /// game's own two clicks: draw while pressed, build on release).</summary>
        private void TickWall(EntityManager em)
        {
            // frame plan like the game's own clicks: per point move, pressed a few frames (draw), release (build);
            // then the finishing click at the last point, end the line, leave wall mode
            var pts = (JArray)_wall["p"];
            int f = _wallStep++;
            if (f == 0) { Cmd<Components.Commands.ConstructionCommands.ConstructionSelectCommand>(em, (int)_wall["obj"], null); return; }
            int k = (f - 1) / 6, r = (f - 1) % 6; // 6 frames per click
            bool keep = _wall["keep"] != null; // the host's own line: set up again, not finished
            int clicks = pts.Count + (keep ? 0 : 1);
            if (k < clicks)
            {
                var pt = (JArray)pts[Math.Min(k, pts.Count - 1)];
                // wall drawing also reads the cursor from the input state
                Replay.GroundOverride = new Unity.Mathematics.float2((float)pt[0], (float)pt[1]);
                if (r == 0) Cmd<Components.Commands.ConstructionCommands.ConstructionMoveCommand>(em, null, new Unity.Mathematics.float2((float)pt[0], (float)pt[1]));
                else if (r <= 3) Cmd<Components.Commands.ConstructionCommands.ConstructionDrawCommand>(em, null, null);
                else if (r == 4) Cmd<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(em, null, null);
                return;
            }
            int after = f - 1 - clicks * 6;
            if (keep)
            {
                if (after < 2) return;
                HostWall.Points.Clear();
                foreach (JArray pt in pts) HostWall.Points.Add(new Unity.Mathematics.float2((float)pt[0], (float)pt[1]));
                HostWall.Obj = (int)_wall["obj"];
                HeldView.Clear();
                Plugin.Write($"host's own wall line set up again ({pts.Count} points)");
                Replay.GroundOverride = null;
                _wall = null;
                _hostObj = -2;
                return;
            }
            if (after == 2) Cmd<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(em, null, null);
            else if (after >= 4)
            {
                Cmd<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(em, null, null);
                Plugin.Write($"host built guest wall {Replay.Line(_wall)}");
                Replay.GroundOverride = null;
                _wall = null;
            }
        }

        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private EntityQuery _foreign;
        private int _hostObj = -1, _moves;
        private List<Entity> _hostSelection;

        /// <summary>
        /// While a guest building is replayed the host's own construction commands are dropped. The construction system
        /// reads a command only if there is exactly ONE (HasSingleton): with the host's mouse over the map there were
        /// two move commands, neither counted, and the building went to the host's mouse (playtest 2026-11-29 #1).
        /// </summary>
        private void DropForeign(EntityManager em)
        {
            if (_foreign == default)
                _foreign = em.CreateEntityQuery(new EntityQueryDesc { Any = new[] {
                    ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionMoveCommand>(),
                    ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(),
                    ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionDrawCommand>(),
                    ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionRotateCommand>(),
                    ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionSelectCommand>(),
                    ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(),
                    ComponentType.ReadOnly<Components.Commands.ConstructionCommands.ConstructionCancelTotalCommand>() } });
            if (!_foreign.IsEmpty) em.DestroyEntity(_foreign);
        }

        private void BeginReplay(EntityManager em)
        {
            // what the host itself is placing and has selected, to give it back afterwards
            _hostObj = BuildState.CurrentObject(World);
            _hostFarm = null;
            if (_wall != null && _wall["keep"] != null) _hostObj = -2;
            else if (_hostWall == null && HostWall.Points.Count > 0)
            {
                var wp = new JArray();
                foreach (var p in HostWall.Points) wp.Add(new JArray(p.x, p.y));
                _hostWall = new JObject { ["t"] = "wall", ["obj"] = HostWall.Obj, ["p"] = wp, ["keep"] = true };
                Plugin.Write($"host is drawing a wall ({wp.Count} points): set up again after the guest's building");
            }
            if (_hostWall != null && (_wall == null || _wall["keep"] == null)) HeldView.Capture(em);
            HostWall.Replaying = true;
            var hf = BuildState.FarmEntity(World);
            if (_hostObj >= 0 && hf != Entity.Null && em.Exists(hf) && em.HasComponent<Components.Farm>(hf) && BuildState.CurrentEntity(World) != hf)
            {
                // the host has a farm (and fields) down but not finished
                var at = new List<Entity> { hf };
                var fields = em.GetBuffer<Components.FarmFieldElement>(hf).ToNativeArray(Allocator.Temp);
                foreach (var fe in fields) at.Add(fe.farmField);
                fields.Dispose();
                var pts = new JArray();
                foreach (var e in at)
                {
                    if (!em.Exists(e)) continue;
                    var fp = em.GetComponentData<Unity.Transforms.Translation>(e).Value;
                    var pt = new JObject { ["x"] = fp.x, ["z"] = fp.z, ["px"] = fp.x, ["pz"] = fp.z, ["exact"] = true };
                    if (em.HasComponent<Components.RawComponents.Orientation>(e)) pt["or"] = em.GetComponentData<Components.RawComponents.Orientation>(e).value.ToString();
                    pts.Add(pt);
                }
                HeldView.Capture(em);
                _hostFarm = new JObject { ["t"] = "build", ["obj"] = _hostObj, ["pts"] = pts, ["keep"] = true };
                _putAway = 30;
                Plugin.Write($"host is placing a farm ({pts.Count} places): put away for the guest's building, set up again afterwards");
            }
            _hostSelection = new List<Entity>();
            using (var arr = Commands.Selected.ToEntityArray(Allocator.Temp)) _hostSelection.AddRange(arr.ToArray());
        }

        private void EndReplay(EntityManager em)
        {
            HostWall.Replaying = false;
            HostWall.QuietUntil = UnityEngine.Time.realtimeSinceStartup + (_hostWall != null ? 0.6f : 0.12f);
            if (_hostWall != null && _hostObj != -2)
            {
                // the host's own wall line again, once no more guest buildings wait
                if (Builds.Count == 0 && Walls.Count == 0) { Walls.Enqueue(_hostWall); _hostWall = null; }
            }
            else if (_hostFarm != null)
            {
                // the host's own farm again (before further guest buildings)
                var rest = Builds.ToArray();
                Builds.Clear();
                Builds.Enqueue(_hostFarm);
                foreach (var r in rest) Builds.Enqueue(r);
                _hostFarm = null;
            }
            else if (_hostObj >= 0) Cmd<Components.Commands.ConstructionCommands.ConstructionSelectCommand>(em, _hostObj, null);
            else if (_hostSelection != null && Commands.Selected.IsEmpty)
                foreach (var e in _hostSelection) if (em.Exists(e)) em.AddComponent<Components.RawComponents.Selected>(e);
            _hostObj = -1;
            _hostSelection = null;
        }

        private Unity.Mathematics.float2? PreviewPos(EntityManager em)
        {
            var e = BuildState.CurrentEntity(World);
            if (e == Entity.Null || !em.HasComponent<Unity.Transforms.Translation>(e)) return null;
            var t = em.GetComponentData<Unity.Transforms.Translation>(e).Value;
            return new Unity.Mathematics.float2(t.x, t.z);
        }

        private void Tick()
        {
            ResearchWindowSync.HostTick();
            QuietBuildOverlayPatch.Tick(EntityManager);
            ResearchMark.Tick();
            SelectionHandoff.Tick(EntityManager, true, Replay.SavedSelection != null || HostWall.Replaying);
            if (ResearchWindowSync.ToggleNeeded)
            {
                ResearchWindowSync.ToggleNeeded = false;
                Cmd<Components.Commands.TimeControlCommand>(EntityManager, (int)Utility.EnumsStorage.TimeScaleTaskType.ToggleWindow, null);
            }
            while (Queue.Count > 0)
            {
                var msg = Queue.Dequeue();
                var e = Commands.Create(EntityManager, (JArray)msg["c"], out string summary);
                Plugin.Write($"applied guest time command {e} in init phase: {summary}");
            }
            var em = EntityManager;
            if (_wall == null && _build == null && Walls.Count > 0) { _wall = Walls.Dequeue(); _wallStep = 0; BeginReplay(em); }
            if (_wall != null)
            {
                DropForeign(em);
                TickWall(em);
                if (_wall == null) EndReplay(em);
                return;
            }
            // guest building: select type, then per point (one; a farm also has its fields): turn, move until the preview
            // stands there, build; then leave build mode. The construction system reads these at the start of
            // initialization, like the game's own UI.
            if (_build == null && Builds.Count > 0) { _build = Builds.Dequeue(); _step = 0; _moves = 0; _point = 0; _wait = 0; _tries = 0; _rotLeft = -1; BeginReplay(em); }
            if (_build == null) return;
            DropForeign(em);
            if (_putAway > 0 && _hostFarm != null)
            {
                if (BuildState.CurrentObject(World) < 0) _putAway = 0;
                else if (--_putAway % 2 == 0) { Cmd<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(em, null, null); return; }
                else return;
            }
            var pts = _build["pts"] as JArray ?? new JArray(_build);
            var pt = (JObject)pts[Math.Min(_point, pts.Count - 1)];
            Replay.GroundOverride = new Unity.Mathematics.float2((float)pt["x"], (float)pt["z"]);
            if (_wait > 0) { _wait--; return; }
            if (_step == 0)
            {
                Cmd<Components.Commands.ConstructionCommands.ConstructionSelectCommand>(em, (int)_build["obj"], null);
                _step = 1;
            }
            else if (_step == 1)
            {
                // the guest's orientation (Q/E): turn the host's preview the same way first (one step per frame)
                if (_rotLeft < 0)
                {
                    int cur = OrientationIndex(PreviewOrientation(em)), want = OrientationIndex((string)pt["or"]);
                    _rotLeft = cur < 0 || want < 0 ? 0 : (want - cur + 4) % 4;
                    if (_point == 0) _rotBack = (4 - _rotLeft) % 4;
                }
                if (_rotLeft > 0) { Cmd<Components.Commands.ConstructionCommands.ConstructionRotateCommand>(em, 1, null); _rotLeft--; return; }
                _ground = Replay.GroundOverride.Value;
                _moves = 0;
                Cmd<Components.Commands.ConstructionCommands.ConstructionMoveCommand>(em, null, _ground);
                _step = 2;
            }
            else if (_step == 2)
            {
                var at = PreviewPos(em);
                var click = Replay.GroundOverride.Value;
                var want = new Unity.Mathematics.float2((float)(pt["px"] ?? pt["x"]), (float)(pt["pz"] ?? pt["z"]));
                // the place the guest clicked decides: with a fast mouse the guest's own preview (px, pz) still stood a
                // cell behind (13 lost clicks in the playtest of 2026-11-29)
                bool near = at != null && (Unity.Mathematics.math.distance(at.Value, want) <= 1.5f
                    || _moves >= 2 && Unity.Mathematics.math.distance(at.Value, click) <= 9f && Unity.Mathematics.math.distance(at.Value, want) <= 12f);
                bool exact = (bool?)pt["exact"] ?? false;
                if (exact) near = at != null && Unity.Mathematics.math.distance(at.Value, want) <= 0.6f;
                else if (pts.Count > 1 && at != null && _moves < 10) near = Unity.Mathematics.math.distance(at.Value, want) <= 0.6f;
                if (!near)
                {
                    // the preview snaps with some play: aim further by what is missing
                    if (pts.Count > 1 && at != null) _ground += Unity.Mathematics.math.clamp(want - at.Value, -6f, 6f);
                    if (++_moves < 20) { Cmd<Components.Commands.ConstructionCommands.ConstructionMoveCommand>(em, null, _ground); return; }
                    Plugin.Write($"guest building NOT built: host preview at {at}, guest wanted {want}, clicked {click}: {Replay.Line(_build)}");
                    _step = 4;
                }
                else if (!BuildState.Allowed(World) && _tries < 4)
                {
                    // the game judges a place only when the preview changes its cell: an old "not allowed" stayed when
                    // the preview appeared right at the place (farm refused 6 times, playtest 2026-11-30 #4)
                    _tries++;
                    Cmd<Components.Commands.ConstructionCommands.ConstructionMoveCommand>(em, null, _ground + new Unity.Mathematics.float2(_tries % 2 == 0 ? 30 : -30, 30));
                    _wait = 2;
                    _step = 5;
                }
                else if (!BuildState.Allowed(World))
                {
                    Plugin.Write($"guest building refused by the host's game ({BuildState.Last}), point {_point}, preview {at}, wanted {want}, clicked {click}: {Replay.Line(_build)}");
                    if (_build["keep"] == null) Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "refused" }));
                    _step = 4;
                    _moves = 0;
                }
                else
                {
                    Plugin.Write($"guest building point {_point}: preview {at}, wanted {want}, clicked {click}, moves {_moves}, tries {_tries}");
                    _tries = 0;
                    Cmd<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(em, null, null);
                    HostMirrorSystem.SoonUntil = UnityEngine.Time.realtimeSinceStartup + 0.6f;
                    _point++;
                    _rotLeft = -1;
                    _wait = pts.Count > 1 ? 3 : 1; // the next preview (farm field) appears
                    _step = _point < pts.Count ? 1 : 3;
                }
            }
            else if (_step == 5)
            {
                // every second try aims at the guest's own preview instead of its click
                _ground = _tries % 2 == 0 || pts.Count > 1 ? new Unity.Mathematics.float2((float)(pt["px"] ?? pt["x"]), (float)(pt["pz"] ?? pt["z"])) : Replay.GroundOverride.Value;
                Cmd<Components.Commands.ConstructionCommands.ConstructionMoveCommand>(em, null, _ground);
                _wait = 1;
                _step = 2;
            }
            else if (_step == 3)
            {
                // turn back, so the host's own next building keeps the host's orientation
                if (_rotBack > 0 && pts.Count == 1) { Cmd<Components.Commands.ConstructionCommands.ConstructionRotateCommand>(em, 1, null); _rotBack--; return; }
                _step = 4;
                _moves = 0;
            }
            else
            {
                if (_build["keep"] != null) { _hostObj = -2; HeldView.Clear(); } // the host's own farm stays in its hand
                else if (_hostObj < 0 && BuildState.CurrentObject(World) >= 0 && _moves++ < 6)
                {
                    Cmd<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(em, null, null);
                    _wait = 2;
                    return;
                }
                Plugin.Write($"host built guest building {Replay.Line(_build)} (points {_point}, host was placing {_hostObj})");
                _build = null;
                _rotLeft = -1;
                _rotBack = 0;
                Replay.GroundOverride = null;
                EndReplay(em);
            }
        }

        private JObject _hostFarm, _hostWall;
        private int _putAway;
        private int _point, _wait, _tries;
        private Unity.Mathematics.float2 _ground;

        private static void Cmd<T>(EntityManager em, int? param, Unity.Mathematics.float2? pos) where T : struct, IComponentData
        {
            var types = new List<ComponentType> { ComponentType.ReadWrite<Components.Commands.CommandDataTag>(), ComponentType.ReadWrite<T>() };
            if (param.HasValue) types.Add(ComponentType.ReadWrite<Components.Commands.CommandParameterData>());
            if (pos.HasValue) types.Add(ComponentType.ReadWrite<Components.Commands.CommandGroundPositionData>());
            var e = em.CreateEntity(types.ToArray());
            if (param.HasValue) em.SetComponentData(e, Components.Commands.CommandParameterData.Get(param.Value));
            if (pos.HasValue) em.SetComponentData(e, Components.Commands.CommandGroundPositionData.Get(pos.Value));
        }
    }

    /// <summary>Both: put the local player's selection back after the game processed a replicated command.</summary>
    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup), OrderLast = true)]
    public class RestoreSelectionSystem : SystemBase
    {
        protected override void OnUpdate()
        {
            try { Replay.Restore(EntityManager); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }
    }
}
