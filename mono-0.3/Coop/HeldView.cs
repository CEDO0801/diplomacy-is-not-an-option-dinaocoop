using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Components.RawComponents;
using Unity.Collections;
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

        public static void Capture(EntityManager em)
        {
            if (!Features.On("held")) return;
            Parts.Clear();
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<CurrentBuildingForConstruction>());
            using (var ents = q.ToEntityArray(Allocator.Temp))
                foreach (var e in ents)
                {
                    var members = new List<Entity> { e };
                    if (em.HasComponent<LinkedEntityGroup>(e))
                    {
                        members.Clear();
                        var buf = em.GetBuffer<LinkedEntityGroup>(e);
                        for (int i = 0; i < buf.Length; i++) members.Add(buf[i].Value);
                    }
                    foreach (var m in members)
                    {
                        if (Parts.Count > 600 || !em.Exists(m) || !em.HasComponent<RenderMesh>(m) || !em.HasComponent<LocalToWorld>(m)) continue;
                        if (em.HasComponent<DisableRendering>(m) || em.HasComponent<Disabled>(m)) continue;
                        var rm = em.GetSharedComponentData<RenderMesh>(m);
                        if (rm.mesh == null || rm.material == null || rm.material.name.ToLowerInvariant().Contains("animtex")) continue;
                        Parts.Add(new Part { Mesh = rm.mesh, Mat = rm.material, Sub = rm.subMesh, At = (Matrix4x4)em.GetComponentData<LocalToWorld>(m).Value, Props = Properties(em, m) });
                    }
                }
            _until = Time.realtimeSinceStartup + 3f;
            if (_logged++ < 10) Plugin.Write($"own preview drawn meanwhile: {Parts.Count} parts");
        }

        public static void Clear() => Parts.Clear();

        /// <summary>The preview's colours and fill: the per-entity material values the game's renderer would use.</summary>
        private static MaterialPropertyBlock Properties(EntityManager em, Entity e)
        {
            var b = new MaterialPropertyBlock();
            using (var types = em.GetComponentTypes(e, Allocator.Temp))
                foreach (var ct in types)
                {
                    var t = ct.GetManagedType();
                    if (t == null || !t.IsValueType || TypeManager.GetTypeInfo(ct.TypeIndex).IsZeroSized) continue;
                    if (t.Namespace == "Unity.Rendering") continue; // Unity's own light and transform values
                    var at = t.GetCustomAttributes(typeof(MaterialPropertyAttribute), false).FirstOrDefault() as MaterialPropertyAttribute;
                    if (at == null) continue;
                    var f = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault();
                    if (f == null) continue;
                    object v = f.GetValue(Commands.GetData.MakeGenericMethod(t).Invoke(em, new object[] { e }));
                    if (v is float x) b.SetFloat(at.Name, x);
                    else if (v is float4 c) b.SetVector(at.Name, new Vector4(c.x, c.y, c.z, c.w));
                    else if (v is float3 c3) b.SetVector(at.Name, new Vector4(c3.x, c3.y, c3.z, 0));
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
            if (_n > 100) Plugin.Write($"frames: {_n}, average {_sum / _n:F1} ms, longest {_max:F0} ms, over 25 ms {_slow}, garbage collections {gc - _gc}, screen {Screen.width}x{Screen.height} {Screen.currentResolution.refreshRate} Hz");
            _gc = gc; _n = 0; _sum = 0; _max = 0; _slow = 0;
        }
    }
}
