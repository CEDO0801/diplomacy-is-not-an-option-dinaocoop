using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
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
        public static EntityQuery Movers;
        public static EntityQuery SessionTime;
        public static EntityQuery Prefabs;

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
        public static int3 VelQ(float3 v) => (int3)math.round(v * VelScale);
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

        public static float3 Half(float3 v) => new float3(math.f16tof32(math.f32tof16(v.x)), math.f16tof32(math.f32tof16(v.y)), math.f16tof32(math.f32tof16(v.z)));
        public static quaternion YawQ(ushort a) => quaternion.RotateY(a * (2f * math.PI / 65536f));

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
        private static ComponentType[] MoverAny()
        {
            var any = new List<ComponentType>
            {
                ComponentType.ReadOnly<MoveHeading>(), ComponentType.ReadOnly<AnimalBase>(), ComponentType.ReadOnly<Enemy>(),
                ComponentType.ReadOnly<EnemyCitizen>(), ComponentType.ReadOnly<Citizen>(),
                ComponentType.ReadOnly<ProjectileFlyData>(), ComponentType.ReadOnly<ProjectileStuckData>(),
            };
            if (Features.On("boids")) any.Add(ComponentType.ReadOnly<Boid>());
            return any.ToArray();
        }

        public static void Init(EntityManager em)
        {
            // Everything that lives and can move: units, citizens, enemies (incl. enemy structures without MoveHeading),
            // enemy citizens, animals (no MoveHeading) and projectiles (own entities with ObjectId).
            Movers = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Translation>(), ComponentType.ReadOnly<Rotation>(), ComponentType.ReadOnly<ObjectId>() },
                Any = MoverAny(),
            });
            SessionTime = em.CreateEntityQuery(ComponentType.ReadWrite<CurrentSessionTimeSingleton>());
            Prefabs = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<ObjectId>(), ComponentType.ReadOnly<Prefab>() },
                Options = EntityQueryOptions.IncludePrefab,
            });
        }

        public static int StateBits(EntityManager em, Entity e)
        {
            int bits = 0;
            for (int i = 0; i < StateTypes.Length; i++)
                if (em.HasComponent(e, ComponentType.ReadOnly(StateTypes[i]))) bits |= 1 << i;
            return bits;
        }

        public static string StateJson(EntityManager em, Entity e)
        {
            var extras = new JObject();
            foreach (var st in StateTypes)
            {
                var ct = ComponentType.ReadOnly(st);
                if (!em.HasComponent(e, ct)) continue;
                extras[st.Name] = TypeManager.GetTypeInfo(ct.TypeIndex).IsZeroSized
                    ? (JToken)true
                    : Commands.WriteStruct(Commands.GetData.MakeGenericMethod(st).Invoke(em, new object[] { e }), 0);
            }
            return extras.ToString(Formatting.None);
        }

        public static bool SameF(float a, float b) => a == b || (float.IsNaN(a) && float.IsNaN(b));

        public static float Now() =>
            SessionTime.IsEmpty ? 0f : SessionTime.GetSingleton<CurrentSessionTimeSingleton>().elapsedTime;
    }

    /// <summary>Host: every frame, send the units whose guest-side prediction drifted, plus spawns and removals.</summary>
    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup), OrderLast = true)]
    public class HostSnapshotSystem : SystemBase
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
            public bool IsSent, HasLast, Listed; // Listed: index is in _active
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

        protected override void OnCreate() => _w = new BinaryWriter(_buf);

        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private void Tick()
        {
            if (!Plugin.Net.Connected) { GuestReady = false; return; }
            if (!GuestReady || Snapshot.SessionTime.IsEmpty) return;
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
            Snapshot.Movers.CompleteDependency();
            var st = Snapshot.SessionTime.GetSingleton<CurrentSessionTimeSingleton>();
            float now = st.elapsedTime;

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

            var entityType = GetEntityTypeHandle();
            var tType = GetComponentTypeHandle<Translation>(true);
            var rType = GetComponentTypeHandle<Rotation>(true);
            var oType = GetComponentTypeHandle<ObjectId>(true);
            var atType = GetComponentTypeHandle<MmAnimationPropertyType>(true);
            var amType = GetComponentTypeHandle<MmAnimationPropertyTime>(true);
            var alType = GetComponentTypeHandle<MmAnimationPropertyLoop>(true);
            var hType = GetComponentTypeHandle<Health>(true);
            var d0 = GetComponentTypeHandle<Dead>(true); var d1 = GetComponentTypeHandle<DeadInProgress>(true); var d2 = GetComponentTypeHandle<DeadProcessed>(true);
            var d3 = GetComponentTypeHandle<ProjectileFlyData>(true); var d4 = GetComponentTypeHandle<ProjectileStuckData>(true);
            var d5 = GetComponentTypeHandle<Citizen>(true); bool citTag = Snapshot.StateTypes.Length > 5;
            using (var chunks = Snapshot.Movers.CreateArchetypeChunkArray(Allocator.TempJob))
            {
                foreach (var chunk in chunks)
                {
                    var ents = chunk.GetNativeArray(entityType);
                    var ts = chunk.GetNativeArray(tType);
                    var rs = chunk.GetNativeArray(rType);
                    var os = chunk.GetNativeArray(oType);
                    bool hasAT = chunk.Has(atType), hasAM = chunk.Has(amType), hasAL = chunk.Has(alType), hasH = chunk.Has(hType);
                    var ats = hasAT ? chunk.GetNativeArray(atType) : default;
                    var ams = hasAM ? chunk.GetNativeArray(amType) : default;
                    var als = hasAL ? chunk.GetNativeArray(alType) : default;
                    var hs = hasH ? chunk.GetNativeArray(hType) : default;
                    int chunkBits = (chunk.Has(d0) ? 1 : 0) | (chunk.Has(d1) ? 2 : 0) | (chunk.Has(d2) ? 4 : 0) | (chunk.Has(d3) ? 8 : 0) | (chunk.Has(d4) ? 16 : 0)
                                    | (citTag && chunk.Has(d5) ? 32 : 0);
                    for (int i = 0; i < chunk.Count; i++)
                    {
                        var e = ents[i];
                        ref var slot = ref SlotFor(e);
                        slot.SeenFrame = _frameNo;
                        _seenCount++;
                        var pos = ts[i].Value;
                        var rot = rs[i].Value;

                        // the host's own velocity, from its positions on consecutive frames (session time)
                        var vel = float3.zero;
                        if (slot.HasLast)
                        {
                            float dt = now - slot.LastTime;
                            vel = dt > 1e-5f ? (pos - slot.LastPos) / dt : slot.LastVel;
                        }
                        slot.LastPos = pos; slot.LastTime = now; slot.LastVel = vel; slot.HasLast = true;

                        float animType = hasAT ? ats[i].Value : -1f;
                        float animTime = hasAM ? ams[i].Value : 0f, loop = hasAL ? als[i].Value : 0f;
                        float hp = hasH ? hs[i].currentHealth : float.NaN, attacked = hasH ? hs[i].underAttackTimerEnd : 0f;
                        int bits = chunkBits; // state components are per archetype: same for the whole chunk

                        byte mask;
                        float prio;
                        bool byError = false;
                        var s = slot.S;
                        if (!slot.IsSent)
                        {
                            mask = (byte)(Snapshot.New | Snapshot.Pos | Snapshot.Rot | Snapshot.Anim | Snapshot.Hp | (bits != 0 ? Snapshot.State : 0));
                            prio = float.MaxValue;
                        }
                        else
                        {
                            mask = 0;
                            var predicted = Snapshot.Predict(s.Pos, s.Vel, now - s.Time);
                            bool movingNow = math.lengthsq(s.Vel) > 0f;
                            float tol = UnityEngine.Time.timeScale == 0f ? 0.0005f : Snapshot.PosError; // paused: exact
                            float err = math.distance(predicted, pos);
                            prio = err;
                            if (err > tol || (movingNow && now - s.Time > Snapshot.Refresh)) { mask |= Snapshot.Pos; prio = math.max(err, 0.05f); byError = err > tol; }
                            if (math.abs(math.dot(s.Rot.value, rot.value)) < Snapshot.RotDot) { mask |= Snapshot.Rot; prio = math.max(prio, 0.02f); }
                            // events: always sent at once, whatever the budget
                            if (s.AnimType != animType || s.AnimTime != animTime || s.Loop != loop) { mask |= Snapshot.Anim; prio = float.MaxValue; }
                            if (!Snapshot.SameF(s.Hp, hp) || s.Attacked != attacked) { mask |= Snapshot.Hp; prio = float.MaxValue; }
                            if (s.StateBits != bits) { mask |= Snapshot.State; prio = float.MaxValue; }
                        }
                        if (mask == 0) continue;
                        _cands.Add(new Cand
                        {
                            E = e, Mask = mask, Prio = prio, Obj = os[i].value, Pos = pos, Vel = vel, Rot = rot,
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
                    qd = math.round((c.Pos - basePos) * 1000f);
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
                    float ang = 2f * math.atan2(c.Rot.value.y, c.Rot.value.w);
                    yaw = (ushort)((int)math.round(ang / (2f * math.PI) * 65536f) & 0xffff);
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
                slot.IsSent = true;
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
    [HarmonyLib.HarmonyPatch(typeof(Systems.GameWorldUnloaderSystem), "OnUpdate")]
    internal static class GuestLeavePatch
    {
        private static void Prefix(Systems.GameWorldUnloaderSystem __instance)
        {
            if (Plugin.Role != Role.Guest) return;
            try
            {
                if (_q == default || _w != __instance.World) { _w = __instance.World; _q = __instance.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.BeginGameWorldUnloadingSingleton>()); }
                if (!_q.IsEmpty) GuestPuppetSystem.Leave();
            }
            catch (Exception ex) { Guard.Report("GuestLeave", ex); }
        }

        private static EntityQuery _q;
        private static World _w;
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

    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup))]
    [UpdateAfter(typeof(GuestApplySystem)), UpdateBefore(typeof(TransformSystemGroup))]
    public class GuestPuppetSystem : SystemBase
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

        /// <summary>Guest puppet for a host unit key (index, version), or Entity.Null.</summary>
        internal static Entity Resolve(long key) =>
            _instance != null && _instance._map.TryGetValue(key, out var e) && _instance.EntityManager.Exists(e) ? e : Entity.Null;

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
            try { return Systems.GameStateSystems.GameState.Settings.missionConfiguration.type == ScriptableObjectDefinitions.MissionConfiguration.MissionType.Campaign; }
            catch (Exception) { return false; }
        }

        private void Tick()
        {
            for (int i = _hideLater.Count - 1; i >= 0; i--)
                if (UnityEngine.Time.frameCount >= _hideLater[i].frame)
                {
                    if (EntityManager.Exists(_hideLater[i].e)) EntityManager.SetEnabled(_hideLater[i].e, false);
                    _hideLater.RemoveAt(i);
                }
            if (ResetRequested)
            {
                _hideLater.Clear();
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
            Snapshot.Movers.CompleteDependency();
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
            if (_gotFrame)
            {
                _gotFrame = false;
                if (!float.IsInfinity(_stampPrev) && _stampLast > _stampPrev) _ivl += (math.min(0.25f, _stampLast - _stampPrev) - _ivl) * 0.05f;
                double err = _hostNewest - _delay - _clock;
                _dev += ((float)Math.Abs(err) - _dev) * 0.05f;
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
            if (_clockSet)
            {
                var st = Snapshot.SessionTime.GetSingleton<CurrentSessionTimeSingleton>();
                st.elapsedTime = Clock;
                Snapshot.SessionTime.SetSingleton(st);
            }
            _sw.Stop();
            _msApply += _sw.Elapsed.TotalMilliseconds;
            try { FogHide.GuestTick(em); } catch (Exception ex) { if (_errors++ < 5) Plugin.Write($"fog hide failed: {ex}"); }

            _sw.Restart();
            Smooth();
            _sw.Stop();
            _msSmooth += _sw.Elapsed.TotalMilliseconds;
            _frames++;
            float rt = UnityEngine.Time.realtimeSinceStartup;
            if (rt >= _nextLog)
            {
                // puppets that vanished WITHOUT a removal from the host (destroyed by a guest system?)
                var vanished = new Dictionary<int, int>();
                foreach (var kv in _map)
                    if (!EntityManager.Exists(kv.Value) && _objOf.TryGetValue(kv.Key, out int vo)) { vanished.TryGetValue(vo, out int vn); vanished[vo] = vn + 1; }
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
            if (Snapshot.SessionTime.IsEmpty || Snapshot.Movers.IsEmpty) return false;
            if (!_readyLogged) { _readyLogged = true; Plugin.Write($"guest ready: {Snapshot.Movers.CalculateEntityCount()} own movers loaded"); }
            return true;
        }

        private void Activate()
        {
            Active = true;
            _ownLoadTime = Snapshot.Now();
            Commands.OutMapper = HostId;
            Commands.InMapper = hostId =>
            {
                var p = hostId.Split(':');
                if (p.Length != 2) return Entity.Null;
                long key = Key(int.Parse(p[0]), int.Parse(p[1]));
                if (_map.TryGetValue(key, out var mine) && EntityManager.Exists(mine)) return mine;
                // a unit removed a moment ago: messages that still name it (alert removal for a buried body) must find
                // the same guest entity (retired puppets stay as disabled entities)
                if (_recent.TryGetValue(key, out var gone) && EntityManager.Exists(gone)) return gone;
                var b = GuestMirrorSystem.Local(key); // buildings and other mirrored entities
                return b != Entity.Null && EntityManager.Exists(b) ? b : Entity.Null;
            };
            var off = new List<string>();
            foreach (var s in World.Systems)
                if (Array.IndexOf(SimSystems, s.GetType().Name) >= 0 && !(s.GetType().Name == "SquadsSystem" && Features.On("squadlocal")) || !Features.On("tomb") && s.GetType().Name == "TombstonesSystem") { s.Enabled = false; off.Add(s.GetType().Name); }
            using (var arr = Snapshot.Prefabs.ToEntityArray(Allocator.Temp))
                foreach (var p in arr)
                {
                    int id = EntityManager.GetComponentData<ObjectId>(p).value;
                    if (!_prefabs.ContainsKey(id)) _prefabs[id] = p;
                }
            Plugin.Write($"puppet mode on: {off.Count} systems off; {_prefabs.Count} prefabs; waiting for the host's full state");
        }

        private void Apply(EntityManager em, byte[] frame)
        {
            using (var r = new BinaryReader(Snapshot.Unpack(frame)))
            {
                float now = r.ReadSingle();
                if (now != _stampLast) { _stampPrev = _stampLast; _stampLast = now; }
                byte speed = r.ReadByte();
                float uts = r.ReadSingle();
                bool keyframe = r.ReadBoolean();
                var st = Snapshot.SessionTime.GetSingleton<CurrentSessionTimeSingleton>();
                if (keyframe || !_clockSet) { _clock = now; _clockSet = true; st.elapsedTime = now; } // else the clock follows in OnUpdate
                _hostNewest = now; _gotFrame = true;
                st.timeSpeed = (Utility.EnumsStorage.TimeSpeed)speed;
                Snapshot.SessionTime.SetSingleton(st);
                UnityEngine.Time.timeScale = uts; // same clock rate as the host (pause = 0)

                // Reuse our own loaded entities by id only when both started from the same save at the same moment
                // (same session time). A guest that rejoins later loaded an old save: its ids mean other units.
                bool sameStart = keyframe && math.abs(_ownLoadTime - now) < 5f;
                if (keyframe) Plugin.Write($"keyframe at host time {now:F2}, own save time {_ownLoadTime:F2}: reuse own units {(sameStart ? "yes" : "no")}");
                var used = keyframe ? new HashSet<Entity>() : null;
                var inKeyframe = keyframe ? new HashSet<long>() : null;
                // own unmapped entities by type, to match unmoved ones (buildings, enemy structures) by position
                Dictionary<int, List<(Entity e, float3 pos)>> ownByType = null;
                if (keyframe) // position matching on EVERY keyframe: a freshly loaded save has other entity ids than the host (2026-11-25 crash)
                {
                    ownByType = new Dictionary<int, List<(Entity, float3)>>();
                    using (var arr = Snapshot.Movers.ToEntityArray(Allocator.Temp))
                        foreach (var oe in arr)
                        {
                            if (_reverse.ContainsKey(oe)) continue;
                            int oid = em.GetComponentData<ObjectId>(oe).value;
                            if (!ownByType.TryGetValue(oid, out var list)) ownByType[oid] = list = new List<(Entity, float3)>();
                            list.Add((oe, em.GetComponentData<Translation>(oe).Value));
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
                        if (_map.TryGetValue(key, out var old) && em.Exists(old)) e = old; // resent after a reset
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
                        if (e != Entity.Null) { _map[key] = e; _reverse[e] = key; _objOf[key] = objId; }
                    }
                    else if (!_map.TryGetValue(key, out e) || !em.Exists(e)) e = Entity.Null;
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
                        Retire(em, e);
                        Recent(key, e); _map.Remove(key); _reverse.Remove(e); _track.Remove(e); _pend.Remove(e);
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
                        Retire(em, se);
                        Recent(k, se); _map.Remove(k); _reverse.Remove(se); _track.Remove(se); _pend.Remove(se);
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
                    using (var arr = Snapshot.Movers.ToEntityArray(Allocator.Temp))
                        foreach (var e in arr)
                            if (!_reverse.ContainsKey(e))
                            {
                                if (keep) { if (!em.HasComponent<InternalDisable>(e)) em.AddComponent<InternalDisable>(e); _hideLater.Add((e, UnityEngine.Time.frameCount + 4)); }
                                else Retire(em, e);
                                extra++;
                            }
                    // corpses from the loaded save lose their unit components, so they are not movers; the host has
                    // usually cleared them by the time a guest joins (rejoin over Steam left 32 extra corpses). Hide them.
                    int corpses = 0;
                    var deadQ = em.CreateEntityQuery(new EntityQueryDesc
                    {
                        All = new[] { ComponentType.ReadOnly<Translation>(), ComponentType.ReadOnly<ObjectId>() },
                        Any = new[] { ComponentType.ReadOnly<Dead>(), ComponentType.ReadOnly<DeadInProgress>(), ComponentType.ReadOnly<DeadProcessed>() },
                    });
                    using (var arr = deadQ.ToEntityArray(Allocator.Temp))
                        foreach (var e in arr)
                            if (!_reverse.ContainsKey(e) && !Snapshot.Movers.Matches(e)) { em.SetEnabled(e, false); corpses++; }
                    Plugin.Write($"keyframe: {count} host units, {_map.Count} mapped, spawned {_spawned}, removed {extra} guest-only ({(keep ? "hidden, campaign" : "destroyed")}), hid {corpses} old corpses");
                }
            }
        }

        /// <summary>A unit new to the guest: in the keyframe reuse our own entity with the same id and type (both
        /// loaded the same save; ids checked equal), otherwise instantiate the prefab with the same ObjectId.</summary>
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
                if (Safe.Alive(em, own) && !used.Contains(own) && !_reverse.ContainsKey(own) && Snapshot.Movers.Matches(own)
                    && em.GetComponentData<ObjectId>(own).value == objId)
                {
                    used.Add(own);
                    return own;
                }
            }
            if (!_prefabs.TryGetValue(objId, out var prefab))
            {
                if (_missingPrefab.Add(objId)) Plugin.Write($"no prefab for ObjectId {objId}: unit not shown");
                return Entity.Null;
            }
            _spawned++;
            return em.Instantiate(prefab);
        }

        /// <summary>
        /// Remove an entity the host does not have. Units, animals and projectiles are destroyed (proven in combat);
        /// anything else (buildings, enemy structures that UI or missions may still reference) is only disabled:
        /// destroying the guest's own enemy structures on a late join crashed the game natively (2026-11-25).
        /// </summary>
        private static void Retire(EntityManager em, Entity e)
        {
            if (!em.Exists(e)) return;
            bool unit = em.HasComponent<MoveHeading>(e) || em.HasComponent<AnimalBase>(e) || em.HasComponent<Boid>(e) || em.HasComponent<Citizen>(e)
                        || em.HasComponent<ProjectileFlyData>(e) || em.HasComponent<ProjectileStuckData>(e);
            if (unit) em.DestroyEntity(e);
            else em.SetEnabled(e, false); // with its model parts
        }

        /// <summary>Read the fields in mask order; e may be Entity.Null (unknown unit): fields are skipped then.</summary>
        // playtest 0.3.7 (guest log): twice a write to a puppet threw inside SetComponentData and the rest of
        // that snapshot frame was lost. A failed write now only skips that entity; the reader keeps its place.
        private int _writeErrors;
        private void WriteFailed(Entity e, Exception ex)
        {
            if (_writeErrors++ < 5) Plugin.Write($"puppet write skipped for {e}: {ex.GetType().Name} {ex.Message}");
        }

        private void ReadFields(EntityManager em, BinaryReader r, Entity e, byte mask, float now)
        {
            bool ok = e != Entity.Null && em.Exists(e);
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
                    try { em.SetComponentData(e, new Translation { Value = Drawn(tq, Clock, qd2) }); } catch (Exception ex) { WriteFailed(e, ex); ok = false; }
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
                    try { em.SetComponentData(e, new Translation { Value = pos }); } catch (Exception ex) { WriteFailed(e, ex); ok = false; }
                }
            }
            if ((mask & Snapshot.Rot) != 0)
            {
                var q = (mask & Snapshot.RotY) != 0 ? Snapshot.YawQ(r.ReadUInt16()) : new quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                if (ok)
                {
                    try { em.SetComponentData(e, new Rotation { Value = q }); } catch (Exception ex) { WriteFailed(e, ex); ok = false; }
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
                    if (type >= 0 && em.HasComponent<MmAnimationPropertyType>(e)) em.SetComponentData(e, new MmAnimationPropertyType { Value = type });
                    if (em.HasComponent<MmAnimationPropertyTime>(e)) em.SetComponentData(e, new MmAnimationPropertyTime { Value = time });
                    if (em.HasComponent<MmAnimationPropertyLoop>(e)) em.SetComponentData(e, new MmAnimationPropertyLoop { Value = loop });
                }
                catch (Exception ex) { WriteFailed(e, ex); ok = false; }
            }
            if ((mask & Snapshot.Hp) != 0)
            {
                float hp = r.ReadSingle(), attacked = r.ReadSingle();
                if (ok && !float.IsNaN(hp) && em.HasComponent<Health>(e)) try
                {
                    var h = em.GetComponentData<Health>(e);
                    h.currentHealth = hp;
                    h.underAttackTimerEnd = attacked; // health bar shows while under attack
                    em.SetComponentData(e, h);
                    // playtest 0.2.9 #13: the systems that fill the bar and add Damaged are off on the guest, so unit
                    // bars never showed. TriggerBarRefresh makes the game's own BarDrawSystem recompute both.
                    if (Features.On("hpbars") && em.HasComponent<Components.HealthBarReference>(e)
                        && !em.HasComponent<Components.TriggerBarRefresh>(e))
                        em.AddComponent<Components.TriggerBarRefresh>(e);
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
            foreach (var st in Snapshot.StateTypes)
            {
                var ct = ComponentType.ReadWrite(st);
                bool has = em.HasComponent(e, ct);
                var token = extras?[st.Name];
                if (token == null)
                {
                    if (has) em.RemoveComponent(e, ct);
                    continue;
                }
                if (TypeManager.GetTypeInfo(ct.TypeIndex).IsZeroSized)
                {
                    if (!has) em.AddComponent(e, ct);
                    continue;
                }
                object data;
                try { data = Commands.ReadStruct(st, token, 0); }
                catch (Exception ex)
                {
                    if (_errors++ < 5) Plugin.Write($"state {st.Name} not applied ({ex.Message}); component left out");
                    continue;
                }
                if (!has) em.AddComponent(e, ct);
                Commands.SetData.MakeGenericMethod(st).Invoke(em, new[] { e, data });
            }
        }

        /// <summary>
        /// Put EVERY puppet where the host's unit is NOW: last update + host velocity * session time since, and the
        /// host's rotation. Done every frame for all units, also standing ones: guest systems that still run may move
        /// units, and with delta updates the host would never notice (10 of 269 were off at start, 2026-11-25).
        /// The host corrects as soon as its own unit is more than 2 cm from this prediction.
        /// </summary>
        private void Smooth()
        {
            float now = _clockSet ? Clock : Snapshot.Now();
            DrawnAt = now;
            var translations = GetComponentDataFromEntity<Translation>();
            _promote.Clear();
            var rotations = GetComponentDataFromEntity<Rotation>();
            _moving = 0;
            foreach (var kv in _track)
            {
                var tr = kv.Value;
                var e = kv.Key;
                if (tr.HasPos && translations.HasComponent(e))
                {
                    PendQ q = null;
                    if (tr.Pending && _pend.TryGetValue(e, out q))
                    {
                        int last = -1;
                        while (last + 1 < q.N && now >= q.T[last + 1] - ClockEps) last++;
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
                    translations[e] = new Translation { Value = Drawn(tr, now, q) };
                    if (tr.SVel.x != 0f || tr.SVel.y != 0f || tr.SVel.z != 0f) _moving++;
                }
                if (tr.HasRot && rotations.HasComponent(e)) rotations[e] = new Rotation { Value = tr.Rot };
            }
            foreach (var pr in _promote)
            {
                var t = _track[pr.e];
                t.SPos = pr.p; t.SVel = pr.v; t.STime = pr.t; t.Pending = pr.more;
                _track[pr.e] = t;
            }
        }
    }
}
