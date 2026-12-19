using System;
using Unity.Entities;
using Unity.Rendering;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>0.4.1 (#43, #69): in the Unity 6.7 game many drawn entities carry no RenderMeshArray entry for their
    /// MaterialMeshInfo; the ids are runtime ids registered with Entities Graphics. This asks EntitiesGraphicsSystem for
    /// the mesh and material. Shared by PartnerView and HeldView (drawing only).</summary>
    internal static class RenderIds
    {
        private static EntitiesGraphicsSystem _egs;
        private static ulong _world;

        public static EntitiesGraphicsSystem Egs(EntityManager em)
        {
            try
            {
                var w = em.World;
                if (w == null) return null;
                if (_egs != null && _world == w.SequenceNumber) return _egs;
                _world = w.SequenceNumber;
                _egs = w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<EntitiesGraphicsSystem>())?.TryCast<EntitiesGraphicsSystem>();
            }
            catch (Exception ex) { _egs = null; Plugin.Write("render ids: no EntitiesGraphicsSystem: " + ex.Message); }
            return _egs;
        }

        /// <summary>Mesh and material for a MaterialMeshInfo without index range, by its runtime ids. False if either is missing.</summary>
        public static bool TryGet(EntityManager em, MaterialMeshInfo mmi, out Mesh mesh, out Material mat)
        {
            mesh = null; mat = null;
            if (mmi.HasMaterialMeshIndexRange) return false;
            var egs = Egs(em);
            if (egs == null) return false;
            try { mesh = egs.GetMesh(mmi.MeshID); } catch (Exception) { }
            try { mat = egs.GetMaterial(mmi.MaterialID); } catch (Exception) { }
            return mesh != null && mat != null;
        }
    }
}
