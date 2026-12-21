using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DinaoCoop.Json;
using Unity.Collections;
using Unity.Entities;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;
using Unity.Mathematics;
using Unity.Transforms;
using Components;
using Components.RawComponents;
using Components.SingletonComponents;

namespace DinaoCoop
{
    /// <summary>
    /// Units on the guest are puppets of the host's units. The host checks EVERY frame, for every unit, whether the
    /// guest's prediction (last sent position + velocity * time) is more than 2 cm off, and only then sends an update
    /// with its real current velocity ("dead reckoning" with an error bound). Rotation, animation, health and state
    /// (dead, projectile) are sent when they change. Binary frames; scales to thousands of units because units that
    /// walk straight or stand still cost almost nothing.
    /// Animation is shader-driven from the session clock, so the guest copies the host's session time.
    /// </summary>
    internal static class Snapshot
    {
        // 0.4.0: own raw queries (Ecs.Query/QueryAny) instead of EntityQuery; LocalTransform holds position and rotation
        public static Ecs.QueryAny Movers;
        public static Ecs.Query SessionTime;
        public static Ecs.Query Prefabs; // Prefab named in the query: prefab entities match (no IncludePrefab needed)
        private static TypeIndex[] _moverAny;
        private static TypeIndex _lt, _oid;

        public const float PosError = 0.01f;      // metres the guest may be off before the host sends a correction (5 mm: units jitter, 217k updates/s)
        public const float RotDot = 0.99999f;     // |dot| below this (about 0.5 degrees) sends the rotation
        public const float MaxAge = 3f;           // prediction never runs longer than this (session seconds)
        public const int Budget = 3000;            // position/rotation corrections per frame (events are always sent)
        public const float Refresh = 2f;          // a moving unit is resent at least this often, so MaxAge never bites

        /// <summary>The ONE prediction both sides use (host: to decide whether to send; guest: to display).</summary>
        public static float3 Predict(float3 pos, float3 vel, float age) => pos + vel * math.clamp(age, 0f, MaxAge);

        public const byte New = 1, Pos = 2, Rot = 4, Anim = 8, Hp = 16, State = 32;
        // compact forms (Steam has about 1 MB/s; a 2000-unit fight needed more with full floats):
        // PosQ = position as mm offset (3 x int16) from the shared prediction, velocity as 3 half floats;
        // RotY = pure yaw rotation as one ushort angle. Host and guest rebuild the same values bit for bit.
        public const byte PosQ = 64, RotY = 128;

        public static void WriteVar(BinaryWriter w, uint v)
        {
            while (v >= 0x80) { w.Write((byte)(v | 0x80)); v >>= 7; }
            w.Write((byte)v);
        }

        public static uint ReadVar(BinaryReader r)
        {
            uint v = 0;
            for (int shift = 0; ; shift += 7)
            {
                byte b = r.ReadByte();
                v |= (uint)(b & 0x7f) << shift;
                if (b < 0x80) return v;
            }
        }

        // 0.3.6 packing: signed ints as zigzag varints (small offsets take 1 byte), velocity in mm/s
        public static uint Zig(int v) => (uint)((v << 1) ^ (v >> 31));
        public static int Unzig(uint v) => (int)(v >> 1) ^ -(int)(v & 1);
        public const float VelScale = 1000f;
        public static int3 VelQ(float3 v) => new int3((int)MathF.Round(v.x * VelScale), (int)MathF.Round(v.y * VelScale), (int)MathF.Round(v.z * VelScale)); // 0.4.0: no math.round(float3) in the interop
        public static float3 VelF(int3 q) => (float3)q * (1f / VelScale);
        // 0.3.6: the whole unit frame deflated (lossless). First byte: 0 = raw, 1 = deflated.
        private static readonly MemoryStream _z = new MemoryStream(1 << 16);
        public static readonly bool Deflate = Features.On("deflate"); // DINAO_COOP_OFF=deflate sends raw frames
        public static double PackMs;
        public static (byte[] buf, int len) Pack(byte[] raw, int len)
        {
            if (!Deflate || len < 64) { raw[0] = 0; return (raw, len); }
            var t0 = Stopwatch.GetTimestamp();
            _z.SetLength(0);
            _z.WriteByte(1);
            using (var d = new System.IO.Compression.DeflateStream(_z, System.IO.Compression.CompressionLevel.Fastest, true))
                d.Write(raw, 1, len - 1);
            PackMs += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (_z.Length >= len) { raw[0] = 0; return (raw, len); }
            return (_z.GetBuffer(), (int)_z.Length);
        }
        public static MemoryStream Unpack(byte[] frame)
        {
            if (frame[0] == 0) return new MemoryStream(frame, 1, frame.Length - 1);
            var o = new MemoryStream(frame.Length * 4);
            using (var d = new System.IO.Compression.DeflateStream(new MemoryStream(frame, 1, frame.Length - 1), System.IO.Compression.CompressionMode.Decompress))
                d.CopyTo(o);
            o.Position = 0;
            return o;
        }

        /// <summary>Velocity both sides work out alone: from the last shared position to the new one (no bytes sent).</summary>
        public static float3 Derived(float3 oldPos, float oldTime, float3 newPos, float now, float3 fallback)
        {
            float dt = now - oldTime;
            return dt > 1e-4f ? (newPos - oldPos) / dt : fallback;
        }

        public static float3 Half(float3 v) => new float3((float)(System.Half)v.x, (float)(System.Half)v.y, (float)(System.Half)v.z); // 0.4.0: System.Half (no math.f32tof16)
        public const float Pi = 3.14159265358979f; // 0.4.0: math.PI is not in the interop
        public static quaternion YawQ(ushort a) => quaternion.RotateY(a * (2f * Pi / 65536f));

        /// <summary>
        /// State components copied WITH their data. Never add these zeroed: a zeroed ProjectileFlyData on a visible
        /// arrow crashes the game natively (reproduced 2026-11-25 in a single copy).
        /// </summary>
        // Citizen (feature "citizentag"): trained soldiers keep the Citizen tag on the host, but a puppet spawned from the
        // unit prefab has none, so the guest counted them as plain movers (test_defeatclick after a restart, 2026-12-07).
        public static readonly Type[] StateTypes = Features.On("citizentag")
            ? new[] { typeof(Dead), typeof(DeadInProgress), typeof(DeadProcessed), typeof(ProjectileFlyData), typeof(ProjectileStuckData), typeof(Citizen) }
            : new[] { typeof(Dead), typeof(DeadInProgress), typeof(DeadProcessed), typeof(ProjectileFlyData), typeof(ProjectileStuckData) };

        // playtest 0.3.7 #22: deer and other herd animals are Boids (no AnimalBase). They were not streamed and their
        // simulation is off on the guest, so they stood where they appeared. Now streamed like units (feature "boids").
        // AnimalBase and Enemy hold a BlobAssetReference (CS8377): TiOf (no size check)
        private static TypeIndex[] MoverAny()
        {
            var any = new List<TypeIndex>
            {
                Ecs.Ti<MoveHeading>(), Ecs.TiOf<AnimalBase>(), Ecs.TiOf<Enemy>(), Ecs.Ti<EnemyCitizen>(), Ecs.Ti<Citizen>(),
                Ecs.Ti<ProjectileFlyData>(), Ecs.Ti<ProjectileStuckData>(),
            };
            if (Features.On("boids")) any.Add(Ecs.Ti<Boid>());
            return any.ToArray();
        }

        private static TypeIndex[] _stateTi;
        /// <summary>TypeIndex of each StateTypes entry (same order).</summary>
        public static TypeIndex[] StateTi => _stateTi ??= StateTypes.Select(Ecs.TiOf).ToArray();

        public static void Init(EntityManager em)
        {
            // Everything that lives and can move: units, citizens, enemies (incl. enemy structures without MoveHeading),
            // enemy citizens, animals (no MoveHeading) and projectiles (own entities with ObjectId).
            // 0.4.0: Translation + Rotation became one LocalTransform
            _lt = Ecs.Ti<LocalTransform>(); _oid = Ecs.Ti<ObjectId>();
            _moverAny = MoverAny();
            Movers = new Ecs.QueryAny(_moverAny, Ecs.RO(_lt), Ecs.RO(_oid));
            SessionTime = new Ecs.Query(Ecs.RW<CurrentSessionTimeSingleton>());
            Prefabs = new Ecs.Query(Ecs.RO(_oid), Ecs.RO<Prefab>());
        }

        /// <summary>Old Movers.Matches(e): has LocalTransform and ObjectId and one of the mover types.</summary>
        public static bool IsMover(EntityManager em, Entity e)
        {
            if (!Ecs.Has(em, e, _lt) || !Ecs.Has(em, e, _oid)) return false;
            foreach (var ti in _moverAny) if (Ecs.Has(em, e, ti)) return true;
            return false;
        }

        /// <summary>One of the mover types, with or without LocalTransform (test API "ecsprefabs").</summary>
        public static bool IsMoverKind(EntityManager em, Entity e)
        {
            foreach (var ti in _moverAny) if (Ecs.Has(em, e, ti)) return true;
            return false;
        }

        public static int StateBits(EntityManager em, Entity e)
        {
            int bits = 0;
            var tis = StateTi;
            for (int i = 0; i < tis.Length; i++)
                if (Ecs.Has(em, e, tis[i])) bits |= 1 << i;
            return bits;
        }

        public static string StateJson(EntityManager em, Entity e)
        {
            var extras = new JObject();
            var tis = StateTi;
            for (int i = 0; i < tis.Length; i++)
            {
                var st = StateTypes[i]; var ti = tis[i];
                if (!Ecs.Has(em, e, ti)) continue;
                extras[st.Name] = Ecs.Size(ti) == 0
                    ? (JToken)true
                    : Commands.WriteStruct(Ecs.GetBoxed(em, e, ti, st), 0);
            }
            return extras.ToString(Formatting.None);
        }

        public static bool SameF(float a, float b) => a == b || (float.IsNaN(a) && float.IsNaN(b));

        public static bool HasClock(EntityManager em) => SessionTime != null && SessionTime.Any(em);
        public static CurrentSessionTimeSingleton GetClock(EntityManager em) => Ecs.Get<CurrentSessionTimeSingleton>(em, SessionTime.Single(em));
        public static void SetClock(EntityManager em, CurrentSessionTimeSingleton v) => Ecs.Set(em, SessionTime.Single(em), v);
        public static float Now(EntityManager em) => HasClock(em) ? GetClock(em).elapsedTime : 0f;
    }

    /// <summary>Host: every frame, send the units whose guest-side prediction drifted, plus spawns and removals.</summary>
    public unsafe class HostSnapshotSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        public static bool GuestReady, ResetTracking;

        private struct Sent
        {
            public float3 Pos, Vel;
            public float Time;
            public quaternion Rot;
            public int StateBits;
            public float AnimType;
            public float AnimTime, Loop, Hp, Attacked;
        }

        // Per-unit bookkeeping in arrays indexed by Entity.Index (no dictionary lookups: thousands of units per frame).
        private struct Slot
        {
            public int Version, SeenFrame;
            public bool IsSent, HasLast, Listed, Refresh; // Listed: index is in _active
            public Sent S;
            public float3 LastPos, LastVel;
            public float LastTime;
        }

        private struct Cand
        {
            public Entity E;
            public byte Mask;
            public float Prio, AnimType, AnimTime, Loop, Hp, Attacked;
            public int Obj, Bits;
            public bool ByError; // measurement: position sent because of the error, not the 2 s refresh
            public float3 Pos, Vel;
            public quaternion Rot;
        }

        private readonly List<Cand> _cands = new List<Cand>(4096);
        private readonly List<Cand> _sel = new List<Cand>(4096); // chosen this frame, written in index order
        private int _deferred;
        private Slot[] _slots = new Slot[1 << 16];
        private readonly List<int> _active = new List<int>();          // indices with IsSent
        private readonly List<(int, int)> _gone = new List<(int, int)>(); // (index, version) to remove on the guest
        private int _frameNo, _seenCount;

        // A guest lost a puppet locally. Keep IsSent set: if it dies on the host before
        // the next snapshot, normal version changes and removals must still reach the guest.
        internal static void RefreshPuppet(JObject msg)
        {
            if (Plugin.Role != Role.Host || !GuestReady || ResetTracking || _inst == null) return;
            if (!int.TryParse((string)msg["i"], out int i) || !int.TryParse((string)msg["v"], out int v) ||
                (uint)i >= (uint)_inst._slots.Length) return;
            ref var slot = ref _inst._slots[i];
            if (slot.IsSent && slot.Version == v) slot.Refresh = true;
        }

        private ref Slot SlotFor(Entity e)
        {
            if (e.Index >= _slots.Length) Array.Resize(ref _slots, Math.Max(_slots.Length * 2, e.Index + 1));
            ref var slot = ref _slots[e.Index];
            if (slot.Version != e.Version)
            {
                if (slot.IsSent) _gone.Add((e.Index, slot.Version)); // the old entity at this index is gone
                slot = new Slot { Version = e.Version, Listed = slot.Listed };
            }
            return ref slot;
        }
        private readonly MemoryStream _buf = new MemoryStream(1 << 16);
        private BinaryWriter _w;
        private readonly Stopwatch _sw = new Stopwatch();
        private double _ms;
        private long _records, _frames, _bytesAtLog;
        private float _nextLog;

        private static HostSnapshotSystem _inst;
        protected override void OnCreate() { _w = new BinaryWriter(_buf); _inst = this; }

        private static string V3(float3 v) => $"{v.x:F4},{v.y:F4},{v.z:F4}";
        /// <summary>Test only (utrack): what the host last sent for the movers with this ObjectId.</summary>
        internal static DinaoCoop.Json.JArray DebugSlots(EntityManager em, int obj, int max)
        {
            var arr = new DinaoCoop.Json.JArray();
            var h = _inst; if (h == null) return arr;
            float now = Snapshot.HasClock(em) ? Snapshot.GetClock(em).elapsedTime : -1f;
            foreach (var e in Snapshot.Movers.Entities(em))
            {
                if (arr.Count >= max) break;
                if (!Ecs.TryGet<ObjectId>(em, e, out var o) || o.value != obj) continue;
                Ecs.TryGet<LocalTransform>(em, e, out var lt);
                var sl = e.Index < h._slots.Length ? h._slots[e.Index] : default;
                bool same = sl.Version == e.Version;
                arr.Add(new DinaoCoop.Json.JObject
                {
                    ["id"] = Commands.ToWire(e), ["same"] = same, ["sent"] = sl.IsSent, ["pos"] = V3(lt.Position),
                    ["spos"] = V3(sl.S.Pos), ["svel"] = V3(sl.S.Vel), ["st"] = sl.S.Time, ["lastVel"] = V3(sl.LastVel),
                    ["pred"] = V3(Snapshot.Predict(sl.S.Pos, sl.S.Vel, now - sl.S.Time)), ["now"] = now, ["ts"] = UnityEngine.Time.timeScale,
                });
            }
            return arr;
        }

        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private void Tick()
        {
            if (!Plugin.Net.Connected) { GuestReady = false; return; }
            if (!GuestReady || !Snapshot.HasClock(EntityManager)) return;
            bool keyframe = false;
            if (ResetTracking)
            {
                foreach (int idx in _active) { _slots[idx].IsSent = false; _slots[idx].Listed = false; }
                _active.Clear();
                ResetTracking = false;
                keyframe = true;
                Plugin.Write("guest ready: sending full state");
            }
            _frameNo++;
            _seenCount = 0;
            _gone.Clear();

            _sw.Restart();
            var em = EntityManager;
            // 0.4.0: the Raw getters complete the write jobs of their type themselves (old: Movers.CompleteDependency)
            var st = Snapshot.GetClock(em);
            float now = st.elapsedTime;
            bool paused = UnityEngine.Time.timeScale == 0f;

            _buf.SetLength(0);
            _w.Write((byte)0); // format byte, set by Snapshot.Pack
            _w.Write(now);
            _w.Write((byte)st.timeSpeed);
            _w.Write(UnityEngine.Time.timeScale);
            _w.Write(keyframe); // this frame holds every host unit (sent after the guest's "ready")
            long countPos = _buf.Position;
            _w.Write(0); // record count, patched below
            int count = 0;
            Traffic.Parts[0] += _buf.Position;
            Traffic.Frames++;

            // 0.4.0: no chunk iteration (GetComponentTypeHandle is generic): one raw read per component and entity.
            // Cost per unit about 6-15 native calls; the "host snapshot ... ms/frame" log line measures it.
            var tiAT = Ecs.Ti<MmAnimationPropertyType>(); var tiAM = Ecs.Ti<MmAnimationPropertyTime>(); var tiAL = Ecs.Ti<MmAnimationPropertyLoop>();
            var tiH = Ecs.Ti<Health>(); var tiLT = Ecs.Ti<LocalTransform>(); var tiO = Ecs.Ti<ObjectId>();
            {
                {
                    var ents = Snapshot.Movers.Entities(em);
                    for (int i = 0; i < ents.Length; i++)
                    {
                        var e = ents[i];
                        ref var slot = ref SlotFor(e);
                        slot.SeenFrame = _frameNo;
                        _seenCount++;
                        var lt = *(LocalTransform*)Ecs.PtrRO(em, e, tiLT);
                        var pos = lt.Position;
                        var rot = lt.Rotation;
                        int objId = ((ObjectId*)Ecs.PtrRO(em, e, tiO))->value;
                        bool hasAT = Ecs.Has(em, e, tiAT), hasAM = Ecs.Has(em, e, tiAM), hasAL = Ecs.Has(em, e, tiAL), hasH = Ecs.Has(em, e, tiH);
                        var hcur = hasH ? *(Health*)Ecs.PtrRO(em, e, tiH) : new Health();
                        int chunkBits = Snapshot.StateBits(em, e);

                        // the host's own velocity, from its positions on consecutive frames (session time)
                        var vel = float3.zero;
                        if (slot.HasLast)
                        {
                            float dt = now - slot.LastTime;
                            vel = dt > 1e-5f ? (pos - slot.LastPos) / dt : slot.LastVel;
                        }
                        slot.LastPos = pos; slot.LastTime = now; slot.LastVel = vel; slot.HasLast = true;
                        // 0.4.3 (z15j): paused, nothing moves; the guest gets velocity 0, so what it draws no longer
                        // depends on its clock (sps_105: 38 animals 0.94 m off = 0.094 s at 10 m/s while paused)
                        if (paused) vel = float3.zero;

                        float animType = hasAT ? ((MmAnimationPropertyType*)Ecs.PtrRO(em, e, tiAT))->Value : -1f;
                        float animTime = hasAM ? ((MmAnimationPropertyTime*)Ecs.PtrRO(em, e, tiAM))->Value : 0f, loop = hasAL ? ((MmAnimationPropertyLoop*)Ecs.PtrRO(em, e, tiAL))->Value : 0f;
                        float hp = hasH ? hcur.currentHealth : float.NaN, attacked = hasH ? hcur.underAttackTimerEnd : 0f;
                        int bits = chunkBits; // 0.4.0: per entity (was per chunk)

                        byte mask;
                        float prio;
                        bool byError = false;
                        var s = slot.S;
                        if (!slot.IsSent || slot.Refresh)
                        {
                            mask = (byte)(Snapshot.New | Snapshot.Pos | Snapshot.Rot | Snapshot.Anim | Snapshot.Hp | (bits != 0 || slot.Refresh ? Snapshot.State : 0));
                            prio = float.MaxValue;
                        }
                        else
                        {
                            mask = 0;
                            var predicted = Snapshot.Predict(s.Pos, s.Vel, now - s.Time);
                            bool movingNow = math.lengthsq(s.Vel) > 0f;
                            float tol = paused ? 0.0005f : Snapshot.PosError; // paused: exact
                            float err = math.distance(predicted, pos);
                            prio = err;
                            if (err > tol || (movingNow && now - s.Time > Snapshot.Refresh)) { mask |= Snapshot.Pos; prio = math.max(err, 0.05f); byError = err > tol; }
                            else if (paused && movingNow) { mask |= Snapshot.Pos; prio = 0.05f; } // pause keyframe: velocity 0
                            if (math.abs(math.dot(s.Rot.value, rot.value)) < Snapshot.RotDot) { mask |= Snapshot.Rot; prio = math.max(prio, 0.02f); }
                            // events: always sent at once, whatever the budget
                            if (s.AnimType != animType || s.AnimTime != animTime || s.Loop != loop) { mask |= Snapshot.Anim; prio = float.MaxValue; }
                            if (!Snapshot.SameF(s.Hp, hp) || s.Attacked != attacked) { mask |= Snapshot.Hp; prio = float.MaxValue; }
                            if (s.StateBits != bits) { mask |= Snapshot.State; prio = float.MaxValue; }
                        }
                        if (mask == 0) continue;
                        _cands.Add(new Cand
                        {
                            E = e, Mask = mask, Prio = prio, Obj = objId, Pos = pos, Vel = vel, Rot = rot,
                            AnimType = animType, AnimTime = animTime, Loop = loop, Hp = hp, Attacked = attacked, Bits = bits, ByError = byError,
                        });
                    }
                }
            }

            // Budget: events always; position/rotation corrections largest error first, as many as the budget allows.
            // A unit left out keeps its error and gets a higher priority next frame. Less budget when the link backs up.
            long queued = Plugin.Net.QueuedBytes;
            // keep our own backlog short (time, not bytes): over Steam a 4 MB queue meant the guest was 15 s behind
            float lag = Plugin.Net.QueuedSeconds;
            int budget = lag > 0.25f || queued > 4 << 20 ? 0 : lag > 0.1f || queued > 1 << 20 ? 300 : Snapshot.Budget;
            _cands.Sort((x, y) => y.Prio.CompareTo(x.Prio));
            _deferred = 0;
            _sel.Clear();
            foreach (var c in _cands)
            {
                if (c.Prio != float.MaxValue && _sel.Count >= budget) { _deferred++; Traffic.Why[7]++; continue; }
                _sel.Add(c);
            }
            // 0.3.6: index order, so each id is a small gap to the previous one (1 byte instead of 3-5)
            _sel.Sort((x, y) => x.E.Index.CompareTo(y.E.Index));
            int prevIndex = 0;
            foreach (var c in _sel)
            {
                var e = c.E;
                ref var slot = ref _slots[e.Index];
                var s = slot.S;
                byte mask = c.Mask;
                bool live = UnityEngine.Time.timeScale != 0f; // paused: full floats, the guest must match exactly
                float3 qd = default, basePos = default;
                int3 vq = default; bool velSame = false, velDerived = false;
                if ((mask & Snapshot.Pos) != 0 && (mask & Snapshot.New) == 0 && live && math.all(math.abs(c.Vel) < 1000f))
                {
                    basePos = Snapshot.Predict(s.Pos, s.Vel, now - s.Time);
                    var dd = (c.Pos - basePos) * 1000f;
                    qd = new float3(MathF.Round(dd.x), MathF.Round(dd.y), MathF.Round(dd.z));
                    if (math.all(math.abs(qd) < 32000f))
                    {
                        mask |= Snapshot.PosQ;
                        vq = Snapshot.VelQ(c.Vel);
                        velSame = math.all(Snapshot.VelQ(s.Vel) == vq); // guest keeps the velocity it has
                        if (!velSame)
                        {
                            // the velocity the guest can work out alone; used when it predicts about as well over the
                            // time this unit usually goes without a correction (2 mm). The 1 cm check stays the same.
                            var dv = Snapshot.Derived(s.Pos, s.Time, basePos + qd * 0.001f, now, s.Vel);
                            float horizon = math.max(now - s.Time, 1f / 60f);
                            velDerived = math.length(dv - Snapshot.VelF(vq)) * horizon <= 0.002f;
                        }
                    }
                }
                ushort yaw = 0;
                if ((mask & Snapshot.Rot) != 0 && (mask & Snapshot.New) == 0 && math.abs(c.Rot.value.x) < 1e-5f && math.abs(c.Rot.value.z) < 1e-5f)
                {
                    float ang = 2f * MathF.Atan2(c.Rot.value.y, c.Rot.value.w);
                    yaw = (ushort)((int)MathF.Round(ang / (2f * Snapshot.Pi) * 65536f) & 0xffff);
                    mask |= Snapshot.RotY;
                }
                long p0 = _buf.Position;
                if ((mask & Snapshot.New) != 0) Traffic.Why[6]++;
                else
                {
                    if ((mask & Snapshot.Pos) != 0) Traffic.Why[c.ByError ? 0 : 1]++;
                    if ((mask & Snapshot.Rot) != 0) Traffic.Why[2]++;
                    if ((mask & Snapshot.Anim) != 0) Traffic.Why[3]++;
                    if ((mask & Snapshot.Hp) != 0) Traffic.Why[4]++;
                    if ((mask & Snapshot.State) != 0) Traffic.Why[5]++;
                }
                Snapshot.WriteVar(_w, (uint)(e.Index - prevIndex));
                prevIndex = e.Index;
                _w.Write(mask);
                if ((mask & Snapshot.New) != 0) Snapshot.WriteVar(_w, (uint)e.Version); // later records: the guest knows it
                Traffic.Parts[1] += _buf.Position - p0; p0 = _buf.Position;
                if ((mask & Snapshot.New) != 0) _w.Write(c.Obj);
                Traffic.Parts[2] += _buf.Position - p0; p0 = _buf.Position;
                if ((mask & Snapshot.PosQ) != 0)
                {
                    // mm offsets as zigzag varints; the lowest bit of x says "velocity unchanged"
                    Snapshot.WriteVar(_w, (Snapshot.Zig((int)qd.x) << 1) | (velSame ? 1u : 0u));
                    // lowest bit of y: "velocity derived" (from the old and new position, see Snapshot.Derived)
                    Snapshot.WriteVar(_w, (Snapshot.Zig((int)qd.y) << 1) | (velDerived ? 1u : 0u));
                    Snapshot.WriteVar(_w, Snapshot.Zig((int)qd.z));
                    if (velDerived) s.Vel = Snapshot.Derived(s.Pos, s.Time, basePos + qd * 0.001f, now, s.Vel);
                    else if (!velSame)
                    {
                        Snapshot.WriteVar(_w, Snapshot.Zig(vq.x)); Snapshot.WriteVar(_w, Snapshot.Zig(vq.y)); Snapshot.WriteVar(_w, Snapshot.Zig(vq.z));
                        s.Vel = Snapshot.VelF(vq);
                    }
                    s.Pos = basePos + qd * 0.001f; s.Time = now;
                    Traffic.Parts[3] += _buf.Position - p0; p0 = _buf.Position;
                }
                else if ((mask & Snapshot.Pos) != 0)
                {
                    _w.Write(c.Pos.x); _w.Write(c.Pos.y); _w.Write(c.Pos.z);
                    _w.Write(c.Vel.x); _w.Write(c.Vel.y); _w.Write(c.Vel.z);
                    s.Pos = c.Pos; s.Vel = c.Vel; s.Time = now;
                    Traffic.Parts[4] += _buf.Position - p0; p0 = _buf.Position;
                }
                if ((mask & Snapshot.RotY) != 0)
                {
                    _w.Write(yaw);
                    s.Rot = Snapshot.YawQ(yaw);
                    Traffic.Parts[5] += _buf.Position - p0; p0 = _buf.Position;
                }
                else if ((mask & Snapshot.Rot) != 0)
                {
                    _w.Write(c.Rot.value.x); _w.Write(c.Rot.value.y); _w.Write(c.Rot.value.z); _w.Write(c.Rot.value.w);
                    s.Rot = c.Rot;
                    Traffic.Parts[6] += _buf.Position - p0; p0 = _buf.Position;
                }
                if ((mask & Snapshot.Anim) != 0)
                {
                    _w.Write(c.AnimType); _w.Write(c.AnimTime); _w.Write(c.Loop);
                    s.AnimType = c.AnimType; s.AnimTime = c.AnimTime; s.Loop = c.Loop;
                    Traffic.Parts[7] += _buf.Position - p0; p0 = _buf.Position;
                }
                if ((mask & Snapshot.Hp) != 0)
                {
                    _w.Write(c.Hp); _w.Write(c.Attacked);
                    s.Hp = c.Hp; s.Attacked = c.Attacked;
                    Traffic.Parts[8] += _buf.Position - p0; p0 = _buf.Position;
                }
                if ((mask & Snapshot.State) != 0)
                {
                    _w.Write(c.Bits);
                    _w.Write(c.Bits != 0 ? Snapshot.StateJson(em, e) : "");
                    s.StateBits = c.Bits;
                    Traffic.Parts[9] += _buf.Position - p0;
                }
                slot.S = s;
                slot.IsSent = true; slot.Refresh = false;
                if (!slot.Listed) { slot.Listed = true; _active.Add(e.Index); }
                count++;
            }
            _cands.Clear();
            _sel.Clear();

            // removals: units the host no longer has
            for (int k = _active.Count - 1; k >= 0; k--)
            {
                int idx = _active[k];
                ref var slot = ref _slots[idx];
                if (!slot.IsSent) { slot.Listed = false; _active[k] = _active[_active.Count - 1]; _active.RemoveAt(_active.Count - 1); continue; }
                if (slot.SeenFrame == _frameNo) continue;
                _gone.Add((idx, slot.Version));
                slot = new Slot { Version = slot.Version };
                _active[k] = _active[_active.Count - 1];
                _active.RemoveAt(_active.Count - 1);
            }
            long g0 = _buf.Position;
            _w.Write(_gone.Count);
            foreach (var (index, version) in _gone)
            {
                Snapshot.WriteVar(_w, (uint)index);
                Snapshot.WriteVar(_w, (uint)version);
            }
            long end = _buf.Position;
            Traffic.Parts[10] += end - g0;
            _buf.Position = countPos;
            _w.Write(count);
            _buf.Position = end;

            var (pk, pkLen) = Snapshot.Pack(_buf.GetBuffer(), (int)end);
            Plugin.Net.Send(Transport.Snap, pk, pkLen);
            _sw.Stop();
            _ms += _sw.Elapsed.TotalMilliseconds;
            _records += count + _gone.Count;
            _frames++;
            float rt = UnityEngine.Time.realtimeSinceStartup;
            if (rt >= _nextLog)
            {
                long bytes = Plugin.Net.BytesSent;
                float span = _nextLog == 0 ? 1f : 5f;
                Plugin.Write($"host snapshot: {_seenCount} units, {_ms / math.max(1, _frames):F3} ms/frame (deflate {Snapshot.PackMs / math.max(1, _frames):F3}), {_records / span:F0} records/s, deferred {_deferred} last frame, queue {Plugin.Net.QueuedBytes / 1024} KB, rate {Plugin.Net.SendRate / 1024:F0} KB/s, {(bytes - _bytesAtLog) / 1024f / span:F1} KB/s");
                _nextLog = rt + 5f;
                _ms = 0; Snapshot.PackMs = 0; _records = 0; _frames = 0; _bytesAtLog = bytes;
            }
        }
    }

    /// <summary>
    /// Guest: show the host's units. Runs before the transform system so the rendered position is this frame's.
    /// Turns the guest's own gameplay simulation off once the save is loaded, then tells the host it is ready.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.GameWorldUnloaderSystem), "OnUpdate")]
    internal static class GuestLeavePatch
    {
        private static void Prefix(Il2CppSystems.GameWorldUnloaderSystem __instance)
        {
            if (Plugin.Role != Role.Guest) return;
            try
            {
                // 0.4.0: own raw query (it follows a new world by itself); called inside the game system's OnUpdate
                _q ??= new Ecs.Query(Ecs.RO<Components.SingletonComponents.BeginGameWorldUnloadingSingleton>());
                if (_q.Any(__instance.EntityManager)) GuestPuppetSystem.Leave();
            }
            catch (Exception ex) { Guard.Report("GuestLeave", ex); }
        }

        private static Ecs.Query _q;
    }

    /// <summary>
    /// Playtest 0.2.9 #1: a click on the defeat screen calls SkipWinLose(restart: true) = MainMenu.RestartMission. On the
    /// guest that started its own new game while the host still showed the defeat; the next host load then crashed the
    /// guest (Burst, dump 2026-12-02 17:00). The guest follows the host instead: its restart click does nothing while
    /// connected. (Win: restart false = quit to menu, the tested leave path, stays.)
    /// </summary>
    [HarmonyLib.HarmonyPatch]
    internal static class GuestNoRestartPatch
    {
        public static int Blocked; // test
        private static System.Reflection.MethodBase TargetMethod() => HarmonyLib.AccessTools.Method("UI.New.UIViewManager:SkipWinLose");

        private static bool Prefix(bool restart)
        {
            try
            {
                if (Plugin.Role != Role.Guest || !restart || Plugin.Net == null || !Plugin.Net.Connected || !Features.On("norestart")) return true;
                Blocked++;
                Plugin.Write("guest: restart click on the defeat screen ignored, waiting for the host");
                return false;
            }
            catch (Exception ex) { Guard.Report("GuestNoRestart", ex); return true; }
        }
    }
    public unsafe class GuestPuppetSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        // Gameplay systems that change units, economy or the world. The guest shows the host's results instead.
        private static readonly string[] SimSystems =
        {
            "FightGroup", "PathFindingGroup", "ResourceDeliveryGroup", "ResourceProducingGroup", "LoiteringSystem",
            "UnitCollisionSystem", "EnemiesSpawnerSystem", "WavesTrackSystem", "WavesSpawnSystem", "PeoplePopulationSystem",
            "UndeadPopulationSystem", "ArmyTrainingSystem", "ArmyUndeadTrainingSystem", "DeadProcessor", "HealthTrackSystem",
            "SquadsSystem", "ZombieSystem", "CaravanSystem", "AnimalsBoidsSimulationSystem", "AnimalsSimpleSimulationSystem",
            "EnemyCitizenSimulationSystem", "WorkersDistributionSystem", "DisastersSystem", "MeteoriteSystem",
            "DeadlyColdSystem", "DiseaseTrackingSystem", "DroughtAndPestilenceSystem", "SummonSpellSystem", // TombstonesSystem: visual only, from the mirrored CorpseStorage (#16)
            "SpellEffectSystem", "UnitsFightStateSwitchSystem", "PickableResourceSystem", "SarangaRitualsSystem",
            "UndeadCitizensConvertSystem", "FoodConsumingSystem",
        };

        internal static string[] SimSystemNames => SimSystems; // 0.4.6 SimGuard (Ctrl046.cs)
        public static bool Active;
        public static readonly ConcurrentQueue<byte[]> Incoming = new ConcurrentQueue<byte[]>();

        private struct Track
        {
            public float3 Pos, Vel;
            public float Time; // host session time of the update
            public quaternion Rot;
            public bool HasPos, HasRot;
            // what is drawn: the newest update once the display clock has reached its host time (Pos/Vel/Time above are
            // always the newest, the base of the next update). Until then the previous one goes on, as in 0.3.6 at that time.
            public float3 SPos, SVel;
            public float STime;
            public bool Pending;
        }

        private readonly Dictionary<long, Entity> _map = new Dictionary<long, Entity>();
        private static readonly Dictionary<Entity, long> _reverse = new Dictionary<Entity, long>();
        private readonly Dictionary<Entity, Track> _track = new Dictionary<Entity, Track>();
        private readonly Dictionary<long, int> _objOf = new Dictionary<long, int>(); // host key -> ObjectId
        private readonly Dictionary<int, int> _verOf = new Dictionary<int, int>(); // host index -> its current version (0.3.6: only New records carry it)
        private int _moving;
        private readonly Dictionary<int, Entity> _prefabs = new Dictionary<int, Entity>();
        private readonly HashSet<int> _missingPrefab = new HashSet<int>();
        private readonly Dictionary<long, Entity> _recent = new Dictionary<long, Entity>();
        private readonly Queue<long> _recentOrder = new Queue<long>();

        private void Recent(long key, Entity e)
        {
            _recent[key] = e;
            _recentOrder.Enqueue(key);
            while (_recentOrder.Count > 4000) _recent.Remove(_recentOrder.Dequeue());
        }
        private bool _readyLogged;
        private int _readySentFor;
        private float _ownLoadTime;
        private int _spawned, _destroyed, _errors;
        private readonly Stopwatch _sw = new Stopwatch();
        private double _msApply, _msSmooth;

        // Display clock. The host's session time comes with every frame, but frames arrive unevenly over a real network
        // (Steam: bursts and gaps). Setting the clock to each frame's time made every walking unit jump back and forth
        // with that unevenness. Now the clock runs on with the local frame time and is pulled gently toward the newest
        // host time minus a small buffer (see _delay); only a big gap (load, hitch) still jumps, and a pause sets it exactly. Updates are drawn from their
        // own host time on, so at any session time the guest draws what 0.3.6 drew then. DINAO_COOP_OFF=clock: old way.
        private static readonly bool SmoothClock = Features.On("clock");
        private double _clock;
        private bool _clockSet, _gotFrame;
        private float _hostNewest;
        private int _clockJumps; private double _clockErrMax, _clockErrSum; private int _clockErrN;
        private const float ClockGain = 0.05f, ClockJump = 0.25f, ClockEps = 0.002f;
        // the display clock stays a little behind the newest host time (one host frame plus the measured arrival jitter), so
        // the guest only ever draws between two known host states and never guesses past the newest one
        private float _ivl = 1f / 60f, _dev;
        private double _delay;
        private readonly List<(Entity e, float3 p, float3 v, float t, bool more)> _promote = new List<(Entity, float3, float3, float, bool)>();

        // updates waiting for the display clock, oldest first (a unit can get one every frame while the clock is a bit behind)
        // TP = the host's frame before the one that brought the update: up to TP the drawn update was still right (else the
        // host would have corrected it then), between TP and T the guest interpolates toward the update instead of guessing
        private sealed class PendQ { public const int Max = 8; public readonly float3[] P = new float3[Max], V = new float3[Max]; public readonly float[] T = new float[Max], TP = new float[Max]; public int N; }
        private float _stampPrev = float.NegativeInfinity, _stampLast = float.NegativeInfinity;
        private readonly Dictionary<Entity, PendQ> _pend = new Dictionary<Entity, PendQ>();
        private int _dbgHold, _dbgOverflow;

        // test only: "-coopjitter:min:max" holds every incoming frame min..max ms (in order), like a jittery network
        private static readonly int[] NetJitter = ParseNetJitter();
        private readonly Queue<(float at, byte[] f)> _held = new Queue<(float, byte[])>();
        private float _lastRelease;
        private readonly System.Random _jitRnd = new System.Random(7);

        private static int[] ParseNetJitter()
        {
            foreach (var arg in Environment.GetCommandLineArgs())
                if (arg.StartsWith("-coopjitter:"))
                {
                    var p = arg.Split(':');
                    return new[] { int.Parse(p[1]), int.Parse(p[2]) };
                }
            return null;
        }

        private float Clock => (float)_clock;
        /// <summary>Test only: the session time the puppets were last drawn for (the driver's census reports it).</summary>
        public static float DrawnAt = -1f;
        /// <summary>How far the drawn units trail the host's newest state, in real seconds (F10 sync line).</summary>
        public static float Lag = -1f;

        /// <summary>Make the newest update the drawn one if the display clock has reached it, else queue it.</summary>
        private void Show(Entity e, ref Track t)
        {
            _pend.TryGetValue(e, out var q);
            if (!_clockSet || Clock >= t.Time - ClockEps)
            {
                t.SPos = t.Pos; t.SVel = t.Vel; t.STime = t.Time; t.Pending = false;
                if (q != null) q.N = 0;
                return;
            }
            if (q == null) _pend[e] = q = new PendQ();
            if (q.N == PendQ.Max) // full (clock far behind): show the oldest now
            {
                _dbgOverflow++;
                t.SPos = q.P[0]; t.SVel = q.V[0]; t.STime = q.T[0];
                Array.Copy(q.P, 1, q.P, 0, q.N - 1); Array.Copy(q.V, 1, q.V, 0, q.N - 1); Array.Copy(q.T, 1, q.T, 0, q.N - 1); Array.Copy(q.TP, 1, q.TP, 0, q.N - 1); q.N--;
            }
            q.P[q.N] = t.Pos; q.V[q.N] = t.Vel; q.T[q.N] = t.Time; q.TP[q.N] = math.max(_stampPrev, q.N > 0 ? q.T[q.N - 1] : t.STime); q.N++;
            t.Pending = true;
        }

        private static float3 Drawn(in Track t, float clock, PendQ q)
        {
            bool moving = t.SVel.x != 0f || t.SVel.y != 0f || t.SVel.z != 0f;
            if (t.Pending && q != null && q.N > 0 && clock > q.TP[0] && q.T[0] > q.TP[0])
            {
                var from = Snapshot.Predict(t.SPos, t.SVel, moving ? q.TP[0] - t.STime : 0f);
                return math.lerp(from, q.P[0], math.saturate((clock - q.TP[0]) / (q.T[0] - q.TP[0])));
            }
            return Snapshot.Predict(t.SPos, t.SVel, moving ? clock - t.STime : 0f);
        }
        private long _records, _frames;
        private float _nextLog;

        private static long Key(int index, int version) => ((long)index << 32) | (uint)version;
        private static string Wire(long key) => $"{(int)(key >> 32)}:{(int)(key & 0xffffffff)}";

        /// <summary>Guest entity -> host id for commands. Entities that are not puppets (buildings, trees: not
        /// streamed yet) keep their own id, which matches the host as long as both loaded the same save.</summary>
        internal static string HostId(Entity e) =>
            _reverse.TryGetValue(e, out var k) ? Wire(k) : GuestMirrorSystem.HostKey(e, out k) ? Wire(k) : Commands.ToWire(e);

        private static GuestPuppetSystem _instance;
        protected override void OnCreate() => _instance = this;
        internal static double DelayNow => _instance?._delay ?? -1; // 0.4.6 test API "pausedev"
        internal static double DevNow => _instance?._dev ?? -1;

        /// <summary>Test only (utrack): the guest's track of the puppets with this ObjectId and what it draws.</summary>
        internal static DinaoCoop.Json.JObject DebugTrack(EntityManager em, int obj, int max)
        {
            var arr = new DinaoCoop.Json.JArray();
            var g = _instance;
            var res = new DinaoCoop.Json.JObject { ["units"] = arr };
            if (g == null) return res;
            res["clock"] = g._clock; res["hostNewest"] = g._hostNewest; res["delay"] = g._delay;
            foreach (var kv in g._track)
            {
                if (arr.Count >= max) break;
                var e = kv.Key;
                if (!Ecs.Exists(em, e) || !Ecs.TryGet<ObjectId>(em, e, out var o) || o.value != obj) continue;
                var t = kv.Value;
                g._pend.TryGetValue(e, out var q);
                Ecs.TryGet<LocalTransform>(em, e, out var lt);
                arr.Add(new DinaoCoop.Json.JObject
                {
                    ["id"] = HostId(e), ["pos"] = V3(t.Pos), ["vel"] = V3(t.Vel), ["t"] = t.Time, ["spos"] = V3(t.SPos), ["svel"] = V3(t.SVel),
                    ["st"] = t.STime, ["pend"] = t.Pending, ["q"] = q != null ? q.N : 0, ["drawn"] = V3(Drawn(t, g.Clock, q)), ["lt"] = V3(lt.Position),
                });
            }
            return res;
        }
        private static string V3(float3 v) => $"{v.x:F4},{v.y:F4},{v.z:F4}";

        /// <summary>Test only (ecspups): mapped puppets as "guest entity, host unit, ObjectId, has LocalTransform, moving".</summary>
        internal static DinaoCoop.Json.JObject DebugPuppets(EntityManager em, int max, bool movingOnly)
        {
            var arr = new DinaoCoop.Json.JArray();
            var g = _instance;
            var res = new DinaoCoop.Json.JObject { ["units"] = arr };
            if (g == null) return res;
            int noLt = 0, gone = 0;
            var tiLT = Ecs.Ti<LocalTransform>();
            foreach (var kv in g._map)
            {
                var e = kv.Value;
                if (!Ecs.Exists(em, e)) { gone++; continue; }
                bool has = Ecs.Has(em, e, tiLT);
                if (!has) noLt++;
                g._track.TryGetValue(e, out var t);
                bool moving = t.SVel.x != 0f || t.SVel.y != 0f || t.SVel.z != 0f;
                if (arr.Count >= max || (movingOnly && !moving && has)) continue;
                g._objOf.TryGetValue(kv.Key, out int obj);
                arr.Add(new DinaoCoop.Json.JObject { ["e"] = $"{e.Index}:{e.Version}", ["host"] = Wire(kv.Key), ["obj"] = obj, ["lt"] = has, ["moving"] = moving, ["hasPos"] = t.HasPos });
            }
            res["mapped"] = g._map.Count; res["noTransform"] = noLt; res["gone"] = gone; res["skips"] = NoTransformSkips;
            res["restored"] = g._restored; res["tracked"] = g._track.Count; res["reverse"] = _reverse.Count;
            return res;
        }

        /// <summary>Test only (ecsprefabs): the prefabs with an ObjectId that have no LocalTransform, and which of them
        /// puppet mode would instantiate (the first prefab per ObjectId).</summary>
        internal static DinaoCoop.Json.JObject DebugPrefabs(EntityManager em)
        {
            var tiLT = Ecs.Ti<LocalTransform>();
            var first = new Dictionary<int, Entity>();
            var count = new Dictionary<int, int>();
            var bare = new DinaoCoop.Json.JArray();
            int n = 0, noLt = 0;
            foreach (var p in Snapshot.Prefabs.Entities(em))
            {
                n++;
                int id = Ecs.Get<ObjectId>(em, p).value;
                count[id] = count.TryGetValue(id, out int c) ? c + 1 : 1;
                bool isFirst = !first.ContainsKey(id);
                if (isFirst) first[id] = p;
                if (Ecs.Has(em, p, tiLT)) continue;
                noLt++;
                if (bare.Count < 60)
                    bare.Add(new DinaoCoop.Json.JObject { ["e"] = $"{p.Index}:{p.Version}", ["obj"] = id, ["first"] = isFirst, ["mover"] = Snapshot.IsMoverKind(em, p), ["ncomp"] = Ecs.Types(em, p).Length });
            }
            var dup = new DinaoCoop.Json.JArray();
            foreach (var kv in count) if (kv.Value > 1 && dup.Count < 60) dup.Add($"{kv.Key}x{kv.Value}");
            var used = new DinaoCoop.Json.JArray();
            if (_instance != null)
                foreach (var kv in _instance._prefabs) if (!Ecs.Exists(em, kv.Value) || !Ecs.Has(em, kv.Value, tiLT)) used.Add(kv.Key);
            return new DinaoCoop.Json.JObject { ["prefabs"] = n, ["objectIds"] = first.Count, ["noTransform"] = noLt, ["bare"] = bare, ["duplicates"] = dup, ["puppetPrefabsWithout"] = used };
        }

        /// <summary>Test API "ecsremap" (crash worker): point a host unit at a NEW guest entity that never had a
        /// LocalTransform (the owner's dump: the puppet existed, the component did not). The old puppet stays in the
        /// world unmapped; taking LocalTransform off a real unit instead kills the game in one of its own Burst jobs.</summary>
        internal static bool DebugRemap(EntityManager em, long key, out Entity old, out Entity e)
        {
            old = e = Entity.Null;
            var g = _instance;
            if (g == null || !g._map.TryGetValue(key, out old) || !Ecs.Exists(em, old)) return false;
            e = Ecs.Create(em);
            g._track.TryGetValue(old, out var t);
            g._track.Remove(old); g._pend.Remove(old); _reverse.Remove(old);
            g._map[key] = e; _reverse[e] = key; g._track[e] = t;
            return true;
        }

        /// <summary>Test only (ecscleanup): mapped puppets with cleanup components (a DestroyEntity leaves those behind as a
        /// remnant entity), remnants among the mapped puppets right now, puppets without Simulate.</summary>
        internal static DinaoCoop.Json.JObject DebugCleanup(EntityManager em, int max)
        {
            var ex = new DinaoCoop.Json.JArray();
            var res = new DinaoCoop.Json.JObject { ["examples"] = ex };
            var g = _instance;
            if (g == null) return res;
            var sim = Ecs.Ti("Unity.Entities.Simulate");
            bool hasRem = Ecs.TryTi("Unity.Entities.CleanupEntity", out var rem);
            var tiLT = Ecs.Ti<LocalTransform>();
            var count = new Dictionary<string, int>();
            int with = 0, noSim = 0, remnants = 0, noLt = 0;
            foreach (var kv in g._map)
            {
                var e = kv.Value;
                if (!Ecs.Exists(em, e)) continue;
                bool any = false, hasSim = false, isRem = false;
                foreach (var t in Ecs.Types(em, e))
                {
                    if (t.Value == sim.Value) hasSim = true;
                    if (hasRem && t.Value == rem.Value) isRem = true;
                    if (!t.IsCleanupComponent) continue;
                    any = true;
                    string n = Ecs.Name(t);
                    count[n] = count.TryGetValue(n, out int c) ? c + 1 : 1;
                }
                if (!hasSim) noSim++;
                if (isRem) remnants++;
                if (!Ecs.Has(em, e, tiLT)) noLt++;
                if (!any) continue;
                with++;
                if (ex.Count < max) ex.Add(new DinaoCoop.Json.JObject { ["e"] = $"{e.Index}:{e.Version}", ["host"] = Wire(kv.Key) });
            }
            var types = new DinaoCoop.Json.JObject();
            foreach (var kv in count) types[kv.Key] = kv.Value;
            res["mapped"] = g._map.Count; res["withCleanup"] = with; res["types"] = types; res["remnants"] = remnants; res["noSimulate"] = noSim; res["noTransform"] = noLt;
            return res;
        }

        /// <summary>Test only (ecsdestroy apply): one position and one rotation write for this puppet, through the
        /// methods a host record takes (ReadFields).</summary>
        internal static void DebugWrite(EntityManager em, Entity e)
        {
            var g = _instance;
            if (g == null) return;
            g.SetPos(em, e, new float3(1f, 0f, 1f));
            g.SetRot(em, e, quaternion.identity);
        }

        /// <summary>Guest puppet for a host unit key (index, version), or Entity.Null.</summary>
        internal static Entity Resolve(long key) =>
            _instance != null && _instance._map.TryGetValue(key, out var e) && Ecs.Exists(_instance.EntityManager, e) ? e : Entity.Null;

        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        /// <summary>The host is loading another save: forget this world's puppets, wait for our own reload.</summary>
        public static volatile bool ResetRequested;
        private bool _waitForLoad;
        private static float _leftAt;

        /// <summary>
        /// The guest's own world is being unloaded (score screen or menu). Everything of ours must let go of it at once: the
        /// host goes on sending, and writing into a world that is being taken down crashed the guest after a defeat
        /// (dump 2026-12-01 19:28, reproduced 1 of 2 with test_guestleave.py).
        /// </summary>
        public static void Leave()
        {
            bool was = Active;
            Active = false;
            ResetRequested = true;
            GuestMirrorSystem.ResetRequested = true;
            if (!was || UnityEngine.Time.realtimeSinceStartup - _leftAt < 2f) return;
            _leftAt = UnityEngine.Time.realtimeSinceStartup;
            if (Plugin.Net != null && Plugin.Net.Connected) Plugin.Net.Send("{\"t\":\"left\"}");
            Plugin.Write("guest leaves its game: nothing is written into it any more");
        }

        private readonly List<(Entity e, int frame)> _hideLater = new List<(Entity, int)>();
        private static bool IsCampaign()
        {
            // 0.4.3: challenge maps (Block) run mission scripts like the campaign
            try { var t = Il2CppSystems.GameStateSystems.GameState.Settings.missionConfiguration.type; return t == ScriptableObjectDefinitions.MissionConfiguration.MissionType.Campaign || t == ScriptableObjectDefinitions.MissionConfiguration.MissionType.Block; }
            catch (Exception) { return false; }
        }

        /// <summary>0.4.6 (crash worker; the ui worker's SEHException on the guest's rejoin): co-op ended while the puppets
        /// were active (the host stopped hosting, a kick: the role goes Off without Leave(), on purpose, SimGuard keeps
        /// that world frozen), the guest went to its main menu and joined again. Active was still true, so the first host
        /// frame was applied in a world without a game: the clock read named no entity (SEHException out of the game's
        /// native null check). A new co-op start (a new transport object) that finds no running game here drops the old
        /// puppets like a host reload does. A start inside the still loaded puppet world stays as it was.</summary>
        private object _netSeen;
        internal static int StaleDrops;
        private void DropStale()
        {
            var net = Plugin.Net;
            if (ReferenceEquals(net, _netSeen)) return;
            _netSeen = net;
            if (!Active || !Features.On("stalepup")) return;
            string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            if (!UI.LoadingProgressBar.inProgress && scene == "GameWorld" && Snapshot.HasClock(EntityManager)) return;
            StaleDrops++;
            Active = false;
            ResetRequested = true;
            GuestMirrorSystem.ResetRequested = true;
            Plugin.Write($"new co-op start with the puppets of an earlier session still active and no game loaded (scene {scene}): dropped");
        }

        private void Tick()
        {
            DropStale();
            for (int i = _hideLater.Count - 1; i >= 0; i--)
                if (UnityEngine.Time.frameCount >= _hideLater[i].frame)
                {
                    if (Ecs.Exists(EntityManager, _hideLater[i].e)) Ecs.SetEnabled(EntityManager, _hideLater[i].e, false);
                    _hideLater.RemoveAt(i);
                }
            if (ResetRequested)
            {
                _hideLater.Clear(); _retryAt.Clear(); _checkAt = 0;
                ResetRequested = false;
                Active = false;
                _map.Clear(); _reverse.Clear(); _track.Clear(); _objOf.Clear(); _verOf.Clear(); _prefabs.Clear(); _missingPrefab.Clear(); _recent.Clear(); _recentOrder.Clear();
                _readyLogged = false;
                _readySentFor = -1;
                _clockSet = false; _gotFrame = false; _held.Clear(); _lastRelease = 0f; _pend.Clear(); _stampPrev = _stampLast = float.NegativeInfinity; _ivl = 1f / 60f; _dev = 0f; _delay = 0;
                _waitForLoad = true;
                Commands.InMapper = null;
                Plugin.Write("puppets cleared, waiting for the next game");
            }
            if (_waitForLoad && UI.LoadingProgressBar.inProgress) _waitForLoad = false; // our reload has started
            if (!Active)
            {
                while (Incoming.TryDequeue(out _)) { } // nothing to apply before our own save is loaded
                if (_waitForLoad || !Ready()) return;
                Activate();
            }
            // tell the host we are ready on every (re)connection; it answers with a keyframe
            if (Plugin.Net.Connected && Plugin.Net.Connection != _readySentFor)
            {
                _readySentFor = Plugin.Net.Connection;
                Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "ready" }));
                Plugin.Write($"sent ready on connection {_readySentFor}");
            }

            _sw.Restart();
            var em = EntityManager;
            if (_clockSet) _clock += UnityEngine.Time.deltaTime; // the host's time scale is ours too
            float realNow = UnityEngine.Time.unscaledTime;
            if (NetJitter != null)
            {
                while (Incoming.TryDequeue(out var f))
                {
                    float at = math.max(_lastRelease, realNow + _jitRnd.Next(NetJitter[0], NetJitter[1] + 1) / 1000f);
                    _lastRelease = at;
                    _held.Enqueue((at, f));
                }
                while (_held.Count > 0 && _held.Peek().at <= realNow)
                {
                    var f = _held.Dequeue().f;
                    try { Apply(em, f); }
                    catch (Exception ex) { if (_errors++ < 5) Plugin.Write($"snapshot apply failed: {ex}"); }
                }
            }
            else
                while (Incoming.TryDequeue(out var frame))
                {
                    try { Apply(em, frame); }
                    catch (Exception ex) { if (_errors++ < 5) Plugin.Write($"snapshot apply failed: {ex}"); }
                }
            bool received = _gotFrame;
            if (_gotFrame)
            {
                _gotFrame = false;
                if (!float.IsInfinity(_stampPrev) && _stampLast > _stampPrev) _ivl += (math.min(0.25f, _stampLast - _stampPrev) - _ivl) * 0.05f;
                double err = _hostNewest - _delay - _clock;
                // 0.4.6 (playtest 2026-12-21, item 3): paused, the clock sits on the newest host state, so err = -delay fed
                // the jitter and the delay climbed to its 200 ms cap; after every unpause the guest drew 200 ms late for 1-3 s
                if (UnityEngine.Time.timeScale > 0f || !Features.On("pausedev")) _dev += ((float)Math.Abs(err) - _dev) * 0.05f;
                _delay = math.clamp(_ivl + 2f * _dev, 1f / 120f, 0.2f * math.max(1f, UnityEngine.Time.timeScale));
                _clockErrSum += Math.Abs(err); _clockErrN++; if (Math.Abs(err) > _clockErrMax) _clockErrMax = Math.Abs(err);
                if (!SmoothClock || UnityEngine.Time.timeScale == 0f) _clock = _hostNewest;
                else if (Math.Abs(err) > ClockJump * math.max(1f, UnityEngine.Time.timeScale)) { _clock = _hostNewest - _delay; _clockJumps++; }
                else _clock += err * ClockGain;
            }
            // never far past the newest host state: when the host hangs (or a frame is late) the guest waits like the host
            // instead of guessing ahead and then snapping back
            if (SmoothClock && _clockSet && !float.IsInfinity(_stampPrev))
            {
                if (_clock > _hostNewest) { _clock = _hostNewest; _dbgHold++; }
                Lag = (float)((_hostNewest - _clock) / math.max(1f, UnityEngine.Time.timeScale));
            }
            if (_clockSet && UnityEngine.Time.timeScale == 0f && !float.IsInfinity(_stampPrev)) _clock = _hostNewest; // 0.4.3 z15j: paused = newest host state
            if (_clockSet)
            {
                var st = Snapshot.GetClock(em);
                st.elapsedTime = Clock;
                Snapshot.SetClock(em, st);
            }
            _sw.Stop();
            _msApply += _sw.Elapsed.TotalMilliseconds;
            try { FogHide.GuestTick(em); } catch (Exception ex) { if (_errors++ < 5) Plugin.Write($"fog hide failed: {ex}"); }

            _sw.Restart();
            Smooth(received);
            _sw.Stop();
            _msSmooth += _sw.Elapsed.TotalMilliseconds;
            _frames++;
            float rt = UnityEngine.Time.realtimeSinceStartup;
            if (rt >= _nextLog)
            {
                // puppets that vanished WITHOUT a removal from the host (destroyed by a guest system?)
                var vanished = new Dictionary<int, int>();
                foreach (var kv in _map)
                    if (!Ecs.Exists(EntityManager, kv.Value) && _objOf.TryGetValue(kv.Key, out int vo)) { vanished.TryGetValue(vo, out int vn); vanished[vo] = vn + 1; }
                if (vanished.Count > 0) Plugin.Write("guest puppets VANISHED without host removal: " + string.Join(" ", vanished.Select(v => $"obj{v.Key}x{v.Value}")));
                Plugin.Write($"guest puppets: {_map.Count} mapped, {_moving} moving, apply {_msApply / math.max(1, _frames):F3} ms/frame, " +
                             $"smooth {_msSmooth / math.max(1, _frames):F3} ms/frame, {_records / 5f:F0} records/s, spawned {_spawned}, destroyed {_destroyed}, " +
                             $"clock err avg {_clockErrSum / math.max(1, _clockErrN) * 1000:F1} max {_clockErrMax * 1000:F1} ms, jumps {_clockJumps}, delay {_delay * 1000:F0} ms (frame {_ivl * 1000:F0}, jitter {_dev * 1000:F0}), waits {_dbgHold}, overflow {_dbgOverflow}");
                _dbgHold = _dbgOverflow = 0;
                _clockErrSum = 0; _clockErrMax = 0; _clockErrN = 0; _clockJumps = 0;
                _nextLog = rt + 5f;
                _msApply = _msSmooth = 0; _records = 0; _frames = 0;
            }
        }

        /// <summary>The guest has finished loading the save (loading screen gone, units exist, game world scene).</summary>
        private bool Ready()
        {
            if (UI.LoadingProgressBar.inProgress) return false;
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "GameWorld") return false;
            if (!Snapshot.HasClock(EntityManager) || !Snapshot.Movers.Any(EntityManager)) return false;
            if (!_readyLogged) { _readyLogged = true; Plugin.Write($"guest ready: {Snapshot.Movers.Count(EntityManager)} own movers loaded"); }
            return true;
        }

        private void Activate()
        {
            Active = true;
            _ownLoadTime = Snapshot.Now(EntityManager);
            Commands.OutMapper = HostId;
            Commands.InMapper = hostId =>
            {
                var p = hostId.Split(':');
                if (p.Length != 2) return Entity.Null;
                long key = Key(int.Parse(p[0]), int.Parse(p[1]));
                if (_map.TryGetValue(key, out var mine) && Ecs.Exists(EntityManager, mine)) return mine;
                // a unit removed a moment ago: messages that still name it (alert removal for a buried body) must find
                // the same guest entity (retired puppets stay as disabled entities)
                if (_recent.TryGetValue(key, out var gone) && Ecs.Exists(EntityManager, gone)) return gone;
                var b = GuestMirrorSystem.Local(key); // buildings and other mirrored entities
                return b != Entity.Null && Ecs.Exists(EntityManager, b) ? b : Entity.Null;
            };
            var off = new List<string>();
            // 0.4.0: World.Systems hands out interop base wrappers (GetType() is ComponentSystemBase), the game type name
            // comes from the il2cpp object (pair3 2026-12-13: 0 systems off, the guest simulated on its own and Burst aborted)
            foreach (var s in World.Systems)
            {
                if (s == null) continue;
                string n = s.GetIl2CppType().Name;
                if (Array.IndexOf(SimSystems, n) >= 0 && !(n == "SquadsSystem" && Features.On("squadlocal")) || !Features.On("tomb") && n == "TombstonesSystem") { s.Enabled = false; off.Add(n); }
            }
            SimGuard.Off(World, off); // 0.4.6 item 1: back on when this process hosts or plays alone later
            foreach (var p in Snapshot.Prefabs.Entities(EntityManager))
                {
                    int id = Ecs.Get<ObjectId>(EntityManager, p).value;
                    if (!_prefabs.ContainsKey(id)) _prefabs[id] = p;
                }
            Plugin.Write($"puppet mode on: {off.Count} systems off ({string.Join(",", off)}); {_prefabs.Count} prefabs; waiting for the host's full state");
        }

        private Ecs.QueryAny _deadQ;
        private void Apply(EntityManager em, byte[] frame)
        {
            using (var r = new BinaryReader(Snapshot.Unpack(frame)))
            {
                float now = r.ReadSingle();
                if (now != _stampLast) { _stampPrev = _stampLast; _stampLast = now; }
                byte speed = r.ReadByte();
                float uts = r.ReadSingle();
                bool keyframe = r.ReadBoolean();
                var st = Snapshot.GetClock(em);
                if (keyframe || !_clockSet) { _clock = now; _clockSet = true; st.elapsedTime = now; } // else the clock follows in OnUpdate
                _hostNewest = now; _gotFrame = true;
                st.timeSpeed = (Utility.EnumsStorage.TimeSpeed)speed;
                Snapshot.SetClock(em, st);
                UnityEngine.Time.timeScale = uts; // same clock rate as the host (pause = 0)

                // Reuse our own loaded entities by id only when both started from the same save at the same moment
                // (same session time). A guest that rejoins later loaded an old save: its ids mean other units.
                bool sameStart = keyframe && math.abs(_ownLoadTime - now) < 5f;
                if (keyframe) Plugin.Write($"keyframe at host time {now:F2}, own save time {_ownLoadTime:F2}: reuse own units {(sameStart ? "yes" : "no")}");
                if (keyframe) JoinCamera.Arm();
                var used = keyframe ? new HashSet<Entity>() : null;
                var inKeyframe = keyframe ? new HashSet<long>() : null;
                // own unmapped entities by type, to match unmoved ones (buildings, enemy structures) by position
                Dictionary<int, List<(Entity e, float3 pos)>> ownByType = null;
                if (keyframe) // position matching on EVERY keyframe: a freshly loaded save has other entity ids than the host (2026-11-25 crash)
                {
                    ownByType = new Dictionary<int, List<(Entity, float3)>>();
                    foreach (var oe in Snapshot.Movers.Entities(em))
                        {
                            if (_reverse.ContainsKey(oe)) continue;
                            int oid = Ecs.Get<ObjectId>(em, oe).value;
                            if (!ownByType.TryGetValue(oid, out var list)) ownByType[oid] = list = new List<(Entity, float3)>();
                            list.Add((oe, Ecs.Get<LocalTransform>(em, oe).Position));
                        }
                }
                int count = r.ReadInt32();
                int index = 0;
                for (int n = 0; n < count; n++)
                {
                    index += (int)Snapshot.ReadVar(r); // gap to the previous record (records come in index order)
                    byte mask = r.ReadByte();
                    int version;
                    if ((mask & Snapshot.New) != 0) { version = (int)Snapshot.ReadVar(r); _verOf[index] = version; }
                    else if (!_verOf.TryGetValue(index, out version)) version = -1; // unknown: fields are skipped
                    long key = Key(index, version);
                    inKeyframe?.Add(key);
                    Entity e = Entity.Null;
                    if ((mask & Snapshot.New) != 0)
                    {
                        int objId = r.ReadInt32();
                        bool mapped = _map.TryGetValue(key, out var old);
                        if (mapped && !Lost(em, old)) e = old; // resent after a reset
                        else if (mapped && (!_prefabs.TryGetValue(objId, out var prefab) || !Ecs.Has<LocalTransform>(em, prefab)))
                        {
                            if (_missingPrefab.Add(objId)) Plugin.Write($"cannot restore {Wire(key)}: no usable prefab for ObjectId {objId}");
                        }
                        else
                        {
                            float3? hostPos = null;
                            if (ownByType != null && (mask & Snapshot.Pos) != 0)
                            {
                                long at = r.BaseStream.Position; // peek at the position that follows
                                hostPos = new float3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                                r.BaseStream.Position = at;
                            }
                            e = Spawn(em, index, version, objId, sameStart, used, ownByType, hostPos);
                        }
                        if (mapped && e != Entity.Null && old != e)
                        {
                            Forget(key, old);
                            if (_restored++ < 12) Plugin.Write($"puppet restored: host {Wire(key)} obj{objId}, {old.Index}:{old.Version} -> {e.Index}:{e.Version}");
                        }
                        if (e != Entity.Null) { _map[key] = e; _reverse[e] = key; _objOf[key] = objId; }
                    }
                    else if (!_map.TryGetValue(key, out e) || !Ecs.Exists(em, e)) e = Entity.Null;
                    ReadFields(em, r, e, mask, now);
                    _records++;
                }
                int removed = r.ReadInt32();
                for (int n = 0; n < removed; n++)
                {
                    int gi = (int)Snapshot.ReadVar(r), gv = (int)Snapshot.ReadVar(r);
                    if (_verOf.TryGetValue(gi, out int cur) && cur == gv) _verOf.Remove(gi); // a newer unit at this index stays
                    long key = Key(gi, gv);
                    if (_map.TryGetValue(key, out var e))
                    {
                        RemovePuppet(em, key, e);
                        _destroyed++;
                    }
                    _records++;
                }

                if (keyframe)
                {
                    // puppets of host units that vanished while we were disconnected
                    int stale = 0;
                    var staleKeys = new List<long>();
                    foreach (var kv in _map) if (!inKeyframe.Contains(kv.Key)) staleKeys.Add(kv.Key);
                    foreach (var k in staleKeys)
                    {
                        var se = _map[k];
                        RemovePuppet(em, k, se);
                        stale++;
                    }
                    if (stale > 0) Plugin.Write($"keyframe removed {stale} stale puppets");
                    // movers the guest has but the host does not (guest-only leftovers from before puppet mode)
                    // Campaign missions: only hidden, never destroyed. The game's own systems (most likely the mission
                    // scripts) may already have recorded command-buffer writes to them; playing those back on a destroyed
                    // entity crashed the guest at join (3 Natives 4 of 4, 7c, 2026-12-02). Tagged InternalDisable first
                    // and disabled 4 frames later (disabled at once: 7c crashed in the unit space cache, index 2048 of 2048).
                    // Everything else (sandbox, endless): destroyed as in 0.2.10. Hiding there crashed the guest in the
                    // space cache (spellkeep 4 of 4, also without InternalDisable; destroying 2 of 2 fine, 2026-12-02).
                    int extra = 0; bool keep = Features.On("keepextra") && IsCampaign();
                    foreach (var e in Snapshot.Movers.Entities(em))
                            if (!_reverse.ContainsKey(e))
                            {
                                if (Ecs.Has<ObjectId>(em, e)) { int xo = Ecs.Get<ObjectId>(em, e).value; _extraTypes[xo] = _extraTypes.TryGetValue(xo, out var xc) ? xc + 1 : 1; }
                                if (keep) { if (!Ecs.Has<InternalDisable>(em, e)) Ecs.Add<InternalDisable>(em, e); _hideLater.Add((e, UnityEngine.Time.frameCount + 4)); }
                                else Retire(em, e);
                                extra++;
                            }
                    // corpses from the loaded save lose their unit components, so they are not movers; the host has
                    // usually cleared them by the time a guest joins (rejoin over Steam left 32 extra corpses). Hide them.
                    int corpses = 0;
                    _deadQ ??= new Ecs.QueryAny(new[] { Ecs.Ti<Dead>(), Ecs.Ti<DeadInProgress>(), Ecs.Ti<DeadProcessed>() }, Ecs.RO<LocalTransform>(), Ecs.RO<ObjectId>());
                    foreach (var e in _deadQ.Entities(em))
                            if (!_reverse.ContainsKey(e) && !Snapshot.IsMover(em, e)) { Ecs.SetEnabled(em, e, false); corpses++; }
                    Plugin.Write($"keyframe: {count} host units, {_map.Count} mapped, spawned {_spawned}, reused nearest {_reusedNear}, removed {extra} guest-only ({(keep ? "hidden, campaign" : "destroyed")}), hid {corpses} old corpses; spawned types {Types(_spawnTypes)}; guest-only types {Types(_extraTypes)}");
                    // 0.4.0 check: does new Entity { Index, Version } give the same raw value as the game's entity? (pair5: the guest
                    // mirror hung, suspected per-record full scans because this never matched)
                    foreach (var kv in _map) { var g = kv.Value; var t = new Entity { Index = g.Index, Version = g.Version };
                        Plugin.Write($"entity raw check: game {g.m_RawData:X16} ({g.Index}:{g.Version}) rebuilt {t.m_RawData:X16} same {t.m_RawData == g.m_RawData}"); break; }
                }
            }
        }

        private void Forget(long key, Entity e)
        {
            _map.Remove(key); _reverse.Remove(e); _track.Remove(e); _pend.Remove(e);
            _objOf.Remove(key); _retryAt.Remove(key);
        }

        private void RemovePuppet(EntityManager em, long key, Entity e)
        {
            Forget(key, e);
            if (Lost(em, e)) return;
            Recent(key, e);
            // A failed retirement used to discard all subsequent removals in this frame.
            try { Retire(em, e); }
            catch (Exception ex) { WriteFailed(e, ex); }
        }

        // DestroyEntity can leave a cleanup-only entity alive for several frames. A missing
        // transform alone is insufficient: never duplicate a live unit with an unusual layout.
        private static bool Lost(EntityManager em, Entity e) =>
            !Ecs.Exists(em, e) || (!Ecs.Has<LocalTransform>(em, e) &&
                Ecs.TryTi("Unity.Entities.CleanupEntity", out var cleanup) && Ecs.Has(em, e, cleanup));

        // Ask for one full New record, including health, animation, state and a fresh prediction
        // baseline. Never reconstruct from a delta or respawn until the host confirms this version.
        private readonly Dictionary<long, float> _retryAt = new();
        private float _checkAt;
        private int _restored;
        private bool RequestRepair(EntityManager em, Entity e, float now)
        {
            if (!_reverse.TryGetValue(e, out var key) || (_retryAt.TryGetValue(key, out var at) && now < at) ||
                !_objOf.TryGetValue(key, out int obj) || _missingPrefab.Contains(obj) || !Lost(em, e)) return false;
            _retryAt[key] = now + 2f;
            Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "puprefresh", ["i"] = (int)(key >> 32), ["v"] = (int)key }));
            return true;
        }

        /// <summary>A unit new to the guest: in the keyframe reuse our own entity with the same id and type (both
        /// loaded the same save; ids checked equal), otherwise instantiate the prefab with the same ObjectId.</summary>
        private int _reusedNear;
        private readonly Dictionary<int, int> _spawnTypes = new Dictionary<int, int>(), _extraTypes = new Dictionary<int, int>();
        private static string Types(Dictionary<int, int> d) { var sb = new System.Text.StringBuilder(); foreach (var kv in d) sb.Append($"{kv.Key}x{kv.Value} "); d.Clear(); return sb.ToString().Trim(); }

        private Entity Spawn(EntityManager em, int index, int version, int objId, bool sameStart, HashSet<Entity> used,
            Dictionary<int, List<(Entity e, float3 pos)>> ownByType, float3? hostPos)
        {
            // late join / rejoin: our save is older, but things that never moved (buildings, enemy structures) are
            // still where the host has them: reuse the own one of the same type within 0.5 m
            if (ownByType != null && hostPos.HasValue && ownByType.TryGetValue(objId, out var cands))
                for (int i = 0; i < cands.Count; i++)
                    if (!used.Contains(cands[i].e) && !_reverse.ContainsKey(cands[i].e) && math.distancesq(cands[i].pos.xz, hostPos.Value.xz) < 0.25f)
                    {
                        used.Add(cands[i].e);
                        return cands[i].e;
                    }
            if (sameStart)
            {
                var own = new Entity { Index = index, Version = version };
                // never an entity that is already a puppet: a puppet spawned earlier in this keyframe can get exactly this
                // index:version (two host units then shared one puppet, City of Joy 2026-11-26)
                if (Safe.Alive(em, own) && !used.Contains(own) && !_reverse.ContainsKey(own) && Snapshot.IsMover(em, own)
                    && Ecs.Get<ObjectId>(em, own).value == objId)
                {
                    used.Add(own);
                    return own;
                }
            }
            // keyframe: a moving unit (animal, boid, citizen, soldier) of this type that we own but could not match by
            // id or position: take the nearest unused one instead of a fresh prefab. A fresh prefab plus the hidden own
            // copy crashed the guest in a Burst job after the campaign start cutscene (camp1-3, 2026-12-13).
            if (ownByType != null && hostPos.HasValue && Features.On("reusenear") && ownByType.TryGetValue(objId, out var near))
            {
                int best = -1; float bd = float.MaxValue;
                for (int i = 0; i < near.Count; i++)
                {
                    var c = near[i].e;
                    if (used.Contains(c) || _reverse.ContainsKey(c)) continue;
                    float d = math.distancesq(near[i].pos.xz, hostPos.Value.xz);
                    if (d < bd) { bd = d; best = i; }
                }
                if (best >= 0)
                {
                    var c = near[best].e;
                    if (Ecs.Has<MoveHeading>(em, c) || Ecs.Has(em, c, Ecs.TiOf<AnimalBase>()) || Ecs.Has<Boid>(em, c) || Ecs.Has<Citizen>(em, c))
                    {
                        used.Add(c); _reusedNear++;
                        return c;
                    }
                }
            }
            if (!_prefabs.TryGetValue(objId, out var prefab))
            {
                if (_missingPrefab.Add(objId)) Plugin.Write($"no prefab for ObjectId {objId}: unit not shown");
                return Entity.Null;
            }
            _spawned++;
            _spawnTypes[objId] = _spawnTypes.TryGetValue(objId, out var sc) ? sc + 1 : 1;
            return Ecs.Instantiate(em, prefab);
        }

        /// <summary>
        /// Remove an entity the host does not have. Units, animals and projectiles are destroyed (proven in combat);
        /// anything else (buildings, enemy structures that UI or missions may still reference) is only disabled:
        /// destroying the guest's own enemy structures on a late join crashed the game natively (2026-11-25).
        /// </summary>
        private static void Retire(EntityManager em, Entity e)
        {
            if (!Ecs.Exists(em, e)) return;
            bool unit = Ecs.Has<MoveHeading>(em, e) || Ecs.Has(em, e, Ecs.TiOf<AnimalBase>()) || Ecs.Has<Boid>(em, e) || Ecs.Has<Citizen>(em, e)
                        || Ecs.Has<ProjectileFlyData>(em, e) || Ecs.Has<ProjectileStuckData>(em, e);
            if (unit) Ecs.Destroy(em, e);
            else Ecs.SetEnabled(em, e, false); // with its model parts
        }

        /// <summary>Read the fields in mask order; e may be Entity.Null (unknown unit): fields are skipped then.</summary>
        // playtest 0.3.7 (guest log): twice a write to a puppet threw inside SetComponentData and the rest of
        // that snapshot frame was lost. A failed write now only skips that entity; the reader keeps its place.
        private int _writeErrors;
        private void WriteFailed(Entity e, Exception ex)
        {
            if (_writeErrors++ < 5) Plugin.Write($"puppet write skipped for {e}: {ex.GetType().Name} {ex.Message}");
        }

        // 0.4.0: position and rotation live in LocalTransform; read, change, write (Scale stays)
        // 0.4.6 crash fix (owner's guest crash 2026-12-20 23:31, dump: entity 81865:5): a puppet that exists but has no
        // LocalTransform made the native read return a pointer far outside its chunk; the access violation in this
        // method killed the game (.NET 6 fail-fast, the catch around the call never ran). Now: ask first, skip the
        // position and rotation of such a puppet, apply the rest of its record (health, state). With the test switch
        // "ecsguard" off the unchecked read of 0.4.0-0.4.5 runs again (mutation check).
        private void SetPos(EntityManager em, Entity e, float3 p)
        {
            var ti = Ecs.Ti<LocalTransform>();
            if (!Ecs.Has(em, e, ti) && Ecs.GuardOn) { NoTransform(em, e); return; }
            var lt = *(LocalTransform*)Ecs.PtrROKnown(em, e, ti); lt.Position = p; Ecs.SetKnown(em, e, ti, lt);
        }
        private void SetRot(EntityManager em, Entity e, quaternion q)
        {
            var ti = Ecs.Ti<LocalTransform>();
            if (!Ecs.Has(em, e, ti) && Ecs.GuardOn) { NoTransform(em, e); return; }
            var lt = *(LocalTransform*)Ecs.PtrROKnown(em, e, ti); lt.Rotation = q; Ecs.SetKnown(em, e, ti, lt);
        }

        /// <summary>Writes to a puppet without LocalTransform that were skipped (test API "ecsguard").</summary>
        internal static long NoTransformSkips;
        private readonly HashSet<Entity> _noTransformSeen = new HashSet<Entity>();
        /// <summary>Count, and say for the first 8 such puppets what they are (nobody knows yet which unit loses its
        /// LocalTransform on the guest, or why; this line is the evidence the crash dumps could not give).</summary>
        private void NoTransform(EntityManager em, Entity e)
        {
            NoTransformSkips++;
            if (_noTransformSeen.Count >= 8 || !_noTransformSeen.Add(e)) return;
            string what;
            try
            {
                string obj = Ecs.TryGet<ObjectId>(em, e, out var o) ? o.value.ToString() : "none";
                string host = _reverse.TryGetValue(e, out long k) ? Wire(k) : "?";
                what = $"ObjectId {obj}, host unit {host}, {(Ecs.Has<Disabled>(em, e) ? "disabled, " : "")}{(Ecs.Has<Prefab>(em, e) ? "PREFAB, " : "")}components: " +
                       string.Join(" ", Ecs.Types(em, e).Select(t => Ecs.Name(t)));
            }
            catch (Exception ex) { what = "details failed: " + ex.Message; }
            Plugin.Write($"puppet {e.Index}:{e.Version} has no LocalTransform, position and rotation skipped ({what})");
        }

        private void ReadFields(EntityManager em, BinaryReader r, Entity e, byte mask, float now)
        {
            bool ok = e != Entity.Null && Ecs.Exists(em, e);
            if ((mask & Snapshot.PosQ) != 0)
            {
                uint x = Snapshot.ReadVar(r);
                bool velSame = (x & 1) != 0;
                uint y = Snapshot.ReadVar(r);
                bool velDerived = (y & 1) != 0;
                var qd = new float3(Snapshot.Unzig(x >> 1), Snapshot.Unzig(y >> 1), Snapshot.Unzig(Snapshot.ReadVar(r)));
                float3? vel = null;
                if (!velSame && !velDerived) vel = Snapshot.VelF(new int3(Snapshot.Unzig(Snapshot.ReadVar(r)), Snapshot.Unzig(Snapshot.ReadVar(r)), Snapshot.Unzig(Snapshot.ReadVar(r))));
                if (ok && _track.TryGetValue(e, out var tq) && tq.HasPos)
                {
                    var pos = Snapshot.Predict(tq.Pos, tq.Vel, now - tq.Time) + qd * 0.001f;
                    if (velDerived) tq.Vel = Snapshot.Derived(tq.Pos, tq.Time, pos, now, tq.Vel);
                    else if (vel.HasValue) tq.Vel = vel.Value;
                    tq.Pos = pos; tq.Time = now;
                    Show(e, ref tq);
                    _track[e] = tq;
                    _pend.TryGetValue(e, out var qd2);
                    try { SetPos(em, e, Drawn(tq, Clock, qd2)); } catch (Exception ex) { WriteFailed(e, ex); ok = false; }
                }
            }
            else if ((mask & Snapshot.Pos) != 0)
            {
                var pos = new float3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var vel = new float3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                if (ok)
                {
                    var t0 = _track.TryGetValue(e, out var old0) ? old0 : default;
                    t0.Pos = pos; t0.Vel = vel; t0.Time = now; t0.HasPos = true;
                    t0.SPos = pos; t0.SVel = vel; t0.STime = now; t0.Pending = false; // full positions (spawn, pause): at once
                    if (_pend.TryGetValue(e, out var q0)) q0.N = 0;
                    _track[e] = t0;
                    try { SetPos(em, e, pos); } catch (Exception ex) { WriteFailed(e, ex); ok = false; }
                }
            }
            if ((mask & Snapshot.Rot) != 0)
            {
                var q = (mask & Snapshot.RotY) != 0 ? Snapshot.YawQ(r.ReadUInt16()) : new quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                if (ok)
                {
                    try { SetRot(em, e, q); } catch (Exception ex) { WriteFailed(e, ex); ok = false; }
                    var t1 = _track.TryGetValue(e, out var old1) ? old1 : default;
                    t1.Rot = q; t1.HasRot = true;
                    _track[e] = t1;
                }
            }
            if ((mask & Snapshot.Anim) != 0)
            {
                float type = r.ReadSingle();
                float time = r.ReadSingle(), loop = r.ReadSingle();
                if (ok) try
                {
                    if (type >= 0 && Ecs.Has<MmAnimationPropertyType>(em, e)) Ecs.Set(em, e, new MmAnimationPropertyType { Value = type });
                    if (Ecs.Has<MmAnimationPropertyTime>(em, e)) Ecs.Set(em, e, new MmAnimationPropertyTime { Value = time });
                    if (Ecs.Has<MmAnimationPropertyLoop>(em, e)) Ecs.Set(em, e, new MmAnimationPropertyLoop { Value = loop });
                }
                catch (Exception ex) { WriteFailed(e, ex); ok = false; }
            }
            if ((mask & Snapshot.Hp) != 0)
            {
                float hp = r.ReadSingle(), attacked = r.ReadSingle();
                if (ok && !float.IsNaN(hp) && Ecs.Has<Health>(em, e)) try
                {
                    var h = Ecs.Get<Health>(em, e);
                    h.currentHealth = hp;
                    h.underAttackTimerEnd = attacked; // health bar shows while under attack
                    Ecs.Set(em, e, h);
                    // playtest 0.2.9 #13: the systems that fill the bar and add Damaged are off on the guest, so unit
                    // bars never showed. TriggerBarRefresh makes the game's own BarDrawSystem recompute both.
                    if (Features.On("hpbars") && Ecs.Has<Components.HealthBarReference>(em, e)
                        && !Ecs.Has<Components.TriggerBarRefresh>(em, e))
                        Ecs.Add<Components.TriggerBarRefresh>(em, e);
                }
                catch (Exception ex) { WriteFailed(e, ex); ok = false; }
            }
            if ((mask & Snapshot.State) != 0)
            {
                r.ReadInt32(); // bits (the JSON lists the components)
                string json = r.ReadString();
                if (ok) try { ApplyState(em, e, json.Length > 0 ? JObject.Parse(json) : null); } catch (Exception ex) { WriteFailed(e, ex); }
            }
        }

        /// <summary>
        /// Make the state components (dead, projectile) match the host, with the host's data. A component is only
        /// added when its data arrived: never zeroed (zeroed ProjectileFlyData crashes the game).
        /// </summary>
        private void ApplyState(EntityManager em, Entity e, JObject extras)
        {
            var tis = Snapshot.StateTi;
            for (int i = 0; i < tis.Length; i++)
            {
                var st = Snapshot.StateTypes[i]; var ti = tis[i];
                bool has = Ecs.Has(em, e, ti);
                var token = extras?[st.Name];
                if (token == null)
                {
                    if (has) Ecs.Remove(em, e, ti);
                    continue;
                }
                if (Ecs.Size(ti) == 0)
                {
                    if (!has) Ecs.Add(em, e, ti);
                    continue;
                }
                object data;
                try { data = Commands.ReadStruct(st, token, 0); }
                catch (Exception ex)
                {
                    if (_errors++ < 5) Plugin.Write($"state {st.Name} not applied ({ex.Message}); component left out");
                    continue;
                }
                // added and filled in a row (no frame in between): never seen zeroed by the game's systems
                if (!has) Ecs.Add(em, e, ti);
                Ecs.SetBoxed(em, e, ti, data);
            }
        }

        /// <summary>
        /// Put EVERY puppet where the host's unit is NOW: last update + host velocity * session time since, and the
        /// host's rotation. Done every frame for all units, also standing ones: guest systems that still run may move
        /// units, and with delta updates the host would never notice (10 of 269 were off at start, 2026-11-25).
        /// The host corrects as soon as its own unit is more than 2 cm from this prediction.
        /// </summary>
        private void Smooth(bool received)
        {
            var em = EntityManager;
            float now = _clockSet ? Clock : Snapshot.Now(em);
            bool paused = UnityEngine.Time.timeScale == 0f;
            DrawnAt = now;
            _promote.Clear();
            float rt = UnityEngine.Time.unscaledTime;
            int repairs = 0;
            if (received && rt >= _checkAt && Plugin.Net.Connected && Features.On("pupheal"))
            {
                _checkAt = rt + 0.5f;
                if (!UI.LoadingProgressBar.inProgress && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "GameWorld")
                    repairs = 16;
            }
            var tiLT = Ecs.Ti<LocalTransform>();
            _moving = 0;
            foreach (var kv in _track)
            {
                var tr = kv.Value;
                var e = kv.Key;
                // 0.4.0: one LocalTransform read and write per puppet (was Translation and Rotation)
                // 0.4.6: Has is false for a puppet that is gone too; the read and the write below are the unchecked ones
                // (same entity, same type, no structural change in between), so the guard costs nothing here
                if (!(tr.HasPos || tr.HasRot)) continue;
                if (!Ecs.Has(em, e, tiLT))
                {
                    if (repairs > 0 && RequestRepair(em, e, rt)) repairs--;
                    continue;
                }
                var lt = *(LocalTransform*)Ecs.PtrROKnown(em, e, tiLT);
                if (tr.HasPos)
                {
                    PendQ q = null;
                    if (tr.Pending && _pend.TryGetValue(e, out q))
                    {
                        int last = -1;
                        while (last + 1 < q.N && (paused || now >= q.T[last + 1] - ClockEps)) last++; // 0.4.3 z15j: paused = all
                        if (last >= 0)
                        {
                            tr.SPos = q.P[last]; tr.SVel = q.V[last]; tr.STime = q.T[last];
                            int rest = q.N - last - 1;
                            if (rest > 0) { Array.Copy(q.P, last + 1, q.P, 0, rest); Array.Copy(q.V, last + 1, q.V, 0, rest); Array.Copy(q.T, last + 1, q.T, 0, rest); Array.Copy(q.TP, last + 1, q.TP, 0, rest); }
                            q.N = rest;
                            _promote.Add((e, tr.SPos, tr.SVel, tr.STime, rest > 0));
                        }
                    }
                    if (tr.Pending && q != null && q.N == 0) tr.Pending = false;
                    lt.Position = Drawn(tr, now, q);
                    if (tr.SVel.x != 0f || tr.SVel.y != 0f || tr.SVel.z != 0f) _moving++;
                }
                if (tr.HasRot) lt.Rotation = tr.Rot;
                Ecs.SetKnown(em, e, tiLT, lt);
            }
            foreach (var pr in _promote)
            {
                var t = _track[pr.e];
                t.SPos = pr.p; t.SVel = pr.v; t.STime = pr.t; t.Pending = pr.more;
                _track[pr.e] = t;
            }
        }
    }

    /// <summary>
    /// 0.4.0 (cj10, sba2): after loading the host's save the guest camera sometimes stood at a map corner (500,500 on
    /// City of Joy, 320,320 on a sandbox) instead of over the town (2 of 16 bot joins); a right drag outwards then did
    /// nothing. Cause not found. 1.5 s after the keyframe: if the camera is far from every town hall, jump to the nearest
    /// one (the game's own instant camera move). Only right after a load, so a player who looks elsewhere is never moved.
    /// Feature "joincam".
    /// </summary>
    internal static class JoinCamera
    {
        private static float _at = -1f;
        private static Ecs.QueryAny _halls;
        private static Ecs.Query _root;
        private const float Far = 150f;

        public static void Arm()
        {
            if (Features.On("joincam")) _at = UnityEngine.Time.realtimeSinceStartup + 1.5f;
            UnfocusedBorderPatch.Hold(3f);
            if (!TraceOn) return; // camera trace: test runs only (DINAO_COOP_TESTMODE=1)
            _traceUntil = math.max(_traceUntil, UnityEngine.Time.realtimeSinceStartup + 30f); _traceLast = new float3(float.NaN); _traceAt = 0f;
            Plugin.Write("camera trace: keyframe");
        }

        // 0.4.1 (corner hunt): guest camera root position with time for 30 s after each keyframe, a line whenever it moved
        // more than 15 m since the last line (or every 3 s), with the camera system's move/follow state. Counted:
        // Corner = lines with the camera more than Far from every town hall.
        private static float _traceUntil = -1f, _traceAt;
        private static float3 _traceLast;
        internal static int Moved, Checked;
        private static Il2CppSystems.CameraControllerSystem CamSys(World w) =>
            w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.CameraControllerSystem>())?.TryCast<Il2CppSystems.CameraControllerSystem>();

        public static void Trace(World w)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!TraceOn || now > _traceUntil) return;
            try
            {
                var em = w.EntityManager;
                _root ??= new Ecs.Query(Ecs.RO<MainCameraRoot>(), Ecs.RO<LocalTransform>());
                var root = _root.Single(em);
                if (root == Entity.Null) return;
                var c = Ecs.Get<LocalTransform>(em, root).Position;
                bool jump = float.IsNaN(_traceLast.x) || math.distance(c.xz, _traceLast.xz) > 15f;
                if (!jump && now - _traceAt < 3f) return;
                _traceLast = c; _traceAt = now;
                string st = "";
                var cam = CamSys(w);
                if (cam != null)
                {
                    var t = cam._targetCameraPosition; var f = cam._followEntity;
                    st = $" target {t.x:F1} {t.z:F1} follow {(f == Entity.Null ? "-" : f.Index + ":" + f.Version + (Ecs.Exists(em, f) ? "" : "(gone)"))} move {cam._hasMove} focus {cam._hasFocusProcess} custom {cam._hasCustomMoveProcess} ready {cam._ready} center {cam._centerX:F0} {cam._centerY:F0} area {cam._cameraAllowedMovementAreaSize}";
                }
                st += $" mouse {UnfocusedBorderPatch.RealX:F0} {UnfocusedBorderPatch.RealY:F0} screen {UnityEngine.Screen.width}x{UnityEngine.Screen.height} focused {UnityEngine.Application.isFocused} borderblocked {UnfocusedBorderPatch.Blocked} borderoff {UnfocusedBorderPatch.Off}";
                Plugin.Write($"camera trace t={now:F2} {(jump ? "MOVED " : "")}at {c.x:F1} {c.z:F1}{st}");
            }
            catch (Exception ex) { _traceUntil = -1f; Plugin.Write("camera trace: " + (ex.InnerException ?? ex).Message); }
        }

        // M35 (REVIEW-0.4.1 #4): the hold is armed once per real world (World.SequenceNumber), not per Il2CppInterop wrapper
        // reference (a re-created wrapper of the same world re-armed the 3 s border-scroll hold and the trace). The trace and
        // its start need DINAO_COOP_TESTMODE=1; players keep only the join hold and the joincam check (Arm).
        private static ulong _seq;
        private static bool _seqSet;
        internal static bool TraceOn => Plugin.TestMode;
        public static void Tick(World w)
        {
            if (Plugin.Role == Role.Guest)
            {
                ulong seq = w.SequenceNumber;
                if (!_seqSet || seq != _seq)
                {
                    _seq = seq; _seqSet = true;
                    UnfocusedBorderPatch.Hold(3f);
                    if (TraceOn)
                    {
                        _traceUntil = UnityEngine.Time.realtimeSinceStartup + 60f; _traceLast = new float3(float.NaN);
                        Plugin.Write($"camera trace: new world (seq {seq})");
                    }
                }
            }
            if (TraceOn) Trace(w);
            if (_at < 0f || UnityEngine.Time.realtimeSinceStartup < _at) return;
            _at = -1f;
            try
            {
                var em = w.EntityManager;
                _root ??= new Ecs.Query(Ecs.RO<MainCameraRoot>(), Ecs.RO<LocalTransform>());
                var root = _root.Single(em);
                if (root == Entity.Null) { Plugin.Write("join camera: no camera root"); return; }
                var c = Ecs.Get<LocalTransform>(em, root).Position;
                var types = new List<TypeIndex>();
                foreach (var n in new[] { "Components.TownHall", "Components.TownHallAlternative" })
                    if (Ecs.TryTi(n, out var ti)) types.Add(ti);
                _halls ??= new Ecs.QueryAny(types, Ecs.RO<LocalTransform>());
                float best = float.MaxValue; float2 at = default;
                foreach (var e in _halls.Entities(em))
                {
                    var p = Ecs.Get<LocalTransform>(em, e).Position;
                    float d = math.distance(new float2(p.x, p.z), new float2(c.x, c.z));
                    if (d < best) { best = d; at = new float2(p.x, p.z); }
                }
                if (best == float.MaxValue) { Plugin.Write($"join camera at {c.x:F1} {c.z:F1}: no town hall, left as it is"); return; }
                Checked++;
                if (best <= Far) { Plugin.Write($"join camera at {c.x:F1} {c.z:F1}: town hall {best:F0} m away, ok"); return; }
                Moved++;
                CameraDragPatch.JumpTo(w, at);
                var n2 = Ecs.Get<LocalTransform>(em, root).Position;
                Plugin.Write($"join camera at {c.x:F1} {c.z:F1}: town hall {best:F0} m away, moved to the town hall {at.x:F1} {at.y:F1} (now {n2.x:F1} {n2.z:F1})");
            }
            catch (Exception ex) { Guard.Report("JoinCamera", ex); }
        }
    }
}
