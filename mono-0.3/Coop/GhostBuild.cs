using System.Collections.Generic;
using Components.RawComponents;
using Unity.Collections;
using Unity.Entities;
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
        private static World _world;
        private static EntityQuery _previews, _buildings;
        private static float _nextCheck;
        private static int _logged;

        public static void Clear() => Ghosts.Clear();

        public static void Capture(EntityManager em)
        {
            if (!Features.On("ghost")) return;
            Hook(em);
            var old = new HashSet<int2>(); // what stands there already
            using (var ts = _buildings.ToComponentDataArray<Translation>(Allocator.Temp))
                foreach (var t in ts) old.Add(new int2(math.round(t.Value.xz)));
            using (var ents = _previews.ToEntityArray(Allocator.Temp))
                foreach (var e in ents)
                {
                    if (Ghosts.Count > 150) break;
                    var t = em.GetComponentData<Translation>(e).Value;
                    var q = em.GetComponentData<Rotation>(e).Value.value;
                    Ghosts.Add(new Ghost { Obj = em.GetComponentData<ObjectId>(e).value, Pos = t, Rot = new Quaternion(q.x, q.y, q.z, q.w), At = Time.realtimeSinceStartup, Old = old });
                }
        }

        private static void Hook(EntityManager em)
        {
            if (_world == em.World) return;
            _world = em.World;
            Ghosts.Clear();
            _previews = em.CreateEntityQuery(ComponentType.ReadOnly<CurrentBuildingForConstruction>(), ComponentType.ReadOnly<ObjectId>(), ComponentType.ReadOnly<Translation>(), ComponentType.ReadOnly<Rotation>());
            _buildings = em.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Components.BuildingBase>(), ComponentType.ReadOnly<Translation>(), ComponentType.ReadOnly<ObjectId>() }, None = new[] { ComponentType.ReadOnly<CurrentBuildingForConstruction>() } });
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
                using (var ts = _buildings.ToComponentDataArray<Translation>(Allocator.Temp))
                using (var os = _buildings.ToComponentDataArray<ObjectId>(Allocator.Temp))
                    for (int i = Ghosts.Count - 1; i >= 0; i--)
                        for (int k = 0; k < ts.Length; k++)
                            // a building that snaps (fishing hut) may end some cells beside the preview
                            if (math.distancesq(ts[k].Value.xz, new float2(Ghosts[i].Pos.x, Ghosts[i].Pos.z)) < 1f
                                || os[k].value == Ghosts[i].Obj && !Ghosts[i].Old.Contains(new int2(math.round(ts[k].Value.xz)))
                                   && math.distancesq(ts[k].Value.xz, new float2(Ghosts[i].Pos.x, Ghosts[i].Pos.z)) < 400f)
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
