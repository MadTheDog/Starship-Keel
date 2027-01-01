using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using VoxelEngine;
using Object = UnityEngine.Object;

namespace Sevo.Framework.Runtime
{
    /// <summary>Extends the native atlases once, before the game uploads the material table.</summary>
    internal sealed class AttachmentMaterialResources
    {
        internal const int MaxPaletteSize=32;
        internal const int MaxExtraLayers=256;
        internal static int Capacity(int limit,int diffuse,int specular)
            => Math.Max(0,Math.Min(MaxExtraLayers,limit-Math.Max(diffuse,specular)));

        // Normalize assigned IDs before comparison. The remaining audited value-type fields
        // include all inherited resize thresholds, translation, blend and deformation settings.
        internal readonly struct SurfaceKey : IEquatable<SurfaceKey>
        {
            private readonly VoxelMaterial row;
            private readonly string albedo, surface;
            private readonly byte emission;
            private readonly bool mask;

            internal SurfaceKey(VoxelMaterial row,VoxelVisualMaterial material,Color32[]? pixels,Color32[]? map)
            {
                this.row=row;
                emission=material.Emission;
                mask=material.UseAlphaAsEmissionMask;
                var color=material.Color;
                albedo=pixels==null ? $"{color.r:X2}{color.g:X2}{color.b:X2}" : Digest(pixels);
                if(map!=null)
                    for(int i=0;i<map.Length;i++) map[i].b=map[i].a=0; // Private mip copy. Only RG contributes.
                surface=map==null ? $"{material.Metallic:X2}{material.Smoothness:X2}" : Digest(map);
            }

            private static string Digest(Color32[] pixels)
            {
                using var sha=SHA256.Create();
                return Convert.ToBase64String(sha.ComputeHash(MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray()));
            }

            public bool Equals(SurfaceKey other) => emission==other.emission && mask==other.mask
                && albedo==other.albedo && surface==other.surface && row.Equals(other.row);
            public override bool Equals(object? obj) => obj is SurfaceKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(row,albedo,surface,emission,mask);
        }
        private const string DiffuseName="MAIN_TEX", SpecularName="SPECULAR_TEX";
        private readonly List<PendingPalette> pending=new List<PendingPalette>();
        private MaterialBindingSnapshot<VoxelMaterial>? binding;
        private string[] paletteKeys=Array.Empty<string>();

        private sealed class PendingPalette
        {
            internal PendingPalette(string key,Brick template,WeaponAttachmentVisual input,PreparedAttachmentVisual fallback)
            {
                Key=key; Template=template; Input=input; Fallback=fallback;
            }

            internal string Key { get; }
            internal Brick Template { get; }
            internal WeaponAttachmentVisual Input { get; }
            internal PreparedAttachmentVisual Fallback { get; }
        }

        internal void Stage(string key,Brick template,WeaponAttachmentVisual input,PreparedAttachmentVisual fallback)
            => pending.Add(new PendingPalette(key,template,input,fallback));

        internal string? Commit(bool allowPaint,Action<string> warn)
        {
            if(pending.Count==0) return null;
            var textures=new List<(Texture2D diffuse,Texture2D specular)>();
            var prepared=new List<(PendingPalette source,Mesh mesh,VoxelMaterial[] rows)>();
            Texture2DArray? diffuse=null, specular=null;
            bool published=false;
            try
            {
                var stockDiffuse=ResourcesLoader.VOXEL_DIFFUSE;
                var stockSpecular=Shader.GetGlobalTexture(SpecularName) as Texture2DArray;
                var stockRows=VoxelMaterialResources.materialParamDatas;
                int cursor=VoxelMaterialResources.MaterialCount;
                var nativeBuffer=typeof(VoxelMaterialResources).GetField("materialParamsBuffer",
                    BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
                if(nativeBuffer==null || nativeBuffer.GetValue(null)!=null || stockRows==null
                    || cursor<0 || cursor>stockRows.Length || stockDiffuse!=Shader.GetGlobalTexture(DiffuseName)
                    || !SupportsAtlas(stockDiffuse) || !SupportsAtlas(stockSpecular)
                    || stockDiffuse.width!=stockSpecular!.width || stockDiffuse.height!=stockSpecular.height
                    || stockDiffuse.mipmapCount!=stockSpecular.mipmapCount)
                    throw new InvalidOperationException("The live native material table or readable BC3 atlas contract is unavailable.");

                int available=Capacity(SystemInfo.maxTextureArraySlices,stockDiffuse.depth,stockSpecular.depth);
                var layers=new Dictionary<SurfaceKey,VoxelMaterial>();
                foreach(var palette in pending)
                    PreparePalette(palette,stockDiffuse,stockSpecular,stockRows.Length,available,layers,textures,prepared,allowPaint,warn);
                if(prepared.Count==0) return null;

                var rows=new VoxelMaterial[stockRows.Length+textures.Count];
                Array.Copy(stockRows,rows,stockRows.Length);
                foreach(var row in layers.Values) rows[row.Id]=row;
                diffuse=Expand(stockDiffuse,textures.ConvertAll(pair=>pair.diffuse));
                specular=Expand(stockSpecular,textures.ConvertAll(pair=>pair.specular));
                // The global shader binding alone does not keep a runtime texture alive during world loading.
                // The diffuse atlas already has a native owner through ResourcesLoader.VOXEL_DIFFUSE.
                specular.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                if(nativeBuffer.GetValue(null)!=null || !ReferenceEquals(stockRows,VoxelMaterialResources.materialParamDatas)
                    || cursor!=VoxelMaterialResources.MaterialCount || stockDiffuse!=ResourcesLoader.VOXEL_DIFFUSE
                    || stockDiffuse!=Shader.GetGlobalTexture(DiffuseName) || stockSpecular!=Shader.GetGlobalTexture(SpecularName))
                    throw new InvalidOperationException("Native material resources changed while Keel was preparing the palette.");

                var ownedRows=layers.Values.ToDictionary(row=>row.Id);
                var snapshot=new MaterialBindingSnapshot<VoxelMaterial>(ownedRows,
                    CaptureSlices(diffuse,ownedRows.Values.Select(row=>row.TextureID)),
                    CaptureSlices(specular,ownedRows.Values.Select(row=>row.specularID)));
                var keys=prepared.Select(palette=>palette.source.Key).ToArray();
                try { Bind(diffuse,specular,rows,cursor); }
                catch(Exception publicationError)
                {
                    try { Bind(stockDiffuse,stockSpecular,stockRows,cursor); }
                    catch(Exception restorationError)
                    {
                        // Native globals may still reference these arrays. Stop registration and keep them alive.
                        published=true;
                        throw new MaterialRestorationException(publicationError,restorationError);
                    }
                    throw;
                }
                binding=snapshot; paletteKeys=keys;
                published=true;
                foreach(var palette in prepared)
                {
                    var previous=palette.source.Fallback.Mesh;
                    palette.source.Fallback.Mesh=palette.mesh;
                    palette.source.Fallback.Palette=palette.rows;
                    Object.Destroy(previous);
                }
                return null;
            }
            catch(Exception exception) when(!published)
            {
                return "Using baked material fallbacks: "+exception.Message;
            }
            finally
            {
                if(!published)
                {
                    if(diffuse!=null) Object.Destroy(diffuse);
                    if(specular!=null) Object.Destroy(specular);
                    foreach(var palette in prepared) Object.Destroy(palette.mesh);
                }
                foreach(var (albedo,packed) in textures)
                {
                    Object.Destroy(albedo);
                    Object.Destroy(packed);
                }
                pending.Clear();
            }
        }

        internal string? BindingConflict()
        {
            if(binding==null) return null;
            string? mismatch;
            try
            {
                var diffuse=Shader.GetGlobalTexture(DiffuseName) as Texture2DArray;
                var specular=Shader.GetGlobalTexture(SpecularName) as Texture2DArray;
                var rows=VoxelMaterialResources.materialParamDatas;
                mismatch=!SupportsAtlas(diffuse) || diffuse!=ResourcesLoader.VOXEL_DIFFUSE
                    ? "MAIN_TEX or its native diffuse alias has an incompatible layout"
                    : !SupportsAtlas(specular) ? "SPECULAR_TEX has an incompatible layout"
                    : rows==null ? "the native material table is missing"
                    : binding.Mismatch(rows,
                        (slice,mip)=>ReadMip(diffuse!,slice,mip),
                        (slice,mip)=>ReadMip(specular!,slice,mip));
            }
            catch(Exception exception)
            {
                mismatch="material bindings could not be inspected: "+exception.Message;
            }
            return mismatch==null ? null : string.Join(", ",paletteKeys)+": "+mismatch;
        }

        private static Dictionary<int,byte[][]> CaptureSlices(Texture2DArray atlas,IEnumerable<int> slices)
            => slices.Distinct().ToDictionary(slice=>slice,slice=>Enumerable.Range(0,atlas.mipmapCount)
                .Select(mip=>ReadMip(atlas,slice,mip)).ToArray());

        private static byte[] ReadMip(Texture2DArray atlas,int slice,int mip)
            => (uint)slice<(uint)atlas.depth ? atlas.GetPixelData<byte>(mip,slice).ToArray() : Array.Empty<byte>();

        private static void PreparePalette(PendingPalette palette,Texture2DArray diffuse,Texture2DArray specular,int stockCount,int available,
            Dictionary<SurfaceKey,VoxelMaterial> layers,List<(Texture2D diffuse,Texture2D specular)> textures,
            List<(PendingPalette source,Mesh mesh,VoxelMaterial[] rows)> prepared,bool allowPaint,Action<string> warn)
        {
            int start=textures.Count;
            var added=new List<SurfaceKey>();
            Mesh? mesh=null;
            try
            {
                var materials=palette.Input.Materials!;
                foreach(var source in materials)
                {
                    ValidateTexture(source.Texture,diffuse,"albedo");
                    ValidateTexture(source.SurfaceMap,specular,"surface");
                }
                if(!allowPaint && materials.Any(material=>material.Paintable))
                    warn("Using fixed colors for "+palette.Key+": the native attachment paint contract is unavailable.");

                VoxelMaterial Resolve(int index)
                {
                    var source=materials[index];
                    if(source.UseTemplateMaterial)
                        return palette.Template.VoxelMaterials[source.FallbackMaterialSlot];
                    bool paintable=allowPaint && source.Paintable;
                    var row=CreateRow(palette.Template.VoxelMaterials[source.FallbackMaterialSlot],source,paintable);
                    var pixels=source.Texture?.GetPixels32(0);
                    var map=source.SurfaceMap?.GetPixels32(0);
                    var key=new SurfaceKey(row,source,pixels,map);
                    if(layers.TryGetValue(key,out var shared)) return shared;
                    int layer=textures.Count;
                    if(layer>=available) throw new InvalidOperationException("The session's custom texture slice limit is exhausted.");
                    textures.Add(Encode(source,diffuse,paintable,pixels,map));
                    row.Id=stockCount+layer;
                    row.TextureID=diffuse.depth+layer;
                    row.specularID=specular.depth+layer;
                    layers.Add(key,row);
                    added.Add(key);
                    return row;
                }

                var rows=Compact(materials.Count,palette.Input.TriangleMaterialSlots,Resolve,out var slots);
                mesh=AttachmentVisualResources.Prepare(palette.Input,palette.Template,palette.Key,customSlots:slots,
                    renderEnvelope:palette.Fallback.RenderEnvelope,shiftToEnvelopeCenter:palette.Fallback.ShiftToEnvelopeCenter);
                prepared.Add((palette,mesh,rows));
            }
            catch(Exception exception)
            {
                if(mesh!=null) Object.Destroy(mesh);
                for(int index=start;index<textures.Count;index++)
                {
                    Object.Destroy(textures[index].diffuse);
                    Object.Destroy(textures[index].specular);
                }
                foreach(var key in added) layers.Remove(key);
                textures.RemoveRange(start,textures.Count-start);
                warn("Using baked material fallbacks for "+palette.Key+": "+exception.Message);
            }
        }

        internal static VoxelMaterial[] Compact(int count,IReadOnlyList<int> triangles,Func<int,VoxelMaterial> resolve,out int[] slots)
        {
            slots=new int[count];
            Array.Fill(slots,-1);
            var rows=new List<VoxelMaterial>();
            var local=new Dictionary<int,int>();
            foreach(int index in triangles)
            {
                if((uint)index>=count) throw new InvalidOperationException("Triangle material slot is out of range.");
                if(slots[index]>=0) continue;
                var row=resolve(index);
                if(!local.TryGetValue(row.Id,out int slot))
                {
                    slot=rows.Count;
                    rows.Add(row);
                    local.Add(row.Id,slot);
                }
                slots[index]=slot;
            }
            return rows.ToArray();
        }

        internal static VoxelMaterial CreateRow(VoxelMaterial row,VoxelVisualMaterial source,bool paintable)
        {
            row.Id=row.TextureID=row.specularID=0;
            row.normalID=-1;
            row.BorderId=-1;
            row.borderNormalID=-1;
            row.borderSpecularID=-1;
            row.BorderMode=BorderMode.noBorder;
            row.AlphaMode=source.Emission==0 ? AlphaMode.noAlpha : AlphaMode.glowDiffuse;
            row.paintMode=paintable ? PaintMode.on : PaintMode.noPaint;
            row.dynDataVert=DynData_Vert.none;
            row.dynDataPixel=DynData_Pixel.none;
            row.uvProj=UV_Proj.off;
            row.Tiling=1;
            row.UVScale=Vector2.zero;
            row.recomputeNormal=RecomputeNormal.off;
            row.buildingOffset=BuildingOffset.off;
            row.fuelOverlay=FuelOverlay.off;
            return row;
        }

        private static void ValidateTexture(Texture2D? source,Texture2DArray atlas,string name)
        {
            if(source is { } && (source==null || !source.isReadable || source.width!=atlas.width || source.height!=atlas.height))
                throw new InvalidOperationException($"Expected a readable {atlas.width}x{atlas.height} {name} texture.");
        }

        internal static byte EmissionByte(byte emission,bool mask,byte alpha) =>
            (byte)((emission*(mask ? alpha : 255)+127)/255);

        // Custom/Voxel D3D11: R blends dielectric F0 toward albedo, 1-G drives reflection
        // roughness, B gates native paint and A weights the selected glowDiffuse mode.
        internal static Color32 Pack(VoxelVisualMaterial material,bool paintable,byte alpha,Color32? map)
        {
            return new Color32(map?.r ?? material.Metallic,map?.g ?? material.Smoothness,
                paintable ? (byte)255 : (byte)0,EmissionByte(material.Emission,material.UseAlphaAsEmissionMask,alpha));
        }

        private static (Texture2D diffuse,Texture2D specular) Encode(VoxelVisualMaterial material,Texture2DArray atlas,
            bool paintable,Color32[]? albedo,Color32[]? map)
        {
            if(albedo==null)
            {
                albedo=new Color32[atlas.width*atlas.height];
                Array.Fill(albedo,material.Color);
            }
            var packed=new Color32[albedo.Length];
            for(int index=0;index<albedo.Length;index++)
            {
                packed[index]=Pack(material,paintable,albedo[index].a,map?[index]);
                albedo[index].a=255;
            }
            var diffuse=Compress(albedo,atlas);
            try { return (diffuse,Compress(packed,atlas)); }
            catch { Object.Destroy(diffuse); throw; }
        }

        private static Texture2D Compress(Color32[] pixels,Texture2DArray atlas)
        {
            var texture=new Texture2D(atlas.width,atlas.height,TextureFormat.RGBA32,true,true);
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(true,false);
                texture.Compress(true);
                if(!texture.isReadable || texture.graphicsFormat!=atlas.graphicsFormat || texture.mipmapCount!=atlas.mipmapCount)
                    throw new InvalidOperationException("Unity did not produce readable BC3 voxel texture data with the native mip chain.");
                return texture;
            }
            catch { Object.Destroy(texture); throw; }
        }

        private static bool SupportsAtlas(Texture2DArray? atlas) => atlas!=null && atlas.isReadable && atlas.depth>0
            && atlas.width==256 && atlas.height==256 && atlas.mipmapCount==9
            && atlas.graphicsFormat==GraphicsFormat.RGBA_DXT5_UNorm;

        private static Texture2DArray Expand(Texture2DArray stock,IReadOnlyList<Texture2D> extra)
        {
            var mipLimit=new MipmapLimitDescriptor(!stock.ignoreMipmapLimit,stock.mipmapLimitGroup);
            var atlas=new Texture2DArray(stock.width,stock.height,stock.depth+extra.Count,
                stock.graphicsFormat,TextureCreationFlags.MipChain,stock.mipmapCount,mipLimit);
            try
            {
                if(atlas.graphicsFormat!=stock.graphicsFormat || atlas.mipmapCount!=stock.mipmapCount || !atlas.isReadable
                    || atlas.ignoreMipmapLimit!=stock.ignoreMipmapLimit
                    || !string.Equals(atlas.mipmapLimitGroup ?? "",stock.mipmapLimitGroup ?? "",StringComparison.Ordinal))
                    throw new InvalidOperationException("Unity did not create a compatible expanded voxel atlas.");
                atlas.name="Keel "+stock.name;
                atlas.wrapModeU=stock.wrapModeU;
                atlas.wrapModeV=stock.wrapModeV;
                atlas.wrapModeW=stock.wrapModeW;
                atlas.anisoLevel=stock.anisoLevel;
                atlas.filterMode=stock.filterMode;
                atlas.mipMapBias=stock.mipMapBias;
                for(int slice=0;slice<stock.depth;slice++)
                    for(int mip=0;mip<stock.mipmapCount;mip++)
                        CopyMip(stock.GetPixelData<byte>(mip,slice),atlas.GetPixelData<byte>(mip,slice));
                for(int slice=0;slice<extra.Count;slice++)
                    for(int mip=0;mip<stock.mipmapCount;mip++)
                        CopyMip(extra[slice].GetPixelData<byte>(mip),atlas.GetPixelData<byte>(mip,stock.depth+slice));
                // Stock decal loading also reads the diffuse atlas on the CPU.
                atlas.Apply(false,false);
                return atlas;
            }
            catch { Object.Destroy(atlas); throw; }
        }

        private static void CopyMip(NativeArray<byte> source,NativeArray<byte> target)
        {
            if(!source.IsCreated || !target.IsCreated || source.Length==0 || source.Length!=target.Length)
                throw new InvalidOperationException("The native voxel mip data has an unexpected layout.");
            source.CopyTo(target);
        }

        private static void Bind(Texture2DArray diffuse,Texture2DArray specular,VoxelMaterial[] rows,int cursor)
        {
            VoxelMaterialResources.SetMaterialParamDatas(rows);
            VoxelMaterialResources.MaterialCount=cursor;
            ResourcesLoader.VOXEL_DIFFUSE=diffuse;
            Shader.SetGlobalTexture(DiffuseName,diffuse);
            Shader.SetGlobalTexture(SpecularName,specular);
            if(!HasBindings(diffuse,specular,rows) || VoxelMaterialResources.MaterialCount!=cursor)
                throw new InvalidOperationException("The native material bindings did not retain the published values.");
        }

        private static bool HasBindings(Texture2DArray? diffuse,Texture2DArray? specular,VoxelMaterial[] rows)
            => diffuse!=null && specular!=null
                && diffuse==ResourcesLoader.VOXEL_DIFFUSE && diffuse==Shader.GetGlobalTexture(DiffuseName)
                && specular==Shader.GetGlobalTexture(SpecularName)
                && ReferenceEquals(rows,VoxelMaterialResources.materialParamDatas);

        private sealed class MaterialRestorationException : InvalidOperationException
        {
            internal MaterialRestorationException(Exception publication,Exception restoration)
                : base("The native material bindings could not be restored.",new AggregateException(publication,restoration)) { }
        }
    }
}
