using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using DinaoCoop.Json;
using Unity.Entities;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// The green formation circles while a player drags a move order with the right button (playtest 2026-11-28 #12).
    /// The game draws them with a pool of view entities (FormationViewPriority, ObjectId 297) that only the host's
    /// unit command system fills, also for the guest's drag (its move commands run on the host). The host sends the
    /// visible ones (10/s, fast channel) and the guest copies them onto its own pool, made from the same prefab.
    /// </summary>
    internal class FormationMirror : MonoBehaviour
    {
        // 0.4.0: ECS work no longer runs in MonoBehaviour.Update (only valid in system context). The logic runs as Driver
        // handlers (Register); the MonoBehaviour stays empty only so that Plugin.cs (RegisterTypeInIl2Cpp/AddComponent)
        // still compiles, and can be dropped there.
        public FormationMirror(IntPtr p) : base(p) { }

        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        // the prefab query needs no IncludePrefab: Prefab is named in it (Entities rule, im Spiel nicht geprüft)
        // made on first use: Ecs.RO<T> needs the loaded type list (Register runs in Plugin.Load, before it)
        private static Ecs.Query _views, _prefabs;
        private static IntPtr _world;
        // r78 (REVIEW-0.4.1 #7): the game world is told apart by pointer and World.SequenceNumber (a pointer can come back
        // for a new world), and the pool remembers the world its copies were made in
        private static ulong _worldSeq, _poolSeq;
        private static IntPtr _poolWorld;
        private static float _next;
        private static int _emptySends = 3; // the empty list (all circles gone) goes out 3 times: fast channel may drop one
        private static readonly List<Entity> _pool = new List<Entity>();
        private static Entity _prefab;
        private static int _logged, _dragUpdates, _dragLogs;
        private static float _dragStart, _lastChange, _maxGap, _burstEnd;
        private static int _burstN; private static bool _burstDone;
        // _lastSent: the host's last list as text (compared and sent, one conversion per tick). _lastFv is only kept for
        // TestApiUnits (reads it by reflection, "lastFvLen"): since r78 the number of shown circles as text; the guest
        // compares the numbers (_lastList) instead of turning every list into text again
        private static string _lastFv, _lastSent;
        private static JArray _lastList;
        // 0.4.1 z14 (REVIEW-041 #4): fv goes over the unreliable channel. Every preview carries a sequence number (older
        // ones arriving late are dropped) and shown copies expire on the guest when nothing came for 1.5 s (the host
        // sends shown circles at least twice a second), so a lost "all gone" cannot leave circles standing.
        // r78 (REVIEW-0.4.1 #7): strictly rising within one connection (a much later packet no longer resets it); a new
        // connection (Plugin.Net.Connection, reconnects included) starts at 0 again, the host may be a new process
        private static long _seq, _lastSeq;
        private static int _seqConn = -1;
        private static float _lastRx;
        private static int _shownNow;
        private static float _resendAt;
        private const int ViewObjectId = 297;

        /// <summary>Host reads the views after the game's unit command system filled them (SimLast); the guest writes its
        /// pool before the transform pass (BeforeTransforms), like the old Update before the frame's systems.</summary>
        public static void Register()
        {
            Driver.On(Slot.SimLast, 500, "FormationMirror.Host", w => { if (Ready(w) && Plugin.Role == Role.Host) HostTick(w.EntityManager); });
            Driver.On(Slot.BeforeTransforms, 300, "FormationMirror.Guest", w => { if (Ready(w) && Plugin.Role == Role.Guest) GuestTick(w); else RemoveLeftovers(w); });
        }

        /// <summary>Guest left the session (or the mirror is off) while its copies still exist: the world they were made
        /// in destroys them (r78, REVIEW-0.4.1 #7; before they were hidden and forgotten, so a second join in the same
        /// world made new ones on top). Only the mirror's own copies, never the game's views. This runs for every world
        /// with a transform pass; any other world leaves the list alone, nothing of it can be reached from there.</summary>
        private static void RemoveLeftovers(World w)
        {
            if (_pool.Count == 0) return;
            bool mine;
            try { mine = w != null && w.Pointer == _poolWorld && w.SequenceNumber == _poolSeq; }
            catch (Exception) { return; } // a world that cannot say which one it is, is not treated as the pool's
            if (!mine) return;
            try
            {
                var em = w.EntityManager;
                int gone = 0;
                foreach (var e in _pool)
                {
                    if (!Ecs.Exists(em, e)) continue;
                    Ecs.Destroy(em, e); gone++;
                }
                Plugin.Write($"formation mirror: removed {gone} of {_pool.Count} copies (left or off)");
            }
            catch (Exception ex) { Guard.Report("FormationMirror.RemoveLeftovers", ex); }
            _pool.Clear(); _lastFv = null; _lastList = null; _dragUpdates = 0; _shownNow = 0;
        }

        private static bool Ready(World w)
        {
            if (Plugin.Role == Role.Off || Plugin.Net == null || !Plugin.Net.Connected || w == null
                || w.Pointer != Runner.GameWorld || Runner.GameWorld == IntPtr.Zero
                || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "GameWorld") return false;
            if (!Ecs.TypesLoaded) return false;
            // r78: the pool is not cleared here any more. It stays with its own world (RemoveLeftovers, GuestTick)
            ulong seq = w.SequenceNumber;
            if (_world != w.Pointer || _worldSeq != seq) { _world = w.Pointer; _worldSeq = seq; _prefab = new Entity(); }
            _views ??= new Ecs.Query(Ecs.RO<Components.FormationViewPriority>(), Ecs.RO<LocalTransform>());
            _prefabs ??= new Ecs.Query(Ecs.RO<ObjectId>(), Ecs.RO<Prefab>());
            return Features.On("formation");
        }

        private static float R(float v) => (float)Math.Round(v, 2);

        private static void HostTick(EntityManager em)
        {
            if (!HostSnapshotSystem.GuestReady || Time.realtimeSinceStartup < _next) return;
            // playtest 0.3.1 #25: at 10/s the guest's preview turned in steps while dragging. Now every frame in which
            // it changed (big formations at most 20/s); unchanged ones are not sent again
            bool fast = Features.On("fvfast");
            _next = Time.realtimeSinceStartup + (fast ? 0f : 0.1f);
            var list = new JArray();
            foreach (var e in _views.Entities(em))
            {
                // 0.4.0: LocalTransform has one uniform scale (was NonUniformScale x/z). The wire keeps 3 values: s, s, s
                var lt = Ecs.Get<LocalTransform>(em, e);
                float s = lt.Scale;
                if (s == 0) continue;
                // 6.7 (ShowFormationCursorJob IL): shown = PostTransformMatrix Scale(worldSize.x, worldSize.y, 1), hidden = Scale(0);
                // LocalTransform.Scale stays 1. Only shown views go out, with the PTM diagonal (indices 27-29)
                float3 pd = new float3(1, 1, 1);
                if (Ecs.Has<PostTransformMatrix>(em, e))
                {
                    var m = Ecs.Get<PostTransformMatrix>(em, e).Value;
                    pd = new float3(m.c0.x, m.c1.y, m.c2.z);
                    if (math.abs(pd.x) < 1e-4f) continue;
                }
                var p = lt.Position;
                var q = lt.Rotation.value;
                var vp = Ecs.Get<Components.FormationViewParameters>(em, e).Value;
                var dp = Ecs.Get<Components.FormationDrawParameters>(em, e).Value;
                var mc = Ecs.Get<Components.FormationViewMainColor>(em, e).Value;
                var bc = Ecs.Get<Components.FormationViewBackColor>(em, e).Value;
                float al = Ecs.Get<Components.FormationViewAlphaMul>(em, e).Value;
                list.Add(new JArray(R(p.x), R(p.y), R(p.z), R(q.x), R(q.y), R(q.z), R(q.w), R(s), R(s), R(s),
                    R(vp.x), R(vp.y), R(vp.z), R(vp.w), R(dp.x), R(dp.y), R(dp.z), R(dp.w),
                    R(mc.x), R(mc.y), R(mc.z), R(mc.w), R(bc.x), R(bc.y), R(bc.z), R(bc.w), R(al), R(pd.x), R(pd.y), R(pd.z)));
                if (list.Count >= 150) break;
            }
            if (list.Count == 0)
            {
                // a circle went from shown to hidden: the guest must hide its copies too (else the last one stays)
                if (_emptySends >= 3) return;
                _emptySends++;
                _lastSent = null;
                _next = Time.realtimeSinceStartup + 0.15f;
                Plugin.Net.SendFast(Replay.Line(new JObject { ["t"] = "fv", ["n"] = ++_seq, ["v"] = list }));
                return;
            }
            _emptySends = 0;
            // r78 (REVIEW-0.4.1 #7): the list becomes text once per tick. That text is what "unchanged" is compared on and
            // it goes into the line as it is (same bytes as Replay.Line of { t, n, v } gave: compact, this key order)
            string body = list.ToString(Formatting.None);
            if (fast)
            {
                if (body == _lastSent && Time.realtimeSinceStartup < _resendAt) return; // resend a still one twice a second
                _lastSent = body;
                _resendAt = Time.realtimeSinceStartup + 0.5f;
                if (list.Count > 60) _next = Time.realtimeSinceStartup + 0.05f;
            }
            Plugin.Net.SendFast("{\"t\":\"fv\",\"n\":" + (++_seq).ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"v\":" + body + "}");
        }

        /// <summary>Test aid: the same numbers in both lists (counts preview changes without a JSON conversion).</summary>
        private static bool SameList(JArray a, JArray b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = (JArray)a[i]; var y = (JArray)b[i];
                if (x.Count != y.Count) return false;
                for (int k = 0; k < x.Count; k++)
                    if ((float)x[k] != (float)y[k]) return false;
            }
            return true;
        }

        private static void GuestTick(World w)
        {
            var em = w.EntityManager;
            JObject latest = null;
            float nowRx = Time.realtimeSinceStartup;
            int conn = Plugin.Net?.Connection ?? 0; // z14w: Role can be Guest before Net exists
            if (conn != _seqConn)
            {
                // new connection: the count starts again. What is still queued may be from the old one and cannot be
                // compared, so it is dropped (a shown preview comes again within 0.5 s, an empty one 3 times)
                _seqConn = conn; _lastSeq = 0;
                while (Incoming.TryDequeue(out _)) { }
            }
            while (Incoming.TryDequeue(out var m))
            {
                long n = m["n"] != null ? (long)m["n"] : 0;
                // late, older than what is shown (no number: a host without them). Z1 (review z14x): a drop back by more
                // than 1000 is no late packet but a host whose count started again on the same connection: take it.
                if (n > 0 && n <= _lastSeq && _lastSeq - n <= 1000) continue;
                if (n > 0) _lastSeq = n;
                latest = m;
            }
            if (latest != null) _lastRx = nowRx;
            else if (_shownNow > 0 && nowRx - _lastRx > 1.5f)
            {
                latest = new JObject { ["t"] = "fv", ["v"] = new JArray() };
                Plugin.Write("formation preview: nothing from the host for 1.5 s, copies hidden");
            }
            if (latest == null) return;
            _shownNow = ((JArray)latest["v"]).Count;
            // test aid: how often the preview changes during a drag
            int shown = ((JArray)latest["v"]).Count;
            var nowList = (JArray)latest["v"];
            bool changed = !SameList(nowList, _lastList);
            _lastList = nowList;
            if (changed) _lastFv = shown.ToString(System.Globalization.CultureInfo.InvariantCulture);
            float nowT = Time.realtimeSinceStartup;
            if (shown > 0)
            {
                if (changed)
                {
                    if (_dragUpdates++ == 0) { _dragStart = nowT; _maxGap = 0f; _burstN = 1; _burstEnd = nowT; _burstDone = false; }
                    else
                    {
                        float gap = nowT - _lastChange;
                        if (!_burstDone && gap > 1f) _burstDone = true; // the drag is over: later changes are not the drag
                        if (!_burstDone) { _maxGap = Math.Max(_maxGap, gap); _burstN++; _burstEnd = nowT; }
                    }
                    _lastChange = nowT;
                }
            }
            else if (_dragUpdates > 0)
            {
                // 0.4.1 #53: the still time after the drag (copies shown, nothing changes) does not count: the rate is
                // first -> last change; the largest gap between two changes shows a stutter
                float secs = nowT - _dragStart, act = _burstEnd - _dragStart;
                if (_dragLogs++ < 30) Plugin.Write($"formation preview: {_dragUpdates} changes in {secs:F2} s ({(secs > 0 ? _dragUpdates / secs : 0):F0}/s); active {act:F2} s ({(act > 0 ? (_burstN - 1) / act : 0):F0}/s active, {_burstN} changes), max gap {_maxGap * 1000:F0} ms");
                _dragUpdates = 0;
            }
            if (_prefab.m_RawData == 0 || !Ecs.Exists(em, _prefab))
            {
                // the view prefab (ObjectId 297); the game adds the view components when it instantiates it
                _prefab = new Entity();
                foreach (var p in _prefabs.Entities(em))
                    if (Ecs.Get<ObjectId>(em, p).value == ViewObjectId) { _prefab = p; break; }
                if (_prefab.m_RawData == 0) { if (_logged++ < 3) Plugin.Write("formation mirror: no view prefab on the guest"); return; }
            }
            var list = (JArray)latest["v"];
            if (_pool.Count > 0 && (_poolWorld != _world || _poolSeq != _worldSeq))
            {
                // copies of an earlier world: their ids mean nothing here (Exists could even hit a stranger). That world
                // removes them itself when it runs once more (RemoveLeftovers); a disposed one took them along
                Plugin.Write($"formation mirror: {_pool.Count} copies of an earlier world forgotten");
                _pool.Clear();
            }
            if (_pool.Count == 0) { _poolWorld = _world; _poolSeq = _worldSeq; }
            _pool.RemoveAll(e => !Ecs.Exists(em, e));
            while (_pool.Count < list.Count)
            {
                var n = Ecs.Instantiate(em, _prefab);
                if (!Ecs.Has<LocalTransform>(em, n)) Ecs.Add(em, n, new LocalTransform { Rotation = quaternion.identity, Scale = 0 });
                if (!Ecs.Has<PostTransformMatrix>(em, n)) Ecs.Add(em, n, new PostTransformMatrix { Value = float4x4.Scale(0f) });
                if (!Ecs.Has<Components.FormationViewPriority>(em, n)) Ecs.Add(em, n, new Components.FormationViewPriority());
                if (!Ecs.Has<Components.FormationViewParameters>(em, n)) Ecs.Add(em, n, new Components.FormationViewParameters());
                if (!Ecs.Has<Components.FormationDrawParameters>(em, n)) Ecs.Add(em, n, new Components.FormationDrawParameters());
                if (!Ecs.Has<Components.FormationViewMainColor>(em, n)) Ecs.Add(em, n, new Components.FormationViewMainColor());
                if (!Ecs.Has<Components.FormationViewBackColor>(em, n)) Ecs.Add(em, n, new Components.FormationViewBackColor());
                if (!Ecs.Has<Components.FormationViewAlphaMul>(em, n)) Ecs.Add(em, n, new Components.FormationViewAlphaMul());
                _pool.Add(n);
            }
            for (int i = 0; i < _pool.Count; i++)
            {
                var e = _pool[i];
                var lt = Ecs.Get<LocalTransform>(em, e); // read-modify-write, other fields stay
                // hidden like the game: PTM Scale(0) (an instantiated view starts with PTM identity and would draw at 0,0)
                if (i >= list.Count) { lt.Scale = 0; Ecs.Set(em, e, lt); Ecs.Set(em, e, new PostTransformMatrix { Value = float4x4.Scale(0f) }); continue; }
                var v = (JArray)list[i];
                float F(int k) => (float)v[k];
                lt.Position = new float3(F(0), F(1), F(2));
                lt.Rotation = new quaternion(F(3), F(4), F(5), F(6));
                lt.Scale = F(7); // host sends s, s, s (indices 7-9)
                Ecs.Set(em, e, lt);
                Ecs.Set(em, e, new Components.FormationViewParameters { Value = new float4(F(10), F(11), F(12), F(13)) });
                Ecs.Set(em, e, new Components.FormationDrawParameters { Value = new float4(F(14), F(15), F(16), F(17)) });
                Ecs.Set(em, e, new Components.FormationViewMainColor { Value = new float4(F(18), F(19), F(20), F(21)) });
                Ecs.Set(em, e, new Components.FormationViewBackColor { Value = new float4(F(22), F(23), F(24), F(25)) });
                Ecs.Set(em, e, new Components.FormationViewAlphaMul { Value = F(26) });
                Ecs.Set(em, e, new PostTransformMatrix { Value = v.Count >= 30 ? float4x4.Scale(F(27), F(28), F(29)) : float4x4.Scale(F(7)) });
            }
        }
    }
}
