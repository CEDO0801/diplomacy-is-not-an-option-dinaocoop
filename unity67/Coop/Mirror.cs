using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Il2CppInterop.Runtime;
using Unity.Entities;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;
using Unity.Mathematics;
using Unity.Transforms;
using Components;
using Components.RawComponents;

namespace DinaoCoop
{
    /// <summary>
    /// Mirror of the game state that is not units: economy totals (CurrentFood, CurrentWood...), storages, resource
    /// sources, buildings. The host scans the game's own components on non-unit entities 10 times a second, sends the raw
    /// bytes of components that changed (hash per entity and type), and the guest writes them with SetComponentDataRaw.
    /// Entity fields inside are translated host -> guest. Types with pointers, blob or weak asset references, or purely
    /// local meaning (camera, cursor, selection, fog, UI, effects) are never mirrored.
    /// 0.4.0 (IL2CPP): all ECS access through Ecs.* by TypeIndex; no chunk iteration (no change-version filter any more).
    /// </summary>
    internal static unsafe class Mirror
    {
        /// <summary>Mirrored component types; the list position is the type number on the wire (same order on both sides).</summary>
        public static List<TypeIndex> Types = new List<TypeIndex>();
        /// <summary>Names of the mirrored types (log only; Plugin clears it together with Types).</summary>
        public static List<string> ManagedTypes = new List<string>();

        private static readonly string[] LocalOnly =
        {
            "Commands.", "Camera", "Cursor", "Selected", "Selection", "Hover", "Indicator", "Audio", "Sound", "Fog", "Boid",
            "UIComponents", "Tutorial", "Twitch", "MapEditor", "Advice", "Hint", "Highlight", "BarFill", "Bar.", "Gpu", "Render",
            "Draw", "Grass", "Wind", "Weather", "SessionTime", "Achievement", "Sandbox", "Input", "Hotkey", "Cheat", "Debug",
            "Settings", "Loading", "Unloading", "Spatial", "Cache", "Tracker", "Proxy",
        };

        // the same set Snapshot streams as units: never mirrored here (by name: several are not blittable in the interop)
        private static readonly string[] UnitMarkerNames =
        {
            "Components.RawComponents.MoveHeading", "Components.AnimalBase", "Components.Enemy", "Components.EnemyCitizen",
            "Components.Citizen", "Components.RawComponents.ProjectileFlyData", "Components.RawComponents.ProjectileStuckData",
            "Components.Boid", // decorative birds/fish fly around: not matchable by position, not shared state
        };
        private static TypeIndex[] _unitMarkerTi;
        public static TypeIndex[] UnitMarkerTi => _unitMarkerTi ??= UnitMarkerNames.Select(T).ToArray();
        /// <summary>Unit markers as query excludes.</summary>
        public static ComponentType[] UnitMarkers => UnitMarkerTi.Select(Ecs.Excl).ToArray();

        // ------------------------------------------------------------ small helpers (local: interop math/props may be stripped)
        private static readonly Dictionary<string, TypeIndex> _ti = new Dictionary<string, TypeIndex>();
        /// <summary>TypeIndex by IL2CPP full name, cached.</summary>
        public static TypeIndex T(string name)
        {
            if (!_ti.TryGetValue(name, out var ti)) _ti[name] = ti = Ecs.Ti(name);
            return ti;
        }
        public static bool Has(EntityManager em, Entity e, string name) => Ecs.Has(em, e, T(name));
        public static bool IsNull(Entity e) => e.m_RawData == 0;
        /// <summary>Hash key of a local entity (raw bits; never sent).</summary>
        public static long K(Entity e) => (long)e.m_RawData;
        public static float3 F3(float x, float y, float z) { var v = new float3(); v.x = x; v.y = y; v.z = z; return v; }
        public static float4 F4(float x, float y, float z, float w) { var v = new float4(); v.x = x; v.y = y; v.z = z; v.w = w; return v; }
        public static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        /// <summary>Byte offset of a field inside a component struct that is not blittable in the interop (no C# layout):
        /// asked from IL2CPP (field offset minus the object header of a boxed value).</summary>
        public static int FieldOffset<TStruct>(string field)
        {
            IntPtr cls = Il2CppClassPointerStore<TStruct>.NativeClassPtr;
            if (cls == IntPtr.Zero) throw new Exception("no IL2CPP class for " + typeof(TStruct).Name);
            IntPtr f = IL2CPP.il2cpp_class_get_field_from_name(cls, field);
            if (f == IntPtr.Zero) throw new Exception($"no field {typeof(TStruct).Name}.{field}");
            return (int)IL2CPP.il2cpp_field_get_offset(f) - 2 * IntPtr.Size;
        }

        private static readonly Dictionary<(Type, string), int> _fieldOff = new Dictionary<(Type, string), int>();

        /// <summary>TypeIndex of an interop component type by its full name (works for types that are not blittable).</summary>
        public static TypeIndex TiOf<TStruct>() => T(Il2CppInterop.Runtime.Il2CppType.Of<TStruct>().FullName); // same name source as Ecs.Ti<T>
        public static bool HasT<TStruct>(EntityManager em, Entity e) => Ecs.Has(em, e, TiOf<TStruct>());

        private static int CheckedOff<TStruct>(string field, int size)
        {
            var k = (typeof(TStruct), field);
            if (!_fieldOff.TryGetValue(k, out int o)) _fieldOff[k] = o = FieldOffset<TStruct>(field);
            int max = Ecs.Info[TiOf<TStruct>().Value].SizeInChunk;
            if (o < 0 || o + size > max) throw new Exception($"field {typeof(TStruct).Name}.{field} at {o}+{size} outside the component ({max})");
            return o;
        }

        /// <summary>One field of a component that is not blittable in the interop (blob reference inside), read raw.</summary>
        public static TVal Field<TStruct, TVal>(EntityManager em, Entity e, string field) where TVal : unmanaged
        {
            int o = CheckedOff<TStruct>(field, sizeof(TVal));
            return *(TVal*)((byte*)Ecs.PtrRO(em, e, TiOf<TStruct>()) + o);
        }

        /// <summary>Writes one field of such a component in place (the rest, e.g. the blob reference, stays).</summary>
        public static void SetField<TStruct, TVal>(EntityManager em, Entity e, string field, TVal v) where TVal : unmanaged
        {
            int o = CheckedOff<TStruct>(field, sizeof(TVal));
            *(TVal*)((byte*)Ecs.PtrRW(em, e, TiOf<TStruct>()) + o) = v;
        }

        /// <summary>Builds the type list from the TypeManager (the spike's whitelist, 24 types in spike run 18).
        /// Call in system context once the game's world exists.</summary>
        public static void Init(EntityManager em)
        {
            Types.Clear(); ManagedTypes.Clear(); _ti.Clear(); _fieldOff.Clear(); _unitMarkerTi = null;
            if (!Ecs.TypesLoaded) Ecs.LoadTypes();
            int comps = 0, cat = 0, local = 0, unsafeN = 0;
            var skipped = new List<string>();
            // 0.4.0: ObjectId is Door407.DOTS.Core.Runtime.Components.ObjectId in 6.7, outside "Components.". Without it buildings
            // that have no Health (farm fields) never got a record and never showed up on the guest (accept8)
            string objIdName = null;
            try { objIdName = Il2CppType.Of<ObjectId>().FullName; } catch (Exception e) { Plugin.Write($"mirror: ObjectId type name unreadable ({e.Message})"); }
            string objIdState = objIdName == null ? "no name" : "not in TypeManager";
            foreach (var kv in Ecs.ByName.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                bool isObjId = objIdName != null && kv.Key == objIdName;
                if (!kv.Key.StartsWith("Components.") && !isObjId) continue;
                if (isObjId) objIdState = "skipped";
                comps++;
                var info = Ecs.Info[kv.Value.Value];
                if (info.Category != TypeManager.TypeCategory.ComponentData || info.IsZeroSized) { cat++; continue; }
                if (LocalOnly.Any(p => kv.Key.Contains(p))) { local++; continue; }
                // WHITELIST of plain value components only. Copying all 241 types as raw bytes crashed a joining guest
                // inside a Burst job (2026-11-25): some components hold indices into the game's own tables (cells,
                // caches), which differ in a freshly loaded world.
                if (!IsSafeValueType(kv.Key)) { unsafeN++; continue; }
                bool ptr = info.BlobAssetRefOffsetCount > 0 || info.WeakAssetRefOffsetCount > 0;
                try { ptr |= HasPointer(TypeManager.GetType(kv.Value), 0); }
                catch (Exception e) { Plugin.Write($"mirror: fields of {kv.Key} not readable ({e.Message}), skipped"); ptr = true; }
                if (ptr) { skipped.Add(kv.Key); continue; }
                Types.Add(kv.Value);
                ManagedTypes.Add($"{kv.Key}({info.SizeInChunk})");
                if (isObjId) objIdState = $"added as type {Types.Count - 1} ({info.SizeInChunk} bytes)";
            }
            Plugin.Write($"mirror: ObjectId {objIdName ?? "?"}: {objIdState}");
            // no single query over all types: an Any-query with this many types threw inside Unity (2026-11-25)
            Plugin.Write($"mirror: components.*={comps} notData/zero={cat} localOnly={local} notWhitelisted={unsafeN} pointers={skipped.Count} -> {Types.Count} types: {string.Join(" ", ManagedTypes)}");
            if (skipped.Count > 0) Plugin.Write($"mirror: skipped (pointers/blobs): {string.Join(" ", skipped.Take(30))}");
        }

        private static bool IsSafeValueType(string full)
        {
            string n = full.Substring(full.LastIndexOf('.') + 1);
            int plus = n.LastIndexOf('+'); if (plus >= 0) n = n.Substring(plus + 1);
            bool economyTotal = full.StartsWith("Components.RawComponents.Current") && !n.Contains("Construction");
            return economyTotal || n.EndsWith("Storage") || n == "ResourceSource" || n == "BerryBush" || n == "BushFillData"
                   || n == "FoodReserve" || n == "GatheringAnimationData" || n == "ObjectId" // ObjectId: so new buildings show up
                   // #118: building orientation enum (Q/E), else the guest keeps the prefab value; sent for buildings only
                   || full == "Components.RawComponents.Orientation"
                   || n == "Health" || n == "HealthBase" // building damage (units get theirs from the snapshot)
                   || n == "KilledEnemiesCounterSingleton" // end screen statistics
                   || n == "SpellsSettingSingleton" // how many are summoned: the size of the summoning circle
                   // global auto repair on/off: the guest's button and its per-building buttons read it (playtest 0.3.0 #23)
                   || n == "GlobalRepairSingleton" && Features.On("globalrepair");
        }

        private static bool HasPointer(Il2CppSystem.Type t, int depth)
        {
            if (t == null || depth > 6) return false;
            var fs = t.GetFields(Il2CppSystem.Reflection.BindingFlags.Instance | Il2CppSystem.Reflection.BindingFlags.Public | Il2CppSystem.Reflection.BindingFlags.NonPublic);
            foreach (var f in fs)
            {
                var ft = f.FieldType;
                if (ft.IsPointer) return true;
                string n = ft.FullName ?? ft.Name;
                if (n == "System.IntPtr" || n == "System.UIntPtr") return true;
                if (n.Contains("Native") || n.Contains("Unsafe") || n.Contains("BlobAssetReference") || n.Contains("BlobArray")) return true;
                if (ft.IsValueType && !ft.IsPrimitive && !ft.IsEnum && n != "Unity.Entities.Entity" && HasPointer(ft, depth + 1)) return true;
            }
            return false;
        }

        /// <summary>Byte offsets of Entity fields inside a component (from Unity's type info).</summary>
        public static int[] EntityOffsets(TypeIndex typeIndex)
        {
            var p = TypeManager.GetEntityOffsets(typeIndex, out int count);
            var result = new int[count];
            for (int i = 0; i < count; i++) result[i] = p[i].Offset;
            return result;
        }

        /// <summary>Host key of an entity (index, version) as Puppet/Snapshot use it on the wire.</summary>
        public static long WireKey(int index, int version) => ((long)index << 32) | (uint)version;

        /// <summary>Entity equality on the raw 64-bit value. 0.4.0: the interop Entity's GetHashCode is a native call
        /// (il2cpp_runtime_invoke), so every HashSet/Dictionary lookup with the default comparer went into the game.</summary>
        internal sealed class EntityRawEq : IEqualityComparer<Entity>
        {
            public static readonly EntityRawEq I = new EntityRawEq();
            public bool Equals(Entity a, Entity b) => a.m_RawData == b.m_RawData;
            public int GetHashCode(Entity e) => e.m_RawData.GetHashCode();
        }

        /// <summary>Host entity bits at data[off] (raw Entity, 8 bytes) -> wire key.</summary>
        public static long WireKeyOfRaw(byte[] data, int off)
        {
            var he = new Entity();
            he.m_RawData = BitConverter.ToUInt64(data, off);
            return he.m_RawData == 0 ? 0 : WireKey(he.Index, he.Version);
        }

        public static void PutRaw(byte[] data, int off, Entity e) => Buffer.BlockCopy(BitConverter.GetBytes(e.m_RawData), 0, data, off, 8);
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
        private const string InConsT = "Components.RawComponents.InConstruction", SourceT = "Components.RawComponents.BuildingInConstructionSource";
        private const string BuildingT = "Components.BuildingBase", CacheT = "Components.SystemStateComponents.BuildingCacheState";
        private static int _boundsOff = -2; // BuildingBase is not blittable in the interop: offset of currentMapWorldBounds from IL2CPP

        private static int BoundsOff()
        {
            if (_boundsOff == -2)
            {
                try
                {
                    _boundsOff = Mirror.FieldOffset<Components.BuildingBase>("currentMapWorldBounds");
                    int size = Ecs.Info[Mirror.T(BuildingT).Value].SizeInChunk;
                    if (_boundsOff < 0 || _boundsOff + 16 > size) { Plugin.Write($"construction: bounds offset {_boundsOff} outside BuildingBase ({size}), bounds off"); _boundsOff = -1; }
                    else Plugin.Write($"construction: BuildingBase.currentMapWorldBounds at {_boundsOff} (size {size})");
                }
                catch (Exception ex) { Plugin.Write($"construction: bounds offset unknown ({ex.Message}), bounds off"); _boundsOff = -1; }
            }
            return _boundsOff;
        }

        public static byte[] Read(EntityManager em, Entity e)
        {
            byte f = 0;
            if (Mirror.Has(em, e, InConsT)) f |= InCons;
            if (Mirror.Has(em, e, SourceT)) f |= Source;
            float progress = 0;
            if (Ecs.TryGet<Progress>(em, e, out var pr)) { f |= HasProgress; progress = pr.Value; }
            var work = new ConstructionWorkCollector();
            if (Ecs.TryGet(em, e, out work)) f |= HasWork;
            int ws = sizeof(ConstructionWorkCollector);
            var data = new byte[1 + 4 + ws + 16];
            data[0] = f;
            Buffer.BlockCopy(BitConverter.GetBytes(progress), 0, data, 1, 4);
            fixed (byte* d = data) *(ConstructionWorkCollector*)(d + 5) = work;
            // the building's cells on the map: a building the guest spawned from the prefab had (0,0,0,0), so the
            // construction frame and scaffolding (made from these bounds) never appeared there (playtest #2)
            int bo = BoundsOff();
            if (bo >= 0 && Mirror.Has(em, e, BuildingT))
            {
                var b = (byte*)Ecs.PtrRO(em, e, Mirror.T(BuildingT));
                fixed (byte* d = data) Buffer.MemoryCopy(b + bo, d + 5 + ws, 16, 16);
            }
            return data;
        }

        public static void Write(EntityManager em, Entity e, byte[] data)
        {
            if (!Ecs.Exists(em, e) || data.Length < 5) return;
            byte f = data[0];
            Tag(em, e, InConsT, (f & InCons) != 0);
            Tag(em, e, SourceT, (f & Source) != 0);
            if ((f & HasProgress) != 0)
            {
                var v = new Progress();
                Ecs.TryGet(em, e, out v);
                v.Value = BitConverter.ToSingle(data, 1);
                Ecs.Add(em, e, v); // Add with value: sets it if the component is already there
            }
            else if (Ecs.Has<Progress>(em, e)) Ecs.Remove<Progress>(em, e);
            int ws = sizeof(ConstructionWorkCollector);
            if ((f & HasWork) != 0 && data.Length >= 5 + ws)
            {
                ConstructionWorkCollector w;
                fixed (byte* d = data) w = *(ConstructionWorkCollector*)(d + 5);
                if (w.WorkAmountRequired > 0 && w.WorkAmountDone >= w.WorkAmountRequired) w.WorkAmountDone = w.WorkAmountRequired - 1;
                Ecs.Add(em, e, w);
            }
            else if (Ecs.Has<ConstructionWorkCollector>(em, e)) Ecs.Remove<ConstructionWorkCollector>(em, e);
            // only before the game has registered the building in its cell caches (BuildingCacheState): changing the
            // bounds of a registered building would leave its cached cells inconsistent
            int bo = BoundsOff();
            if (bo >= 0 && data.Length >= 5 + ws + 16 && Mirror.Has(em, e, BuildingT) && !Mirror.Has(em, e, CacheT) && Features.On("bounds"))
            {
                int x = BitConverter.ToInt32(data, 5 + ws), y = BitConverter.ToInt32(data, 9 + ws), z = BitConverter.ToInt32(data, 13 + ws), ww = BitConverter.ToInt32(data, 17 + ws);
                var cur = (int*)((byte*)Ecs.PtrRO(em, e, Mirror.T(BuildingT)) + bo);
                bool zero = x == 0 && y == 0 && z == 0 && ww == 0;
                if (!zero && (cur[0] != x || cur[1] != y || cur[2] != z || cur[3] != ww))
                {
                    var nb = (int*)((byte*)Ecs.PtrRW(em, e, Mirror.T(BuildingT)) + bo);
                    nb[0] = x; nb[1] = y; nb[2] = z; nb[3] = ww;
                }
            }
            // the model: every part of a building has Fillable (shader fill 0..1); the host's construction system sets
            // it from the work done, the guest's is off, so the spawned (finished) prefab stayed full
            float fill = 1f;
            if ((f & InCons) != 0 && Ecs.TryGet<ConstructionWorkCollector>(em, e, out var wc))
            {
                float req = wc.WorkAmountRequired;
                fill = req > 0 ? Mirror.Clamp01(wc.WorkAmountDone / req) : 0f;
            }
            else if ((f & InCons) != 0) fill = 0f;
            if (Ecs.Has<LinkedEntityGroup>(em, e))
                foreach (var part in Ecs.Buf<LinkedEntityGroup>(em, e))
                    if (Ecs.Exists(em, part.Value) && Ecs.TryGet<Fillable>(em, part.Value, out var fl))
                    {
                        fl.Value = fill;
                        Ecs.Set(em, part.Value, fl);
                    }
        }

        private static void Tag(EntityManager em, Entity e, string name, bool want)
        {
            var ti = Mirror.T(name);
            bool has = Ecs.Has(em, e, ti);
            if (want && !has) Ecs.Add(em, e, ti);
            else if (!want && has) Ecs.Remove(em, e, ti);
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

        private static byte Pct(float v) => (byte)Math.Max(0, Math.Min(100, (int)Math.Round(v * 100f)));

        public static byte[] Read(EntityManager em, Entity e)
        {
            var d = new byte[8];
            d[0] = 255; d[1] = 255; d[4] = 255; d[5] = 255;
            if (Ecs.TryGet<Components.HealthBarReference>(em, e, out var h)) Get(em, h.Bar, d, 0);
            if (Ecs.TryGet<Components.ProgressBarReference>(em, e, out var p)) Get(em, p.Bar, d, 4);
            return d;
        }

        private static void Get(EntityManager em, Entity bar, byte[] d, int o)
        {
            if (Mirror.IsNull(bar) || !Ecs.Exists(em, bar)) return;
            if (Ecs.TryGet<Components.BarFillPercent>(em, bar, out var fp)) d[o] = Pct(fp.Value);
            if (Ecs.TryGet<Components.BarShowState>(em, bar, out var ss)) d[o + 1] = Pct(ss.Value);
        }

        public static void Write(EntityManager em, Entity e, byte[] data)
        {
            if (!Ecs.Exists(em, e) || data.Length < 8) return;
            if (Ecs.TryGet<Components.HealthBarReference>(em, e, out var h)) Set(em, e, h.Bar, data, 0);
            if (Ecs.TryGet<Components.ProgressBarReference>(em, e, out var p)) Set(em, e, p.Bar, data, 4);
        }

        private static int _hidden;
        private static readonly Dictionary<Entity, float> _hostShow = new Dictionary<Entity, float>();
        private static readonly List<Entity> _gone = new List<Entity>();
        private static float _nextEnforce;

        private static void Show(EntityManager em, Entity e, Entity bar, float v)
        {
            if (!Features.On("barhide") || !Ecs.TryGet<Components.BarShowState>(em, bar, out var s)) return;
            if (Math.Abs(s.Value - v) < 0.011f) return;
            s.Value = v;
            Ecs.Set(em, bar, s);
            if (_hidden++ < 20) Plugin.Write(v <= 0f ? $"bar of {e.Index}:{e.Version} hidden: the host has none (finished)" : $"bar of {e.Index}:{e.Version} shown again like on the host ({v:0.00})");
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
                if (!Ecs.Exists(em, e) || !Ecs.TryGet<Components.ProgressBarReference>(em, e, out var p)) { _gone.Add(e); continue; }
                if (!Mirror.IsNull(p.Bar) && Ecs.Exists(em, p.Bar)) Show(em, e, p.Bar, kv.Value);
            }
            foreach (var e in _gone) _hostShow.Remove(e);
        }

        private static void Set(EntityManager em, Entity e, Entity bar, byte[] d, int o)
        {
            if (Mirror.IsNull(bar) || !Ecs.Exists(em, bar)) return;
            // playtest 0.3.7 #25: a finished building (walls, houses) loses its progress bar on the host, which reads
            // as 255/255 here; the guest kept its last "being built" bar showing. The host has none: hide ours.
            if (d[o] == 255 && d[o + 1] == 255)
            {
                if (o == 4 && Features.On("barhide")) _hostShow[e] = 0f; // the record comes once; Enforce keeps it that way
                Show(em, e, bar, 0f);
                return;
            }
            if (o == 4 && d[o + 1] != 255 && Features.On("barhide")) _hostShow[e] = d[o + 1] / 100f;
            if (d[o] != 255 && Ecs.TryGet<Components.BarFillPercent>(em, bar, out var fp)) { fp.Value = d[o] / 100f; Ecs.Set(em, bar, fp); }
            if (d[o + 1] != 255 && Ecs.TryGet<Components.BarShowState>(em, bar, out var ss)) { ss.Value = d[o + 1] / 100f; Ecs.Set(em, bar, ss); }
        }
    }

    /// <summary>
    /// Training queue of a trainer building (UnitTrainingProcess buffer) as one mirror record (type index -3). The
    /// element holds an UnsafeList (_possibleGhosts), so it is never copied raw: unit id, times and the citizen (host
    /// id, mapped to the guest's puppet) only; the guest's list stays as it is (only the host's training system uses it).
    /// Without the buffer the guest's UI did not count its barracks as a trainer (no train buttons, no queue).
    /// 0.4.0: the element is not blittable in the interop, so its fields are read and written raw at the offsets IL2CPP
    /// reports. The length is set with Ecs.BufResize (new elements are zero: an empty _possibleGhosts list).
    /// </summary>
    internal static unsafe class TrainQueue
    {
        public const int TypeIndex = -3;
        private const string BufT = "Components.RawComponents.UnitTrainingProcess";
        private static bool _tried, _ok;
        private static int _size, _oUnit, _oCit, _oEnd, _oFull;
        private static bool _resizeErr;

        /// <summary>Ecs.BufResize; it throws on a buffer header mismatch instead of writing somewhere wrong: logged once.</summary>
        private static bool Resize(EntityManager em, Entity e, TypeIndex ti, int n)
        {
            try { Ecs.BufResize(em, e, ti, n); return true; }
            catch (Exception ex)
            {
                if (!_resizeErr) { _resizeErr = true; Plugin.Write($"train queue: buffer resize to {n} failed (logged once): {ex.Message}"); }
                return false;
            }
        }

        private static bool Layout()
        {
            if (_tried) return _ok;
            _tried = true;
            try
            {
                _size = Ecs.Info[Mirror.T(BufT).Value].ElementSize;
                _oUnit = Mirror.FieldOffset<UnitTrainingProcess>("UnitId");
                _oCit = Mirror.FieldOffset<UnitTrainingProcess>("CitizenEntity");
                _oEnd = Mirror.FieldOffset<UnitTrainingProcess>("TimeToTrainingEnd");
                _oFull = Mirror.FieldOffset<UnitTrainingProcess>("FullTime");
                _ok = _oUnit >= 0 && _oUnit + 4 <= _size && _oCit >= 0 && _oCit + 8 <= _size && _oEnd >= 0 && _oEnd + 4 <= _size && _oFull >= 0 && _oFull + 4 <= _size;
                Plugin.Write($"train queue layout: size {_size} UnitId@{_oUnit} CitizenEntity@{_oCit} TimeToTrainingEnd@{_oEnd} FullTime@{_oFull} {(_ok ? "ok" : "OUT OF RANGE: queue mirror off")}");
            }
            catch (Exception ex) { Plugin.Write($"train queue layout unknown ({ex.Message}): queue mirror off"); _ok = false; }
            return _ok;
        }

        public static byte[] Read(EntityManager em, Entity e)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            var ti = Mirror.T(BufT);
            if (!Layout() || !Ecs.Has(em, e, ti)) { w.Write(-1); return ms.ToArray(); }
            int n = Ecs.BufLen(em, e, ti);
            w.Write(n);
            var b = n > 0 ? (byte*)Ecs.BufRO(em, e, ti) : null;
            for (int i = 0; i < n; i++)
            {
                byte* p = b + i * _size;
                var cit = *(Entity*)(p + _oCit);
                w.Write(*(int*)(p + _oUnit)); w.Write(*(float*)(p + _oEnd)); w.Write(*(float*)(p + _oFull));
                if (Mirror.IsNull(cit)) { w.Write(0); w.Write(0); } else { w.Write(cit.Index); w.Write(cit.Version); }
            }
            return ms.ToArray();
        }

        /// <summary>Returns true when the queue length changed (the UI needs a refresh).</summary>
        public static bool Write(EntityManager em, Entity e, byte[] data)
        {
            if (!Ecs.Exists(em, e) || !Layout()) return false;
            var ti = Mirror.T(BufT);
            var r = new BinaryReader(new MemoryStream(data));
            int n = r.ReadInt32();
            bool has = Ecs.Has(em, e, ti);
            int len = has ? Ecs.BufLen(em, e, ti) : 0;
            if (n <= 0)
            {
                // the host has no queue (any more): an old last entry stayed as a picture with 0 % (playtest 2026-11-30 #8)
                if (n == 0 && !has) { Ecs.Add(em, e, ti); return false; } // an empty buffer: the UI counts the trainer
                if (!has || len == 0) return false;
                if (!Resize(em, e, ti, 0)) Clear(em, e, ti); // fallback: remove + add the buffer
                return true;
            }
            var unit = new int[n]; var end = new float[n]; var full = new float[n]; var cit = new Entity[n];
            for (int i = 0; i < n; i++)
            {
                unit[i] = r.ReadInt32(); end[i] = r.ReadSingle(); full[i] = r.ReadSingle();
                int ci = r.ReadInt32(), cv = r.ReadInt32();
                cit[i] = ci == 0 && cv == 0 ? new Entity() : GuestPuppetSystem.Resolve(Mirror.WireKey(ci, cv));
            }
            if (!has) { Ecs.Add(em, e, ti); len = 0; }
            if (len != n && !Resize(em, e, ti, n)) return false;
            var b = (byte*)Ecs.BufRW(em, e, ti); // fetched after the resize: the buffer can move
            for (int i = 0; i < n; i++)
            {
                byte* p = b + i * _size;
                *(int*)(p + _oUnit) = unit[i];
                *(float*)(p + _oEnd) = end[i];
                *(float*)(p + _oFull) = full[i];
                *(Entity*)(p + _oCit) = cit[i];
            }
            return len != n;
        }

        /// <summary>Fallback when BufResize fails: empty the buffer by removing and adding it (structural change).</summary>
        private static void Clear(EntityManager em, Entity e, TypeIndex ti)
        {
            Ecs.Remove(em, e, ti);
            Ecs.Add(em, e, ti);
        }
    }

    /// <summary>Host: send changed non-unit components (10/s), new and removed mirrored entities.</summary>
    public class HostMirrorSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        public static bool Reset;
        private readonly Dictionary<(long, int), ulong> _sent = new Dictionary<(long, int), ulong>();
        private readonly Dictionary<long, Entity> _known = new Dictionary<long, Entity>();
        private readonly HashSet<long> _sentAsBuilding = new HashSet<long>();
        private float _next;
        public static float SoonUntil;
        private int _sentWinLose;
        private readonly HashSet<long> _destroyed = new HashSet<long>();
        private HashSet<long> _prevBuildings = new HashSet<long>();
        private readonly MemoryStream _buf = new MemoryStream(1 << 16);
        private BinaryWriter _w;
        private readonly Stopwatch _sw = new Stopwatch();
        private float _nextLog;
        private long _records;
        private double _ms;
        private Ecs.Query[] _typeQ;
        private Ecs.Query _buildingQ;
        private int _typeCount = -1;

        protected override void OnCreate() { _w = new BinaryWriter(_buf); _typeQ = null; }

        /// <summary>Queries: one per mirrored type, without units, prefabs, disabled entities, construction previews
        /// (no buildings: the guest would spawn them, City of Joy 2026-11-26) and spell circles.</summary>
        private void BuildQueries()
        {
            var skip = Mirror.UnitMarkerTi.Concat(new[] { Mirror.T("Components.SpellTarget"), Mirror.T("Unity.Entities.Prefab"), Mirror.T("Unity.Entities.Disabled"),
                    Mirror.T("Components.RawComponents.CurrentBuildingForConstruction") }).Select(Ecs.Excl).ToArray();
            // r78 (REVIEW-0.4.1 #8): Orientation is sent for buildings only (#118). Its query asks for BuildingBase as well
            // (same excludes as _buildingQ, so exactly the entities the later check let through): pure orientation objects
            // no longer get into seen/_known and the removal list
            var building = Ecs.RO(Mirror.T("Components.BuildingBase"));
            int orientation = Ecs.Ti<Components.RawComponents.Orientation>().Value;
            _typeQ = Mirror.Types.Select(ti => new Ecs.Query((ti.Value == orientation ? new[] { Ecs.RO(ti), building } : new[] { Ecs.RO(ti) }).Concat(skip).ToArray())).ToArray();
            _buildingQ = new Ecs.Query(new[] { building }.Concat(skip).ToArray());
            _typeCount = Mirror.Types.Count;
        }

        private struct Info { public int Obj; public float Px, Py, Pz, Qx, Qy, Qz, Qw; }
        private readonly Dictionary<long, Info> _info = new Dictionary<long, Info>();

        /// <summary>ObjectId, position and rotation of an entity, read once per scan (only for entities that send).</summary>
        private Info InfoOf(EntityManager em, Entity e)
        {
            long k = Mirror.K(e);
            if (_info.TryGetValue(k, out var i)) return i;
            i = new Info { Obj = -1, Qw = 1f };
            if (Ecs.TryGet<ObjectId>(em, e, out var o)) i.Obj = o.value;
            if (Ecs.TryGet<LocalTransform>(em, e, out var t))
            {
                i.Px = t.Position.x; i.Py = t.Position.y; i.Pz = t.Position.z;
                var q = t.Rotation.value;
                i.Qx = q.x; i.Qy = q.y; i.Qz = q.z; i.Qw = q.w;
            }
            _info[k] = i;
            return i;
        }

        private void Header(EntityManager em, Entity e, bool isBuilding, int typeIndex, int size)
        {
            var i = InfoOf(em, e);
            _w.Write(e.Index); _w.Write(e.Version);
            _w.Write(i.Obj);
            _w.Write(i.Px); _w.Write(i.Py); _w.Write(i.Pz);
            _w.Write(i.Qx); _w.Write(i.Qy); _w.Write(i.Qz); _w.Write(i.Qw);
            _w.Write(isBuilding);
            _w.Write((short)typeIndex);
            _w.Write((short)size);
        }

        /// <summary>One synthetic record (negative type index) if its bytes changed since the last send.</summary>
        private void WriteRecord(EntityManager em, Entity e, int typeIndex, byte[] data, ref int count)
        {
            ulong hash = 1469598103934665603UL;
            foreach (var b in data) hash = (hash ^ b) * 1099511628211UL;
            var key = (Mirror.K(e), typeIndex);
            if (_sent.TryGetValue(key, out var old) && old == hash) return;
            _sent[key] = hash;
            Header(em, e, true, typeIndex, data.Length);
            _w.Write(data);
            count++;
        }

        private void ForgetSent(long k)
        {
            for (int ti = 0; ti < Mirror.Types.Count; ti++) _sent.Remove((k, ti));
            _sent.Remove((k, Construction.TypeIndex)); _sent.Remove((k, TrainQueue.TypeIndex)); _sent.Remove((k, Bars.TypeIndex)); _sent.Remove((k, BuildingStateRecord.TypeIndex));
        }

        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        private unsafe void Tick()
        {
            if (!Plugin.Net.Connected || !HostSnapshotSystem.GuestReady) return;
            float rt = UnityEngine.Time.realtimeSinceStartup;
            if (!Reset) VfxMirror.HostTick(EntityManager); // its own, faster clock
            if (rt < _next && !Reset) return;
            _next = rt + (rt < SoonUntil ? 0.034f : 0.1f); // right after a guest command: 30 times a second
            bool full = Reset;
            if (Reset) { _sent.Clear(); _known.Clear(); Reset = false; _prevBuildings.Clear(); _sentAsBuilding.Clear(); ResearchSync.Reset(); CellSync.Reset(); VfxMirror.Reset(); HostState.Reset(); TowerSync.Reset(); WaveSync.Reset(); WaveIndicatorSync.Reset(); }
            ResearchSync.HostTick(EntityManager);
            CellSync.HostTick(EntityManager);
            HostState.HostTick(EntityManager);
            TowerSync.HostTick(EntityManager);
            WaveSync.HostTick();
            IndicatorSync.HostSetTick(EntityManager);
            // game end: WinLoseSingleton appears on the host when the mission is won or lost
            int wl = Ecs.TryGetSingleton<Components.SingletonComponents.WinLoseSingleton>(EntityManager, out var wls) ? (wls.isWin ? 2 : 1) : 0;
            if (wl != 0 && (wl != _sentWinLose || full))
            {
                Plugin.Net.Send($"{{\"t\":\"winlose\",\"win\":{(wl == 2 ? "true" : "false")}}}");
                Plugin.Write($"sent game end to the guest ({(wl == 2 ? "win" : "lose")})");
            }
            _sentWinLose = wl;

            _sw.Restart();
            var em = EntityManager;
            Ecs.CompleteAllJobs(em);
            if (_typeQ == null || _typeCount != Mirror.Types.Count) BuildQueries();
            _info.Clear();
            _buf.SetLength(0);
            _w.Write(full);
            long countPos = _buf.Position;
            _w.Write(0);
            int count = 0;
            var seen = new Dictionary<long, Entity>();     // mirrored entities this scan (not destroyed, not the mod's display copies)
            var inScan = new HashSet<long>();              // all entities with a mirrored type (also destroyed ones)
            var perType = new Entity[Mirror.Types.Count][];
            for (int ti = 0; ti < perType.Length; ti++)
            {
                perType[ti] = _typeQ[ti].Entities(em);
                foreach (var e in perType[ti])
                {
                    long k = Mirror.K(e);
                    if (!inScan.Add(k)) continue;
                    if (!_destroyed.Contains(k) && !AimView.Display.Contains(e)) seen[k] = e;
                }
            }
            // buildings (with at least one mirrored type, like the old chunk scan)
            var buildingsNow = new Dictionary<long, Entity>();
            foreach (var e in _buildingQ.Entities(em))
            {
                long k = Mirror.K(e);
                if (!inScan.Contains(k)) continue;
                buildingsNow[k] = e;
                // an entity that just became a building (wall pieces get BuildingBase later): send everything again
                // with the building flag, the guest only spawns buildings (wall gaps on the guest, 2026-11-28)
                if (_sentAsBuilding.Add(k)) ForgetSent(k);
            }
            for (int ti = 0; ti < perType.Length; ti++)
            {
                var type = Mirror.Types[ti];
                int size = Ecs.Info[type.Value].SizeInChunk;
                foreach (var e in perType[ti])
                {
                    long k = Mirror.K(e);
                    if (!seen.ContainsKey(k)) continue; // #118 Orientation for buildings only: in its query (BuildQueries)
                    var src = (byte*)Ecs.PtrRO(em, e, type);
                    ulong hash = 1469598103934665603UL;
                    for (int b = 0; b < size; b++) hash = (hash ^ src[b]) * 1099511628211UL;
                    var key = (k, ti);
                    if (_sent.TryGetValue(key, out var old) && old == hash) continue;
                    _sent[key] = hash;
                    Header(em, e, buildingsNow.ContainsKey(k), ti, size);
                    src = (byte*)Ecs.PtrRO(em, e, type); // Header may read other components: fetch again
                    for (int b = 0; b < size; b++) _w.Write(src[b]);
                    count++;
                }
            }
            foreach (var kv in buildingsNow)
            {
                var e = kv.Value;
                if (_destroyed.Contains(kv.Key)) continue;
                if (Mirror.Has(em, e, "Components.UnitTrainer")) WriteRecord(em, e, TrainQueue.TypeIndex, TrainQueue.Read(em, e), ref count);
                if (Ecs.Has<Components.HealthBarReference>(em, e) || Ecs.Has<Components.ProgressBarReference>(em, e) || Features.On("barhide")) // no bars any more: still sent (all 255), the guest hides its own (#25)
                    WriteRecord(em, e, Bars.TypeIndex, Bars.Read(em, e), ref count);
                if (Features.On("bstate")) WriteRecord(em, e, BuildingStateRecord.TypeIndex, BuildingStateRecord.Read(em, e), ref count);
                WriteRecord(em, e, Construction.TypeIndex, Construction.Read(em, e), ref count);
            }
            foreach (var kv in seen) _known[kv.Key] = kv.Value;
            // a destroyed building is not deleted at once: it loses BuildingBase/Health and gets Damaged + DelayedDestroy
            // (castle, 2026-11-27). Report it as gone so the guest hides it, and never mirror it again.
            foreach (var k in _prevBuildings)
                if (!buildingsNow.ContainsKey(k) && seen.TryGetValue(k, out var e) && Ecs.Exists(em, e)
                    && (Mirror.Has(em, e, "Components.RawComponents.Damaged") || Mirror.Has(em, e, "Components.RawComponents.DelayedDestroy")))
                { _destroyed.Add(k); seen.Remove(k); Plugin.Write($"mirror: building {e.Index}:{e.Version} destroyed"); }
            _prevBuildings = new HashSet<long>(buildingsNow.Keys);
            if (_destroyed.Count > 256) _destroyed.RemoveWhere(k => { var de = new Entity(); de.m_RawData = (ulong)k; return !Ecs.Exists(em, de); });
            // removed mirrored entities
            var gone = _known.Where(kv => !seen.ContainsKey(kv.Key)).ToList();
            if (gone.Count > 0 && gone.Count <= 5) Plugin.Write($"mirror: {gone.Count} entities gone: {string.Join(" ", gone.Select(g => g.Value.Index + ":" + g.Value.Version))}");
            _w.Write(gone.Count);
            foreach (var g in gone)
            {
                _w.Write(g.Value.Index); _w.Write(g.Value.Version);
                _known.Remove(g.Key);
                ForgetSent(g.Key);
                _sentAsBuilding.Remove(g.Key);
            }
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
    public class GuestMirrorSystem : CoopSystem /* was SystemBase (0.4.0: Driver slot) */
    {
        public static readonly ConcurrentQueue<byte[]> Incoming = new ConcurrentQueue<byte[]>();
        private readonly Dictionary<long, Entity> _map = new Dictionary<long, Entity>();
        private readonly HashSet<Entity> _mapped = new HashSet<Entity>(Mirror.EntityRawEq.I);
        /// <summary>Guest entity -> host key for mirrored non-units (buildings, resources): commands that act on a
        /// selected building need the host's entity, the ids differ after a join by save transfer.</summary>
        private static readonly Dictionary<Entity, long> _hostKey = new Dictionary<Entity, long>(Mirror.EntityRawEq.I);
        private static readonly Dictionary<long, Entity> _byKey = new Dictionary<long, Entity>();
        internal static bool HostKey(Entity e, out long key) => _hostKey.TryGetValue(e, out key);
        internal static Entity Local(long key) => _byKey.TryGetValue(key, out var e) ? e : new Entity();
        private readonly HashSet<Entity> _spawnedHere = new HashSet<Entity>(Mirror.EntityRawEq.I);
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
        private Il2CppSystems.GameStateSystems.GameStateArchetypesStorage _ui;
        private bool _uiCreated;
        private Ecs.Query _objQ, _prefabQ;
        private readonly Dictionary<int, Ecs.Query> _typeQ = new Dictionary<int, Ecs.Query>();

        // UI refresh tasks: the guest's own systems that would trigger them are off, so the UI (resource bar, panels)
        // would keep showing old values although the data underneath is the host's
        private static readonly Il2CppSystems.GameStateSystems.GameStateUpdateTaskType[] UiTasks =
        {
            Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Resources, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Population,
            Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Workers,
            Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Researches, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.ResearchesProgress,
            Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Progress, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Health,
            Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.DailyStatisticUpdate, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.ArmyLimiterUpdate,
            Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Units, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Squads,
            Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.GlobalRepair,
        };

        private void RefreshUi(EntityManager em)
        {
            float rt = UnityEngine.Time.realtimeSinceStartup;
            if (_written == _writtenAtUi || rt < _nextUi) return;
            _nextUi = rt + 0.5f;
            _writtenAtUi = _written;
            if (!_uiCreated) { _ui = new Il2CppSystems.GameStateSystems.GameStateArchetypesStorage(em); _uiCreated = true; }
            foreach (var task in UiTasks) _ui.UpdateGameState(em, task);
            if (_queueChanged)
            {
                _queueChanged = false;
                _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Selection);
                _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings);
                _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Workers);
            }
        }

        protected override void OnDestroy()
        {
            if (_uiCreated) _ui.Dispose();
            _uiCreated = false;
            _prefabs = null;
        }
        private float _nextLog;

        private static long Key(int index, int version) => Mirror.WireKey(index, version);

        protected override void OnUpdate()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report(GetType().Name, ex); }
        }

        /// <summary>Win/lose from the host (JSON "winlose"); applied on the main thread here.</summary>
        public static volatile DinaoCoop.Json.JObject WinLose;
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
                _stacks = null; _stacksGroup = null;
                try
                {
                    _stacks = World.GetExistingSystemManaged(Il2CppType.Of<Il2CppSystems.ResourceStacksSystem>());
                    if (_stacks != null)
                    {
                        // the group that lists it (World.Systems holds every managed system; groups list theirs in m_managedSystemsToUpdate)
                        var all = World.Systems;
                        for (int i = 0; i < all.Count && _stacksGroup == null; i++)
                        {
                            var g = all[i]?.TryCast<ComponentSystemGroup>();
                            var list = g?.m_managedSystemsToUpdate;
                            if (list == null) continue;
                            for (int j = 0; j < list.Count; j++)
                                if (list[j] != null && list[j].Pointer == _stacks.Pointer) { _stacksGroup = g; break; }
                        }
                    }
                }
                catch (Exception ex) { Plugin.Write($"resource stacks lookup failed: {ex.Message}"); _stacks = null; }
                Plugin.Write($"resource stacks: system {(_stacks != null)}, group {(_stacksGroup == null ? "none" : _stacksGroup.GetIl2CppType().Name)} {(_stacksGroup != null && !_stacksGroup.Enabled ? "(off: run by the mirror)" : "")}");
            }
            if (_stacks == null || _stacksGroup == null || _stacksGroup.Enabled || !_stacks.Enabled) return;
            try { _stacks.Update(); }
            catch (Exception ex) { if (_stacksErrors++ < 3) Plugin.Write($"resource stacks update failed: {ex.Message}"); }
        }

        private void Tick()
        {
            if (ResetRequested) { ResetRequested = false; Dying.Clear(); _lateRemovals.Clear(); _hide.Clear(); RequestSync.Reset(); IndicatorSync.Reset(); VfxMirror.Reset(); HostState.Reset(); FarmLinks.Reset(); TowerSync.Reset(); WaveSync.Reset(); WaveIndicatorSync.Reset(); _stacksLooked = false; GhostBuild.Clear(); _map.Clear(); _mapped.Clear(); _spawnedHere.Clear(); _hostKey.Clear(); _byKey.Clear(); _prefabs = null; }
            if (!GuestPuppetSystem.Active) { while (Incoming.TryDequeue(out _)) { } return; }
            var em = EntityManager;
            if (!_uiCreated) { _ui = new Il2CppSystems.GameStateSystems.GameStateArchetypesStorage(em); _uiCreated = true; }
            if (Features.On("late")) TickLateRemovals(em);
            TickHide(em);
            RequestSync.GuestTick(em);
            if (Features.On("indtick")) IndicatorSync.GuestTick(em);
            CellSync.GuestTick(em);
            VfxMirror.GuestTick(em);
            FarmLinks.Tick(em, k => _map.TryGetValue(k, out var fe) ? fe : new Entity());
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
                _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Researches);
                _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.ResearchesProgress);
            }
            // the guest's building panel stayed empty after a click (town hall, barracks: playtest 2026-11-28): the
            // selection update task normally comes from a system that is off here, so make it on every selection change
            ulong selHash = 1469598103934665603UL;
            foreach (var se in Commands.Selected.Entities(em)) selHash = (selHash ^ se.m_RawData) * 1099511628211UL;
            // playtest 0.2.9 #15: the panel's "not enough resources" check (action restrictions) is computed with the
            // selection and kept; on the host the training system recomputes it, here that system is off. So with a
            // building selected, a resource change from the host recomputes it like a new selection
            long resHash = 0;
            if (Features.On("trainwarn") && selHash != 1469598103934665603UL)
            {
                var rc = Il2CppSystems.GameStateSystems.GameState.ResourceState.AsResourcesContainer;
                resHash = ((((long)rc.Wood * 31 + rc.Stone) * 31 + rc.Iron) * 31 + rc.Food) * 31 + rc.Money;
                resHash = (resHash * 31 + rc.Souls) * 31 + rc.Bones;
            }
            float rtNow = UnityEngine.Time.realtimeSinceStartup;
            if (selHash != _lastSelHash || resHash != _lastResHash && rtNow >= _nextResUi)
            {
                _lastSelHash = selHash; _lastResHash = resHash; _nextResUi = rtNow + 0.3f;
                _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Selection);
                _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings);
            }
            // the guest's own time UI showed PAUSE while the host ran: refresh it whenever the host's clock rate changes
            if (UnityEngine.Time.timeScale != _lastTimeScale)
            {
                _lastTimeScale = UnityEngine.Time.timeScale;
                _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.TimeScale);
            }
            var wl = WinLose;
            if (wl != null)
            {
                WinLose = null;
                bool win = (bool)wl["win"];
                if (Mirror.IsNull(Ecs.SingletonEntity<Components.SingletonComponents.WinLoseSingleton>(em)))
                {
                    // run the game's own end-of-mission step: it updates the endless leaderboard, creates the
                    // WinLoseSingleton and opens the end screen (creating the singleton first made a second one and
                    // the guest fell into the pause menu; ShowLose alone showed placeholder numbers)
                    foreach (var task in UiTasks) _ui.UpdateGameState(em, task);
                    _ui.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Other);
                    var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    Il2CppSystems.MissionEventsSystems.EventTriggersSystem sys = null;
                    try { sys = World.GetExistingSystemManaged(Il2CppType.Of<Il2CppSystems.MissionEventsSystems.EventTriggersSystem>())?.TryCast<Il2CppSystems.MissionEventsSystems.EventTriggersSystem>(); }
                    catch (Exception ex) { Plugin.Write($"end-of-mission system lookup failed: {ex.Message}"); }
                    // plain managed reflection on the interop wrapper (not generic): the native method is private
                    var end = typeof(Il2CppSystems.MissionEventsSystems.EventTriggersSystem).GetMethod(win ? "ProcessWinEndOfMission" : "ProcessLoseEndOfMission", flags, null, Type.EmptyTypes, null);
                    try
                    {
                        if (sys != null && end != null) end.Invoke(sys, null);
                        else
                        {
                            var e = Ecs.Create(em, Ecs.RW<Components.SingletonComponents.WinLoseSingleton>());
                            var v = new Components.SingletonComponents.WinLoseSingleton();
                            v.isWin = win;
                            Ecs.Set(em, e, v);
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
            var sw = Stopwatch.StartNew();
            int c0 = _fCalls, f0 = _fFast, i0 = _fIdx, t0 = _fType, m0 = _fMiss, b0 = _idxBuilds;
            double bm0 = _idxBuildMs;
            using (var r = new BinaryReader(new MemoryStream(frame)))
            {
                bool full = r.ReadBoolean();
                int count = r.ReadInt32();
                if (full) _idxValid = false; // a full state after a join or reset: index the guest's entities fresh
                for (int n = 0; n < count; n++)
                {
                    int index = r.ReadInt32(), version = r.ReadInt32(), obj = r.ReadInt32();
                    float px = r.ReadSingle(), py = r.ReadSingle(), pz = r.ReadSingle();
                    float qx = r.ReadSingle(), qy = r.ReadSingle(), qz = r.ReadSingle(), qw = r.ReadSingle();
                    bool isBuilding = r.ReadBoolean();
                    int ti = r.ReadInt16(), size = r.ReadInt16();
                    var data = r.ReadBytes(size);
                    try
                    {
                        long key = Key(index, version);
                        if (!_map.TryGetValue(key, out var e) || !Ecs.Exists(em, e))
                        {
                            e = Find(em, key, obj, px, pz, ti);
                            if (Mirror.IsNull(e) && isBuilding && obj >= 0) e = SpawnPrefab(em, obj, px, py, pz, qx, qy, qz, qw); // a building the host just placed
                            if (Mirror.IsNull(e)) { _unmapped++; continue; }
                            _map[key] = e;
                            _mapped.Add(e);
                            _hostKey[e] = key; _byKey[key] = e;
                        }
                        if (ti == Construction.TypeIndex) { Construction.Write(em, e, data); _written++; continue; }
                        if (ti == TrainQueue.TypeIndex) { if (TrainQueue.Write(em, e, data) && Mirror.Has(em, e, "Components.RawComponents.Selected")) _queueChanged = true; _written++; continue; }
                        if (ti == BuildingStateRecord.TypeIndex)
                        {
                            if (BuildingStateRecord.Write(em, e, data, (hi, hv) =>
                                {
                                    var l = GuestPuppetSystem.Resolve(Key(hi, hv));
                                    return Mirror.IsNull(l) && _map.TryGetValue(Key(hi, hv), out var lm) ? lm : l;
                                }) && Mirror.Has(em, e, "Components.RawComponents.Selected")) _queueChanged = true;
                            _written++;
                            continue;
                        }
                        if (ti == Bars.TypeIndex) { if (Features.On("bars")) Bars.Write(em, e, data); _written++; continue; }
                        if (ti < 0 || ti >= Mirror.Types.Count) continue;
                        var type = Mirror.Types[ti];
                        if (Ecs.Info[type.Value].SizeInChunk != size) continue; // different game build
                        if (!Ecs.Has(em, e, type)) { _unmapped++; continue; } // never add components to a guest entity
                        // Entity fields: host ids -> guest entities (units via the puppet map, the rest via this map).
                        // Unity 6: an Entity is one 64-bit raw value; host bits -> host key -> local entity bits
                        if (!_offsets.TryGetValue(type.Value, out var offs)) _offsets[type.Value] = offs = Mirror.EntityOffsets(type);
                        foreach (int off in offs)
                        {
                            if (off + 8 > data.Length) continue;
                            long hk = Mirror.WireKeyOfRaw(data, off);
                            var local = hk == 0 ? new Entity() : GuestPuppetSystem.Resolve(hk);
                            if (Mirror.IsNull(local) && hk != 0 && _map.TryGetValue(hk, out var m)) local = m;
                            Mirror.PutRaw(data, off, local);
                        }
                        fixed (byte* src = data) Ecs.SetRaw(em, e, type, src, size);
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
                        if (Ecs.Exists(em, e) && Mirror.Has(em, e, "Components.BuildingBase"))
                            _lateRemovals.Add((e, UnityEngine.Time.realtimeSinceStartup + 1.5f));
                        else if (Ecs.Exists(em, e) && !Dying.Contains(e)) Remove(em, e);
                        _map.Remove(key);
                        _mapped.Remove(e);
                        _hostKey.Remove(e); _byKey.Remove(key);
                    }
                }
                if (Features.On("late")) RetireTownHalls(em);   // same frame as the successor's spawn
                long ms = sw.ElapsedMilliseconds;
                bool first = _fCalls > c0 && _applyLogs < 6, slow = ms > 200 && _slowLogs < 10;
                if (first || slow)
                {
                    if (first) _applyLogs++; else _slowLogs++;
                    Plugin.Write($"guest mirror apply: {count} records{(full ? " (full)" : "")}, {ms} ms, find {_fCalls - c0}: fast hits {_fFast - f0}, index hits {_fIdx - i0}, type hits {_fType - t0}, misses {_fMiss - m0}; index builds {_idxBuilds - b0} ({_idxBuildMs - bm0:0} ms, {_idxByKey.Count} entities)");
                }
            }
        }

        // ANALYSE-par2a "140 Raycast": a town hall upgrade on the host leaves the old local hall active for 1.5 s next to the
        // mirrored successor; two Components.TownHall entities make AdviceTriggerSystem.ProcessTierTrigger throw (HasSingleton)
        // every frame. Only for a pending removal with TownHall when another active town hall stands at the same spot: drop the
        // empty tag from the retiring entity. Runs every frame, so both packet orders (spawn first or removal first) work.
        private int _hallRetired;
        // r78 (REVIEW-0.4.1 #8): one query object for the halls, kept like the other Ecs.Query fields (it renews itself for
        // a new world) instead of a new one per call; still at most one scan per call, and only with a retiring hall
        private Ecs.Query _hallQ;
        private int _hallQTi;
        private void RetireTownHalls(EntityManager em)
        {
            if (_lateRemovals.Count == 0) return;
            var ti = Mirror.T("Components.TownHall");
            if (ti.Value == 0) return;
            Entity[] halls = null;
            foreach (var (e, _) in _lateRemovals)
            {
                if (!Ecs.Exists(em, e) || !Ecs.Has(em, e, ti) || !Ecs.TryGet<Unity.Transforms.LocalTransform>(em, e, out var lt)) continue;
                if (_hallQ == null || _hallQTi != ti.Value) { _hallQ = new Ecs.Query(Ecs.RO(ti)); _hallQTi = ti.Value; }
                halls ??= _hallQ.Entities(em);
                Entity other = Entity.Null;
                foreach (var h in halls)
                {
                    if (h == e || _lateRemovals.Exists(x => x.Item1 == h) || Mirror.Has(em, h, "Unity.Entities.Disabled")) continue;
                    if (Ecs.TryGet<Unity.Transforms.LocalTransform>(em, h, out var ht) && Unity.Mathematics.math.distance(ht.Position.xz, lt.Position.xz) < 3f) { other = h; break; }
                }
                if (Mirror.IsNull(other)) continue;
                Ecs.Remove(em, e, ti);
                if (_hallRetired++ < 10) Plugin.Write($"guest mirror: town hall replaced, tag removed from retiring {e.Index}:{e.Version} (successor {other.Index}:{other.Version})");
            }
        }

        /// <summary>Guest buildings the game is demolishing itself (host's destroy request replayed): left to the game.</summary>
        public static readonly HashSet<Entity> Dying = new HashSet<Entity>(Mirror.EntityRawEq.I);
        private readonly List<(Entity, float)> _lateRemovals = new List<(Entity, float)>();

        private void Remove(EntityManager em, Entity e)
        {
            // the guest's own buildings are never destroyed (UI/missions may reference them): disabled;
            // entities the mirror spawned itself are safe to destroy
            if (_spawnedHere.Remove(e)) { Ecs.Destroy(em, e); return; }
            // first out of the game's ray/building/way caches: it clears an entity tagged InternalDisable, but not one
            // that is Disabled at once. The mouse kept hitting the hidden level-1 town hall in front of the new one, which
            // could not be clicked any more (playtest 2026-11-30 #6)
            var parts = new List<Entity> { e };
            if (Ecs.Has<LinkedEntityGroup>(em, e))
                foreach (var l in Ecs.Buf<LinkedEntityGroup>(em, e)) parts.Add(l.Value);
            bool cached = false;
            var disable = Mirror.T("Components.RawComponents.InternalDisable");
            foreach (var p in parts)
                if (Ecs.Exists(em, p) && (Mirror.Has(em, p, "Components.SystemStateComponents.RayObstacleCacheState")
                    || Mirror.Has(em, p, "Components.SystemStateComponents.NavObstacleCacheState") || Mirror.Has(em, p, "Components.SystemStateComponents.BuildingCacheState")))
                { cached = true; if (!Ecs.Has(em, p, disable)) Ecs.Add(em, p, disable); }
            if (cached && Features.On("uncache")) _hide.Add((e, UnityEngine.Time.frameCount + 4));
            else Ecs.SetEnabled(em, e, false); // also hides the model parts (LinkedEntityGroup)
            // 0.4.5 B4 (owner playtest 0.4.3): dust, scaffold and pillars of a building the host replaced (town hall
            // upgrade) stayed on the guest. The game clears them (DelayedDestroy, ConstructionHelpersTrackSystem) only once
            // their parent has no LocalTransform or no ConstructionWorkCollector; the retired guest building kept both
            // (the host destroyed its copy before the last construction update). Without the collector the game clears
            // them itself, with its own fade.
            if (Features.On("helperclean") && Ecs.Has<ConstructionWorkCollector>(em, e))
            {
                Ecs.Remove<ConstructionWorkCollector>(em, e);
                if (_helperCleans++ < 10) Plugin.Write($"guest mirror: construction work removed from retired {e.Index}:{e.Version} (helpers cleared by the game)");
            }
        }

        private int _helperCleans;

        private readonly List<(Entity, int)> _hide = new List<(Entity, int)>();

        private void TickHide(EntityManager em)
        {
            for (int i = _hide.Count - 1; i >= 0; i--)
            {
                if (UnityEngine.Time.frameCount < _hide[i].Item2) continue;
                if (Ecs.Exists(em, _hide[i].Item1)) Ecs.SetEnabled(em, _hide[i].Item1, false);
                _hide.RemoveAt(i);
            }
        }

        private void TickLateRemovals(EntityManager em)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            RetireTownHalls(em);
            for (int i = _lateRemovals.Count - 1; i >= 0; i--)
            {
                var (e, at) = _lateRemovals[i];
                if (!Ecs.Exists(em, e)) { _lateRemovals.RemoveAt(i); continue; }
                if (now < at + (Dying.Contains(e) ? 5f : 0f)) continue; // the guest's own demolition gets 5 s, then it goes (a blueprint stayed)
                Remove(em, e);
                _lateRemovals.RemoveAt(i);
            }
            if (Dying.Count > 512) Dying.RemoveWhere(x => !Ecs.Exists(em, x));
        }

        // pair5 (0.4.0): Find scanned all ObjectId entities per record (~12000 x 12000 interop calls on a full state) because
        // the fast path new Entity { Index, Version } can not rebuild a 6.7 Entity (TypeId bits in the raw value; setter
        // not trusted). Now: one index of the guest's candidates, reused until the next full state or for 2 s.
        private readonly Dictionary<long, Entity> _idxByKey = new Dictionary<long, Entity>();
        private readonly Dictionary<(int obj, int cx, int cz), List<Entity>> _idxByCell = new Dictionary<(int, int, int), List<Entity>>();
        private readonly Dictionary<int, List<Entity>> _idxNoPos = new Dictionary<int, List<Entity>>();
        private readonly Dictionary<int, (Dictionary<long, Entity> byKey, Entity[] all)> _idxType = new Dictionary<int, (Dictionary<long, Entity>, Entity[])>();
        private bool _idxValid;
        private float _idxAt;
        private int _fCalls, _fFast, _fIdx, _fType, _fMiss, _idxBuilds, _applyLogs, _slowLogs;
        private double _idxBuildMs;

        // host and guest key entities as WireKey(e.Index, e.Version) (getters, each a native call). Decoded from the raw value
        // with the game's masks instead, once checked equal to the getters on a real entity; else the getters.
        private static int _keyMode; // 0 unchecked, 1 masks, 2 getters
        private static ulong _iMask, _vMask;
        private static int _vShift;

        private static long KeyOf(Entity e)
        {
            if (_keyMode == 0)
            {
                try
                {
                    _iMask = Entity.kIndexMask; _vMask = Entity.kVersionMask; _vShift = Entity.kVersionShift;
                    long dec = Mirror.WireKey((int)(e.m_RawData & _iMask), (int)((e.m_RawData & _vMask) >> _vShift));
                    long get = Mirror.WireKey(e.Index, e.Version);
                    _keyMode = dec == get ? 1 : 2;
                    var re = new Entity { Index = e.Index, Version = e.Version };
                    Plugin.Write($"entity key check: raw {e.m_RawData:X16} ({e.Index}:{e.Version}), masks idx {_iMask:X} ver {_vMask:X}>>{_vShift} {(dec == get ? "match" : "DIFFER")} -> {(_keyMode == 1 ? "masks" : "getters")}; setter rebuilt {re.m_RawData:X16} same {re.m_RawData == e.m_RawData}");
                }
                catch (Exception ex) { _keyMode = 2; Plugin.Write($"entity key check failed, getters used: {ex.Message}"); }
            }
            return _keyMode == 1 ? Mirror.WireKey((int)(e.m_RawData & _iMask), (int)((e.m_RawData & _vMask) >> _vShift)) : Mirror.WireKey(e.Index, e.Version);
        }

        private static int Cell(float v) => (int)Math.Floor(v);

        private void BuildIndex(EntityManager em)
        {
            var sw = Stopwatch.StartNew();
            _idxByKey.Clear(); _idxByCell.Clear(); _idxNoPos.Clear(); _idxType.Clear();
            _objQ ??= new Ecs.Query(new[] { Ecs.RO<ObjectId>() }.Concat(Mirror.UnitMarkers).ToArray());
            foreach (var e in _objQ.Entities(em))
            {
                _idxByKey[KeyOf(e)] = e;
                if (!Ecs.TryGet<ObjectId>(em, e, out var o)) continue;
                if (Ecs.TryGet<LocalTransform>(em, e, out var t))
                {
                    var c = (o.value, Cell(t.Position.x), Cell(t.Position.z));
                    if (!_idxByCell.TryGetValue(c, out var l)) _idxByCell[c] = l = new List<Entity>(1);
                    l.Add(e);
                }
                else
                {
                    if (!_idxNoPos.TryGetValue(o.value, out var l)) _idxNoPos[o.value] = l = new List<Entity>(1);
                    l.Add(e);
                }
            }
            _idxValid = true;
            _idxAt = UnityEngine.Time.realtimeSinceStartup;
            _idxBuilds++;
            _idxBuildMs += sw.Elapsed.TotalMilliseconds;
        }

        /// <summary>
        /// The guest entity for a host entity: same id if it has the same ObjectId and position (same save), else the
        /// own entity of the same ObjectId at the same position (late join), else for entities without ObjectId and
        /// position (singletons like CurrentFood) the only guest entity that has this component; else spawn the prefab.
        /// Same rules as before 0.4.0, looked up in the index instead of scanned per record.
        /// </summary>
        private Entity Find(EntityManager em, long key, int obj, float px, float pz, int ti)
        {
            _fCalls++;
            bool tiOk = ti >= 0 && ti < Mirror.Types.Count;
            if (!_idxValid || UnityEngine.Time.realtimeSinceStartup - _idxAt > 2f) BuildIndex(em);
            if (obj >= 0)
            {
                if (_idxByKey.TryGetValue(key, out var same) && tiOk && Usable(em, same, obj, px, pz) && Ecs.Has(em, same, Mirror.Types[ti]))
                { _fFast++; return same; }
                int cx = Cell(px), cz = Cell(pz); // SamePos: within 0.5 m, so in this or a neighbouring 1 m cell
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (_idxByCell.TryGetValue((obj, cx + dx, cz + dz), out var l))
                            foreach (var e in l) if (Usable(em, e, obj, px, pz)) { _fIdx++; return e; }
                if (_idxNoPos.TryGetValue(obj, out var np))
                    foreach (var e in np) if (Usable(em, e, obj, px, pz)) { _fIdx++; return e; }
                _fMiss++;
                return new Entity(); // not found: new buildings come with the construction sync, nothing is spawned here
            }
            if (!tiOk) { _fMiss++; return new Entity(); }
            if (!_idxType.TryGetValue(ti, out var ix))
            {
                if (!_typeQ.TryGetValue(ti, out var q)) _typeQ[ti] = q = new Ecs.Query(new[] { Ecs.RO(Mirror.Types[ti]) }.Concat(Mirror.UnitMarkers).ToArray());
                var all = q.Entities(em);
                var byKey = new Dictionary<long, Entity>(all.Length);
                foreach (var e in all) byKey[KeyOf(e)] = e;
                _idxType[ti] = ix = (byKey, all);
            }
            if (ix.byKey.TryGetValue(key, out var s2) && Usable(em, s2, obj, px, pz) && Ecs.Has(em, s2, Mirror.Types[ti])) { _fFast++; return s2; }
            if (ix.all.Length == 1 && !_mapped.Contains(ix.all[0]) && Ecs.Exists(em, ix.all[0])) { _fType++; return ix.all[0]; }
            _fMiss++;
            return new Entity();
        }

        private bool Usable(EntityManager em, Entity e, int obj, float px, float pz) =>
            !_mapped.Contains(e) && Ecs.Exists(em, e) && IsMirrorEntity(em, e) && SameObj(em, e, obj) && SamePos(em, e, px, pz);

        private static bool IsMirrorEntity(EntityManager em, Entity e)
        {
            foreach (var m in Mirror.UnitMarkerTi) if (Ecs.Has(em, e, m)) return false;
            // never a construction preview (it stands exactly where the new building goes)
            // nor a spell circle (a player's own aiming: mapped to the host's circle it was switched off with it, the spell hung
            // invisible, playtest 2026-11-30 #6) nor a copy shown by the mod
            return !Mirror.Has(em, e, "Unity.Entities.Prefab") && !Mirror.Has(em, e, "Unity.Entities.Disabled") && !Mirror.Has(em, e, "Components.RawComponents.CurrentBuildingForConstruction")
                   && !Mirror.Has(em, e, "Components.SpellTarget") && !AimView.Display.Contains(e);
        }

        private static bool SameObj(EntityManager em, Entity e, int obj) =>
            obj < 0 ? !Ecs.Has<ObjectId>(em, e) : Ecs.TryGet<ObjectId>(em, e, out var o) && o.value == obj;

        private static bool SamePos(EntityManager em, Entity e, float px, float pz)
        {
            if (!Ecs.TryGet<LocalTransform>(em, e, out var t)) return true;
            float dx = t.Position.x - px, dz = t.Position.z - pz;
            return dx * dx + dz * dz < 0.25f;
        }

        private Entity SpawnPrefab(EntityManager em, int obj, float px, float py, float pz, float qx, float qy, float qz, float qw)
        {
            if (_prefabs == null)
            {
                _prefabs = new Dictionary<int, Entity>();
                // Prefab named in the query: prefabs are included (no IncludePrefab option needed)
                _prefabQ ??= new Ecs.Query(Ecs.RO<ObjectId>(), Ecs.RO(Mirror.T("Unity.Entities.Prefab")));
                foreach (var p in _prefabQ.Entities(em))
                {
                    int id = Ecs.Get<ObjectId>(em, p).value;
                    if (!_prefabs.ContainsKey(id)) _prefabs[id] = p;
                }
                Plugin.Write($"mirror: {_prefabs.Count} building/object prefabs");
            }
            if (!_prefabs.TryGetValue(obj, out var prefab)) return new Entity();
            var e = Ecs.Instantiate(em, prefab);
            // LocalTransform: read, change, write (a new LocalTransform has Scale 0: invisible)
            if (Ecs.TryGet<LocalTransform>(em, e, out var t))
            {
                t.Position = Mirror.F3(px, py, pz);
                var q = new quaternion();
                q.value = Mirror.F4(qx, qy, qz, qw);
                t.Rotation = q;
                Ecs.Set(em, e, t);
            }
            _spawned++;
            _spawnedHere.Add(e);
            FarmLinks.Prepare(em, e);
            // a building with places for soldiers (towers, the town hall from level 2) needs the game's list of places:
            // without it the game's hover code failed and the building could not be clicked (playtest 2026-11-30 #6)
            if (Mirror.Has(em, e, "Components.TowerPlace") && !Mirror.Has(em, e, "Components.TowerPlaceReference"))
                Utility.TowerPlacesUtility.InitializePlaceReference(em, e, Mirror.Has(em, e, "Components.SectionBuilding"));
            Plugin.Write($"mirror spawned ObjectId {obj} at {px:F1},{pz:F1}");
            return e;
        }
    }
}
