using System;
using UnityEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>A static native voxel surface with mod-owned albedo and an optional same-color glow.</summary>
    public sealed class VoxelVisualMaterial
    {
        /// <summary>Creates a solid RGB surface. The color's alpha is ignored.</summary>
        public VoxelVisualMaterial(int fallbackMaterialSlot,Color32 albedo,byte emission=0)
            : this(fallbackMaterialSlot,albedo,false,emission) { }

        /// <summary>Creates a solid surface. When paintable, the red channel supplies native grayscale shading.</summary>
        public VoxelVisualMaterial(int fallbackMaterialSlot,Color32 albedo,bool paintable,byte emission=0)
        {
            FallbackMaterialSlot=fallbackMaterialSlot;
            Color=albedo;
            Paintable=paintable;
            Emission=emission;
        }

        /// <summary>Creates a surface from a caller-owned, readable texture matching the game's voxel atlas dimensions.</summary>
        /// <param name="fallbackMaterialSlot">The baked slot in the selected stock template to use on rejection.</param>
        /// <param name="albedo">RGB in the game's gamma-encoded albedo convention. Keel reads mip zero during resource admission.</param>
        /// <param name="emission">Overall glow strength from zero to 255.</param>
        /// <param name="useAlphaAsEmissionMask">Whether each texel's alpha scales the glow strength.</param>
        public VoxelVisualMaterial(int fallbackMaterialSlot,Texture2D albedo,byte emission=0,bool useAlphaAsEmissionMask=false)
            : this(fallbackMaterialSlot,albedo,false,emission,useAlphaAsEmissionMask) { }

        /// <summary>Creates a textured surface. When paintable, red supplies native grayscale shading per texel.</summary>
        public VoxelVisualMaterial(int fallbackMaterialSlot,Texture2D albedo,bool paintable,byte emission=0,bool useAlphaAsEmissionMask=false)
        {
            FallbackMaterialSlot=fallbackMaterialSlot;
            Texture=albedo!=null ? albedo : throw new ArgumentNullException(nameof(albedo));
            Paintable=paintable;
            Emission=emission;
            UseAlphaAsEmissionMask=useAlphaAsEmissionMask;
        }

        private VoxelVisualMaterial(int templateMaterialSlot,bool useTemplateMaterial)
        {
            FallbackMaterialSlot=templateMaterialSlot;
            UseTemplateMaterial=useTemplateMaterial;
            Paintable=false;
        }

        /// <summary>Reuses the selected stock template's native VoxelMaterial row verbatim (same texture, UV projection, Color Paint, and Material Paintability as the template block, consuming zero extra atlas slices).</summary>
        public static VoxelVisualMaterial FromTemplateSlot(int templateMaterialSlot)
            => new VoxelVisualMaterial(templateMaterialSlot,useTemplateMaterial:true);

        private VoxelVisualMaterial(VoxelVisualMaterial source,byte metallic,byte smoothness,Texture2D? map)
        {
            FallbackMaterialSlot=source.FallbackMaterialSlot;
            UseTemplateMaterial=source.UseTemplateMaterial;
            Texture=source.Texture;
            Color=source.Color;
            Paintable=source.Paintable;
            Emission=source.Emission;
            UseAlphaAsEmissionMask=source.UseAlphaAsEmissionMask;
            Metallic=metallic;
            Smoothness=smoothness;
            SurfaceMap=map;
        }

        /// <summary>Returns a copy with constant metallic and smoothness bytes in place of any surface map.</summary>
        public VoxelVisualMaterial WithSurface(byte metallic,byte smoothness)
            => new VoxelVisualMaterial(this,metallic,smoothness,null);

        /// <summary>Returns a copy using a readable atlas-sized linear map. R is metallic, G is smoothness.</summary>
        public VoxelVisualMaterial WithSurfaceMap(Texture2D map)
            => new VoxelVisualMaterial(this,0,0,map!=null ? map : throw new ArgumentNullException(nameof(map)));

        public byte Metallic { get; }
        public byte Smoothness { get; }
        public Texture2D? SurfaceMap { get; }
        public int FallbackMaterialSlot { get; }
        public bool UseTemplateMaterial { get; }
        public bool Paintable { get; }
        public byte Emission { get; }
        public bool UseAlphaAsEmissionMask { get; }
        internal Color32 Color { get; }
        internal Texture2D? Texture { get; }
    }
}
