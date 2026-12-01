using System;
using System.Reflection;
using World.Terrain;

namespace Sevo.Framework.Runtime
{
    /// <summary>Reads native terrain chunk density dimensions at runtime so compiled IL never bakes game-version constants.</summary>
    internal static class TerrainDensityLayout
    {
        internal static readonly int DensityWidth = ReadConst(nameof(OctreeNodeData.DENSITY_WIDTH));
        internal static readonly int DensityHalfWidth = ReadConst(nameof(OctreeNodeData.DENSITY_HW));
        internal static readonly int DensityCount = ReadConst(nameof(OctreeNodeData.DENSITY_COUNT));
        internal static readonly int VoxelWidth = ReadConst(nameof(OctreeNodeData.VOXEL_WIDTH));
        internal static readonly int VoxelHalfWidth = ReadConst(nameof(OctreeNodeData.VOXEL_HW));
        internal static readonly int VoxelPadding = DensityHalfWidth - VoxelHalfWidth;

        private static int ReadConst(string name)
        {
            var field = typeof(OctreeNodeData).GetField(name, BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingFieldException(typeof(OctreeNodeData).FullName, name);
            return Convert.ToInt32(field.IsLiteral ? field.GetRawConstantValue() : field.GetValue(null));
        }
    }
}
