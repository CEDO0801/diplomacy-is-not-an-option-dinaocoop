using System;
using System.Collections.Generic;
using DinaoCoop.Json;
using Unity.Collections;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>
    /// H2 (REVIEW-0.4.1 Hoch 2): the replay state (saved selection, pending guest commands, build queues, active replay,
    /// held command, Shift and ground override) is static and outlived the world it was made for: after loading another
    /// save the host gave old entity ids "back" (fresh worlds start their entity versions at 1, so old ids often exist)
    /// and replayed a queued guest building in the new world. The state now belongs to one world (World.SequenceNumber,
    /// unique per world, unlike the pointer) and one connection (Transport.Connection). Check runs first in every
    /// handler that reads this state (Driver.InputPrefix, HostInit, HostApply, GuestApply, RestoreSelection). A new world
    /// drops everything WITHOUT touching a component (the old ids mean nothing in the new world). A new connection in
    /// the same world drops only queued guest input of older connections; a running replay finishes there.
    /// </summary>
    internal static class ReplaySession
    {
        public static int WorldGen, ConnGen;
        public static ulong WorldSeq;
        public static int Conn = int.MinValue;
        private static Transport _net;
        public static int WorldDrops, ConnDrops, StaleInbox, StaleDropped;
        public static string LastDrop = "";
        // H2 (h12b): loading screens seen (rising edge of the loading bar). The game keeps its World across a save
        // load (SequenceNumber stayed 0 through two loads in bot run h12a4), so the sequence number alone never saw one.
        public static int LoadGen;
        private static int _seenLoad;
        private static bool _wasLoading, _seen, _afterLoad;

        /// <summary>Every frame (Plugin.Update), also while no ECS system runs during the loading screen.</summary>
        public static void WatchLoad()
        {
            bool l = UI.LoadingProgressBar.inProgress;
            if (l && !_wasLoading) LoadGen++;
            _wasLoading = l;
        }

        // the connection a queued guest message came in on (no extra field on the wire: messages are echoed)
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JObject, System.Runtime.CompilerServices.StrongBox<int>> _stamp =
            new System.Runtime.CompilerServices.ConditionalWeakTable<JObject, System.Runtime.CompilerServices.StrongBox<int>>();

        public static void Stamp(JObject msg)
        {
            _stamp.Remove(msg);
            _stamp.Add(msg, new System.Runtime.CompilerServices.StrongBox<int>(Plugin.Net?.Connection ?? -1));
        }

        /// <summary>Queued before the current connection (unstamped entries are the host's own restore jobs: kept).</summary>
        private static bool OldConnection(JObject msg) =>
            msg["keep"] == null && _stamp.TryGetValue(msg, out var c) && c.Value != Conn;

        public static void Check(World w)
        {
            if (w == null || !w.IsCreated) return;
            ulong seq = w.SequenceNumber;
            var net = Plugin.Net;
            int conn = net?.Connection ?? -1;
            bool first = !_seen; _seen = true;
            bool load = LoadGen != _seenLoad;
            if (first || seq != WorldSeq || load)
            {
                // a new World made by the same load after its loading screen was already dropped: one change per load
                bool same = !first && !load && _afterLoad;
                ulong was = WorldSeq;
                int wasConn = Conn;
                WorldSeq = seq; Conn = conn; _net = net; _seenLoad = LoadGen;
                _afterLoad = load;
                if (!same)
                {
                    WorldGen++;
                    DropWorld(was, seq, wasConn, conn, first);
                }
            }
            else if (_afterLoad && !_wasLoading) _afterLoad = false;
            else if (!ReferenceEquals(net, _net) || conn != Conn)
            {
                int wasConn = Conn;
                Conn = conn; _net = net;
                ConnGen++;
                DropConnection(wasConn, conn);
            }
        }

        private static void DropWorld(ulong was, ulong now, int wasConn, int conn, bool first)
        {
            int builds = HostInitCommandSystem.Builds.Count, walls = HostInitCommandSystem.Walls.Count, time = HostInitCommandSystem.Queue.Count;
            int hand = SelectionHandoff.Incoming.Count;
            bool replaying = HostWall.Replaying;
            string replay = Replay.ResetForWorld();
            HostInitCommandSystem.Builds.Clear();
            HostInitCommandSystem.Walls.Clear();
            HostInitCommandSystem.Queue.Clear();
            if (Plugin.TestMode) { HostInitCommandSystem.TestHold = false; HostInitCommandSystem.TestFreeze = false; }
            HostWall.ResetForWorld();
            GuestInitCommandSystem.DropLine = 0; GuestInitCommandSystem.Leave = 0;
            HeldView.Clear();
            SelectionHandoff.Incoming.Clear();
            // messages already waiting in the inbox were sent for the old world (the guest had not seen the load yet)
            StaleInbox = Plugin.Role == Role.Host ? (Plugin.Net?.Inbox.Count ?? 0) : 0;
            if (first) return; // first world of this run: nothing old to report
            WorldDrops++;
            LastDrop = $"world seq {was}->{now}, loading screens {LoadGen}, conn {wasConn}->{conn}: {replay}, builds {builds}, walls {walls}, time cmds {time}, sel handoffs {hand}, wall replaying {replaying}, inbox to check {StaleInbox}";
            Plugin.Write("world change: dropped stale guest state (" + LastDrop + ")");
        }

        private static void DropConnection(int was, int now)
        {
            int pend = Filter(Replay.Pending), builds = Filter(HostInitCommandSystem.Builds), walls = Filter(HostInitCommandSystem.Walls),
                time = Filter(HostInitCommandSystem.Queue), hand = Filter(SelectionHandoff.Incoming);
            if (pend + builds + walls + time + hand == 0) { Plugin.Write($"connection change {was}->{now}: no queued input of the old connection"); return; }
            ConnDrops++;
            LastDrop = $"conn {was}->{now}: pending {pend}, builds {builds}, walls {walls}, time cmds {time}, sel handoffs {hand}";
            Plugin.Write("connection change: dropped queued input of the old connection (" + LastDrop + ")");
        }

        private static int Filter(Queue<JObject> q)
        {
            int n = q.Count;
            if (n == 0) return 0;
            var keep = new List<JObject>(n);
            foreach (var m in q) if (!OldConnection(m)) keep.Add(m);
            q.Clear();
            foreach (var m in keep) q.Enqueue(m);
            return n - keep.Count;
        }

        /// <summary>Drain (host): true when a guest input message was already waiting in the inbox at the world change.</summary>
        public static bool DropStale(string type)
        {
            if (StaleInbox <= 0) return false;
            StaleInbox--;
            if (type != "cmd" && type != "build" && type != "wall" && type != "sel") return false;
            StaleDropped++;
            Plugin.Write($"world change: dropped guest '{type}' sent for the old world");
            return true;
        }
    }

    /// <summary>Applies replicated commands with the sender's selection, one per frame, and puts the local selection back.</summary>
    internal static class Replay
    {
        public static readonly Queue<JObject> Pending = new Queue<JObject>();
        public static List<Entity> SavedSelection;
        public static int Applied;
        public static int AppliedFrame = -1;

        // Command entities can live longer than one frame. Each one is sent at most once, and the ones this mod
        // creates are never sent (otherwise host and guest echo them back and forth).
        private static readonly HashSet<Entity> Seen = new HashSet<Entity>();

        /// <summary>Forwarded command entities that appeared since the last call (excluding ones we created).</summary>
        public static List<Entity> Fresh(EntityManager em)
        {
            var fresh = new List<Entity>();
            var arr = Commands.Forwarded.Entities(em);
            {
                var now = new HashSet<Entity>(arr);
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
                string type = (string)msg["t"];
                if (Plugin.Role == Role.Host && ReplaySession.DropStale(type)) continue; // H2: sent for the host's old world
                if (type == "cmd" || type == "build" || type == "wall" || type == "sel") ReplaySession.Stamp(msg); // H2: its connection
                switch (type)
                {
                    case "cmd": Lat.Received(msg); Pending.Enqueue(msg); break;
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
                    case "bossbar": BossBarSync.Received(msg); break;
                    case "cstate": CutSkipSync.States.Enqueue(msg); break;
                    case "cmap": case "cplay": case "winskip": case "cmapopen": case "hostmenu": CampaignFlow.Incoming.Enqueue(msg); break;
                    case "wind": WaveIndicatorSync.Incoming.Enqueue(msg); break;
                    case "aud": AudioSync.Incoming.Enqueue(msg); break;
                    case "left":
                        // the guest went back to its menu: nothing to stream; it comes along with the next game
                        HostSnapshotSystem.GuestReady = false;
                        Join.GuestLeft = true;
                        Plugin.Write("the guest left its game");
                        break;
                    case "research": ResearchSync.Incoming.Enqueue(msg); break;
                    case "who": Peer.Received(msg); break; // 0.4.5 W1/W2
                    case "kick": Peer.KickPending = true; break;
                    case "stophost": if (Features.On("stophostmsg")) Peer.StopPending = true; break; // 0.4.6 ui
                    case "rwin": ResearchWindowSync.Received(msg); break;
                    case "cpause": CutSkipSync.PauseWish(msg); break; // z15h: the guest's cutscene pause
                    case "sel": SelectionHandoff.Incoming.Enqueue(msg); break;
                    case "rmark": ResearchMark.Received(msg); break;
                    case "join":
                        // both players need the same mod version: other wire formats crash the guest
                        if ((string)msg["v"] != Plugin.Version)
                        {
                            Plugin.Net.Send(Line(new JObject { ["t"] = "refuse", ["reason"] = Txt.Refused.De.Replace("{0}", Plugin.Version).Replace("{1}", (string)msg["v"] ?? "?"), ["hv"] = Plugin.Version, ["gv"] = (string)msg["v"] ?? "?" }));
                            Plugin.Write($"join refused: guest mod version {(string)msg["v"]}, mine {Plugin.Version}");
                        }
                        else Join.HostRequested = true;
                        break;
                    case "refuse": CoopMenu.Status = Txt.RefuseText(msg); CoopMenu.Refused = Features.On("refusebox") ? CoopMenu.Status : ""; Plugin.Write("host refused: " + (string)msg["reason"]); break;
                    case "save": Join.Pending = msg; break;
                    case "winlose": GuestMirrorSystem.WinLose = msg; break;
                    case "hostsave": HostJoinSystem.GuestSaves.Enqueue((string)msg["name"]); break;
                    case "scopy": SaveCopy.Received(msg); break; // 0.4.7: a part of a save copy (host -> guest)
                    case "hostloading":
                        // the host loads another save: stop showing this world, take the save it sends next
                        GuestPuppetSystem.ResetRequested = true; GuestMirrorSystem.ResetRequested = true; Join.ExpectReload = true;
                        Plugin.Write("host is loading another save");
                        break;
                    case "puprefresh": HostSnapshotSystem.RefreshPuppet(msg); break;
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
        // 0.4.1 #52/#87: the game's UnitCommandSystem runs BEFORE the input handler (our AfterInput slot), so it sees a
        // guest command only next frame. Restoring at SimLast of the same frame left it an empty selection (probe
        // fix41z5: 361 of 361 runs with sel 0, the guest's units did not move or climb a tower). The guest's
        // selection now stays until SimLast of the next frame. Separate from _restoreIn: no Holding side effects.
        private static int _ucsWait;
        public static int UcsKept, DragSkipped;
        private static readonly string[] Drag = { "UnitMoveCommand", "UnitMoveAttackCommand", "UnitPatrolCommand" };
        public static bool IsDrag(JObject msg) { var c = (JArray)msg["c"]; foreach (var d in Drag) if (Commands.Has(c, d)) return true; return false; }
        public static bool IsDragView(JObject msg) => IsDrag(msg) && Commands.Has((JArray)msg["c"], "CommandViewUpdateTag");
        /// <summary>Host, after a guest command: keep the guest's selection for the game's command system next frame.</summary>
        public static void KeepForUnitCommands() { _ucsWait = 1; _ucsArmed = true; UcsKept++; }
        // 0.4.1 z14 (REVIEW-041 #1): the kept selection is given back right BEFORE the local input handler of the next
        // frame (the game's UnitCommandSystem has used it by then), not at its end: a click of the local player in that
        // frame used the borrowed units (its packet carried the other player's ids) and its new selection was
        // overwritten by the restore. Driver.InputPrefix calls this.
        private static bool _ucsArmed;
        public static int UcsEarly;
        public static void RestoreBeforeInput(EntityManager em)
        {
            if (!_ucsArmed || _ucsWait > 0 || _restoreIn > 0 || SavedSelection == null || Held != null) return;
            Restore(em);
            if (SavedSelection == null) UcsEarly++;
        }
        // Since 0.2.4 every command on selected buildings: upgrade reads GameState.AllowedUpgradeBuildings, which the
        // game fills from the HOST's selection (the guest could upgrade only while the host had the building selected).
        public static bool NeedsHold(EntityManager em, JObject msg)
        {
            if (Commands.Has((JArray)msg["c"], "UnitTrainCommand") || Commands.Has((JArray)msg["c"], "UnitTrainCancelCommand")) return true;
            if (Commands.Has((JArray)msg["c"], "UnitDisbandCommand")) return true; // reads Selected a frame later (playtest 2026-11-29 #19)
            foreach (var id in (JArray)msg["sel"])
            {
                var e = Commands.FromWire((string)id);
                if (e != Entity.Null && Safe.Alive(em, e) && Ecs.Has<BuildingBaseM>(em, e)) return true;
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

        private static Il2CppSystems.GameStateSystems.GameStateArchetypesStorage _ui;
        private static bool _uiCreated;

        public static void Hold(EntityManager em, JObject msg)
        {
            _heldSel = Select(em, msg, out _heldMissing);
            Held = msg;
            _heldFrames = 4;
            ShiftOverride = (bool?)msg["shift"] ?? false;
            // the game recomputes the selected trainers (GameStateUpdateHandler.UpdateSelectedBuildingsState) only
            // when a selection update task asks for it; a real click makes one, the swapped selection does not
            if (!_uiCreated) { _ui = new Il2CppSystems.GameStateSystems.GameStateArchetypesStorage(em); _uiCreated = true; }
            _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Selection);
            _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings);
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
            SavedSelection = new List<Entity>(Commands.Selected.Entities(em));
            foreach (var s in SavedSelection) Ecs.Remove<Components.RawComponents.Selected>(em, s);
            int sel = 0;
            missing = 0;
            foreach (var id in (JArray)msg["sel"])
            {
                var e = Commands.FromWire((string)id);
                if (e != Entity.Null && Safe.Alive(em, e)) { Ecs.Add<Components.RawComponents.Selected>(em, e); sel++; }
                else missing++;
            }
            return sel;
        }

        private static void Create(EntityManager em, JObject msg, int sel, int missing)
        {
            Commands.ApplyDeal(msg);
            var cmd = Commands.Create(em, (JArray)msg["c"], out string summary);
            Seen.Add(cmd);
            // #124: a bundled density/factor step is made in the same update as its view move (marked against echo)
            if (IsDragView(msg) && msg["formationStep"] is JArray step
                && (Commands.Has(step, "UpdateFormationDensityCommand") ^ Commands.Has(step, "UpdateFormationFactorCommand")))
            {
                Seen.Add(Commands.Create(em, step, out string stepSummary));
                summary += "; + " + stepSummary;
            }
            Applied++;
            AppliedFrame = UnityEngine.Time.frameCount; // 0.4.1 #52 probe (TestApi ucs)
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
            if (_ucsWait > 0) { _ucsWait--; return; }
            _ucsArmed = false;
            ShiftOverride = false;
            bool wasHeld = _heldRestore;
            _heldRestore = false;
            foreach (var s in Commands.Selected.Entities(em)) Ecs.Remove<Components.RawComponents.Selected>(em, s);
            foreach (var e in SavedSelection)
                if (Ecs.Exists(em, e)) Ecs.Add<Components.RawComponents.Selected>(em, e);
            SavedSelection = null;
            if (wasHeld && _uiCreated) // the host's panels show its own selection again
            {
                _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Selection);
                _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings);
            }
        }

        /// <summary>H2: another world is running. Forget every saved id and override without touching a component (the
        /// old ids mean nothing there; fresh worlds start entity versions at 1, so many of them "exist"). Returns what was
        /// dropped, for the log.</summary>
        internal static string ResetForWorld()
        {
            string s = $"pending {Pending.Count}, saved selection {SavedSelection?.Count ?? -1}, held {Held != null}, restoreIn {_restoreIn}, ucs {_ucsWait}/{_ucsArmed}, ground override {(GroundOverride.HasValue ? GroundOverride.Value.ToString() : "off")}, shift {ShiftOverride}";
            Pending.Clear();
            SavedSelection = null;
            Held = null;
            _heldFrames = 0; _heldSel = 0; _heldMissing = 0;
            _heldRestore = false;
            _restoreIn = 0;
            _ucsWait = 0;
            _ucsArmed = false;
            GroundOverride = null;
            ShiftOverride = false;
            _lastWasFlag = false;
            _ui = null; _uiCreated = false; // made with the old world's EntityManager
            Seen.Clear();
            return s;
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
            var cs = Il2CppSystems.GameStateSystems.GameState.CommonState;
            Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "hb", ["time"] = Ecs.WorldTime(world).ElapsedTime, ["ts"] = UnityEngine.Time.timeScale,
                ["unemp"] = cs.unemployedValue, ["workers"] = cs.workerCount }));
        }

        public static void GuestTick(World world)
        {
            if (FromHost == null || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 5f;
            double host = (double)FromHost["time"];
            Plugin.Write($"sim time guest {Ecs.WorldTime(world).ElapsedTime:F2} host {host:F2} diff {Ecs.WorldTime(world).ElapsedTime - host:F2}s (host value up to 1 s old), timeScale guest {UnityEngine.Time.timeScale} host {(float)FromHost["ts"]}");
        }
    }

    /// <summary>
    /// Guest: the free-citizen and worker counts in the resource bar come from the host. The guest's own count uses
    /// the employment state of its citizens, which the snapshot does not carry (guest showed 7 free, host 5).
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.GameStateSystems.GameStateUpdateHandler), "UpdateCommonState")]
    internal static class GuestCommonStatePatch
    {
        private static void Postfix()
        {
            try
            {
                if (Plugin.Role != Role.Guest || !GuestPuppetSystem.Active || Heartbeat.FromHost == null) return;
                var hb = Heartbeat.FromHost;
                var cs = Il2CppSystems.GameStateSystems.GameState.CommonState; // static struct property: read-modify-write
                if (hb["unemp"] != null) cs.unemployedValue = (int)hb["unemp"];
                if (hb["workers"] != null) cs.workerCount = (int)hb["workers"];
                Il2CppSystems.GameStateSystems.GameState.CommonState = cs;
            }
            catch (Exception ex) { Guard.Report("GuestCommonStatePatch", ex); }
        }
    }

    /// <summary>Guest: send each shared-game command to the host instead of running it locally.</summary>
    public class GuestCaptureSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private Ecs.Query _build, _preview, _current;

        /// <summary>Test driver hook: actions run here, right after the game's UI input handler, where the game's
        /// own clicks create their commands (commands made earlier are cleared by the input handler).</summary>
        public static readonly System.Collections.Concurrent.ConcurrentQueue<Action<EntityManager>> Inject =
            new System.Collections.Concurrent.ConcurrentQueue<Action<EntityManager>>();

        private void Tick()
        {
            while (Inject.TryDequeue(out var act)) act(EntityManager);
            ActionCount.Count(EntityManager); // the guest's own clicks, before they are sent away
            if (Plugin.Net.Connected) { CaptureBuild(); SpellSync.GuestCapture(EntityManager); }
            if (!Commands.Forwarded.Any(EntityManager)) return;
            if (!Plugin.Net.Connected) return; // not connected: the guest plays alone, commands run locally
            // #124 (ANALYSE-par2a): the game reads a density/factor step entity in the same UnitCommandSystem update as the
            // drag view move; sent apart, the host may run them in different updates and the step is lost. Bundle one
            // unique pair of the same selection into the view message.
            var batch = new List<(Entity e, JObject msg)>();
            foreach (var e in Replay.Fresh(EntityManager)) batch.Add((e, Commands.Serialize(EntityManager, e)));
            var views = batch.FindAll(x => Replay.IsDragView(x.msg));
            var steps = batch.FindAll(x => Commands.Has((JArray)x.msg["c"], "UpdateFormationDensityCommand")
                                           || Commands.Has((JArray)x.msg["c"], "UpdateFormationFactorCommand"));
            bool pair = views.Count == 1 && steps.Count == 1 && JToken.DeepEquals(views[0].msg["sel"], steps[0].msg["sel"]);
            if (pair) views[0].msg["formationStep"] = steps[0].msg["c"].DeepClone();
            foreach (var (e, msg) in batch)
            {
                if (!pair || e != steps[0].e)
                {
                    msg["src"] = "guest";
                    Lat.Stamp(msg); // 0.4.6 item 3 (Ctrl046.cs)
                    if (Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState.isShiftPress) msg["shift"] = true;
                    bool sent = Plugin.Net.Send(Replay.Line(msg));
                    Plugin.Write($"guest -> host {(sent ? "sent" : "FAILED")}: {Replay.Line(msg)}");
                }
                if (!Commands.RunsOnBoth((JArray)msg["c"])) Ecs.Destroy(EntityManager, e); // market: also runs here
            }
        }

        /// <summary>
        /// The guest's own build click: send building type and preview position to the host and destroy the command,
        /// so the guest does not build locally (the host builds; the mirror then shows it here).
        /// </summary>
        private void CaptureBuild()
        {
            var em = EntityManager;
            if (_build == null)
            {
                _build = new Ecs.Query(Ecs.RO<Components.Commands.ConstructionCommands.ConstructionBuildCommand>());
                _preview = new Ecs.Query(Ecs.RO<Components.RawComponents.CurrentBuildingForConstruction>(), Ecs.RO<Unity.Transforms.LocalTransform>());
                _current = new Ecs.Query(Ecs.RO<Components.SingletonComponents.CurrentConstructionSingleton>());
            }
            TickReanchor(em);
            if (_cancel == null) _cancel = HostWall.CancelQuery();
            // the game's cancel steps back one wall point; a new choice drops the line. A cancelled line stayed in the
            // list and the next wall started at its old point (playtest 2026-11-29 #3)
            if (_cancel.Any(em) && _wallPoints.Count > 0)
            {
                    foreach (var c in _cancel.Entities(em))
                        if (Ecs.Has<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(em, c)) { if (_wallPoints.Count > 0) _wallPoints.RemoveAt(_wallPoints.Count - 1); }
                        else _wallPoints.Clear();
            }
            if (!_build.Any(em))
            {
                if (_wallPoints.Count > 0 && !SectionPreview(em)) _wallPoints.Clear(); // left wall mode (cancel)
                return;
            }
            int obj = !_current.Any(em) ? -1 : Ecs.Get<Components.SingletonComponents.CurrentConstructionSingleton>(em, _current.Single(em)).ObjectId.value;
            if (SectionPreview(em) && CaptureWall(em, obj)) return;
            // not allowed here or too expensive: let the guest's own build command run; the game shows its warning and
            // builds nothing (playtest 2026-11-29 #1: no message for the guest)
            if (Features.On("buildcheck") && !BuildState.Allowed(World))
            {
                Plugin.Write($"guest build click stays local, the game shows its warning ({BuildState.Last})");
                return;
            }
            if (CaptureFarm(em)) return;
            var previews = _preview.Entities(em);
            {
                // the preview is instantiated from the building's prefab, so it carries the building type. A tower over
                // a wall comes with preview copies of the wall pieces: take the preview that is not a wall piece
                var main = previews.Length > 0 ? previews[0] : Entity.Null;
                foreach (var pv in previews) if (!Ecs.Has<SectionBuildingM>(em, pv)) { main = pv; break; }
                if (main != Entity.Null && Ecs.Has<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, main))
                    obj = Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, main).value;
                if (obj >= 0 && previews.Length > 0)
                {
                    // send the ground CURSOR position: the construction system snaps the preview from it (sending the
                    // preview's own position put the host's building half a building off, 2026-11-25)
                    var p = Ecs.Get<Unity.Transforms.LocalTransform>(em, main).Position;
                    var g = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition;
                    var msg = new JObject { ["t"] = "build", ["obj"] = obj, ["x"] = g.x, ["z"] = g.y, ["px"] = p.x, ["pz"] = p.z };
                    if (Ecs.Has<Components.RawComponents.Orientation>(em, main)) // rotated with Q/E
                        msg["or"] = Ecs.Get<Components.RawComponents.Orientation>(em, main).value.ToString();
                    Plugin.Net.Send(Replay.Line(msg));
                    GhostBuild.Capture(em);
                    BuildSound(em, main, "building");
                    Plugin.Write($"guest -> host build: {Replay.Line(msg)}");
                }
                else Plugin.Write($"guest build click ignored (type {obj}, previews {previews.Length})");
            }
            Ecs.Destroy(em, _build);
        }

        private Ecs.QueryAny _cancel;
        private readonly List<JObject> _farm = new List<JObject>();
        private Entity _farmEntity;

        /// <summary>A farm is placed in several clicks: the farm, then its fields. The guest's clicks run here (its own
        /// previews); the last one is not run but sends all places to the host (playtest 2026-11-29 #17: only the host
        /// could place the fields).</summary>
        private bool CaptureFarm(EntityManager em)
        {
            var farm = BuildState.FarmEntity(World);
            var cur = BuildState.CurrentEntity(World);
            if (farm == Entity.Null || cur == Entity.Null || !Ecs.Exists(em, farm) || !Ecs.Has<FarmM>(em, farm)) return false;
            if (farm != _farmEntity) { _farm.Clear(); _farmEntity = farm; }
            int placed = cur == farm ? 0 : 1 + Ecs.BufLen<Components.FarmFieldElement>(em, farm); // the game's own count
            while (_farm.Count > placed) _farm.RemoveAt(_farm.Count - 1);
            if (_farm.Count < placed) { Plugin.Write($"guest farm: {placed} places already there, {_farm.Count} known: not sent"); return false; }
            var p = Ecs.Get<Unity.Transforms.LocalTransform>(em, cur).Position;
            var g = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition;
            var pt = new JObject { ["x"] = g.x, ["z"] = g.y, ["px"] = p.x, ["pz"] = p.z };
            if (Ecs.Has<Components.RawComponents.Orientation>(em, cur)) pt["or"] = Ecs.Get<Components.RawComponents.Orientation>(em, cur).value.ToString();
            _farm.Add(pt);
            // the places already taken: read from the game's own entities and to be met exactly by the host
            // (one field 5 units off overlapped the next and the host dropped the whole farm, playtest 2026-11-30 #4)
            if (placed > 0)
            {
                var at = new List<Entity> { farm };
                foreach (var fe in Ecs.Buf<Components.FarmFieldElement>(em, farm)) at.Add(fe.farmField);
                for (int i = 0; i < placed && i < at.Count; i++)
                {
                    if (!Ecs.Exists(em, at[i])) continue;
                    var fp = Ecs.Get<Unity.Transforms.LocalTransform>(em, at[i]).Position;
                    _farm[i]["px"] = fp.x; _farm[i]["pz"] = fp.z; _farm[i]["x"] = fp.x; _farm[i]["z"] = fp.z; _farm[i]["exact"] = true;
                    if (Ecs.Has<Components.RawComponents.Orientation>(em, at[i])) _farm[i]["or"] = Ecs.Get<Components.RawComponents.Orientation>(em, at[i]).value.ToString();
                }
            }
            int total = 1 + Ecs.Get<FarmM>(em, farm).farmData.Value.farmFieldCount;
            if (_farm.Count < total) return true; // runs locally: the next field's preview
            var msg = new JObject { ["t"] = "build", ["obj"] = Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, farm).value, ["pts"] = new JArray(_farm.ToArray()) };
            Plugin.Net.Send(Replay.Line(msg));
            GhostBuild.Capture(em);
            BuildSound(em, farm, "farm");
            Plugin.Write($"guest -> host farm: {Replay.Line(msg)}");
            Ecs.Destroy(em, _build);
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
            var previews = _preview.Entities(em);
            {
                if (previews.Length == 0) return false;
                foreach (var pv in previews) if (!Ecs.Has<SectionBuildingM>(em, pv)) return false;
                return true;
            }
        }

        private float _ignoreUntil;

        private bool CaptureWall(EntityManager em, int obj)
        {
            // the second click of the finishing double-click comes right after: not a new wall
            if (UnityEngine.Time.realtimeSinceStartup < _ignoreUntil) { Ecs.Destroy(em, _build); return true; }
            var g = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition;
            if (_wallPoints.Count == 0)
            {
                // wall type: the preview's id at the first click (afterwards the preview is the section piece)
                var previews = _preview.Entities(em);
                    if (previews.Length > 0 && Ecs.Has<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, previews[0]))
                        obj = Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, previews[0]).value;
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
            { var pv = _preview.Entities(em); BuildSound(em, pv.Length > 0 ? pv[0] : Entity.Null, "wall"); }
            Plugin.Write($"guest -> host wall: {Replay.Line(msg)}");
            Ecs.Destroy(em, _build); // not built here: the host builds it, the mirror shows it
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
            if (preview != Entity.Null && Ecs.Exists(em, preview) && Ecs.Has<BuildingBaseM>(em, preview))
            {
                var size = Ecs.Get<BuildingBaseM>(em, preview).value.Value.size;
                t = (int)size == 1 ? Audio.ActionAudioEventType.MediumBuild : (int)size == 2 ? Audio.ActionAudioEventType.BigBuild : Audio.ActionAudioEventType.SmallBuild;
            }
            var e = Ecs.Create(em);
            Ecs.Add(em, e, new Components.RawComponents.PlayActionAudioTask(t));
            Plugin.Write($"guest build sound {t} ({what})");
        }

        internal static void LocalCmd<T>(EntityManager em, int? param, Unity.Mathematics.float2? pos) where T : unmanaged
        {
            var types = new List<ComponentType> { Ecs.RW<Components.Commands.CommandDataTag>(), Ecs.RW<T>() };
            if (param.HasValue) types.Add(Ecs.RW<Components.Commands.CommandParameterData>());
            if (pos.HasValue) types.Add(Ecs.RW<Components.Commands.CommandGroundPositionData>());
            var e = Ecs.Create(em, types.ToArray());
            if (param.HasValue) Ecs.Set(em, e, Components.Commands.CommandParameterData.Get(param.Value));
            if (pos.HasValue) Ecs.Set(em, e, Components.Commands.CommandGroundPositionData.Get(pos.Value));
        }
    }

    internal static class BuildCapture { }

    /// <summary>Guest: local construction commands made where the game reads them.</summary>
    public class GuestInitCommandSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        public static int DropLine, Leave; // cancels left
        private Ecs.Query _previews;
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
                if (_previews == null) _previews = new Ecs.Query(Ecs.RO<Components.RawComponents.CurrentBuildingForConstruction>());
                if (_previews.Count(EntityManager) <= 1) { DropLine = 0; return; }
                GuestCaptureSystem.LocalCmd<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(EntityManager, null, null);
                DropLine--;
                _wait = 4;
            }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }
    }

    /// <summary>Guest: run the commands the host broadcasts (the host's own and the guest's echoed back).</summary>
    public class GuestApplySystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private void Tick()
        {
            ReplaySession.Check(World);
            Replay.Drain();
            Heartbeat.GuestTick(World);
            JoinCamera.Tick(World);
            if (GuestPuppetSystem.Active)
            {
                // the guest shows the host's results instead; only market commands also run here (their effects live
                // in the market system, not in mirrored components)
                while (Replay.Pending.Count > 0)
                {
                    var m = Replay.Pending.Dequeue();
                    if ((string)m["src"] == "host" && Commands.RunsOnBoth((JArray)m["c"])) Replay.ApplyLocal(EntityManager, m);
                    if ((string)m["src"] == "host") PrioLocal.HostCommand(EntityManager, m); // 0.4.6 item 4b (Ctrl046.cs)
                    else Lat.Echo(m); // 0.4.6 item 3
                }
                return;
            }
            if (Replay.Pending.Count == 0 || Replay.SavedSelection != null) return;
            Replay.ApplyOne(EntityManager, Replay.Pending.Dequeue());
        }
    }

    /// <summary>Host: broadcast the host's own commands; run one guest command per frame and broadcast it too.</summary>
    public class HostApplySystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private void Tick()
        {
            ReplaySession.Check(World);
            while (GuestCaptureSystem.Inject.TryDequeue(out var act)) act(EntityManager); // test driver: like a real click
            ActionCount.Count(EntityManager); // the host's own clicks, before the guest's commands are replayed here
            Replay.Drain();
            if (Plugin.Net.Connected) Heartbeat.HostTick(World);
            BossBarSync.HostTick();
            var own = Commands.Forwarded.Any(EntityManager) ? Replay.Fresh(EntityManager) : null;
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
                Lat.Applied(guestMsg);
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
            // a guest drag sends a preview command every frame; with the selection kept a frame longer the host
            // runs one every second frame: skip previews that a newer one of the same selection replaces
            while (guestMsg["formationStep"] == null && Replay.IsDragView(guestMsg) && Replay.Pending.Count > 0 && Replay.IsDrag(Replay.Pending.Peek())
                   && JToken.DeepEquals(Replay.Pending.Peek()["sel"], guestMsg["sel"]))
            {
                guestMsg = Replay.Pending.Dequeue();
                Replay.DragSkipped++;
            }
            Replay.ApplyOne(EntityManager, guestMsg);
            Replay.KeepForUnitCommands();
            Lat.Applied(guestMsg); // 0.4.6 item 3 (Ctrl046.cs)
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
        private static IntPtr _world; // em.m_EntityDataAccess: World wrappers are new objects each time (0.4.0)
        private static Ecs.Query _build, _preview;
        private static Ecs.QueryAny _cancel;

        /// <summary>Cancel, cancel-all or a new building choice (any of them).</summary>
        internal static Ecs.QueryAny CancelQuery() => new Ecs.QueryAny(new[] {
            Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(),
            Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionCancelTotalCommand>(),
            Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionSelectCommand>() });
        private static float _ignoreUntil;

        /// <summary>H2: a new world. Replaying stayed true when the load hit a running guest replay (the host's own
        /// wall points were then never recorded again).</summary>
        internal static void ResetForWorld()
        {
            Points.Clear();
            Obj = -1;
            Replaying = false;
            QuietUntil = 0f;
            _ignoreUntil = 0f;
        }

        /// <summary>The host's own click, made by the mod after a replay (H1): the same rule as Tick.</summary>
        internal static void Mirror(int obj, Unity.Mathematics.float2 g)
        {
            if (Points.Count == 0) Obj = obj;
            bool same = Points.Count > 0 && Unity.Mathematics.math.distance(Points[Points.Count - 1], g) < 1f;
            if (Points.Count >= 2 && same) { Points.Clear(); _ignoreUntil = UnityEngine.Time.realtimeSinceStartup + 0.4f; Plugin.Write("host wall line finished (deferred click)"); return; }
            if (!same) Points.Add(g);
            Plugin.Write($"host wall point {Points.Count}: {g} (deferred click)");
        }

        public static void Tick(EntityManager em)
        {
            if (Replaying) return;
            if (_world != em.m_EntityDataAccess)
            {
                _world = em.m_EntityDataAccess;
                Points.Clear();
                _build = new Ecs.Query(Ecs.RO<Components.Commands.ConstructionCommands.ConstructionBuildCommand>());
                _preview = new Ecs.Query(Ecs.RO<Components.RawComponents.CurrentBuildingForConstruction>());
                _cancel = CancelQuery();
            }
            if (_cancel.Any(em) && Points.Count > 0)
                    foreach (var c in _cancel.Entities(em))
                        if (Ecs.Has<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(em, c)) { if (Points.Count > 0) Points.RemoveAt(Points.Count - 1); }
                        else Points.Clear();
            bool section = false;
            int obj = -1;
            var ps = _preview.Entities(em);
            {
                section = ps.Length > 0;
                foreach (var p in ps) if (!Ecs.Has<SectionBuildingM>(em, p)) { section = false; break; }
                if (section && Ecs.Has<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, ps[0])) obj = Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, ps[0]).value;
            }
            if (!section) { Points.Clear(); return; }
            if (!_build.Any(em) || UnityEngine.Time.realtimeSinceStartup < _ignoreUntil) return;
            var g = GroundOverridePatch.RealGround;
            if (Points.Count == 0) Obj = obj;
            bool same = Points.Count > 0 && Unity.Mathematics.math.distance(Points[Points.Count - 1], g) < 1f;
            if (Points.Count >= 2 && same) { Points.Clear(); _ignoreUntil = UnityEngine.Time.realtimeSinceStartup + 0.4f; return; } // finished
            if (!same) Points.Add(g);
            Plugin.Write($"host wall point {Points.Count}: {g}");
        }
    }

    /// <summary>Host: create guest time commands (pause, speed) right before the game's time system reads them.</summary>
    public class HostInitCommandSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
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
            return e != Entity.Null && Ecs.Has<Components.RawComponents.Orientation>(em, e)
                ? Ecs.Get<Components.RawComponents.Orientation>(em, e).value.ToString() : null;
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
            ReplayActive = _build != null || _wall != null;
            ClickActive = _click != null;
            PendingDeferred = _deferred.Count;
        }

        private Ecs.QueryAny _foreign;
        private Ecs.Query _hostBuildClick;
        private int _hostObj = -1, _moves;
        private List<Entity> _hostSelection;

        /// <summary>
        /// While a guest building is replayed the host's own construction commands are dropped. The construction system
        /// reads a command only if there is exactly ONE (HasSingleton): with the host's mouse over the map there were
        /// two move commands, neither counted, and the building went to the host's mouse (playtest 2026-11-29 #1).
        /// </summary>
        private void DropForeign(EntityManager em)
        {
            if (_foreign == null)
                _foreign = new Ecs.QueryAny(new[] {
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionMoveCommand>(),
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(),
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionDrawCommand>(),
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionRotateCommand>(),
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionSelectCommand>(),
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(),
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionCancelTotalCommand>() });
            // H1: the mod's own commands from an earlier frame stay mod commands; everything else is the host's UI
            Own.RemoveWhere(e => !Ecs.Exists(em, e));
            foreach (var f in _foreign.Entities(em))
            {
                if (!Own.Remove(f)) DeferLocal(em, f);
                Ecs.Destroy(em, f);
            }
        }

        // ---- H1 (REVIEW-0.4.1 Hoch 1): a host click during a running replay was destroyed with the rest of the
        // construction commands and lost without a word. The preview in the host's hand is the guest's while a replay
        // runs, so the click must not run there: it is saved here (kind, parameter, the host's own ground position under
        // the mouse, the host's own preview orientation) and made once the host's own building or wall line is back.
        // Mouse moves and draw frames are not saved: the host's mouse makes them again every frame.

        /// <summary>Command entities this class made (they are no host clicks).</summary>
        private static readonly HashSet<Entity> Own = new HashSet<Entity>();
        private readonly Queue<JObject> _deferred = new Queue<JObject>();
        private JObject _click;
        private int _clickStep, _clickRot = -1, _clickObj = -1, _settle;
        private bool _clickSection;
        private string _hostOr; // the host's preview orientation (at replay start, then its deferred rotations)
        private int _gen = -1;
        public static int Deferred, DeferredReplayed, DeferredDropped, ReplayStarts, ReplayStartFrame = -1, PendingDeferred;
        public static bool ReplayActive, ClickActive;
        public static string LastDeferred = "", LastReplayed = "";
        /// <summary>Test only (Plugin.TestMode, TestApiBuild "bldhold"): Hold starts no new replay, Freeze also stops a
        /// running one where it is (both: the bot loads another save while guest state is queued or a replay runs).</summary>
        public static bool TestHold, TestFreeze;

        private string Context()
        {
            if (_click != null) return "click";
            if (_hostFarm != null || _build != null && _build["keep"] != null) return "farm";
            if (_wall != null && _wall["keep"] != null) return "line";
            if (_hostWall != null) return "wall";
            if (_hostObj >= 0) return "building";
            return "none";
        }

        private void DeferLocal(EntityManager em, Entity f)
        {
            string kind = Ecs.Has<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(em, f) ? "build"
                : Ecs.Has<Components.Commands.ConstructionCommands.ConstructionRotateCommand>(em, f) ? "rotate"
                : Ecs.Has<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(em, f) ? "cancel"
                : Ecs.Has<Components.Commands.ConstructionCommands.ConstructionCancelTotalCommand>(em, f) ? "canceltotal"
                : Ecs.Has<Components.Commands.ConstructionCommands.ConstructionSelectCommand>(em, f) ? "select" : null;
            if (kind == null) return; // move or draw: the host's mouse, made again every frame
            int? param = Ecs.TryGet<Components.Commands.CommandParameterData>(em, f, out var p) ? p.parameter : (int?)null;
            var g = GroundOverridePatch.RealGround; // the host's own mouse (PlayerInputSystem postfix), not the override
            string ctx = Context();
            string what = _wall != null ? (_wall["keep"] != null ? "host line" : "guest wall") : _build != null ? (_build["keep"] != null ? "host farm" : "guest building") : _click != null ? "deferred click" : "?";
            string desc = $"{kind}{(param.HasValue ? " " + param.Value : "")} at ({g.x:0.0}, {g.y:0.0}), context {ctx}, frame {UnityEngine.Time.frameCount}, during {what}";
            if (kind == "build" && ctx == "farm")
            {
                // the host's farm is put away or set up again by the mod: a click there is not mapped (known limit)
                DeferredDropped++;
                LastDeferred = "dropped " + desc;
                Plugin.Write($"build replay: host click dropped ({desc}): the host's farm is being put away or set up again");
                return;
            }
            var item = new JObject { ["k"] = kind, ["x"] = g.x, ["z"] = g.y, ["f"] = UnityEngine.Time.frameCount, ["ctx"] = ctx };
            if (param.HasValue) item["p"] = param.Value;
            if (kind == "build" && _hostOr != null) item["or"] = _hostOr;
            if (kind == "rotate" && _hostOr != null)
            {
                int i = OrientationIndex(_hostOr);
                if (i >= 0) _hostOr = OrientationCycle[(i + (param.HasValue && param.Value < 0 ? 3 : 1)) % 4];
            }
            else if (kind != "build") _hostOr = null; // another building or none: its orientation is not known here
            _deferred.Enqueue(item);
            Deferred++;
            LastDeferred = desc;
            Plugin.Write($"build replay: host click deferred ({desc}); made after the host's own construction is back ({_deferred.Count} waiting)");
        }

        /// <summary>Kinds that are made in one frame; a build click gets its own frames in TickClick.</summary>
        private void StartClick(EntityManager em, JObject item)
        {
            _click = item;
            _clickStep = 0;
            _clickRot = -1;
            _clickObj = BuildState.CurrentObject(World);
            _clickSection = false;
            if ((string)item["k"] == "build")
            {
                _previewQ ??= new Ecs.Query(Ecs.RO<Components.RawComponents.CurrentBuildingForConstruction>());
                var ps = _previewQ.Entities(em);
                _clickSection = ps.Length > 0;
                foreach (var e in ps) if (!Ecs.Has<SectionBuildingM>(em, e)) { _clickSection = false; break; }
                // a wall line with points has no single preview entity (CurrentObject -1): the line's wall is the host's
                if (_clickObj < 0 && _clickSection && HostWall.Points.Count > 0 && HostWall.Obj >= 0) _clickObj = HostWall.Obj;
                if (_clickObj < 0)
                {
                    // the host had nothing of its own in hand: the click could only have hit the guest's preview
                    DeferredDropped++;
                    Plugin.Write($"build replay: deferred host click dropped: build at ({(float)item["x"]:0.0}, {(float)item["z"]:0.0}) (frame {(int)item["f"]}), the host holds no building of its own");
                    _click = null;
                    return;
                }
            }
            HostWall.Replaying = true; // the mod's command, not a new host click: HostWall.Mirror records the wall point
            TickClick(em);
        }

        private void TickClick(EntityManager em)
        {
            var item = _click;
            string k = (string)item["k"];
            int? param = item["p"] != null ? (int)item["p"] : (int?)null;
            var g = new Unity.Mathematics.float2((float)item["x"], (float)item["z"]);
            if (k != "build")
            {
                if (_clickStep++ == 0)
                {
                    if (k == "rotate") Cmd<Components.Commands.ConstructionCommands.ConstructionRotateCommand>(em, param, null);
                    else if (k == "cancel") { Cmd<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(em, param, null); if (HostWall.Points.Count > 0) HostWall.Points.RemoveAt(HostWall.Points.Count - 1); }
                    else if (k == "canceltotal") { Cmd<Components.Commands.ConstructionCommands.ConstructionCancelTotalCommand>(em, param, null); HostWall.Points.Clear(); }
                    else if (k == "select") { Cmd<Components.Commands.ConstructionCommands.ConstructionSelectCommand>(em, param, null); HostWall.Points.Clear(); }
                    return;
                }
                EndClick($"{k}{(param.HasValue ? " " + param.Value : "")} (frame {(int)item["f"]})");
                return;
            }
            DropForeign(em); // the host's mouse makes its own move commands (HasSingleton); new host clicks wait their turn
            Replay.GroundOverride = g; // wall drawing reads the cursor from the input state
            if (!_clickSection)
            {
                // the host's own orientation first (one step per frame, as in the guest replay)
                if (_clickRot < 0)
                {
                    int cur = OrientationIndex(PreviewOrientation(em)), want = OrientationIndex((string)item["or"]);
                    _clickRot = cur < 0 || want < 0 ? 0 : (want - cur + 4) % 4;
                }
                if (_clickRot > 0) { Cmd<Components.Commands.ConstructionCommands.ConstructionRotateCommand>(em, 1, null); _clickRot--; return; }
            }
            int s = _clickStep++;
            if (_clickSection)
            {
                // like one point of TickWall: move, pressed (draw) three frames, release (build)
                if (s == 0) Cmd<Components.Commands.ConstructionCommands.ConstructionMoveCommand>(em, null, g);
                else if (s <= 3) Cmd<Components.Commands.ConstructionCommands.ConstructionDrawCommand>(em, null, null);
                else if (s == 4) Cmd<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(em, null, null);
                else if (s >= 6)
                {
                    HostWall.Mirror(_clickObj, g);
                    EndClick($"wall point at ({g.x:0.0}, {g.y:0.0}) (frame {(int)item["f"]}, wall {_clickObj}, line {HostWall.Points.Count} points)");
                }
                return;
            }
            if (s <= 1) { Cmd<Components.Commands.ConstructionCommands.ConstructionMoveCommand>(em, null, g); return; }
            if (s == 2)
            {
                var at = PreviewPos(em);
                Cmd<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(em, null, null);
                HostMirrorSystem.SoonUntil = UnityEngine.Time.realtimeSinceStartup + 0.6f;
                item["at"] = at.HasValue ? $"({at.Value.x:0.0}, {at.Value.y:0.0})" : "none";
                item["ok"] = BuildState.Allowed(World); // before the click (after it the new building blocks its own place)
                return;
            }
            if (s >= 4)
                EndClick($"build at ({g.x:0.0}, {g.y:0.0}) (frame {(int)item["f"]}, building {_clickObj}, orientation {(string)item["or"] ?? "kept"}, preview at {(string)item["at"]}, allowed before the click {(bool?)item["ok"]})");
        }

        private void EndClick(string desc)
        {
            Replay.GroundOverride = null;
            HostWall.Replaying = false;
            _click = null;
            _settle = 1;
            DeferredReplayed++;
            LastReplayed = desc;
            Plugin.Write($"build replay: deferred host click replayed: {desc}; {_deferred.Count} more waiting");
        }

        private Ecs.Query _previewQ;
        private Ecs.QueryAny _hostClicks;

        private void ResetForWorld()
        {
            if (_gen >= 0 && (_build != null || _wall != null || _click != null || _deferred.Count > 0 || _hostWall != null || _hostFarm != null))
                Plugin.Write($"world change: dropped stale build replay (guest building {_build != null}, wall {_wall != null}, host wall kept {_hostWall != null}, host farm kept {_hostFarm != null}, deferred host clicks {_deferred.Count}, click running {_click != null})");
            _gen = ReplaySession.WorldGen;
            _build = null; _wall = null; _click = null;
            _deferred.Clear();
            _hostWall = null; _hostFarm = null; _hostSelection = null;
            _hostObj = -1; _hostOr = null;
            _putAway = 0; _settle = 0; _step = 0; _wallStep = 0; _rotLeft = -1; _rotBack = 0; _moves = 0; _point = 0; _wait = 0; _tries = 0;
            Own.Clear();
        }

        private void BeginReplay(EntityManager em)
        {
            // what the host itself is placing and has selected, to give it back afterwards
            _hostObj = BuildState.CurrentObject(World);
            _hostOr = _hostObj >= 0 ? PreviewOrientation(em) : null;
            bool guestJob = _wall != null ? _wall["keep"] == null : _build != null && _build["keep"] == null;
            if (guestJob) { ReplayStarts++; ReplayStartFrame = UnityEngine.Time.frameCount; }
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
            if (_hostObj >= 0 && hf != Entity.Null && Ecs.Exists(em, hf) && Ecs.Has<FarmM>(em, hf) && BuildState.CurrentEntity(World) != hf)
            {
                // the host has a farm (and fields) down but not finished
                var at = new List<Entity> { hf };
                foreach (var fe in Ecs.Buf<Components.FarmFieldElement>(em, hf)) at.Add(fe.farmField);
                var pts = new JArray();
                foreach (var e in at)
                {
                    if (!Ecs.Exists(em, e)) continue;
                    var fp = Ecs.Get<Unity.Transforms.LocalTransform>(em, e).Position;
                    var pt = new JObject { ["x"] = fp.x, ["z"] = fp.z, ["px"] = fp.x, ["pz"] = fp.z, ["exact"] = true };
                    if (Ecs.Has<Components.RawComponents.Orientation>(em, e)) pt["or"] = Ecs.Get<Components.RawComponents.Orientation>(em, e).value.ToString();
                    pts.Add(pt);
                }
                HeldView.Capture(em);
                _hostFarm = new JObject { ["t"] = "build", ["obj"] = _hostObj, ["pts"] = pts, ["keep"] = true };
                _putAway = 30;
                Plugin.Write($"host is placing a farm ({pts.Count} places): put away for the guest's building, set up again afterwards");
            }
            _hostSelection = new List<Entity>();
            _hostSelection.AddRange(Commands.Selected.Entities(em));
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
            else if (_hostSelection != null && !Commands.Selected.Any(em))
                foreach (var e in _hostSelection) if (Ecs.Exists(em, e)) Ecs.Add<Components.RawComponents.Selected>(em, e);
            _hostObj = -1;
            _hostSelection = null;
            _settle = 3; // H1: deferred host clicks wait until the host's own building is in its hand again
        }

        private Unity.Mathematics.float2? PreviewPos(EntityManager em)
        {
            var e = BuildState.CurrentEntity(World);
            if (e == Entity.Null || !Ecs.Has<Unity.Transforms.LocalTransform>(em, e)) return null;
            var t = Ecs.Get<Unity.Transforms.LocalTransform>(em, e).Position;
            return new Unity.Mathematics.float2(t.x, t.z);
        }

        private void Tick()
        {
            ReplaySession.Check(World);
            if (_gen != ReplaySession.WorldGen) ResetForWorld();
            ResearchWindowSync.HostTick();
            QuietBuildOverlayPatch.Tick(EntityManager);
            ResearchMark.Tick();
            SelectionHandoff.Tick(EntityManager, true, Replay.SavedSelection != null || HostWall.Replaying);
            // 0.4.2: at most one time command per frame. Two in one frame (the guest's forwarded ToggleWindow next to
            // ours, zs76 2026-12-18) and the game's time system runs neither, so the guest's research window paused nobody.
            bool timeMade = false;
            if (ResearchWindowSync.ToggleNeeded)
            {
                ResearchWindowSync.ToggleNeeded = false;
                if (Features.On("timelog")) Plugin.Write($"timelog: ToggleWindow command made (guestOpen={ResearchWindowSync.GuestOpen})");
                Cmd<Components.Commands.TimeControlCommand>(EntityManager, (int)Utility.EnumsStorage.TimeScaleTaskType.ToggleWindow, null);
                timeMade = true;
            }
            while (!timeMade && Queue.Count > 0)
            {
                var msg = Queue.Dequeue();
                // the guest's own ToggleWindow: the guest's window report (rwin) makes the host's one
                if (ResearchWindowSync.IsGuestToggleWindow(msg)) { Plugin.Write("guest ToggleWindow time command dropped: the window report pauses the host"); continue; }
                var e = Commands.Create(EntityManager, (JArray)msg["c"], out string summary);
                Plugin.Write($"applied guest time command {e} in init phase: {summary}");
                timeMade = true;
            }
            var em = EntityManager;
            // test only: keep queued guest state, or the running replay, where it is (world change tests)
            if (Plugin.TestMode && TestFreeze && (_wall != null || _build != null)) { DropForeign(em); return; }
            if (Plugin.TestMode && (TestHold || TestFreeze) && _wall == null && _build == null && _click == null) return;
            // H1: a host click saved during the last replay, once the host's own construction is back (before further
            // guest buildings: the host clicked first)
            if (_click != null) { TickClick(em); return; }
            // the host's line waited for guest buildings that are gone now (connection change dropped them): set it up
            if (_wall == null && _build == null && _hostWall != null && Builds.Count == 0 && Walls.Count == 0) { Walls.Enqueue(_hostWall); _hostWall = null; }
            if (_wall == null && _build == null && _deferred.Count > 0 && _hostWall == null && _hostFarm == null
                && !(Walls.Count > 0 && Walls.Peek()["keep"] != null) && !(Builds.Count > 0 && Builds.Peek()["keep"] != null))
            {
                if (_settle > 0) { _settle--; return; }
                // a fresh host click (not a mouse move) is read by the game this frame first
                _hostClicks ??= new Ecs.QueryAny(new[] {
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionBuildCommand>(),
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionRotateCommand>(),
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionSelectCommand>(),
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionCancelCommand>(),
                    Ecs.Ti<Components.Commands.ConstructionCommands.ConstructionCancelTotalCommand>() });
                if (_hostClicks.Any(em)) foreach (var c in _hostClicks.Entities(em)) if (!Own.Contains(c)) return;
                StartClick(em, _deferred.Dequeue());
                return;
            }
            // The host click from AfterInput belongs to the current preview. Let ConstructionSystem
            // consume it before BeginReplay changes that preview and DropForeign clears the commands.
            if (_wall == null && _build == null && (Walls.Count > 0 || Builds.Count > 0))
            {
                _hostBuildClick ??= new Ecs.Query(Ecs.RO<Components.Commands.ConstructionCommands.ConstructionBuildCommand>());
                if (_hostBuildClick.Any(em))
                {
                    if (Plugin.TestMode) Plugin.Write("build replay: waiting for pending host click");
                    return;
                }
            }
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

        private static void Cmd<T>(EntityManager em, int? param, Unity.Mathematics.float2? pos) where T : unmanaged
        {
            var types = new List<ComponentType> { Ecs.RW<Components.Commands.CommandDataTag>(), Ecs.RW<T>() };
            if (param.HasValue) types.Add(Ecs.RW<Components.Commands.CommandParameterData>());
            if (pos.HasValue) types.Add(Ecs.RW<Components.Commands.CommandGroundPositionData>());
            var e = Ecs.Create(em, types.ToArray());
            if (param.HasValue) Ecs.Set(em, e, Components.Commands.CommandParameterData.Get(param.Value));
            if (pos.HasValue) Ecs.Set(em, e, Components.Commands.CommandGroundPositionData.Get(pos.Value));
            Own.Add(e); // H1: DropForeign does not take it for a host click
        }
    }

    /// <summary>Both: put the local player's selection back after the game processed a replicated command.</summary>
    public class RestoreSelectionSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        protected override void OnUpdate()
        {
            try { ReplaySession.Check(World); Replay.Restore(EntityManager); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }
    }
}
