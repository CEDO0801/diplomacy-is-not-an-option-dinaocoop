using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using DinaoCoop.Json;
using Unity.Collections;
using Unity.Entities;

namespace DinaoCoop
{
    /// <summary>
    /// The map's cell flags (GlobalMap.FullCellMap: walkable, reserved, resources...). The construction preview is red
    /// where cells are taken; a building that only comes from the mirror never marked its cells on the guest, so its
    /// preview stayed green over new buildings and the host then refused (playtest 2026-11-29 #1). The host sends the
    /// whole map when the guest joins and the changed cells twice a second.
    /// </summary>
    internal static unsafe class CellSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static Ecs.Query _mapQ;
        private static int _containerOff = -1;
        private static uint _align;
        private static int[] _last;
        private static float _next;
        private static int _logged;

        public static void Reset() { _last = null; while (Incoming.TryDequeue(out _)) { } }

        private static int _cellsOff = -1, _bufOff, _lenOff;

        /// <summary>GlobalMap._fullMapCellStates (NativeArray&lt;GlobalMapCellFlags&gt;, an Int32 enum) as raw pointer and length.
        /// 0.4.0: generic interop calls on NativeArray&lt;game type&gt; (Reinterpret, ToArray, indexer) throw a
        /// TypeInitializationException (pair3), so the buffer pointer and m_Length are read straight from the component
        /// memory with offsets from the IL2CPP class info. The pointer is the game's own buffer. Null when there is no map.</summary>
        private static int* Cells(EntityManager em, out int n)
        {
            n = 0;
            var gm = MapPtr(em);
            if (gm == null) return null;
            if (_cellsOff < 0)
            {
                int hdr = 2 * IntPtr.Size;
                var gmCls = Il2CppInterop.Runtime.Il2CppClassPointerStore<Utility.NativeContainers.GlobalMap>.NativeClassPtr;
                var f = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(gmCls, "_fullMapCellStates");
                if (f == IntPtr.Zero) throw new Exception("no field GlobalMap._fullMapCellStates");
                var naCls = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_from_type(Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_type(f));
                var bf = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(naCls, "m_Buffer");
                var lf = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_field_from_name(naCls, "m_Length");
                if (bf == IntPtr.Zero || lf == IntPtr.Zero) throw new Exception("no field NativeArray.m_Buffer/m_Length");
                int off = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(f) - hdr;
                int bOff = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(bf) - hdr;
                int lOff = (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_field_get_offset(lf) - hdr;
                uint a = 0;
                int naSize = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(naCls, ref a);
                int gmSize = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(gmCls, ref a);
                var elCls = Il2CppInterop.Runtime.Il2CppClassPointerStore<Utility.EnumsStorage.GlobalMapCellFlags>.NativeClassPtr;
                int elSize = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(elCls, ref a);
                if (off < 0 || off + naSize > gmSize || bOff < 0 || bOff + IntPtr.Size > naSize || lOff < 0 || lOff + 4 > naSize)
                    throw new Exception($"cell map layout: field {off}+{naSize} in GlobalMap {gmSize}, m_Buffer {bOff}, m_Length {lOff}");
                if (elSize != 4) throw new Exception($"GlobalMapCellFlags is {elSize} bytes, expected 4");
                _bufOff = bOff; _lenOff = lOff; _cellsOff = off;
            }
            var na = gm + _cellsOff;
            var buf = *(int**)(na + _bufOff);
            int len = *(int*)(na + _lenOff);
            if (buf == null || len <= 0) return null;
            n = len;
            return buf;
        }

        /// <summary>The map singleton's GlobalMap. 0.4.0: GlobalMapFriendlySingleton is an unmanaged component now (was a
        /// managed one, read via EntityManagerManagedComponentExtensions) and not blittable in the interop (native
        /// containers): the Container field is boxed from the component memory into the interop wrapper. The copy shares
        /// the native containers with the game. Null when there is no single map.</summary>
        public static Utility.NativeContainers.GlobalMap Map(EntityManager em)
        {
            var p = MapPtr(em);
            if (p == null) return null;
            var cls = Il2CppInterop.Runtime.Il2CppClassPointerStore<Utility.NativeContainers.GlobalMap>.NativeClassPtr;
            return new Utility.NativeContainers.GlobalMap(Il2CppInterop.Runtime.IL2CPP.il2cpp_value_box(cls, (IntPtr)p));
        }

        /// <summary>The GlobalMap inside the map singleton's component memory (no copy). Null when there is no single map.</summary>
        private static byte* MapPtr(EntityManager em)
        {
            var ti = Ecs.TiOf<Components.SharedContainerSingletons.GlobalMapFriendlySingleton>();
            _mapQ ??= new Ecs.Query(Ecs.RO(ti));
            var e = _mapQ.Single(em);
            if (e.m_RawData == 0) return null;
            if (_containerOff < 0) _containerOff = Mirror.FieldOffset<Components.SharedContainerSingletons.GlobalMapFriendlySingleton>("Container");
            var cls = Il2CppInterop.Runtime.Il2CppClassPointerStore<Utility.NativeContainers.GlobalMap>.NativeClassPtr;
            if (_containerOff + (int)Il2CppInterop.Runtime.IL2CPP.il2cpp_class_value_size(cls, ref _align) > Ecs.Size(ti))
                throw new Exception($"GlobalMap at {_containerOff} outside GlobalMapFriendlySingleton ({Ecs.Size(ti)})");
            return (byte*)Ecs.PtrRO(em, e, ti) + _containerOff;
        }

        public static void HostTick(EntityManager em)
        {
            if (!Features.On("cells") || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.5f;
            Ecs.CompleteAllJobs(em);
            var cells = Cells(em, out int n);
            if (cells == null) return;
            if (_last == null || _last.Length != n)
            {
                _last = new int[n];
                System.Runtime.InteropServices.Marshal.Copy((IntPtr)cells, _last, 0, n);
                Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "cells", ["n"] = _last.Length, ["z"] = Pack(_last) }));
                return;
            }
            JArray d = null;
            for (int i = 0; i < _last.Length; i++)
            {
                int v = cells[i];
                if (v == _last[i]) continue;
                _last[i] = v;
                (d = d ?? new JArray()).Add(i);
                d.Add(v);
                if (d.Count >= 4000) break; // the rest next time
            }
            if (d != null) Plugin.Net.Send(Replay.Line(new JObject { ["t"] = "cells", ["n"] = _last.Length, ["d"] = d }));
        }

        public static void GuestTick(EntityManager em)
        {
            if (Incoming.IsEmpty) return;
            Ecs.CompleteAllJobs(em);
            var cells = Cells(em, out int n);
            if (cells == null) return;
            while (Incoming.TryDequeue(out var msg))
            {
                if ((int)msg["n"] != n) { if (_logged++ < 3) Plugin.Write($"cells: host has {(int)msg["n"]}, here {n}: ignored"); continue; }
                int changed = 0;
                if (msg["z"] != null)
                {
                    var all = Unpack((string)msg["z"], n);
                    for (int i = 0; i < all.Length; i++) if (cells[i] != all[i]) { cells[i] = all[i]; changed++; }
                    Plugin.Write($"cells: whole map from the host, {changed} of {all.Length} cells differed");
                }
                else
                {
                    var d = (JArray)msg["d"];
                    for (int k = 0; k + 1 < d.Count; k += 2)
                    {
                        int i = (int)d[k];
                        if ((uint)i < (uint)n) cells[i] = (int)d[k + 1];
                    }
                }
            }
        }

        private static string Pack(int[] v)
        {
            var raw = new byte[v.Length * 4];
            Buffer.BlockCopy(v, 0, raw, 0, raw.Length);
            var ms = new MemoryStream();
            using (var z = new DeflateStream(ms, CompressionLevel.Optimal, true)) z.Write(raw, 0, raw.Length);
            return Convert.ToBase64String(ms.ToArray());
        }

        private static int[] Unpack(string s, int n)
        {
            var raw = new byte[n * 4];
            using (var z = new DeflateStream(new MemoryStream(Convert.FromBase64String(s)), CompressionMode.Decompress))
            {
                int off = 0, r;
                while (off < raw.Length && (r = z.Read(raw, off, raw.Length - off)) > 0) off += r;
            }
            var v = new int[n];
            Buffer.BlockCopy(raw, 0, v, 0, raw.Length);
            return v;
        }
    }
}
