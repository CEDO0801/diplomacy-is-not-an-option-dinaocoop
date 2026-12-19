using System.Collections.Generic;
using System.Linq;
using Components.RawComponents;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// Host: while a guest building is replayed the host's own construction preview (a wall line, a farm) is put away and
    /// set up again a moment later. In between its pieces are drawn exactly as they were, so it does not flicker
    /// (playtest 2026-12-01 #3). Drawing only.
    /// </summary>
    internal static class HeldView
    {
        private class Part { public Mesh Mesh; public Material Mat; public int Sub; public Matrix4x4 At; public MaterialPropertyBlock Props; }

        private static readonly List<Part> Parts = new List<Part>();
        private static float _until;
        private static int _logged;

        // 0.4.0 (Unity 6, Entities Graphics): RenderMesh is gone at runtime. A drawn entity has MaterialMeshInfo (indices)
        // and the shared RenderMeshArray (meshes, materials), read boxed by TypeIndex like PartnerView.ReadModel.
        private static Ecs.Query _previews;
        private static TypeIndex _rmaTi;
        private static bool _rmaKnown, _rmaLooked, _off;

        public static unsafe void Capture(EntityManager em)
        {
            if (!Features.On("held") || _off) return;
            Parts.Clear();
            if (!_rmaLooked)
            {
                _rmaLooked = true;
                _rmaKnown = Ecs.TryTi("Unity.Rendering.RenderMeshArray", out _rmaTi);
                if (!_rmaKnown) Plugin.Write("held view: no RenderMeshArray type, runtime ids only");
            }
            _previews ??= new Ecs.Query(Ecs.RO<CurrentBuildingForConstruction>());
            try
            {
                foreach (var e in _previews.Entities(em))
                {
                    var members = new List<Entity> { e };
                    if (Ecs.Has<LinkedEntityGroup>(em, e))
                    {
                        members.Clear();
                        foreach (var l in Ecs.Buf<LinkedEntityGroup>(em, e)) members.Add(l.Value);
                    }
                    foreach (var m in members)
                    {
                        if (Parts.Count > 600 || !Ecs.Exists(em, m) || !Ecs.Has<MaterialMeshInfo>(em, m) || !Ecs.Has<LocalToWorld>(em, m)) continue;
                        if (Ecs.Has<DisableRendering>(em, m) || Ecs.Has<Disabled>(em, m)) continue;
                        var mmi = Ecs.Get<MaterialMeshInfo>(em, m);
                        var found = new List<(Mesh, Material, int)>();
                        if (_rmaKnown && Ecs.Has(em, m, _rmaTi))
                        {
                            var boxed = em.GetSharedComponentData(m, _rmaTi);
                            if (boxed != null) found = Meshes(new RenderMeshArray(boxed.Pointer), mmi);
                        }
                        // 0.4.1 #69: 6.7 previews have runtime ids registered with Entities Graphics (as PartnerView #43)
                        if (!found.Exists(x => x.Item1 != null && x.Item2 != null))
                        {
                            found.Clear();
                            if (RenderIds.TryGet(em, mmi, out var rm, out var rmat)) found.Add((rm, rmat, mmi.SubMesh));
                        }
                        var at = (Matrix4x4)(float4x4)Ecs.Get<LocalToWorld>(em, m).Value;
                        MaterialPropertyBlock props = null;
                        foreach (var (mesh, mat, sub) in found)
                        {
                            if (mesh == null || mat == null || mat.name.ToLowerInvariant().Contains("animtex")) continue;
                            props ??= Properties(em, m);
                            Parts.Add(new Part { Mesh = mesh, Mat = mat, Sub = sub, At = at, Props = props });
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                _off = true; Parts.Clear(); // a switch, not a crash: building and replay go on without the held view
                Plugin.Write($"held view off after an error: {ex.GetType().Name} {ex.Message}");
                return;
            }
            _until = Time.realtimeSinceStartup + 3f;
            if (_logged++ < 10) Plugin.Write($"own preview drawn meanwhile: {Parts.Count} parts");
        }

        private static List<(Mesh, Material, int)> Meshes(RenderMeshArray rma, MaterialMeshInfo mmi)
        {
            var found = new List<(Mesh, Material, int)>();
            if (mmi.HasMaterialMeshIndexRange)
            {
                var range = mmi.MaterialMeshIndexRange;
                var idx = rma.MaterialMeshIndices; var meshes = rma.Meshes; var mats = rma.Materials;
                if (idx == null || meshes == null || mats == null) return found;
                for (int i = range.start; i < range.start + range.length && i < idx.Length; i++)
                {
                    var mi = idx[i];
                    if (mi.MeshIndex < 0 || mi.MeshIndex >= meshes.Length || mi.MaterialIndex < 0 || mi.MaterialIndex >= mats.Length) continue;
                    found.Add((meshes[mi.MeshIndex], mats[mi.MaterialIndex], mi.SubMeshIndex));
                }
            }
            else found.Add((rma.GetMesh(mmi), rma.GetMaterial(mmi), mmi.SubMesh));
            return found;
        }

        public static void Clear() => Parts.Clear();

        // TypeIndex -> material property name ("" = none), read once per type from the IL2CPP attribute
        private static readonly Dictionary<int, string> _propName = new Dictionary<int, string>();
        private static string PropName(TypeIndex ti)
        {
            if (_propName.TryGetValue(ti.Value, out var n)) return n;
            n = "";
            try
            {
                string full = Ecs.Name(ti);
                var t = TypeManager.GetType(ti);
                if (t != null && !full.StartsWith("Unity.Rendering.")) // Unity's own light and transform values
                    foreach (var o in t.GetCustomAttributes(Il2CppInterop.Runtime.Il2CppType.Of<MaterialPropertyAttribute>(), false))
                    {
                        var at = o.TryCast<MaterialPropertyAttribute>();
                        if (at != null) { n = at.Name ?? ""; break; }
                    }
            }
            catch (System.Exception) { n = ""; }
            _propName[ti.Value] = n;
            return n;
        }

        /// <summary>The preview's colours and fill: the per-entity material values the game's renderer would use.
        /// 0.4.0: read raw by size (4 = float, 12 = float3, 16 = float4) instead of the first field via reflection.</summary>
        private static unsafe MaterialPropertyBlock Properties(EntityManager em, Entity e)
        {
            var b = new MaterialPropertyBlock();
            foreach (var ti in Ecs.Types(em, e))
            {
                // 0.4.1 build4: 6.7 units carry an unnamed type (?1610745265) that is not in Ecs.Info; skip it, don't switch off
                if (!Ecs.Info.TryGetValue(ti.Value, out var inf)) continue;
                int size = inf.IsZeroSized ? 0 : inf.ElementSize;
                if (size != 4 && size != 12 && size != 16) continue;
                string name = PropName(ti);
                if (name.Length == 0) continue;
                var p = (float*)Ecs.PtrRO(em, e, ti);
                if (size == 4) b.SetFloat(name, p[0]);
                else b.SetVector(name, new Vector4(p[0], p[1], p[2], size == 16 ? p[3] : 0f));
            }
            return b;
        }

        public static void Draw()
        {
            if (Parts.Count == 0) return;
            if (Time.realtimeSinceStartup > _until) { Parts.Clear(); return; }
            foreach (var p in Parts) Graphics.DrawMesh(p.Mesh, p.At, p.Mat, 0, null, p.Sub, p.Props);
        }
    }

    /// <summary>Evidence for "it stutters": frame times, garbage collections, once a minute in the log.</summary>
    internal static class FrameWatch
    {
        private static float _next, _max, _sum;
        private static int _n, _slow, _gc;

        public static void Tick()
        {
            float dt = Time.unscaledDeltaTime * 1000f;
            _n++; _sum += dt;
            if (dt > _max) _max = dt;
            if (dt > 25f) _slow++;
            if (Time.realtimeSinceStartup < _next) return;
            _next = Time.realtimeSinceStartup + 30f;
            int gc = System.GC.CollectionCount(0);
            if (_n > 100) Plugin.Write($"frames: {_n}, average {_sum / _n:F1} ms, longest {_max:F0} ms, over 25 ms {_slow}, garbage collections {gc - _gc}, screen {Screen.width}x{Screen.height} {Screen.currentResolution.refreshRateRatio.value:F0} Hz");
            _gc = gc; _n = 0; _sum = 0; _max = 0; _slow = 0;
        }
    }
}
