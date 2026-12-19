using System.Collections.Generic;
using Components.RawComponents;
using Unity.Entities;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// Guest: what it just placed stays visible at once. The host builds it a moment later and the mirror brings it back;
    /// in between the place was empty and building felt sluggish (playtest 2026-11-30 #8). Drawing only.
    /// </summary>
    internal static class GhostBuild
    {
        private class Ghost { public int Obj; public Vector3 Pos; public Quaternion Rot; public float At; public HashSet<int2> Old; }

        private static readonly List<Ghost> Ghosts = new List<Ghost>();
        // 0.4.0: own raw queries (follow a new world by themselves), LocalTransform instead of Translation/Rotation,
        // BuildingBaseM mirror (BuildingBase holds a blob: CS8377)
        private static Ecs.Query _previews, _buildings;
        private static System.IntPtr _world;
        private static float _nextCheck;
        private static int _logged;

        public static void Clear() => Ghosts.Clear();

        private static int2 Cell(float3 p) => new int2((int)System.MathF.Round(p.x), (int)System.MathF.Round(p.z));
        private static float DistSqXZ(float3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return dx * dx + dz * dz; }

        public static void Capture(EntityManager em)
        {
            if (!Features.On("ghost")) return;
            Hook(em);
            var old = new HashSet<int2>(); // what stands there already
            foreach (var b in _buildings.Entities(em)) old.Add(Cell(Ecs.Get<LocalTransform>(em, b).Position));
            foreach (var e in _previews.Entities(em))
            {
                if (Ghosts.Count > 150) break;
                var lt = Ecs.Get<LocalTransform>(em, e);
                var t = lt.Position;
                var q = lt.Rotation.value;
                Ghosts.Add(new Ghost { Obj = Ecs.Get<ObjectId>(em, e).value, Pos = new Vector3(t.x, t.y, t.z), Rot = new Quaternion(q.x, q.y, q.z, q.w), At = Time.realtimeSinceStartup, Old = old });
            }
        }

        private static void Hook(EntityManager em)
        {
            _previews ??= new Ecs.Query(Ecs.RO<CurrentBuildingForConstruction>(), Ecs.RO<ObjectId>(), Ecs.RO<LocalTransform>());
            _buildings ??= new Ecs.Query(Ecs.RO<BuildingBaseM>(), Ecs.RO<LocalTransform>(), Ecs.RO<ObjectId>(), Ecs.Excl<CurrentBuildingForConstruction>());
            if (_world == em.m_EntityDataAccess) return;
            _world = em.m_EntityDataAccess; // another world: old ghosts belong to the old game
            Ghosts.Clear();
        }

        /// <summary>The ghosts to draw now (object id, place).</summary>
        public static IEnumerable<(int, Matrix4x4)> Draw(EntityManager em)
        {
            if (Ghosts.Count == 0) yield break;
            Hook(em);
            float now = Time.realtimeSinceStartup;
            if (now >= _nextCheck)
            {
                _nextCheck = now + 0.03f;
                Ghosts.RemoveAll(g => now - g.At > 1.5f);
                var bs = _buildings.Entities(em);
                var ts = new float3[bs.Length]; var os = new int[bs.Length];
                for (int k = 0; k < bs.Length; k++) { ts[k] = Ecs.Get<LocalTransform>(em, bs[k]).Position; os[k] = Ecs.Get<ObjectId>(em, bs[k]).value; }
                for (int i = Ghosts.Count - 1; i >= 0; i--)
                    for (int k = 0; k < ts.Length; k++)
                        // a building that snaps (fishing hut) may end some cells beside the preview
                        if (DistSqXZ(ts[k], Ghosts[i].Pos) < 1f
                            || os[k] == Ghosts[i].Obj && !Ghosts[i].Old.Contains(Cell(ts[k])) && DistSqXZ(ts[k], Ghosts[i].Pos) < 400f)
                        {
                            if (_logged++ < 20) Plugin.Write($"building shown {now - Ghosts[i].At:F2} s after the click ({Ghosts[i].Obj})");
                            Ghosts.RemoveAt(i);
                            break;
                        }
            }
            foreach (var g in Ghosts.ToArray()) yield return (g.Obj, Matrix4x4.TRS(g.Pos, g.Rot, Vector3.one));
        }
    }
}
