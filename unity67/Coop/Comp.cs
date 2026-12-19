// Comp.cs (0.4.0 port, owner: port chat; shared, helpers send wishes). Own mirrors of game components that the interop
// generates as non-blittable wrappers (they hold a generic BlobAssetReference<T>), so Ecs.Get<T> can read them.
// Layout from the beta's real managed DNO.Main.dll (structlayout tool), size checked at runtime by Ecs.Ti<T>().
// BlobAssetReference<T> = BlobAssetReferenceData = one 8-byte pointer (Unity.Entities.dll, explicit size 8).
// Use: Ecs.Get<BuildingBaseM>(em, e).value.Value.size   (the blob data structs themselves are blittable in the interop)
using System;
using System.Runtime.InteropServices;
using Unity.Entities;
using Unity.Mathematics;

namespace DinaoCoop
{
    /// <summary>BlobAssetReference&lt;T&gt; as a plain pointer. Value is only valid while the blob lives (same frame).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct BlobRef<T> where T : unmanaged
    {
        public IntPtr Ptr;
        public bool IsCreated => Ptr != IntPtr.Zero;
        public ref T Value => ref *(T*)Ptr;
    }

    [EcsName("Components.BuildingBase"), StructLayout(LayoutKind.Sequential)]
    public struct BuildingBaseM { public int4 currentMapWorldBounds; public BlobRef<Components.Structs.BuildingBaseData> value; }      // 24

    [EcsName("Components.SectionBuilding"), StructLayout(LayoutKind.Sequential)]
    public struct SectionBuildingM { public Entity viewEntity; public BlobRef<Components.SectionBuildingData> Blob; }                    // 16

    [EcsName("Components.Farm"), StructLayout(LayoutKind.Sequential)]
    public struct FarmM { public BlobRef<Components.FarmData> farmData; }                                                               // 8
}
