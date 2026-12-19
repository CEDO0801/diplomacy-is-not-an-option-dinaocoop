using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using Components;
using Components.RawComponents;

namespace DinaoCoop
{
    /// <summary>
    /// Mirror of the game state that is not units: economy totals (CurrentFood, CurrentWood...), storages, resource
    /// sources, buildings. The host scans the game's own components on non-unit entities 10 times a second (only chunks
    /// whose change version moved), sends the raw bytes of components that changed, and the guest writes them with
    /// SetComponentDataRaw. Entity fields inside are translated host -> guest. Types with pointers, blob or weak asset
    /// references, or purely local meaning (camera, cursor, selection, fog, UI, effects) are never mirrored.
    /// </summary>
    internal static class Mirror
    {
        public static List<ComponentType> Types = new List<ComponentType>();
        public static List<Type> ManagedTypes = new List<Type>();
        // internal in this Entities version; called by reflection. It RETURNS the pointer (Pointer.Unbox works; passing a
        // pointer argument through reflection does not on Mono)
        public static readonly MethodInfo GetRawRW = typeof(EntityManager).GetMethod("GetComponentDataRawRW", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static readonly string[] LocalOnly =
        {
            "Commands.", "Camera", "Cursor", "Selected", "Selection", "Hover", "Indicator", "Audio", "Sound", "Fog", "Boid",
            "UIComponents", "Tutorial", "Twitch", "MapEditor", "Advice", "Hint", "Highlight", "BarFill", "Bar.", "Gpu", "Render",
            "Draw", "Grass", "Wind", "Weather", "SessionTime", "Achievement", "Sandbox", "Input", "Hotkey", "Cheat", "Debug",
            "Settings", "Loading", "Unloading", "Spatial", "Cache", "Tracker", "Proxy",
        };

        // the same set Snapshot streams as units: never mirrored here
        public static readonly ComponentType[] UnitMarkers =
        {
            ComponentType.ReadOnly<MoveHeading>(), ComponentType.ReadOnly<AnimalBase>(), ComponentType.ReadOnly<Enemy>(),
            ComponentType.ReadOnly<EnemyCitizen>(), ComponentType.ReadOnly<Citizen>(),
            ComponentType.ReadOnly<ProjectileFlyData>(), ComponentType.ReadOnly<ProjectileStuckData>(),
            ComponentType.ReadOnly<Boid>(), // decorative birds/fish fly around: not matchable by position, not shared state
        };

        public static void Init(EntityManager em)
        {
            var game = typeof(Systems.GameStateSystems.UIInputHandler).Assembly;
            var skipped = new List<string>();
            foreach (var t in game.GetTypes().OrderBy(x => x.FullName, StringComparer.Ordinal))
            {
                if (!t.IsValueType || t.IsGenericTypeDefinition || !typeof(IComponentData).IsAssignableFrom(t)) continue;
                if (t.FullName == null || !t.FullName.StartsWith("Components.")) continue;
                if (LocalOnly.Any(p => t.FullName.Contains(p))) continue;
                // WHITELIST of plain value components only. Copying all 241 types as raw bytes crashed a joining guest
                // inside a Burst job (2026-11-25): some components hold indices into the game's own tables (cells,
                // caches), which differ in a freshly loaded world.
                if (!IsSafeValueType(t)) continue;
                ComponentType ct;
                try { ct = ComponentType.ReadOnly(t); } catch { continue; }
                var info = TypeManager.GetTypeInfo(ct.TypeIndex);
                if (info.IsZeroSized || ct.IsSharedComponent || ct.IsBuffer || ct.IsManagedComponent) continue;
                if (info.BlobAssetRefOffsetCount > 0 || info.WeakAssetRefOffsetCount > 0 || HasPointer(t, 0))
                {
                    skipped.Add(t.Name);
                    continue;
                }
                Types.Add(ct);
                ManagedTypes.Add(t);
            }
            // no single query over all types: an Any-query with this many types threw inside Unity (2026-11-25)
            Plugin.Write($"mirror: {Types.Count} component types; skipped (pointers/blobs) {skipped.Count}: {string.Join(" ", skipped.Take(30))}");
        }

        private static bool IsSafeValueType(Type t)
        {
            string n = t.Name;
            bool economyTotal = t.FullName.StartsWith("Components.RawComponents.Current") && !n.Contains("Construction");
            return economyTotal || n.EndsWith("Storage") || n == "ResourceSource" || n == "BerryBush" || n == "BushFillData"
                   || n == "FoodReserve" || n == "GatheringAnimationData" || n == "ObjectId" // ObjectId: so new buildings show up
                   || n == "Health" || n == "HealthBase" // building damage (units get theirs from the snapshot)
                   || n == "KilledEnemiesCounterSingleton" // end screen statistics
                   || n == "SpellsSettingSingleton" // how many are summoned: the size of the summoning circle
                   // global auto repair on/off: the guest's button and its per-building buttons read it (playtest 0.3.0 #23)
                   || n == "GlobalRepairSingleton" && Features.On("globalrepair");
        }

        private static bool HasPointer(Type t, int depth)
        {
            if (depth > 6) return false;
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var ft = f.FieldType;
                if (ft.IsPointer || ft == typeof(IntPtr) || ft == typeof(UIntPtr)) return true;
                string n = ft.FullName ?? ft.Name;
                if (n.Contains("Native") || n.Contains("Unsafe") || n.Contains("BlobAssetReference") || n.Contains("BlobArray")) return true;
                if (ft.IsValueType && !ft.IsPrimitive && !ft.IsEnum && ft != typeof(Entity) && HasPointer(ft, depth + 1)) return true;
            }
            return false;
        }

        /// <summary>Byte offsets of Entity fields inside a component (from Unity's type info).</summary>
        public static unsafe int[] EntityOffsets(int typeIndex)
        {
            var p = TypeManager.GetEntityOffsets(typeIndex, out int count);
            var result = new int[count];
            for (int i = 0; i < count; i++) result[i] = p[i].Offset;
            return result;
        }
    }

    /// <summary>
    /// Construction state of a building as one mirror record (type index -2): the "in construction" tags plus build
    /// progress. A guest building is spawned from the finished prefab, so without this it looked finished at once
    /// (playtest 2026-11-28). The guest adds or removes the tags and writes the values; ProgressBarShowed and Damaged
    /// are left to the guest's own UI systems.
    /// </summary>
    internal static unsafe class Construction
    {
        public const int TypeIndex = -2;
        private const byte InCons = 1, Source = 2, HasProgress = 4, HasWork = 8;

        public static byte[] Read(EntityManager em, Entity e)
        {
            byte f = 0;
            if (em.HasComponent<InConstruction>(e)) f |= InCons;
            if (em.HasComponent<BuildingInConstructionSource>(e)) f |= Source;
            float progress = 0;
            if (em.HasComponent<Progress>(e)) { f |= HasProgress; progress = em.GetComponentData<Progress>(e).Value; }
            var work = default(ConstructionWorkCollector);
            if (em.HasComponent<ConstructionWorkCollector>(e)) { f |= HasWork; work = em.GetComponentData<ConstructionWorkCollector>(e); }
            int ws = Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<ConstructionWorkCollector>();
            var data = new byte[1 + 4 + ws + 16];
            data[0] = f;
            Buffer.BlockCopy(BitConverter.GetBytes(progress), 0, data, 1, 4);
            fixed (byte* d = data) Unity.Collections.LowLevel.Unsafe.UnsafeUtility.CopyStructureToPtr(ref work, d + 5);
            // the building's cells on the map: a building the guest spawned from the prefab had (0,0,0,0), so the
            // construction frame and scaffolding (made from these bounds) never appeared there (playtest #2)
            if (em.HasComponent<Components.BuildingBase>(e))
            {
                var b = em.GetComponentData<Components.BuildingBase>(e).currentMapWorldBounds;
                Buffer.BlockCopy(new[] { b.x, b.y, b.z, b.w }, 0, data, 5 + ws, 16);
            }
            return data;
        }

        public static void Write(EntityManager em, Entity e, byte[] data)
        {
            if (!em.Exists(e) || data.Length < 5) return;
            byte f = data[0];
            Tag<InConstruction>(em, e, (f & InCons) != 0);
            Tag<BuildingInConstructionSource>(em, e, (f & Source) != 0);
            if ((f & HasProgress) != 0)
            {
                var v = new Progress { Value = BitConverter.ToSingle(data, 1) };
                if (em.HasComponent<Progress>(e)) em.SetComponentData(e, v); else em.AddComponentData(e, v);
            }
            else if (em.HasComponent<Progress>(e)) em.RemoveComponent<Progress>(e);
            int ws = Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<ConstructionWorkCollector>();
            if ((f & HasWork) != 0 && data.Length >= 5 + ws)
            {
                ConstructionWorkCollector w;
                fixed (byte* d = data) Unity.Collections.LowLevel.Unsafe.UnsafeUtility.CopyPtrToStructure(d + 5, out w);
                if (w.WorkAmountRequired > 0 && w.WorkAmountDone >= w.WorkAmountRequired) w.WorkAmountDone = w.WorkAmountRequired - 1;
                if (em.HasComponent<ConstructionWorkCollector>(e)) em.SetComponentData(e, w); else em.AddComponentData(e, w);
            }
            else if (em.HasComponent<ConstructionWorkCollector>(e)) em.RemoveComponent<ConstructionWorkCollector>(e);
            // only before the game has registered the building in its cell caches (BuildingCacheState): changing the
            // bounds of a registered building would leave its cached cells inconsistent
            if (data.Length >= 5 + ws + 16 && em.HasComponent<Components.BuildingBase>(e) && !em.HasComponent<Components.SystemStateComponents.BuildingCacheState>(e) && Features.On("bounds"))
            {
                var bb = em.GetComponentData<Components.BuildingBase>(e);
                var nb = new int4(BitConverter.ToInt32(data, 5 + ws), BitConverter.ToInt32(data, 9 + ws), BitConverter.ToInt32(data, 13 + ws), BitConverter.ToInt32(data, 17 + ws));
                if (!nb.Equals(int4.zero) && !bb.currentMapWorldBounds.Equals(nb)) { bb.currentMapWorldBounds = nb; em.SetComponentData(e, bb); }
            }
            // the model: every part of a building has Fillable (shader fill 0..1); the host's construction system sets
            // it from the work done, the guest's is off, so the spawned (finished) prefab stayed full
            float fill = 1f;
            if ((f & InCons) != 0 && em.HasComponent<ConstructionWorkCollector>(e))
            {
                var w = em.GetComponentData<ConstructionWorkCollector>(e);
                float req = (float)w.WorkAmountRequired;
                fill = req > 0 ? math.saturate((float)w.WorkAmountDone / req) : 0f;
            }
            else if ((f & InCons) != 0) fill = 0f;
            if (em.HasComponent<LinkedEntityGroup>(e))
            {
                var parts = em.GetBuffer<LinkedEntityGroup>(e).ToNativeArray(Allocator.Temp);
                foreach (var part in parts)
                    if (em.Exists(part.Value) && em.HasComponent<Fillable>(part.Value))
                        em.SetComponentData(part.Value, new Fillable { Value = fill });
                parts.Dispose();
            }
        }

        private static void Tag<T>(EntityManager em, Entity e, bool want) where T : struct, IComponentData
        {
            bool has = em.HasComponent<T>(e);
            if (want && !has) em.AddComponent<T>(e);
            else if (!want && has) em.RemoveComponent<T>(e);
        }
    }

    /// <summary>
    /// The two bars above a building (health, progress: construction, training, production) as one record (type
    /// index -4): fill and show state of each bar entity. The systems that set them (construction, training, health
    /// tracking) are off on the guest: its bars showed full health and no progress (playtest 2026-11-28 #2, #3).
    /// Fill is rounded to 1 %, so a running bar is sent at most once per percent.
    /// </summary>
    internal static class Bars
    {
        public const int TypeIndex = -4;

        public static byte[] Read(EntityManager em, Entity e)
        {
            var d = new byte[8];
            d[0] = 255; d[1] = 255; d[4] = 255; d[5] = 255;
            if (em.HasComponent<Components.HealthBarReference>(e)) Get(em, em.GetComponentData<Components.HealthBarReference>(e).Bar, d, 0);
            if (em.HasComponent<Components.ProgressBarReference>(e)) Get(em, em.GetComponentData<Components.ProgressBarReference>(e).Bar, d, 4);
            return d;
        }

        private static void Get(EntityManager em, Entity bar, byte[] d, int o)
        {
            if (bar == Entity.Null || !em.Exists(bar)) return;
            if (em.HasComponent<Components.BarFillPercent>(bar)) d[o] = (byte)math.clamp(math.round(em.GetComponentData<Components.BarFillPercent>(bar).Value * 100f), 0, 100);
            if (em.HasComponent<Components.BarShowState>(bar)) d[o + 1] = (byte)math.clamp(math.round(em.GetComponentData<Components.BarShowState>(bar).Value * 100f), 0, 100);
        }

        public static void Write(EntityManager em, Entity e, byte[] data)
        {
            if (!em.Exists(e) || data.Length < 8) return;
            if (em.HasComponent<Components.HealthBarReference>(e)) Set(em, e, em.GetComponentData<Components.HealthBarReference>(e).Bar, data, 0);
            if (em.HasComponent<Components.ProgressBarReference>(e)) Set(em, e, em.GetComponentData<Components.ProgressBarReference>(e).Bar, data, 4);
        }

        private static int _hidden;
        private static readonly Dictionary<Entity, float> _hostShow = new Dictionary<Entity, float>();
        private static readonly List<Entity> _gone = new List<Entity>();
        private static float _nextEnforce;

        private static void Show(EntityManager em, Entity e, Entity bar, float v)
        {
            if (!Features.On("barhide") || !em.HasComponent<Components.BarShowState>(bar)) return;
            var cur = em.GetComponentData<Components.BarShowState>(bar).Value;
            if (math.abs(cur - v) < 0.011f) return;
            em.SetComponentData(bar, new Components.BarShowState { Value = v });
            if (_hidden++ < 20) Plugin.Write(v <= 0f ? $"bar of {e} hidden: the host has none (finished)" : $"bar of {e} shown again like on the host ({v:0.00})");
        }

        /// <summary>Guest, about once a second: building progress bars keep the host's last show state, even if the
        /// guest's own systems change them after the single (deduplicated) record (#25 "bars sometimes stay").</summary>
        public static void Enforce(EntityManager em)
        {
            if (_hostShow.Count == 0 || UnityEngine.Time.unscaledTime < _nextEnforce) return;
            _nextEnforce = UnityEngine.Time.unscaledTime + 1f;
            _gone.Clear();
            foreach (var kv in _hostShow)
            {
                var e = kv.Key;
                if (!em.Exists(e) || !em.HasComponent<Components.ProgressBarReference>(e)) { _gone.Add(e); continue; }
                var bar = em.GetComponentData<Components.ProgressBarReference>(e).Bar;
                if (bar != Entity.Null && em.Exists(bar)) Show(em, e, bar, kv.Value);
            }
            foreach (var e in _gone) _hostShow.Remove(e);
        }

        private static void Set(EntityManager em, Entity e, Entity bar, byte[] d, int o)
        {
            if (bar == Entity.Null || !em.Exists(bar)) return;
            // playtest 0.3.7 #25: a finished building (walls, houses) loses its progress bar on the host, which reads
            // as 255/255 here; the guest kept its last "being built" bar showing. The host has none: hide ours.
            if (d[o] == 255 && d[o + 1] == 255)
            {
                if (o == 4 && Features.On("barhide")) _hostShow[e] = 0f; // the record comes once; Enforce keeps it that way
                Show(em, e, bar, 0f);
                return;
            }
            if (o == 4 && d[o + 1] != 255 && Features.On("barhide")) _hostShow[e] = d[o + 1] / 100f;
            if (d[o] != 255 && em.HasComponent<Components.BarFillPercent>(bar)) em.SetComponentData(bar, new Components.BarFillPercent { Value = d[o] / 100f });
            if (d[o + 1] != 255 && em.HasComponent<Components.BarShowState>(bar)) em.SetComponentData(bar, new Components.BarShowState { Value = d[o + 1] / 100f });
        }
    }

    /// <summary>
    /// Training queue of a trainer building (UnitTrainingProcess buffer) as one mirror record (type index -3). The
    /// element holds an UnsafeList (_possibleGhosts), so it is never copied raw: unit id, times and the citizen (host
    /// id, mapped to the guest's puppet) only; the guest's list stays empty (only the host's training system uses it).
    /// Without the buffer the guest's UI did not count its barracks as a trainer (no train buttons, no queue).
    /// </summary>
    internal static class TrainQueue
    {
        public const int TypeIndex = -3;

        public static byte[] Read(EntityManager em, Entity e)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            if (!em.HasComponent<UnitTrainingProcess>(e)) { w.Write(-1); return ms.ToArray(); }
            var buf = em.GetBuffer<UnitTrainingProcess>(e);
            w.Write(buf.Length);
            for (int i = 0; i < buf.Length; i++)
            {
                var p = buf[i];
                w.Write(p.UnitId); w.Write(p.TimeToTrainingEnd); w.Write(p.FullTime);
                w.Write(p.CitizenEntity.Index); w.Write(p.CitizenEntity.Version);
            }
            return ms.ToArray();
        }

        /// <summary>Returns true when the queue length changed (the UI needs a refresh).</summary>
        public static bool Write(EntityManager em, Entity e, byte[] data)
        {
            if (!em.Exists(e)) return false;
            var r = new BinaryReader(new MemoryStream(data));
            int n = r.ReadInt32();
            if (n < 0)
            {
                // the host has no queue (any more): an old last entry stayed as a picture with 0 % (playtest 2026-11-30 #8)
                if (!em.HasComponent<UnitTrainingProcess>(e)) return false;
                var old = em.GetBuffer<UnitTrainingProcess>(e);
                if (old.Length == 0) return false;
                old.Clear();
                return true;
            }
            DynamicBuffer<UnitTrainingProcess> buf = em.HasComponent<UnitTrainingProcess>(e) ? em.GetBuffer<UnitTrainingProcess>(e) : em.AddBuffer<UnitTrainingProcess>(e);
            bool changed = buf.Length != n;
            var items = new UnitTrainingProcess[n];
            for (int i = 0; i < n; i++)
            {
                var p = new UnitTrainingProcess { UnitId = r.ReadInt32(), TimeToTrainingEnd = r.ReadSingle(), FullTime = r.ReadSingle() };
                int ci = r.ReadInt32(), cv = r.ReadInt32();
                p.CitizenEntity = ci == 0 && cv == 0 ? Entity.Null : GuestPuppetSystem.Resolve(((long)ci << 32) | (uint)cv);
                items[i] = p;
            }
            buf = em.GetBuffer<UnitTrainingProcess>(e); // AddBuffer above may have moved the entity
            buf.Clear();
            foreach (var p in items) buf.Add(p);
            return changed;
        }
    }

    /// <summary>Host: send changed non-unit components (10/s), new and removed mirrored entities.</summary>
    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup), OrderLast = true)]
    [UpdateAfter(typeof(HostSnapshotSystem))]
    public class HostMirrorSystem : SystemBase
    {
        public static bool Reset;
        private readonly Dictionary<(Entity, int), ulong> _sent = new Dictionary<(Entity, int), ulong>();
        private readonly HashSet<Entity> _known = new HashSet<Entity>();
        private readonly HashSet<Entity> _sentAsBuilding = new HashSet<Entity>();
        private uint _version;
        private float _next;
        public static float SoonUntil;
        private int _sentWinLose;
        private readonly HashSet<Entity> _destroyed = new HashSet<Entity>();
        private HashSet<Entity> _prevBuildings = new HashSet<Entity>();
        private readonly MemoryStream _buf = new MemoryStream(1 << 16);
        private BinaryWriter _w;
        private readonly Stopwatch _sw = new Stopwatch();
        private float _nextLog;
        private long _records;
        private double _ms;

        protected override void OnCreate() => _w = new BinaryWriter(_buf);

        /// <summary>One synthetic record (negative type index) if its bytes changed since the last send.</summary>
        private void WriteRecord(Entity e, int i, int typeIndex, byte[] data, bool hasObj, NativeArray<ObjectId> objs, bool hasPos,
            NativeArray<Translation> poss, bool hasRot, NativeArray<Rotation> rots, ref int count)
        {
            ulong hash = 1469598103934665603UL;
            foreach (var b in data) hash = (hash ^ b) * 1099511628211UL;
            if (_sent.TryGetValue((e, typeIndex), out var old) && old == hash) return;
            _sent[(e, typeIndex)] = hash;
            _w.Write(e.Index); _w.Write(e.Version);
            _w.Write(hasObj ? objs[i].value : -1);
            var p = hasPos ? poss[i].Value : float3.zero;
            _w.Write(p.x); _w.Write(p.y); _w.Write(p.z);
            var q = hasRot ? rots[i].Value.value : new float4(0, 0, 0, 1);
            _w.Write(q.x); _w.Write(q.y); _w.Write(q.z); _w.Write(q.w);
            _w.Write(true);
            _w.Write((short)typeIndex);
            _w.Write((short)data.Length);
            _w.Write(data);
            count++;
        }

        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private void Tick()
        {
            if (!Plugin.Net.Connected || !HostSnapshotSystem.GuestReady) return;
            float rt = UnityEngine.Time.realtimeSinceStartup;
            if (!Reset) VfxMirror.HostTick(EntityManager); // its own, faster clock
            if (rt < _next && !Reset) return;
            _next = rt + (rt < SoonUntil ? 0.034f : 0.1f); // right after a guest command: 30 times a second
            bool full = Reset;
            if (Reset) { _sent.Clear(); _known.Clear(); _version = 0; Reset = false; _prevBuildings.Clear(); _sentAsBuilding.Clear(); ResearchSync.Reset(); CellSync.Reset(); VfxMirror.Reset(); HostState.Reset(); TowerSync.Reset(); WaveSync.Reset(); WaveIndicatorSync.Reset(); }
            ResearchSync.HostTick(EntityManager);
            CellSync.HostTick(EntityManager);
            HostState.HostTick(EntityManager);
            TowerSync.HostTick(EntityManager);
            WaveSync.HostTick();
            IndicatorSync.HostSetTick(EntityManager);
            // game end: WinLoseSingleton appears on the host when the mission is won or lost
            var wlq = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.WinLoseSingleton>());
            int wl = wlq.IsEmpty ? 0 : wlq.GetSingleton<Components.SingletonComponents.WinLoseSingleton>().isWin ? 2 : 1;
            if (wl != 0 && (wl != _sentWinLose || full))
            {
                Plugin.Net.Send($"{{\"t\":\"winlose\",\"win\":{(wl == 2 ? "true" : "false")}}}");
                Plugin.Write($"sent game end to the guest ({(wl == 2 ? "win" : "lose")})");
            }
            _sentWinLose = wl;

            _sw.Restart();
            var em = EntityManager;
            em.CompleteAllJobs();
            _buf.SetLength(0);
            _w.Write(full);
            long countPos = _buf.Position;
            _w.Write(0);
            int count = 0;
            var seen = new HashSet<Entity>();
            var buildingsNow = new HashSet<Entity>();
            var entityType = GetEntityTypeHandle();
            var objType = GetComponentTypeHandle<ObjectId>(true);
            var posType = GetComponentTypeHandle<Translation>(true);
            var rotType = GetComponentTypeHandle<Rotation>(true);
            var buildingType = em.GetDynamicComponentTypeHandle(ComponentType.ReadOnly<BuildingBase>());
            var handles = Mirror.Types.Select(ct => em.GetDynamicComponentTypeHandle(ct)).ToArray();
            // construction previews are no buildings: the guest would spawn them (seen on City of Joy, 2026-11-26)
            var skip = Mirror.UnitMarkers.Concat(new[] { ComponentType.ReadOnly<Components.SpellTarget>(), ComponentType.ReadOnly<Prefab>(), ComponentType.ReadOnly<Disabled>(),
                    ComponentType.ReadOnly<CurrentBuildingForConstruction>() })
                .Select(ct => em.GetDynamicComponentTypeHandle(ct)).ToArray();
            using (var chunks = em.GetAllChunks(Allocator.Temp))
            {
                foreach (var chunk in chunks)
                {
                    bool isSkipped = false;
                    foreach (var sh in skip) if (chunk.Has(sh)) { isSkipped = true; break; }
                    if (isSkipped) continue;
                    bool any = false;
                    foreach (var h in handles) if (chunk.Has(h)) { any = true; break; }
                    if (!any) continue;
                    var ents = chunk.GetNativeArray(entityType);
                    for (int i = 0; i < chunk.Count; i++) if (!_destroyed.Contains(ents[i]) && !AimView.Display.Contains(ents[i])) seen.Add(ents[i]);
                    // an entity that just became a building (wall pieces get BuildingBase later): send everything again
                    // with the building flag, the guest only spawns buildings (wall gaps on the guest, 2026-11-28)
                    if (chunk.Has(buildingType))
                        for (int i = 0; i < chunk.Count; i++)
                            if (_sentAsBuilding.Add(ents[i]))
                            {
                                for (int ti = 0; ti < Mirror.Types.Count; ti++) _sent.Remove((ents[i], ti));
                                _sent.Remove((ents[i], Construction.TypeIndex)); _sent.Remove((ents[i], TrainQueue.TypeIndex)); _sent.Remove((ents[i], Bars.TypeIndex)); _sent.Remove((ents[i], BuildingStateRecord.TypeIndex));
                            }
                    if (chunk.Has(buildingType)) for (int i = 0; i < chunk.Count; i++) buildingsNow.Add(ents[i]);
                    bool hasObj = chunk.Has(objType), hasPos = chunk.Has(posType);
                    var objs = hasObj ? chunk.GetNativeArray(objType) : default;
                    var poss = hasPos ? chunk.GetNativeArray(posType) : default;
                    bool hasRot = chunk.Has(rotType), isBuilding = chunk.Has(buildingType);
                    var rots = hasRot ? chunk.GetNativeArray(rotType) : default;
                    for (int ti = 0; ti < handles.Length; ti++)
                    {
                        if (!chunk.Has(handles[ti])) continue;
                        bool newEntities = false;
                        for (int i = 0; i < chunk.Count && !newEntities; i++) newEntities = !_known.Contains(ents[i]);
                        if (!full && !newEntities && !chunk.DidChange(handles[ti], _version)) continue;
                        int size = TypeManager.GetTypeInfo(Mirror.Types[ti].TypeIndex).SizeInChunk;
                        var bytes = chunk.GetDynamicComponentDataArrayReinterpret<byte>(handles[ti], size);
                        for (int i = 0; i < chunk.Count; i++)
                        {
                            ulong hash = 1469598103934665603UL;
                            for (int b = i * size, end = b + size; b < end; b++) hash = (hash ^ bytes[b]) * 1099511628211UL;
                            var key = (ents[i], ti);
                            if (_destroyed.Contains(ents[i]) || AimView.Display.Contains(ents[i])) continue;
                            if (_sent.TryGetValue(key, out var old) && old == hash) continue;
                            _sent[key] = hash;
                            var e = ents[i];
                            _w.Write(e.Index); _w.Write(e.Version);
                            _w.Write(hasObj ? objs[i].value : -1);
                            var p = hasPos ? poss[i].Value : float3.zero;
                            _w.Write(p.x); _w.Write(p.y); _w.Write(p.z);
                            var q = hasRot ? rots[i].Value.value : new float4(0, 0, 0, 1);
                            _w.Write(q.x); _w.Write(q.y); _w.Write(q.z); _w.Write(q.w);
                            _w.Write(isBuilding);
                            _w.Write((short)ti);
                            _w.Write((short)size);
                            for (int b = i * size, end = b + size; b < end; b++) _w.Write(bytes[b]);
                            count++;
                        }
                    }
                    if (isBuilding)
                        for (int i = 0; i < chunk.Count; i++)
                        {
                            var e = ents[i];
                            if (_destroyed.Contains(e)) continue;
                            if (em.HasComponent<UnitTrainer>(e)) WriteRecord(e, i, TrainQueue.TypeIndex, TrainQueue.Read(em, e), hasObj, objs, hasPos, poss, hasRot, rots, ref count);
                            if (em.HasComponent<Components.HealthBarReference>(e) || em.HasComponent<Components.ProgressBarReference>(e) || Features.On("barhide")) // no bars any more: still sent (all 255), the guest hides its own (#25)
                                WriteRecord(e, i, Bars.TypeIndex, Bars.Read(em, e), hasObj, objs, hasPos, poss, hasRot, rots, ref count);
                            if (Features.On("bstate")) WriteRecord(e, i, BuildingStateRecord.TypeIndex, BuildingStateRecord.Read(em, e), hasObj, objs, hasPos, poss, hasRot, rots, ref count);
                            var data = Construction.Read(em, e);
                            ulong hash = 1469598103934665603UL;
                            foreach (var b in data) hash = (hash ^ b) * 1099511628211UL;
                            if (_sent.TryGetValue((e, Construction.TypeIndex), out var old) && old == hash) continue;
                            _sent[(e, Construction.TypeIndex)] = hash;
                            _w.Write(e.Index); _w.Write(e.Version);
                            _w.Write(hasObj ? objs[i].value : -1);
                            var p = hasPos ? poss[i].Value : float3.zero;
                            _w.Write(p.x); _w.Write(p.y); _w.Write(p.z);
                            var q = hasRot ? rots[i].Value.value : new float4(0, 0, 0, 1);
                            _w.Write(q.x); _w.Write(q.y); _w.Write(q.z); _w.Write(q.w);
                            _w.Write(true);
                            _w.Write((short)Construction.TypeIndex);
                            _w.Write((short)data.Length);
                            _w.Write(data);
                            count++;
                        }
                    for (int i = 0; i < chunk.Count; i++) if (!_destroyed.Contains(ents[i]) && !AimView.Display.Contains(ents[i])) _known.Add(ents[i]);
                }
            }
            // a destroyed building is not deleted at once: it loses BuildingBase/Health and gets Damaged + DelayedDestroy
            // (castle, 2026-11-27). Report it as gone so the guest hides it, and never mirror it again.
            foreach (var e in _prevBuildings)
                if (!buildingsNow.Contains(e) && seen.Contains(e) && em.Exists(e)
                    && (em.HasComponent<Components.RawComponents.Damaged>(e) || em.HasComponent<Components.RawComponents.DelayedDestroy>(e)))
                { _destroyed.Add(e); seen.Remove(e); Plugin.Write($"mirror: building {e.Index}:{e.Version} destroyed"); }
            _prevBuildings = buildingsNow;
            if (_destroyed.Count > 256) _destroyed.RemoveWhere(e => !em.Exists(e));
            // removed mirrored entities
            var gone = _known.Where(k => !seen.Contains(k)).ToList();
            if (gone.Count > 0 && gone.Count <= 5) Plugin.Write($"mirror: {gone.Count} entities gone: {string.Join(" ", gone.Select(g => g.Index + ":" + g.Version))}");
            _w.Write(gone.Count);
            foreach (var g in gone)
            {
                _w.Write(g.Index); _w.Write(g.Version);
                _known.Remove(g);
                for (int ti = 0; ti < Mirror.Types.Count; ti++) _sent.Remove((g, ti));
                _sent.Remove((g, Construction.TypeIndex));
                _sent.Remove((g, TrainQueue.TypeIndex));
                _sent.Remove((g, Bars.TypeIndex));
                _sent.Remove((g, BuildingStateRecord.TypeIndex));
                _sentAsBuilding.Remove(g);
            }
            _version = em.GlobalSystemVersion;
            long end2 = _buf.Position;
            _buf.Position = countPos;
            _w.Write(count);
            _buf.Position = end2;
            if (count > 0 || gone.Count > 0 || full) Plugin.Net.Send(Transport.MirrorFrame, _buf.GetBuffer(), (int)end2);
            _sw.Stop();
            _ms += _sw.Elapsed.TotalMilliseconds;
            _records += count + gone.Count;
            if (full) Plugin.Write($"mirror full state: {count} components on {seen.Count} entities");
            if (rt >= _nextLog)
            {
                Plugin.Write($"host mirror: {seen.Count} entities, {_records / 5f:F1} records/s, {_ms / 50:F3} ms per scan");
                _nextLog = rt + 5f; _records = 0; _ms = 0;
            }
        }
    }

    /// <summary>Guest: write the host's non-unit components into the matching guest entities.</summary>
    [DisableAutoCreation, UpdateInGroup(typeof(SimulationSystemGroup))]
    [UpdateAfter(typeof(GuestPuppetSystem)), UpdateBefore(typeof(TransformSystemGroup))]
    public class GuestMirrorSystem : SystemBase
    {
        public static readonly ConcurrentQueue<byte[]> Incoming = new ConcurrentQueue<byte[]>();
        private readonly Dictionary<long, Entity> _map = new Dictionary<long, Entity>();
        private readonly HashSet<Entity> _mapped = new HashSet<Entity>();
        /// <summary>Guest entity -> host key for mirrored non-units (buildings, resources): commands that act on a
        /// selected building need the host's entity, the ids differ after a join by save transfer.</summary>
        private static readonly Dictionary<Entity, long> _hostKey = new Dictionary<Entity, long>();
        private static readonly Dictionary<long, Entity> _byKey = new Dictionary<long, Entity>();
        internal static bool HostKey(Entity e, out long key) => _hostKey.TryGetValue(e, out key);
        internal static Entity Local(long key) => _byKey.TryGetValue(key, out var e) ? e : Entity.Null;
        private readonly HashSet<Entity> _spawnedHere = new HashSet<Entity>();
        public static volatile bool ResetRequested;
        private readonly Dictionary<int, int[]> _offsets = new Dictionary<int, int[]>();
        private Dictionary<int, Entity> _prefabs;
        private int _written, _unmapped, _spawned, _errors;
        private int _writtenAtUi;
        private bool _queueChanged;
        private ulong _lastSelHash; // a training queue changed: the selected-building panel needs a refresh
        private long _lastResHash;
        private float _nextResUi;
        private float _nextUi;
        private Systems.GameStateSystems.GameStateArchetypesStorage _ui;
        private bool _uiCreated;

        // UI refresh tasks: the guest's own systems that would trigger them are off, so the UI (resource bar, panels)
        // would keep showing old values although the data underneath is the host's
        private static readonly Systems.GameStateSystems.GameStateUpdateTaskType[] UiTasks =
        {
            Systems.GameStateSystems.GameStateUpdateTaskType.Resources, Systems.GameStateSystems.GameStateUpdateTaskType.Population,
            Systems.GameStateSystems.GameStateUpdateTaskType.Buildings, Systems.GameStateSystems.GameStateUpdateTaskType.Workers,
            Systems.GameStateSystems.GameStateUpdateTaskType.Researches, Systems.GameStateSystems.GameStateUpdateTaskType.ResearchesProgress,
            Systems.GameStateSystems.GameStateUpdateTaskType.Progress, Systems.GameStateSystems.GameStateUpdateTaskType.Health,
            Systems.GameStateSystems.GameStateUpdateTaskType.DailyStatisticUpdate, Systems.GameStateSystems.GameStateUpdateTaskType.ArmyLimiterUpdate,
            Systems.GameStateSystems.GameStateUpdateTaskType.Units, Systems.GameStateSystems.GameStateUpdateTaskType.Squads,
            Systems.GameStateSystems.GameStateUpdateTaskType.GlobalRepair,
        };

        private void RefreshUi(EntityManager em)
        {
            float rt = UnityEngine.Time.realtimeSinceStartup;
            if (_written == _writtenAtUi || rt < _nextUi) return;
            _nextUi = rt + 0.5f;
            _writtenAtUi = _written;
            if (!_uiCreated) { _ui = new Systems.GameStateSystems.GameStateArchetypesStorage(em); _uiCreated = true; }
            foreach (var task in UiTasks) _ui.UpdateGameState(em, task);
            if (_queueChanged)
            {
                _queueChanged = false;
                _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Selection);
                _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Buildings);
                _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Workers);
            }
        }

        protected override void OnDestroy()
        {
            if (_uiCreated) _ui.Dispose();
        }
        private float _nextLog;

        private static long Key(int index, int version) => ((long)index << 32) | (uint)version;

        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        /// <summary>Win/lose from the host (JSON "winlose"); applied on the main thread here.</summary>
        public static volatile Newtonsoft.Json.Linq.JObject WinLose;
        private float _lastTimeScale = -1f;
        private int _unmappedRemovals;

        // playtest 0.2.9 #14: the guest's storage yards stayed empty. ResourceStacksSystem (the wood/stone/iron piles
        // on storages, visual only) sits in a group that is off on the guest, so it never ran there. Run it here.
        private ComponentSystemBase _stacks;
        private ComponentSystemGroup _stacksGroup;
        private bool _stacksLooked;
        private int _stacksErrors;

        private void TickStacks()
        {
            if (!_stacksLooked)
            {
                _stacksLooked = true;
                _stacks = World.GetExistingSystem<Systems.ResourceStacksSystem>();
                foreach (var s in World.Systems)
                    if (s is ComponentSystemGroup g && _stacks != null && g.Systems.Contains(_stacks)) _stacksGroup = g;
                Plugin.Write($"resource stacks: system {(_stacks != null)}, group {_stacksGroup?.GetType().Name ?? "none"} {(_stacksGroup?.Enabled == false ? "(off: run by the mirror)" : "")}");
            }
            if (_stacks == null || _stacksGroup == null || _stacksGroup.Enabled || !_stacks.Enabled) return;
            try { _stacks.Update(); }
            catch (Exception ex) { if (_stacksErrors++ < 3) Plugin.Write($"resource stacks update failed: {ex.Message}"); }
        }

        private void Tick()
        {
            if (ResetRequested) { ResetRequested = false; Dying.Clear(); _lateRemovals.Clear(); _hide.Clear(); RequestSync.Reset(); IndicatorSync.Reset(); VfxMirror.Reset(); HostState.Reset(); FarmLinks.Reset(); TowerSync.Reset(); WaveSync.Reset(); WaveIndicatorSync.Reset(); _stacksLooked = false; GhostBuild.Clear(); _map.Clear(); _mapped.Clear(); _spawnedHere.Clear(); _hostKey.Clear(); _byKey.Clear(); }
            if (!GuestPuppetSystem.Active) { while (Incoming.TryDequeue(out _)) { } return; }
            var em = EntityManager;
            if (!_uiCreated) { _ui = new Systems.GameStateSystems.GameStateArchetypesStorage(em); _uiCreated = true; }
            if (Features.On("late")) TickLateRemovals(em);
            TickHide(em);
            RequestSync.GuestTick(em);
            if (Features.On("indtick")) IndicatorSync.GuestTick(em);
            CellSync.GuestTick(em);
            VfxMirror.GuestTick(em);
            FarmLinks.Tick(em, k => _map.TryGetValue(k, out var fe) ? fe : Entity.Null);
            HostState.GuestTick(em, _ui);
            TowerSync.GuestTick(em, _ui);
            WaveSync.GuestTick();
            if (Features.On("wavetrig")) WaveTriggerSync.GuestTick(World);
            ChoiceSync.GuestTick(); CutSkipSync.GuestTick(); CampaignFlow.WorldTick(em); ResearchWindowSync.GuestTick(); SelectionHandoff.Tick(em, false, false); Bars.Enforce(em); ResearchMark.Tick();
            IndicatorSync.GuestSet(em);
            if (Features.On("stacks")) TickStacks();
            GuestNotice.Tick();
            if (Features.On("research") && ResearchSync.GuestTick(em))
            {
                _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Researches);
                _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.ResearchesProgress);
            }
            // the guest's building panel stayed empty after a click (town hall, barracks: playtest 2026-11-28): the
            // selection update task normally comes from a system that is off here, so make it on every selection change
            ulong selHash = 1469598103934665603UL;
            using (var sel = Commands.Selected.ToEntityArray(Allocator.Temp))
                foreach (var se in sel) selHash = (selHash ^ (ulong)(((long)se.Index << 32) | (uint)se.Version)) * 1099511628211UL;
            // playtest 0.2.9 #15: the panel's "not enough resources" check (action restrictions) is computed with the
            // selection and kept; on the host the training system recomputes it, here that system is off. So with a
            // building selected, a resource change from the host recomputes it like a new selection
            long resHash = 0;
            if (Features.On("trainwarn") && selHash != 1469598103934665603UL)
            {
                var rc = Systems.GameStateSystems.GameState.ResourceState.AsResourcesContainer;
                resHash = ((((long)rc.Wood * 31 + rc.Stone) * 31 + rc.Iron) * 31 + rc.Food) * 31 + rc.Money;
                resHash = (resHash * 31 + rc.Souls) * 31 + rc.Bones;
            }
            float rtNow = UnityEngine.Time.realtimeSinceStartup;
            if (selHash != _lastSelHash || resHash != _lastResHash && rtNow >= _nextResUi)
            {
                _lastSelHash = selHash; _lastResHash = resHash; _nextResUi = rtNow + 0.3f;
                _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Selection);
                _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Buildings);
            }
            // the guest's own time UI showed PAUSE while the host ran: refresh it whenever the host's clock rate changes
            if (UnityEngine.Time.timeScale != _lastTimeScale)
            {
                _lastTimeScale = UnityEngine.Time.timeScale;
                _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.TimeScale);
            }
            var wl = WinLose;
            if (wl != null)
            {
                WinLose = null;
                bool win = (bool)wl["win"];
                var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.WinLoseSingleton>());
                if (q.IsEmpty)
                {
                    // run the game's own end-of-mission step: it updates the endless leaderboard, creates the
                    // WinLoseSingleton and opens the end screen (creating the singleton first made a second one and
                    // the guest fell into the pause menu; ShowLose alone showed placeholder numbers)
                    foreach (var task in UiTasks) _ui.UpdateGameState(em, task);
                    _ui.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Other);
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                    var sys = World.GetExistingSystem<Systems.MissionEventsSystems.EventTriggersSystem>();
                    var end = typeof(Systems.MissionEventsSystems.EventTriggersSystem).GetMethod(win ? "ProcessWinEndOfMission" : "ProcessLoseEndOfMission", flags);
                    try
                    {
                        if (sys != null && end != null) end.Invoke(sys, null);
                        else
                        {
                            var e = em.CreateEntity(typeof(Components.SingletonComponents.WinLoseSingleton));
                            em.SetComponentData(e, new Components.SingletonComponents.WinLoseSingleton { isWin = win });
                        }
                        Plugin.Write($"host game ended ({(win ? "win" : "lose")}): end-of-mission step {(sys != null && end != null ? "run" : "missing, singleton only")}");
                    }
                    catch (Exception ex) { Guard.Report("ShowWinLose", ex.InnerException ?? ex); }
                }
            }
            while (Incoming.TryDequeue(out var frame))
            {
                try { Apply(em, frame); }
                catch (Exception ex) { if (_errors++ < 5) Plugin.Write($"mirror apply failed: {ex}"); }
            }
            RefreshUi(em);
            float rt = UnityEngine.Time.realtimeSinceStartup;
            if (rt >= _nextLog)
            {
                Plugin.Write($"guest mirror: {_map.Count} mapped, {_written} writes, {_unmapped} unmapped records, {_spawned} spawned");
                _nextLog = rt + 5f;
            }
        }

        private unsafe void Apply(EntityManager em, byte[] frame)
        {
            using (var r = new BinaryReader(new MemoryStream(frame)))
            {
                bool full = r.ReadBoolean();
                int count = r.ReadInt32();
                var used = full ? new HashSet<Entity>(_mapped) : null;
                for (int n = 0; n < count; n++)
                {
                    int index = r.ReadInt32(), version = r.ReadInt32(), obj = r.ReadInt32();
                    var pos = new float3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    var rot = new quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    bool isBuilding = r.ReadBoolean();
                    int ti = r.ReadInt16(), size = r.ReadInt16();
                    var data = r.ReadBytes(size);
                    try
                    {
                        long key = Key(index, version);
                        if (!_map.TryGetValue(key, out var e) || !em.Exists(e))
                        {
                            e = Find(em, index, version, obj, pos, ti);
                        if (e == Entity.Null && isBuilding && obj >= 0) e = SpawnPrefab(em, obj, pos, rot); // a building the host just placed
                            if (e == Entity.Null) { _unmapped++; continue; }
                            _map[key] = e;
                            _mapped.Add(e);
                            _hostKey[e] = key; _byKey[key] = e;
                        }
                        if (ti == Construction.TypeIndex) { Construction.Write(em, e, data); _written++; continue; }
                        if (ti == TrainQueue.TypeIndex) { if (TrainQueue.Write(em, e, data) && em.HasComponent<Components.RawComponents.Selected>(e)) _queueChanged = true; _written++; continue; }
                        if (ti == BuildingStateRecord.TypeIndex)
                        {
                            if (BuildingStateRecord.Write(em, e, data, (hi, hv) =>
                                {
                                    var l = GuestPuppetSystem.Resolve(Key(hi, hv));
                                    return l == Entity.Null && _map.TryGetValue(Key(hi, hv), out var lm) ? lm : l;
                                }) && em.HasComponent<Components.RawComponents.Selected>(e)) _queueChanged = true;
                            _written++;
                            continue;
                        }
                        if (ti == Bars.TypeIndex) { if (Features.On("bars")) Bars.Write(em, e, data); _written++; continue; }
                        if (ti < 0 || ti >= Mirror.Types.Count) continue;
                        var ct = Mirror.Types[ti];
                        if (TypeManager.GetTypeInfo(ct.TypeIndex).SizeInChunk != size) continue; // different game build
                        if (!em.HasComponent(e, ct)) { _unmapped++; continue; } // never add components to a guest entity
                        // Entity fields: host ids -> guest entities (units via the puppet map, the rest via this map)
                        if (!_offsets.TryGetValue(ct.TypeIndex, out var offs)) _offsets[ct.TypeIndex] = offs = Mirror.EntityOffsets(ct.TypeIndex);
                        foreach (int off in offs)
                        {
                            int hi = BitConverter.ToInt32(data, off), hv = BitConverter.ToInt32(data, off + 4);
                            var local = hi == 0 && hv == 0 ? Entity.Null : GuestPuppetSystem.Resolve(Key(hi, hv));
                            if (local == Entity.Null && _map.TryGetValue(Key(hi, hv), out var m)) local = m;
                            Buffer.BlockCopy(BitConverter.GetBytes(local.Index), 0, data, off, 4);
                            Buffer.BlockCopy(BitConverter.GetBytes(local.Version), 0, data, off + 4, 4);
                        }
                        var dst = (byte*)Pointer.Unbox(Mirror.GetRawRW.Invoke(em, new object[] { e, ct.TypeIndex }));
                        fixed (byte* src = data) Buffer.MemoryCopy(src, dst, size, size);
                        _written++;
                    }
                    catch (Exception ex) { if (_errors++ < 5) Plugin.Write($"mirror record failed (skipped): {ex}"); }
                }
                int removed = r.ReadInt32();
                for (int n = 0; n < removed; n++)
                {
                    long key = Key(r.ReadInt32(), r.ReadInt32());
                    if (!_map.TryGetValue(key, out var e)) { if (_unmappedRemovals++ < 20) Plugin.Write($"mirror removal for unmapped host entity {key >> 32}:{(int)key}"); }
                    else
                    {
                        // the guest's own buildings are never destroyed (UI/missions may reference them): disabled;
                        // entities the mirror spawned itself are safe to destroy
                        // a building the host demolished: its destroy request comes as its own message, the guest's
                        // game then plays the demolition (dust, sinking) and deletes it itself. Wait briefly for it.
                        if (em.Exists(e) && em.HasComponent<Components.BuildingBase>(e))
                            _lateRemovals.Add((e, UnityEngine.Time.realtimeSinceStartup + 1.5f));
                        else if (em.Exists(e) && !Dying.Contains(e)) Remove(em, e);
                        _map.Remove(key);
                        _mapped.Remove(e);
                        _hostKey.Remove(e); _byKey.Remove(key);
                    }
                }
            }
        }

        /// <summary>Guest buildings the game is demolishing itself (host's destroy request replayed): left to the game.</summary>
        public static readonly HashSet<Entity> Dying = new HashSet<Entity>();
        private readonly List<(Entity, float)> _lateRemovals = new List<(Entity, float)>();

        private void Remove(EntityManager em, Entity e)
        {
            // the guest's own buildings are never destroyed (UI/missions may reference them): disabled;
            // entities the mirror spawned itself are safe to destroy
            if (_spawnedHere.Remove(e)) { em.DestroyEntity(e); return; }
            // first out of the game's ray/building/way caches: it clears an entity tagged InternalDisable, but not one
            // that is Disabled at once. The mouse kept hitting the hidden level-1 town hall in front of the new one, which
            // could not be clicked any more (playtest 2026-11-30 #6)
            var parts = new List<Entity> { e };
            if (em.HasComponent<LinkedEntityGroup>(e))
            {
                var buf = em.GetBuffer<LinkedEntityGroup>(e);
                for (int i = 0; i < buf.Length; i++) parts.Add(buf[i].Value);
            }
            bool cached = false;
            foreach (var p in parts)
                if (em.Exists(p) && (em.HasComponent<Components.SystemStateComponents.RayObstacleCacheState>(p)
                    || em.HasComponent<Components.SystemStateComponents.NavObstacleCacheState>(p) || em.HasComponent<Components.SystemStateComponents.BuildingCacheState>(p)))
                { cached = true; if (!em.HasComponent<InternalDisable>(p)) em.AddComponent<InternalDisable>(p); }
            if (cached && Features.On("uncache")) _hide.Add((e, UnityEngine.Time.frameCount + 4));
            else em.SetEnabled(e, false); // also hides the model parts (LinkedEntityGroup)
        }

        private readonly List<(Entity, int)> _hide = new List<(Entity, int)>();

        private void TickHide(EntityManager em)
        {
            for (int i = _hide.Count - 1; i >= 0; i--)
            {
                if (UnityEngine.Time.frameCount < _hide[i].Item2) continue;
                if (em.Exists(_hide[i].Item1)) em.SetEnabled(_hide[i].Item1, false);
                _hide.RemoveAt(i);
            }
        }

        private void TickLateRemovals(EntityManager em)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            for (int i = _lateRemovals.Count - 1; i >= 0; i--)
            {
                var (e, at) = _lateRemovals[i];
                if (!em.Exists(e)) { _lateRemovals.RemoveAt(i); continue; }
                if (now < at + (Dying.Contains(e) ? 5f : 0f)) continue; // the guest's own demolition gets 5 s, then it goes (a blueprint stayed)
                Remove(em, e);
                _lateRemovals.RemoveAt(i);
            }
            if (Dying.Count > 512) Dying.RemoveWhere(x => !em.Exists(x));
        }

        /// <summary>
        /// The guest entity for a host entity: same id if it has the same ObjectId and position (same save), else the
        /// own entity of the same ObjectId at the same position (late join), else for entities without ObjectId and
        /// position (singletons like CurrentFood) the only guest entity that has this component; else spawn the prefab.
        /// </summary>
        private Entity Find(EntityManager em, int index, int version, int obj, float3 pos, int ti)
        {
            var same = new Entity { Index = index, Version = version };
            if (Safe.Alive(em, same) && !_mapped.Contains(same) && IsMirrorEntity(em, same) && SameObj(em, same, obj) && SamePos(em, same, pos)
                && ti >= 0 && ti < Mirror.Types.Count && em.HasComponent(same, Mirror.Types[ti]))
                return same;
            if (obj >= 0)
            {
                var withObj = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<ObjectId>() }, None = Mirror.UnitMarkers });
                using (var arr = withObj.ToEntityArray(Allocator.Temp))
                    foreach (var e in arr)
                        if (!_mapped.Contains(e) && IsMirrorEntity(em, e) && SameObj(em, e, obj) && SamePos(em, e, pos)) return e;
                return Entity.Null; // not found: new buildings come with the construction sync, nothing is spawned here
            }
            if (ti < 0 || ti >= Mirror.Types.Count) return Entity.Null;
            var q = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { Mirror.Types[ti] }, None = Mirror.UnitMarkers });
            using (var arr = q.ToEntityArray(Allocator.Temp))
                return arr.Length == 1 && !_mapped.Contains(arr[0]) ? arr[0] : Entity.Null;
        }

        private static bool IsMirrorEntity(EntityManager em, Entity e)
        {
            foreach (var m in Mirror.UnitMarkers) if (em.HasComponent(e, m)) return false;
            // never a construction preview (it stands exactly where the new building goes)
            // nor a spell circle (a player's own aiming: mapped to the host's circle it was switched off with it, the spell hung
            // invisible, playtest 2026-11-30 #6) nor a copy shown by the mod
            return !em.HasComponent<Prefab>(e) && !em.HasComponent<Disabled>(e) && !em.HasComponent<CurrentBuildingForConstruction>(e)
                   && !em.HasComponent<Components.SpellTarget>(e) && !AimView.Display.Contains(e);
        }

        private static bool SameObj(EntityManager em, Entity e, int obj) =>
            obj < 0 ? !em.HasComponent<ObjectId>(e) : em.HasComponent<ObjectId>(e) && em.GetComponentData<ObjectId>(e).value == obj;

        private static bool SamePos(EntityManager em, Entity e, float3 pos) =>
            !em.HasComponent<Translation>(e) || math.distancesq(em.GetComponentData<Translation>(e).Value.xz, pos.xz) < 0.25f;

        private Entity SpawnPrefab(EntityManager em, int obj, float3 pos, quaternion rot)
        {
            if (_prefabs == null)
            {
                _prefabs = new Dictionary<int, Entity>();
                using (var arr = Snapshot.Prefabs.ToEntityArray(Allocator.Temp))
                    foreach (var p in arr)
                    {
                        int id = em.GetComponentData<ObjectId>(p).value;
                        if (!_prefabs.ContainsKey(id)) _prefabs[id] = p;
                    }
            }
            if (!_prefabs.TryGetValue(obj, out var prefab)) return Entity.Null;
            var e = em.Instantiate(prefab);
            if (em.HasComponent<Translation>(e)) em.SetComponentData(e, new Translation { Value = pos });
            if (em.HasComponent<Rotation>(e)) em.SetComponentData(e, new Rotation { Value = rot });
            _spawned++;
            _spawnedHere.Add(e);
            FarmLinks.Prepare(em, e);
            // a building with places for soldiers (towers, the town hall from level 2) needs the game's list of places:
            // without it the game's hover code failed and the building could not be clicked (playtest 2026-11-30 #6)
            if (em.HasComponent<Components.TowerPlace>(e) && !em.HasComponent<Components.TowerPlaceReference>(e))
                Utility.TowerPlacesUtility.InitializePlaceReference(em, e, em.HasComponent<Components.SectionBuilding>(e));
            Plugin.Write($"mirror spawned ObjectId {obj} at {pos.x:F1},{pos.z:F1}");
            return e;
        }
    }
}
