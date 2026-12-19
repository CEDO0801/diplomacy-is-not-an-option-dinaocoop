using System.Collections.Generic;
using DinaoCoop.Json;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>
    /// Playtest 0.3.7 #21: the guest selected a unit, the host still had it selected, and the host's next click sent it
    /// back. Now whoever selects a unit last has it: each side reports units it newly selected ({"t":"sel"}), the
    /// other side deselects them (also in a selection the host saved while replaying a guest command).
    /// </summary>
    internal static class SelectionHandoff
    {
        public static readonly Queue<JObject> Incoming = new Queue<JObject>();
        private static readonly HashSet<Entity> _last = new HashSet<Entity>();
        private static int _logs;
        public static int Sent, Dropped;

        private static bool On => Features.On("selhand");

        /// <summary>Both roles, every frame in a game. busy: the host borrows its selection right now (replay).</summary>
        public static void Tick(EntityManager em, bool host, bool busy)
        {
            if (!On || Plugin.Net == null || !Plugin.Net.Connected) { Incoming.Clear(); return; }
            bool changed = false;
            while (Incoming.Count > 0) changed |= Apply(em, host, Incoming.Dequeue());
            if (changed) Il2CppSystems.GameStateSystems.GameStateUpdateTasksUtility.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Selection);
            if (busy) return; // the borrowed selection is the guest's, not the host's own

            var now = new HashSet<Entity>();
            foreach (var e in Commands.Selected.Entities(em)) if (Ecs.Has<Components.Unit>(em, e)) now.Add(e);
            var ids = new JArray();
            foreach (var e in now) if (!_last.Contains(e)) ids.Add(host ? Commands.ToWire(e) : Commands.OutId(e));
            _last.Clear();
            foreach (var e in now) _last.Add(e);
            if (ids.Count == 0) return;
            Sent++;
            if (_logs++ < 30) Plugin.Write($"selection: {ids.Count} unit(s) newly selected, telling the partner to let go of them");
            Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "sel", ["ids"] = ids }));
        }

        private static bool Apply(EntityManager em, bool host, JObject msg)
        {
            int n = 0;
            foreach (var id in (JArray)msg["ids"])
            {
                var e = host ? Commands.FromWire((string)id) : (Commands.InMapper != null ? Commands.InMapper((string)id) : Commands.FromWire((string)id));
                if (e == Entity.Null || !Ecs.Exists(em, e)) continue;
                _last.Remove(e);
                if (Replay.SavedSelection != null && Replay.SavedSelection.Remove(e)) n++;
                if (host && Replay.SavedSelection != null) continue; // Selected now marks the guest's borrowed selection
                if (Deselect(em, e)) n++;
            }
            Dropped += n;
            if (n > 0 && _logs++ < 30) Plugin.Write($"selection: partner took {n} unit(s), deselected them here");
            return n > 0;
        }

        private static bool Deselect(EntityManager em, Entity u)
        {
            if (!Ecs.Has<Components.RawComponents.Selected>(em, u)) return false;
            Ecs.Remove<Components.RawComponents.Selected>(em, u);
            // 0.4.0: Selectable is not blittable in the interop: only its selectionEntity field, read raw
            if (Mirror.HasT<Components.Selectable>(em, u))
            {
                var ring = Mirror.Field<Components.Selectable, Entity>(em, u, "selectionEntity");
                if (ring.m_RawData != 0 && Ecs.Exists(em, ring) && Ecs.Has<Components.SelectableState>(em, ring)) Ecs.Set(em, ring, new Components.SelectableState());
            }
            return true;
        }
    }
}
