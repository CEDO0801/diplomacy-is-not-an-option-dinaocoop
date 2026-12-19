using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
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
    internal static class CellSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private static Type _type;
        private static FieldInfo _container;
        private static int[] _last;
        private static float _next;
        private static int _logged;

        public static void Reset() { _last = null; while (Incoming.TryDequeue(out _)) { } }

        private static NativeArray<int> Cells(EntityManager em)
        {
            var map = Map(em);
            return map == null ? default : map.Value.FullCellMap.Reinterpret<int>();
        }

        public static Utility.NativeContainers.GlobalMap? Map(EntityManager em)
        {
            if (_type == null)
            {
                _type = AccessTools.TypeByName("Components.SharedContainerSingletons.GlobalMapFriendlySingleton");
                _container = AccessTools.Field(_type, "Container");
            }
            var q = em.CreateEntityQuery(ComponentType.ReadOnly(_type));
            if (q.CalculateEntityCount() != 1) return null;
            var get = typeof(EntityManagerManagedComponentExtensions).GetMethods()
                .First(m => m.Name == "GetComponentData" && m.IsGenericMethodDefinition).MakeGenericMethod(_type);
            return (Utility.NativeContainers.GlobalMap)_container.GetValue(get.Invoke(null, new object[] { em, q.GetSingletonEntity() }));
        }

        public static void HostTick(EntityManager em)
        {
            if (!Features.On("cells") || UnityEngine.Time.realtimeSinceStartup < _next) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 0.5f;
            em.CompleteAllJobs();
            var cells = Cells(em);
            if (!cells.IsCreated) return;
            if (_last == null || _last.Length != cells.Length)
            {
                _last = cells.ToArray();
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
            em.CompleteAllJobs();
            var cells = Cells(em);
            if (!cells.IsCreated) return;
            while (Incoming.TryDequeue(out var msg))
            {
                if ((int)msg["n"] != cells.Length) { if (_logged++ < 3) Plugin.Write($"cells: host has {(int)msg["n"]}, here {cells.Length}: ignored"); continue; }
                int changed = 0;
                if (msg["z"] != null)
                {
                    var all = Unpack((string)msg["z"], cells.Length);
                    for (int i = 0; i < all.Length; i++) if (cells[i] != all[i]) { cells[i] = all[i]; changed++; }
                    Plugin.Write($"cells: whole map from the host, {changed} of {all.Length} cells differed");
                }
                else
                {
                    var d = (JArray)msg["d"];
                    for (int k = 0; k + 1 < d.Count; k += 2) cells[(int)d[k]] = (int)d[k + 1];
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
