// Ecs.cs (0.4.0 port, owner: port chat). Raw ECS access and the per-frame driver for the IL2CPP build (Unity 6000.7).
// Shared file: helpers do not edit it, they send wishes to the port chat.
//
// Why: under IL2CPP the generic EntityManager calls (GetComponentData<T> ...) only work for instantiations that exist in
// the game's native code, and an injected SystemBase crashes the process (PORT-LOG runs 20/22). So:
//   - component access goes through the native *Raw* methods by TypeIndex (spike run 18: same values as the wrapper);
//   - per-frame logic runs in Harmony prefix/postfix on existing game systems and groups (Driver below).
// Rules for every file:
//   - Use Ecs.Get/Set/Has/Add/Remove/Query/Buf*, never em.GetComponentData<T>/SetComponentData<T>/HasComponent<T>.
//   - Only call them from a Driver handler (system context). From MonoBehaviour.Update they throw (exclusive transaction).
//   - LocalTransform: read, change, write (Ecs.Get, change Position, Ecs.Set). new LocalTransform{Position=p} has Scale 0.
//   - Interop structs: new T() instead of default(T).
//   - No own SystemBase, no ClassInjector on ECS types.
//   - 0.4.6 guard: every access here first asks the game whether the entity has the component and throws
//     EcsMissingException if not (see "guard" below). Ask Has/TryGet first where a missing component is normal.
using System;
using System.Collections.Generic;
using System.Reflection;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Unity.Core;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>Own mirror of a game component the interop cannot use as a blittable struct (it holds a generic
    /// BlobAssetReference&lt;T&gt;). Same layout as the game; Ecs.Ti&lt;T&gt;() looks up the game type by this name and checks the size.</summary>
    [AttributeUsage(AttributeTargets.Struct)]
    public sealed class EcsNameAttribute : Attribute { public readonly string Name; public EcsNameAttribute(string name) { Name = name; } }

    /// <summary>0.4.6 crash fix: thrown by Ecs INSTEAD of a native raw call that would read or write outside the entity's
    /// chunk (the entity is gone, or it does not have the component). A normal managed exception: callers can catch it.</summary>
    public sealed class EcsMissingException : InvalidOperationException
    {
        public readonly Entity Entity; public readonly bool Alive; public readonly string What;
        public EcsMissingException(Entity e, bool alive, string what)
            : base(alive ? $"entity {e.Index}:{e.Version} has no {what}" : $"entity {e.Index}:{e.Version} does not exist ({what})")
        { Entity = e; Alive = alive; What = what; }
    }

    public static unsafe class Ecs
    {
        // ------------------------------------------------------------------ native entry points
        static IntPtr MI(Type t, string field)
        {
            var f = t.GetField(field, BindingFlags.NonPublic | BindingFlags.Static);
            if (f == null) throw new MissingFieldException(t.FullName, field);
            var mi = (IntPtr)f.GetValue(null);
            if (mi == IntPtr.Zero || *(IntPtr*)mi == IntPtr.Zero) throw new Exception("no native code for " + t.Name + "." + field);
            return mi;
        }

        struct RawArray { public IntPtr Buffer; public int Length; public int Allocator; } // NativeArray<T> in a player build (16 bytes)

        static IntPtr _roMI, _rwMI, _setMI, _hasMI, _addMI, _removeMI, _bufRoMI, _bufRwMI, _bufLenMI, _existsMI, _destroyMI,
                      _instMI, _createMI, _queryMI, _toArrMI, _countMI, _completeMI, _setEnabledMI, _setCompEnabledMI, _timeMI, _typesMI;
        static delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, void*> _ro, _rw, _bufRo, _bufRw;
        static delegate* unmanaged<EntityManager*, Entity, TypeIndex, void*, int, IntPtr, void> _set;
        static delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, byte> _has;
        static delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, void> _add, _remove;
        static delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, int> _bufLen;
        static delegate* unmanaged<EntityManager*, Entity, IntPtr, byte> _exists;
        static delegate* unmanaged<EntityManager*, Entity, IntPtr, void> _destroy;
        static delegate* unmanaged<EntityManager*, Entity, IntPtr, Entity> _inst;
        static delegate* unmanaged<EntityManager*, IntPtr, IntPtr, Entity> _create;
        static delegate* unmanaged<EntityQuery*, EntityManager*, IntPtr, IntPtr, EntityQuery*> _query;   // hidden return buffer first
        static delegate* unmanaged<RawArray*, EntityQuery*, int, IntPtr, RawArray*> _toArr;            // AllocatorHandle passed as int
        static delegate* unmanaged<EntityQuery*, IntPtr, int> _count;
        static delegate* unmanaged<EntityManager*, IntPtr, void> _complete;
        static delegate* unmanaged<EntityManager*, Entity, byte, IntPtr, void> _setEnabled;
        static delegate* unmanaged<EntityManager*, Entity, ComponentType, byte, IntPtr, void> _setCompEnabled;
        static delegate* unmanaged<IntPtr, IntPtr, TimeData*> _time;
        static delegate* unmanaged<RawArray*, EntityManager*, Entity, int, IntPtr, RawArray*> _types;  // hidden return buffer first
        // BufferHeader.EnsureCapacity(header, count, typeSize, alignment, TrashMode, useMemoryInitPattern, memoryInitPattern)
        static IntPtr _ensureCapMI;
        static delegate* unmanaged<BufferHeaderRaw*, int, int, int, int, byte, byte, IntPtr, void> _ensureCap;
        /// <summary>Unity.Entities.BufferHeader (16 bytes): Pointer @0 (null = elements stored inline right after the header), Length @8, Capacity @12.</summary>
        struct BufferHeaderRaw { public byte* Pointer; public int Length; public int Capacity; }
        const int TrashRetainOldData = 1; // BufferHeader.TrashMode.RetainOldData

        const int AllocatorTemp = 2; // AllocatorHandle { Index = Allocator.Temp, Version = 0 }; freed by Unity at frame end

        public static bool Ready { get; private set; }

        /// <summary>Resolve all native entry points. Call once from Plugin.Load. Throws if one is missing.</summary>
        public static void Init()
        {
            var em = typeof(EntityManager);
            _roMI = MI(em, "NativeMethodInfoPtr_GetComponentDataRawRO_Internal_ptr_Void_Entity_TypeIndex_0");
            _rwMI = MI(em, "NativeMethodInfoPtr_GetComponentDataRawRW_Internal_ptr_Void_Entity_TypeIndex_0");
            _setMI = MI(em, "NativeMethodInfoPtr_SetComponentDataRaw_Internal_Void_Entity_TypeIndex_ptr_Void_Int32_0");
            _hasMI = MI(em, "NativeMethodInfoPtr_HasComponentRaw_Internal_Boolean_Entity_TypeIndex_0");
            _addMI = MI(em, "NativeMethodInfoPtr_AddComponentRaw_Internal_Void_Entity_TypeIndex_0");
            _removeMI = MI(em, "NativeMethodInfoPtr_RemoveComponentRaw_Internal_Void_Entity_TypeIndex_0");
            _bufRoMI = MI(em, "NativeMethodInfoPtr_GetBufferRawRO_Internal_ptr_Void_Entity_TypeIndex_0");
            _bufRwMI = MI(em, "NativeMethodInfoPtr_GetBufferRawRW_Internal_ptr_Void_Entity_TypeIndex_0");
            _bufLenMI = MI(em, "NativeMethodInfoPtr_GetBufferLength_Internal_Int32_Entity_TypeIndex_0");
            _existsMI = MI(em, "NativeMethodInfoPtr_Exists_Public_Boolean_Entity_0");
            _destroyMI = MI(em, "NativeMethodInfoPtr_DestroyEntity_Public_Void_Entity_0");
            _instMI = MI(em, "NativeMethodInfoPtr_Instantiate_Public_Entity_Entity_0");
            _createMI = MI(em, "NativeMethodInfoPtr_CreateEntity_Public_Entity_Il2CppStructArray_1_ComponentType_0");
            _queryMI = MI(em, "NativeMethodInfoPtr_CreateEntityQuery_Public_EntityQuery_Il2CppStructArray_1_ComponentType_0");
            _completeMI = MI(em, "NativeMethodInfoPtr_CompleteAllTrackedJobs_Public_Void_0");
            _setEnabledMI = MI(em, "NativeMethodInfoPtr_SetEnabled_Public_Void_Entity_Boolean_0");
            _setCompEnabledMI = MI(em, "NativeMethodInfoPtr_SetComponentEnabled_Public_Void_Entity_ComponentType_Boolean_0");
            _toArrMI = MI(typeof(EntityQuery), "NativeMethodInfoPtr_ToEntityArray_Public_NativeArray_1_Entity_AllocatorHandle_0");
            _countMI = MI(typeof(EntityQuery), "NativeMethodInfoPtr_CalculateEntityCount_Public_Int32_0");
            _timeMI = MI(typeof(World), "NativeMethodInfoPtr_get_Time_Public_get_byref_TimeData_0");

            _ro = (delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, void*>)*(IntPtr*)_roMI;
            _rw = (delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, void*>)*(IntPtr*)_rwMI;
            _set = (delegate* unmanaged<EntityManager*, Entity, TypeIndex, void*, int, IntPtr, void>)*(IntPtr*)_setMI;
            _has = (delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, byte>)*(IntPtr*)_hasMI;
            _add = (delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, void>)*(IntPtr*)_addMI;
            _remove = (delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, void>)*(IntPtr*)_removeMI;
            _bufRo = (delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, void*>)*(IntPtr*)_bufRoMI;
            _bufRw = (delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, void*>)*(IntPtr*)_bufRwMI;
            _bufLen = (delegate* unmanaged<EntityManager*, Entity, TypeIndex, IntPtr, int>)*(IntPtr*)_bufLenMI;
            _exists = (delegate* unmanaged<EntityManager*, Entity, IntPtr, byte>)*(IntPtr*)_existsMI;
            _destroy = (delegate* unmanaged<EntityManager*, Entity, IntPtr, void>)*(IntPtr*)_destroyMI;
            _inst = (delegate* unmanaged<EntityManager*, Entity, IntPtr, Entity>)*(IntPtr*)_instMI;
            _create = (delegate* unmanaged<EntityManager*, IntPtr, IntPtr, Entity>)*(IntPtr*)_createMI;
            _query = (delegate* unmanaged<EntityQuery*, EntityManager*, IntPtr, IntPtr, EntityQuery*>)*(IntPtr*)_queryMI;
            _complete = (delegate* unmanaged<EntityManager*, IntPtr, void>)*(IntPtr*)_completeMI;
            _setEnabled = (delegate* unmanaged<EntityManager*, Entity, byte, IntPtr, void>)*(IntPtr*)_setEnabledMI;
            _setCompEnabled = (delegate* unmanaged<EntityManager*, Entity, ComponentType, byte, IntPtr, void>)*(IntPtr*)_setCompEnabledMI;
            _toArr = (delegate* unmanaged<RawArray*, EntityQuery*, int, IntPtr, RawArray*>)*(IntPtr*)_toArrMI;
            _count = (delegate* unmanaged<EntityQuery*, IntPtr, int>)*(IntPtr*)_countMI;
            _time = (delegate* unmanaged<IntPtr, IntPtr, TimeData*>)*(IntPtr*)_timeMI;
            try { _typesMI = MI(em, "NativeMethodInfoPtr_GetComponentTypes_Public_NativeArray_1_ComponentType_Entity_AllocatorHandle_0");
                  _types = (delegate* unmanaged<RawArray*, EntityManager*, Entity, int, IntPtr, RawArray*>)*(IntPtr*)_typesMI; }
            catch (Exception ex) { _types = null; Plugin.Write("Ecs: GetComponentTypes not available, Types() scans: " + ex.Message); }
            try { _ensureCapMI = MI(typeof(BufferHeader), "NativeMethodInfoPtr_EnsureCapacity_Public_Static_Void_ptr_BufferHeader_Int32_Int32_Int32_TrashMode_Boolean_Byte_0");
                  _ensureCap = (delegate* unmanaged<BufferHeaderRaw*, int, int, int, int, byte, byte, IntPtr, void>)*(IntPtr*)_ensureCapMI; }
            catch (Exception ex) { _ensureCap = null; Plugin.Write("Ecs: BufferHeader.EnsureCapacity not available, buffers can only shrink: " + ex.Message); }
            Ready = true;
        }

        // ------------------------------------------------------------------ component types
        public static readonly Dictionary<string, TypeIndex> ByName = new();
        public static readonly Dictionary<int, string> NameOf = new();
        public static readonly Dictionary<int, TypeManager.TypeInfo> Info = new();
        public static bool TypesLoaded => ByName.Count > 0;

        /// <summary>Fill the type table from TypeManager. Call once the game's world exists (first Driver tick does it).</summary>
        public static void LoadTypes()
        {
            ByName.Clear(); NameOf.Clear(); Info.Clear();
            var all = TypeManager.GetAllTypes();
            for (int i = 0; i < all.Length; i++)
            {
                var info = all[i];
                string name;
                try { var t = TypeManager.GetType(info.TypeIndex); name = t == null ? null : t.FullName; } catch { name = null; }
                if (name == null) continue;
                ByName[name] = info.TypeIndex;
                NameOf[info.TypeIndex.Value] = name;
                Info[info.TypeIndex.Value] = info;
            }
        }

        public static string Name(TypeIndex ti) => NameOf.TryGetValue(ti.Value, out var n) ? n : "?" + ti.Value;

        /// <summary>TypeIndex by IL2CPP full name ("Unity.Transforms.LocalTransform", nested types with '+').</summary>
        public static TypeIndex Ti(string name) { EnsureTypes(); return ByName.TryGetValue(name, out var ti) ? ti : throw new KeyNotFoundException("ECS type " + name); }
        public static bool TryTi(string name, out TypeIndex ti) { EnsureTypes(); return ByName.TryGetValue(name, out ti); }

        /// <summary>0.4.0: a system can build its query before Plugin.Hook loaded the table (pair1: IndicatorSync and
        /// UiIndicatorSync threw "ECS type ..." once in the first GameWorld frame). Load on first use instead.</summary>
        private static void EnsureTypes()
        {
            if (TypesLoaded) return;
            LoadTypes();
            Plugin.Write($"ECS types: {ByName.Count} (loaded on first use)");
        }

        static class TiCache<T> where T : unmanaged { public static int Value; public static string Name; }

        /// <summary>TypeIndex of an interop component struct. Checks that the interop size matches the game's size.</summary>
        public static TypeIndex Ti<T>() where T : unmanaged
        {
            int v = TiCache<T>.Value;
            if (v != 0) { var r = new TypeIndex(); r.Value = v; return r; }
            string name = TiCache<T>.Name ??= (typeof(T).GetCustomAttribute<EcsNameAttribute>()?.Name ?? Il2CppType.Of<T>().FullName);
            var ti = Ti(name);
            var info = Info[ti.Value];
            bool zero = info.IsZeroSized;
            if (!zero && info.ElementSize != sizeof(T) && info.SizeInChunk != sizeof(T))
                throw new Exception($"ECS size mismatch {name}: game {info.ElementSize}/{info.SizeInChunk}, interop {sizeof(T)}");
            TiCache<T>.Value = ti.Value;
            return ti;
        }

        static readonly Dictionary<Type, int> _tiOf = new();
        /// <summary>TypeIndex of any interop component type, also non-blittable ones (CS8377: BlobAssetReference inside)
        /// and System.Type values. No size check: use only for Has/Add/Remove/RO/RW or with Size/GetBoxed.</summary>
        public static TypeIndex TiOf(Type t)
        {
            if (_tiOf.TryGetValue(t, out int v)) { var r = new TypeIndex(); r.Value = v; return r; }
            var ti = Ti(t.GetCustomAttribute<EcsNameAttribute>()?.Name ?? Il2CppType.From(t).FullName);
            _tiOf[t] = ti.Value;
            return ti;
        }
        public static TypeIndex TiOf<T>() => TiOf(typeof(T));

        public static ComponentType RO(TypeIndex ti) { var c = new ComponentType(); c.TypeIndex = ti; c.AccessModeType = ComponentType.AccessMode.ReadOnly; return c; }
        public static ComponentType RW(TypeIndex ti) { var c = new ComponentType(); c.TypeIndex = ti; c.AccessModeType = ComponentType.AccessMode.ReadWrite; return c; }
        public static ComponentType Excl(TypeIndex ti) { var c = new ComponentType(); c.TypeIndex = ti; c.AccessModeType = ComponentType.AccessMode.Exclude; return c; }
        public static ComponentType RO<T>() where T : unmanaged => RO(Ti<T>());
        public static ComponentType RW<T>() where T : unmanaged => RW(Ti<T>());
        public static ComponentType Excl<T>() where T : unmanaged => Excl(Ti<T>());

        // ------------------------------------------------------------------ guard (0.4.6 crash fix)
        // The game's native Raw calls check NOTHING in a player build (disassembly of GameAssembly, game 1.0.223):
        // ChunkDataUtility.GetComponentDataWithTypeRO/RW searches the entity's archetype for the type; not found gives
        // index -1, and the result is chunk + 0x40 + Offsets[-1] + SizeOfs[-1] * row = a pointer up to 2 GB away from the
        // chunk. SetComponentDataRaw copies to that pointer, the buffer calls read a header there. A read usually faults:
        // .NET 6 turns an access violation in managed code into a fail-fast, no catch block sees it (owner's guest crash
        // 2026-12-20 23:31, coreclr ProcessCLRException -> EEPolicy::HandleFatalError; the read was LocalTransform of a
        // puppet without one in GuestPuppetSystem.ReadFields). A write that does not fault damages other ECS memory and
        // the game dies later somewhere else. Under Mono (0.3.x) Unity's checked calls threw instead; the catch blocks
        // written for that ("puppet write skipped") stopped working with the 0.4.0 port.
        // So: ask HasComponentRaw first (it checks Exists itself) and throw a managed exception instead of the call.
        // Structural calls on an entity that is gone: Add and Instantiate throw, Remove/Destroy/SetEnabled do nothing.
        /// <summary>Test switch (mutation check, test API "ecsguard off", DINAO_COOP_OFF=ecsguard): off = the unchecked
        /// calls of 0.4.0-0.4.5.</summary>
        public static bool GuardOn = Features.On("ecsguard");
        /// <summary>Accesses refused (thrown) and structural calls skipped since the process started.</summary>
        public static long Refused, SkippedDead;
        public static string LastRefused = "";
        static readonly Dictionary<string, int> _guardSeen = new();

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static void Need(EntityManager* em, Entity e, TypeIndex ti)
        {
            if (_has(em, e, ti, _hasMI) == 0 && GuardOn) Missing(em, e, ti);
        }

        static bool Live(EntityManager* em, Entity e) => e.m_RawData != 0 && _exists(em, e, _existsMI) != 0;

        /// <summary>Log the 1st to 3rd case per kind with the mod's call stack, then the 4th, 8th, 16th ...</summary>
        static void GuardLog(string kind, string text)
        {
            _guardSeen.TryGetValue(kind, out int n);
            _guardSeen[kind] = ++n;
            LastRefused = text;
            if (n > 3 && (n & (n - 1)) != 0) return;
            string at = "";
            if (n <= 3)
                try
                {
                    var st = new System.Diagnostics.StackTrace(2, false);
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0, shown = 0; i < st.FrameCount && shown < 6; i++)
                    {
                        var m = st.GetFrame(i)?.GetMethod();
                        if (m == null || m.DeclaringType == typeof(Ecs)) continue;
                        sb.Append(shown++ == 0 ? " at " : " < ").Append(m.DeclaringType?.Name).Append('.').Append(m.Name);
                    }
                    at = sb.ToString();
                }
                catch (Exception) { }
            Plugin.Write($"Ecs guard: {text} (case {n} of this kind){at}");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void Missing(EntityManager* em, Entity e, TypeIndex ti)
        {
            bool alive = Live(em, e);
            var ex = new EcsMissingException(e, alive, Name(ti));
            Refused++;
            GuardLog((alive ? "no " : "gone ") + Name(ti), "refused, " + ex.Message);
            throw ex;
        }

        /// <summary>For Add/Instantiate: the entity must exist.</summary>
        static void NeedLive(EntityManager* em, Entity e, string op, int ti = 0)
        {
            if (!GuardOn || Live(em, e)) return;
            if (ti != 0) { var t = new TypeIndex(); t.Value = ti; op += " " + Name(t); }
            var ex = new EcsMissingException(e, false, op);
            Refused++;
            GuardLog("gone " + op, "refused, " + ex.Message);
            throw ex;
        }

        /// <summary>For Remove/Destroy/SetEnabled: false = the entity is gone, there is nothing to do.</summary>
        static bool LiveOrSkip(EntityManager* em, Entity e, string op)
        {
            if (!GuardOn || Live(em, e)) return true;
            SkippedDead++;
            GuardLog("skip " + op, $"{op} skipped, entity {e.Index}:{e.Version} does not exist");
            return false;
        }

        // ------------------------------------------------------------------ entities and components
        public static bool Exists(EntityManager em, Entity e) => e.m_RawData != 0 && _exists(&em, e, _existsMI) != 0;
        public static void Destroy(EntityManager em, Entity e) { if (LiveOrSkip(&em, e, "Destroy")) _destroy(&em, e, _destroyMI); }
        public static void Destroy(EntityManager em, Query q) { foreach (var e in q.Entities(em)) Destroy(em, e); }
        public static void Destroy(EntityManager em, QueryAny q) { foreach (var e in q.Entities(em)) Destroy(em, e); }
        public static Entity Instantiate(EntityManager em, Entity prefab) { NeedLive(&em, prefab, "Instantiate"); return _inst(&em, prefab, _instMI); }
        public static void CompleteAllJobs(EntityManager em) => _complete(&em, _completeMI);
        /// <summary>Adds or removes the Disabled tag (same as em.SetEnabled).</summary>
        public static void SetEnabled(EntityManager em, Entity e, bool on) { if (LiveOrSkip(&em, e, "SetEnabled")) _setEnabled(&em, e, on ? (byte)1 : (byte)0, _setEnabledMI); }
        public static void SetComponentEnabled(EntityManager em, Entity e, TypeIndex ti, bool on) { Need(&em, e, ti); _setCompEnabled(&em, e, RW(ti), on ? (byte)1 : (byte)0, _setCompEnabledMI); }

        public static Entity Create(EntityManager em, params ComponentType[] types)
        {
            var arr = new Il2CppStructArray<ComponentType>(types.Length);
            for (int i = 0; i < types.Length; i++) arr[i] = types[i];
            return _create(&em, arr.Pointer, _createMI);
        }

        /// <summary>All component types of an entity (native GetComponentTypes; not checked in game yet).</summary>
        public static TypeIndex[] Types(EntityManager em, Entity e)
        {
            if (_types == null) throw new NotSupportedException("GetComponentTypes not available");
            RawArray a; _types(&a, &em, e, AllocatorTemp, _typesMI);
            var r = new TypeIndex[a.Length];
            var p = (ComponentType*)a.Buffer;
            for (int i = 0; i < a.Length; i++) r[i] = p[i].TypeIndex;
            return r;
        }

        /// <summary>False also for an entity that does not exist (the native call checks Exists first).</summary>
        public static bool Has(EntityManager em, Entity e, TypeIndex ti) => _has(&em, e, ti, _hasMI) != 0;
        public static void Add(EntityManager em, Entity e, TypeIndex ti) { NeedLive(&em, e, "Add", ti.Value); _add(&em, e, ti, _addMI); }
        public static void Remove(EntityManager em, Entity e, TypeIndex ti) { if (LiveOrSkip(&em, e, "Remove")) _remove(&em, e, ti, _removeMI); }
        /// <summary>Pointer to the component data in its chunk (read only). Valid until the next structural change.
        /// Throws EcsMissingException when the entity does not have the component.</summary>
        public static void* PtrRO(EntityManager em, Entity e, TypeIndex ti) { Need(&em, e, ti); return _ro(&em, e, ti, _roMI); }
        /// <summary>Pointer for writing in place (bumps the change version). Valid until the next structural change.
        /// Throws EcsMissingException when the entity does not have the component.</summary>
        public static void* PtrRW(EntityManager em, Entity e, TypeIndex ti) { Need(&em, e, ti); return _rw(&em, e, ti, _rwMI); }
        public static void SetRaw(EntityManager em, Entity e, TypeIndex ti, void* data, int size) { Need(&em, e, ti); _set(&em, e, ti, data, size, _setMI); }

        /// <summary>Hot loops only: the UNCHECKED calls. Allowed only right after Has(em, e, ti) returned true for this
        /// entity and type, with no structural change (Add/Remove/Destroy/Instantiate/SetEnabled) in between.</summary>
        internal static void* PtrROKnown(EntityManager em, Entity e, TypeIndex ti) => _ro(&em, e, ti, _roMI);
        /// <summary>See PtrROKnown.</summary>
        internal static void SetKnown<T>(EntityManager em, Entity e, TypeIndex ti, T v) where T : unmanaged => _set(&em, e, ti, &v, sizeof(T), _setMI);

        public static bool Has<T>(EntityManager em, Entity e) where T : unmanaged => Has(em, e, Ti<T>());
        public static T Get<T>(EntityManager em, Entity e) where T : unmanaged { var ti = Ti<T>(); Need(&em, e, ti); return *(T*)_ro(&em, e, ti, _roMI); }
        public static T* Ptr<T>(EntityManager em, Entity e) where T : unmanaged { var ti = Ti<T>(); Need(&em, e, ti); return (T*)_rw(&em, e, ti, _rwMI); }
        public static void Set<T>(EntityManager em, Entity e, T v) where T : unmanaged { var ti = Ti<T>(); Need(&em, e, ti); _set(&em, e, ti, &v, sizeof(T), _setMI); }
        public static void Add<T>(EntityManager em, Entity e) where T : unmanaged => Add(em, e, Ti<T>());
        /// <summary>Add with a value (AddComponentData). Never add a state component without its data (0.3 lesson: zeroed data can crash).</summary>
        public static void Add<T>(EntityManager em, Entity e, T v) where T : unmanaged
        {
            var ti = Ti<T>();
            if (!Has(em, e, ti)) Add(em, e, ti); // throws for an entity that is gone
            if (!Info[ti.Value].IsZeroSized) { Need(&em, e, ti); _set(&em, e, ti, &v, sizeof(T), _setMI); }
        }
        public static void Remove<T>(EntityManager em, Entity e) where T : unmanaged => Remove(em, e, Ti<T>());
        public static bool TryGet<T>(EntityManager em, Entity e, out T v) where T : unmanaged
        {
            var ti = Ti<T>();
            if (_has(&em, e, ti, _hasMI) != 0) { v = *(T*)_ro(&em, e, ti, _roMI); return true; }
            v = new T(); return false;
        }

        // ------------------------------------------------------------------ dynamic buffers (elements, plus BufResize/BufAdd/BufRemoveAt via the header)
        // 0.4.6 guard: the native buffer calls read the buffer header through the same unchecked lookup
        public static int BufLen(EntityManager em, Entity e, TypeIndex ti) { Need(&em, e, ti); return _bufLen(&em, e, ti, _bufLenMI); }
        public static void* BufRO(EntityManager em, Entity e, TypeIndex ti) { Need(&em, e, ti); return _bufRo(&em, e, ti, _bufRoMI); }
        public static void* BufRW(EntityManager em, Entity e, TypeIndex ti) { Need(&em, e, ti); return _bufRw(&em, e, ti, _bufRwMI); }
        public static int BufLen<T>(EntityManager em, Entity e) where T : unmanaged => BufLen(em, e, Ti<T>());
        /// <summary>Copy of all buffer elements.</summary>
        public static T[] Buf<T>(EntityManager em, Entity e) where T : unmanaged
        {
            var ti = Ti<T>();
            Need(&em, e, ti);
            int n = _bufLen(&em, e, ti, _bufLenMI);
            var r = new T[n];
            if (n > 0) { var p = (T*)_bufRo(&em, e, ti, _bufRoMI); for (int i = 0; i < n; i++) r[i] = p[i]; }
            return r;
        }
        /// <summary>Element pointer for in-place writes; index range 0..BufLen-1.</summary>
        public static T* BufPtr<T>(EntityManager em, Entity e) where T : unmanaged => (T*)BufRW(em, e, Ti<T>());

        /// <summary>The buffer's header in its chunk. GetComponentDataRawRW on a buffer type returns the header (derived from the
        /// Entities source, not checked in game), so every call cross-checks it against GetBufferLength and GetBufferRawRW and
        /// throws on a mismatch instead of writing somewhere wrong. Valid until the next structural change.</summary>
        static BufferHeaderRaw* BufHeader(EntityManager em, Entity e, TypeIndex ti)
        {
            Need(&em, e, ti);
            int len = _bufLen(&em, e, ti, _bufLenMI);
            var elems = (byte*)_bufRw(&em, e, ti, _bufRwMI);     // also bumps the change version
            var h = (BufferHeaderRaw*)_rw(&em, e, ti, _rwMI);
            byte* expect = h->Pointer != null ? h->Pointer : (byte*)(h + 1);
            if (h->Length != len || expect != elems || h->Capacity < len)
                throw new Exception($"Ecs: buffer header check failed for {Name(ti)} (len {h->Length}/{len}, cap {h->Capacity})");
            return h;
        }

        /// <summary>Sets the element count. Growing keeps the old elements and zero-fills the new ones (needs
        /// BufferHeader.EnsureCapacity); shrinking only lowers Length. Not checked in game yet.</summary>
        public static void BufResize(EntityManager em, Entity e, TypeIndex ti, int newLen)
        {
            if (newLen < 0) throw new ArgumentOutOfRangeException(nameof(newLen));
            var info = Info[ti.Value];
            int size = info.ElementSize;
            var h = BufHeader(em, e, ti);
            int old = h->Length;
            if (newLen > h->Capacity)
            {
                if (_ensureCap == null) throw new NotSupportedException("Ecs: cannot grow buffers (EnsureCapacity missing)");
                _ensureCap(h, newLen, size, Math.Max(info.AlignmentInBytes, 1), TrashRetainOldData, 0, 0, _ensureCapMI);
            }
            h->Length = newLen;
            if (newLen > old)
            {
                byte* p = (h->Pointer != null ? h->Pointer : (byte*)(h + 1)) + (long)old * size;
                for (long i = 0, n = (long)(newLen - old) * size; i < n; i++) p[i] = 0;
            }
        }

        /// <summary>Appends one element (DynamicBuffer.Add).</summary>
        public static void BufAdd<T>(EntityManager em, Entity e, T v) where T : unmanaged
        {
            var ti = Ti<T>();
            int n = BufLen(em, e, ti);
            BufResize(em, e, ti, n + 1);
            ((T*)BufRW(em, e, ti))[n] = v;
        }

        /// <summary>Removes the element at index and shifts the rest down (DynamicBuffer.RemoveAt).</summary>
        public static void BufRemoveAt<T>(EntityManager em, Entity e, int index) where T : unmanaged
        {
            var ti = Ti<T>();
            int n = BufLen(em, e, ti);
            if ((uint)index >= (uint)n) throw new ArgumentOutOfRangeException(nameof(index));
            var p = (T*)BufRW(em, e, ti);
            for (int i = index; i < n - 1; i++) p[i] = p[i + 1];
            BufResize(em, e, ti, n - 1);
        }

        /// <summary>Adds the buffer component if missing (EntityManager.AddBuffer without the returned handle).</summary>
        public static void EnsureBuf<T>(EntityManager em, Entity e) where T : unmanaged
        {
            var ti = Ti<T>();
            if (!Has(em, e, ti)) Add(em, e, ti);
        }

        // ------------------------------------------------------------------ queries
        /// <summary>Query that is created on first use per world and reused (like the old cached EntityQuery fields).</summary>
        public sealed class Query
        {
            readonly ComponentType[] _types;
            EntityQuery _q;
            IntPtr _access; // EntityManager.m_EntityDataAccess the query belongs to; a new world gets a new query

            public Query(params ComponentType[] types) { _types = types; }

            EntityQuery* Q(ref EntityManager em, EntityQuery* slot)
            {
                if (_access != em.m_EntityDataAccess || _access == IntPtr.Zero)
                {
                    var arr = new Il2CppStructArray<ComponentType>(_types.Length);
                    for (int i = 0; i < _types.Length; i++) arr[i] = _types[i];
                    EntityQuery q = new EntityQuery();
                    fixed (EntityManager* pem = &em) _query(&q, pem, arr.Pointer, _queryMI);
                    _q = q;
                    _access = em.m_EntityDataAccess;
                }
                *slot = _q;
                return slot;
            }

            public int Count(EntityManager em) { EntityQuery q; return _count(Q(ref em, &q), _countMI); }
            public bool Any(EntityManager em) => Count(em) > 0;

            /// <summary>Managed copy of the matching entities (Temp allocation inside, nothing to dispose).</summary>
            public Entity[] Entities(EntityManager em)
            {
                EntityQuery q; RawArray a;
                _toArr(&a, Q(ref em, &q), AllocatorTemp, _toArrMI);
                var r = new Entity[a.Length];
                var p = (Entity*)a.Buffer;
                for (int i = 0; i < a.Length; i++) r[i] = p[i];
                return r;
            }

            /// <summary>The single matching entity, or Entity.Null (new Entity()) when there is none or more than one.</summary>
            public Entity Single(EntityManager em)
            {
                var es = Entities(em);
                return es.Length == 1 ? es[0] : new Entity();
            }
        }

        /// <summary>"Any of these types" query (old EntityQueryDesc.Any): one Query per type, entities merged without
        /// duplicates in first-seen order. Optional extra types (e.g. Excl) are added to every part.</summary>
        public sealed class QueryAny
        {
            readonly Query[] _parts;
            public readonly TypeIndex[] Types;
            public QueryAny(IList<TypeIndex> any, params ComponentType[] extra)
            {
                Types = new TypeIndex[any.Count];
                _parts = new Query[any.Count];
                for (int i = 0; i < any.Count; i++)
                {
                    Types[i] = any[i];
                    var ts = new ComponentType[extra.Length + 1];
                    ts[0] = RO(any[i]);
                    Array.Copy(extra, 0, ts, 1, extra.Length);
                    _parts[i] = new Query(ts);
                }
            }
            public bool Any(EntityManager em) { foreach (var p in _parts) if (p.Count(em) > 0) return true; return false; }
            public int Count(EntityManager em) => Entities(em).Length;
            public Entity[] Entities(EntityManager em)
            {
                List<Entity> r = null; HashSet<ulong> seen = null;
                foreach (var p in _parts)
                {
                    if (p.Count(em) == 0) continue;
                    r ??= new List<Entity>(); seen ??= new HashSet<ulong>();
                    foreach (var e in p.Entities(em)) if (seen.Add(e.m_RawData)) r.Add(e);
                }
                return r == null ? Array.Empty<Entity>() : r.ToArray();
            }
        }

        // ------------------------------------------------------------------ raw bytes <-> boxed interop struct
        /// <summary>Component data size in bytes (0 for tags).</summary>
        public static int Size(TypeIndex ti) { var i = Info[ti.Value]; return i.IsZeroSized ? 0 : i.ElementSize; }

        static readonly Dictionary<string, Type> _mtypes = new();
        /// <summary>Interop System.Type for an IL2CPP full name ("Systems.X" lives in "Il2CppSystems.X"). Null if none.</summary>
        public static Type ManagedType(string il2cppName)
        {
            if (il2cppName == null) return null;
            if (_mtypes.TryGetValue(il2cppName, out var t)) return t;
            foreach (var n in new[] { il2cppName, "Il2Cpp" + il2cppName })
            {
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try { t = a.GetType(n, false); } catch { t = null; }
                    if (t != null) break;
                }
                if (t != null) break;
            }
            return _mtypes[il2cppName] = t;
        }

        /// <summary>True when the interop type is a plain CLR struct (blittable, fields at their FieldOffset).
        /// Non-blittable game structs become classes based on Il2CppSystem.ValueType and cannot be read this way.</summary>
        public static bool IsPlainStruct(Type t) => t != null && t.IsValueType;

        static int PrimSize(Type t)
        {
            if (t.IsEnum) t = Enum.GetUnderlyingType(t);
            if (t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte)) return 1;
            if (t == typeof(short) || t == typeof(ushort) || t == typeof(char)) return 2;
            if (t == typeof(int) || t == typeof(uint) || t == typeof(float)) return 4;
            if (t == typeof(long) || t == typeof(ulong) || t == typeof(double) || t == typeof(IntPtr) || t == typeof(UIntPtr)) return 8;
            return 0;
        }

        static object ReadPrim(Type t, byte* p)
        {
            var u = t.IsEnum ? Enum.GetUnderlyingType(t) : t;
            object v;
            if (u == typeof(bool)) v = *p != 0;
            else if (u == typeof(byte)) v = *p;
            else if (u == typeof(sbyte)) v = *(sbyte*)p;
            else if (u == typeof(short)) v = *(short*)p;
            else if (u == typeof(ushort)) v = *(ushort*)p;
            else if (u == typeof(char)) v = *(char*)p;
            else if (u == typeof(int)) v = *(int*)p;
            else if (u == typeof(uint)) v = *(uint*)p;
            else if (u == typeof(float)) v = *(float*)p;
            else if (u == typeof(long)) v = *(long*)p;
            else if (u == typeof(ulong)) v = *(ulong*)p;
            else if (u == typeof(double)) v = *(double*)p;
            else if (u == typeof(IntPtr)) v = *(IntPtr*)p;
            else v = *(UIntPtr*)p;
            return t.IsEnum ? Enum.ToObject(t, v) : v;
        }

        static void WritePrim(Type t, object v, byte* p)
        {
            var u = t.IsEnum ? Enum.GetUnderlyingType(t) : t;
            if (t.IsEnum) v = Convert.ChangeType(v, u);
            if (u == typeof(bool)) *p = (bool)v ? (byte)1 : (byte)0;
            else if (u == typeof(byte)) *p = (byte)v;
            else if (u == typeof(sbyte)) *(sbyte*)p = (sbyte)v;
            else if (u == typeof(short)) *(short*)p = (short)v;
            else if (u == typeof(ushort)) *(ushort*)p = (ushort)v;
            else if (u == typeof(char)) *(char*)p = (char)v;
            else if (u == typeof(int)) *(int*)p = (int)v;
            else if (u == typeof(uint)) *(uint*)p = (uint)v;
            else if (u == typeof(float)) *(float*)p = (float)v;
            else if (u == typeof(long)) *(long*)p = (long)v;
            else if (u == typeof(ulong)) *(ulong*)p = (ulong)v;
            else if (u == typeof(double)) *(double*)p = (double)v;
            else if (u == typeof(IntPtr)) *(IntPtr*)p = (IntPtr)v;
            else *(UIntPtr*)p = (UIntPtr)v;
        }

        static readonly Dictionary<Type, (FieldInfo f, int off)[]> _layout = new();
        static (FieldInfo f, int off)[] Layout(Type t)
        {
            if (_layout.TryGetValue(t, out var l)) return l;
            var fs = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            l = new (FieldInfo, int)[fs.Length];
            for (int i = 0; i < fs.Length; i++)
            {
                var fo = fs[i].GetCustomAttribute<System.Runtime.InteropServices.FieldOffsetAttribute>();
                if (fo == null) throw new Exception($"no FieldOffset on {t.FullName}.{fs[i].Name} (run fixlayout?)");
                l[i] = (fs[i], fo.Value);
            }
            return _layout[t] = l;
        }

        /// <summary>Boxed copy of the interop struct t read from raw memory (field by field, at the interop FieldOffsets).</summary>
        public static object Box(Type t, void* p)
        {
            if (PrimSize(t) > 0) return ReadPrim(t, (byte*)p);
            if (!IsPlainStruct(t)) throw new Exception("not a plain interop struct: " + t.FullName);
            object o = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t);
            foreach (var (f, off) in Layout(t))
            {
                if (f.FieldType.IsPointer) continue; // pointers stay zero
                f.SetValue(o, Box(f.FieldType, (byte*)p + off));
            }
            return o;
        }

        /// <summary>Write a boxed interop struct (from Box or Commands.ReadStruct) to raw memory.</summary>
        public static void Unbox(object v, void* p)
        {
            var t = v.GetType();
            if (PrimSize(t) > 0) { WritePrim(t, v, (byte*)p); return; }
            if (!IsPlainStruct(t)) throw new Exception("not a plain interop struct: " + t.FullName);
            foreach (var (f, off) in Layout(t))
            {
                if (f.FieldType.IsPointer) continue;
                var fv = f.GetValue(v);
                if (fv != null) Unbox(fv, (byte*)p + off);
            }
        }

        /// <summary>Component data as a boxed interop struct (null for tags).</summary>
        public static object GetBoxed(EntityManager em, Entity e, TypeIndex ti, Type t)
            => Size(ti) == 0 ? null : Box(t, PtrRO(em, e, ti)); // PtrRO checks

        /// <summary>Set component data from a boxed interop struct (bytes outside the interop fields stay as they were).</summary>
        public static void SetBoxed(EntityManager em, Entity e, TypeIndex ti, object v)
        {
            int size = Size(ti);
            if (size == 0 || v == null) return;
            byte* buf = stackalloc byte[size];
            var cur = (byte*)PtrRO(em, e, ti); // checks
            for (int i = 0; i < size; i++) buf[i] = cur[i];
            Unbox(v, buf);
            _set(&em, e, ti, buf, size, _setMI);
        }

        static readonly Dictionary<int, Query> _singleQ = new();
        /// <summary>Entity of a singleton component (GetSingletonEntity), Entity.Null when missing.</summary>
        public static Entity SingletonEntity<T>(EntityManager em) where T : unmanaged
        {
            var ti = Ti<T>();
            if (!_singleQ.TryGetValue(ti.Value, out var q)) _singleQ[ti.Value] = q = new Query(RO(ti));
            return q.Single(em);
        }
        public static bool TryGetSingleton<T>(EntityManager em, out T v) where T : unmanaged
        {
            var e = SingletonEntity<T>(em);
            if (e.m_RawData != 0) { v = Get<T>(em, e); return true; }
            v = new T(); return false;
        }

        // ------------------------------------------------------------------ time
        /// <summary>World.Time through the native getter (the interop wrapper returns a wrong pointer, PORT-LOG run 17).</summary>
        public static TimeData WorldTime(World w) => *_time(w.Pointer, _timeMI);
    }
}
