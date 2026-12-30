using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Common;
using Game;
using HarmonyLib;
using Manager;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using VoxelEngine;
using World;

namespace Sevo.Framework.Runtime
{
    internal static class ItemVisualResources
    {
        private const string BufferName = "WorldPropMeshDataBuffer";
        private const string DiffuseGlobalName = "WORLD_PROPS_DIFFUSE_TEX";
        private const string NormalGlobalName = "WORLD_PROPS_NORMAL_TEX";
        private const string SpecularGlobalName = "WORLD_PROPS_SPECULAR_TEX";
        private const int ClusterVertices = 42;
        private static readonly FieldInfo BufferField =
            AccessTools.DeclaredField(typeof(WorldPropsResources), "propMeshDataBuffer");
        private static readonly Dictionary<int, (Color32 Tint, ItemSurfaceMode Surface)> Tints =
            new Dictionary<int, (Color32, ItemSurfaceMode)>();
        private static readonly HashSet<int> CustomMaterialIds = new HashSet<int>();
        private static ComputeBuffer? originalBuffer;
        private static ComputeBuffer? expandedBuffer;
        private static Texture2DArray? originalDiffuse;
        private static Texture2DArray? originalNormal;
        private static Texture2DArray? originalSpecular;
        private static Texture2DArray? expandedDiffuse;
        private static Texture2DArray? expandedNormal;
        private static Texture2DArray? expandedSpecular;
        private static int flatNormalSlice = -1;
        private static int customDonorSubMaterialType;
        private static PropMeshData? tintedMaterial;
        private static PropMeshData? smoothTintedMaterial;
        private static PropMeshData? customDonorMaterial;
        private static bool tintedSupported;
        private static bool customMaterialsSupported;
        private static Action<string>? logInfo;

        internal static bool Enabled { get; private set; }
        internal static bool CustomMaterialsEnabled => Enabled && customMaterialsSupported;

        internal static void Install(Harmony harmony, bool allowTinted, bool allowCustomMaterials = false, Action<string>? logger = null)
        {
            var render = AccessTools.DeclaredMethod(typeof(ItemInstanceData), nameof(ItemInstanceData.SetRenderData),
                new[] { typeof(EvoRenderer), typeof(float), typeof(int), typeof(bool) });
            harmony.Patch(render, prefix: new HarmonyMethod(typeof(ItemVisualResources), nameof(ApplyTint)),
                finalizer: new HarmonyMethod(typeof(ItemVisualResources), nameof(RestoreTint)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(WorldPropsResources), nameof(WorldPropsResources.OnApplicationQuit)),
                prefix: new HarmonyMethod(typeof(ItemVisualResources), nameof(ReleaseBuffer)));
            tintedSupported = allowTinted;
            customMaterialsSupported = allowCustomMaterials;
            logInfo = logger;
            Enabled = true;
        }

        internal static void Disable()
        {
            Enabled = false;
            customMaterialsSupported = false;
            CustomMaterialIds.Clear();
        }

        internal sealed class MeshRow
        {
            internal readonly MeshBuffer Mesh;
            internal readonly Aabb RenderBounds;
            internal readonly Aabb ColliderBounds;
            internal readonly Color32 Tint;
            internal readonly ItemSurfaceMode Surface;
            internal readonly PropMeshData? MaterialOverride;
            internal readonly int[]? TriangleMaterialSlots;
            internal readonly IReadOnlyList<ItemVisualMaterial>? CustomMaterials;
            internal int FirstTriangle = -1;

            internal MeshRow(ItemVisualDefinition visual)
            {
                var mesh = visual.Mesh;
                if (!mesh.isReadable || mesh.subMeshCount != 1 || mesh.GetTopology(0) != MeshTopology.Triangles
                    || mesh.vertexCount < 3 || mesh.vertexCount > 4096 || mesh.GetIndexCount(0) is < 3 or > 12288)
                    throw new ArgumentException("Supply one readable triangle submesh with up to 4,096 vertices and 4,096 triangles.");

                Mesh = new MeshBuffer(mesh);
                var bounds = new Bounds(Mesh.vertices[0], Vector3.zero);
                foreach (var vertex in Mesh.vertices)
                {
                    ValidateVector(vertex, 16f);
                    bounds.Encapsulate(vertex);
                }
                if (bounds.size.sqrMagnitude < 0.000025f)
                    throw new ArgumentException("Item mesh must span at least 5 mm.");
                RenderBounds = new Aabb(bounds);

                var box = visual.ColliderBox;
                ValidateVector(box.min, 16f);
                ValidateVector(box.max, 16f);
                if (box.size.x < 0.005f || box.size.y < 0.005f || box.size.z < 0.005f)
                    throw new ArgumentException("Each box collider dimension must be at least 5 mm.");
                ColliderBounds = new Aabb(box);
                Tint = visual.Tint;
                Surface = visual.Surface;
                TriangleMaterialSlots = visual.TriangleMaterialSlots;
                CustomMaterials = visual.Materials;

                if (Surface == ItemSurfaceMode.Tinted) MaterialOverride = ReadTintedMaterial();
                else if (Surface == ItemSurfaceMode.TintedSmooth) MaterialOverride = ReadSmoothTintedMaterial();
                else if (Surface == ItemSurfaceMode.CustomMaterials)
                {
                    if (TriangleMaterialSlots == null || CustomMaterials == null
                        || TriangleMaterialSlots.Length != Mesh.triangles.Count / 3)
                        throw new ArgumentException("Custom item material slots must match triangle count.");
                    MaterialOverride = ReadCustomDonorMaterial();
                }

                if (Mesh.normals.Count != mesh.vertexCount || Mesh.tangents.Count != mesh.vertexCount
                    || Mesh.uv.Count != mesh.vertexCount)
                    throw new ArgumentException("Supply finite normals, tangents and UV0 for each item mesh vertex.");
                foreach (var normal in Mesh.normals) ValidateVector(normal, 1.001f);
                foreach (var tangent in Mesh.tangents) ValidateVector(new Vector3(tangent.x, tangent.y, tangent.z), 1.001f);
                foreach (var uv in Mesh.uv) ValidateVector(new Vector3(uv.x, uv.y, 0f), 128f);
            }

            private static void ValidateVector(Vector3 value, float limit)
            {
                if (!float.IsFinite(value.x) || !float.IsFinite(value.y) || !float.IsFinite(value.z)
                    || Mathf.Abs(value.x) > limit || Mathf.Abs(value.y) > limit || Mathf.Abs(value.z) > limit)
                    throw new ArgumentException("Item mesh or collider contains an invalid coordinate.");
            }

            internal int PaddedVertexCount => ((Mesh.triangles.Count + ClusterVertices - 1) / ClusterVertices) * ClusterVertices;

            internal PrefabData Apply(PrefabData stock)
            {
                stock.renderData.clusterStart = FirstTriangle;
                stock.renderData.clusterCount = PaddedVertexCount / ClusterVertices;
                stock.renderData.clusterStartLOD = 0;
                stock.renderData.clusterCountLOD = 0;
                stock.renderData.bounds = RenderBounds;
                if (MaterialOverride.HasValue) stock.renderData.pass = RenderablePass.worldItemOpaque;
                stock.renderData2 = default;
                stock.radius = RenderBounds.Radius;
                stock.colliderBounds = ColliderBounds;
                stock.useColliderBounds = true;
                stock.shape = ColliderShapeCommon.Shape.box;
                stock.triangleTreeId = 0;
                stock.collisionPointsTreeId = -1;
                return stock;
            }
        }

        private static PropMeshData ReadTintedMaterial()
        {
            if (!tintedSupported) throw new InvalidOperationException("The native tinted item surface contract is unavailable.");
            if (tintedMaterial.HasValue) return tintedMaterial.Value;
            var buffer = BufferField.GetValue(null) as ComputeBuffer;
            var shaderMaterial = AssetRepoStarSystem.Mat_WorldItem;
            var prefabs = ItemInstanceRenderResources.PrefabDatas;
            var donorId = (int)WorldPropCommon.WorldPropId.rockSmallA;
            if (buffer == null || !buffer.IsValid() || buffer.stride != Marshal.SizeOf<PropMeshData>()
                || !prefabs.IsCreated || donorId <= 0 || donorId >= prefabs.Length
                || shaderMaterial == null || shaderMaterial.shader == null || !shaderMaterial.shader.isSupported
                || shaderMaterial.shader.name != "Custom/WorldItemIndirect"
                || shaderMaterial.passCount <= (int)WorldItemShaderPass.forward)
                throw new InvalidOperationException("The live tinted world-item buffer or material is unavailable.");
            var donor = WorldPropsResources.worldPropsIndex[donorId];
            var render = prefabs[donorId].renderData;
            if (donor == null || donor.Id != WorldPropCommon.WorldPropId.rockSmallA || !render.IsValid
                || render.clusterStart < 0 || 3L * render.clusterStart + ClusterVertices > buffer.count)
                throw new InvalidOperationException("The native rock tint surface no longer has a valid world-item row.");
            var row = new PropMeshData[1];
            buffer.GetData(row, 0, render.clusterStart * 3, 1);
            if (row[0].materialType != WorldPropRenderType.rock)
                throw new InvalidOperationException("The native rock tint source changed material mode to " + row[0].materialType + ".");
            tintedMaterial = row[0];
            return row[0];
        }

        private static PropMeshData ReadSmoothTintedMaterial()
        {
            if (!tintedSupported) throw new InvalidOperationException("The native tinted item surface contract is unavailable.");
            if (smoothTintedMaterial.HasValue) return smoothTintedMaterial.Value;
            var buffer = BufferField.GetValue(null) as ComputeBuffer;
            var shaderMaterial = AssetRepoStarSystem.Mat_WorldItem;
            var prefabs = ItemInstanceRenderResources.PrefabDatas;
            var donorId = (int)WorldPropCommon.WorldPropId.ingot;
            if (buffer == null || !buffer.IsValid() || buffer.stride != Marshal.SizeOf<PropMeshData>()
                || !prefabs.IsCreated || donorId <= 0 || donorId >= prefabs.Length
                || shaderMaterial == null || shaderMaterial.shader == null || !shaderMaterial.shader.isSupported
                || shaderMaterial.shader.name != "Custom/WorldItemIndirect"
                || shaderMaterial.passCount <= (int)WorldItemShaderPass.forward)
                throw new InvalidOperationException("The live smooth tinted world-item buffer or material is unavailable.");
            var donor = WorldPropsResources.worldPropsIndex[donorId];
            var render = prefabs[donorId].renderData;
            if (donor == null || donor.Id != WorldPropCommon.WorldPropId.ingot || !render.IsValid
                || render.pass != RenderablePass.worldItemOpaque
                || render.clusterStart < 0 || 3L * render.clusterStart + ClusterVertices > buffer.count)
                throw new InvalidOperationException("The native ingot tint surface no longer has a valid world-item row.");
            var row = new PropMeshData[1];
            buffer.GetData(row, 0, render.clusterStart * 3, 1);
            if (row[0].materialType is WorldPropRenderType.transparent or WorldPropRenderType.grass
                or WorldPropRenderType.foliage or WorldPropRenderType.leaf or WorldPropRenderType.leafPine
                or WorldPropRenderType.fern or WorldPropRenderType.cutout or WorldPropRenderType.none
                or WorldPropRenderType.cutoutParam)
                throw new InvalidOperationException("The native ingot tint source is no longer opaque (" + row[0].materialType + ").");
            smoothTintedMaterial = row[0];
            return row[0];
        }

        private static PropMeshData ReadCustomDonorMaterial()
        {
            if (!customMaterialsSupported) throw new InvalidOperationException("The native custom item materials contract is unavailable.");
            if (customDonorMaterial.HasValue) return customDonorMaterial.Value;
            var buffer = BufferField.GetValue(null) as ComputeBuffer;
            var shaderMaterial = AssetRepoStarSystem.Mat_WorldItem;
            var prefabs = ItemInstanceRenderResources.PrefabDatas;
            if (buffer == null || !buffer.IsValid() || buffer.stride != Marshal.SizeOf<PropMeshData>()
                || !prefabs.IsCreated
                || shaderMaterial == null || shaderMaterial.shader == null || !shaderMaterial.shader.isSupported
                || shaderMaterial.shader.name != "Custom/WorldItemIndirect"
                || shaderMaterial.passCount <= (int)WorldItemShaderPass.forward)
                throw new InvalidOperationException("The live world-item buffer or material is unavailable.");

            var candidates = new[]
            {
                WorldPropCommon.WorldPropId.component_construction,
                WorldPropCommon.WorldPropId.plate,
                WorldPropCommon.WorldPropId.computer,
                WorldPropCommon.WorldPropId.ingot
            };
            var row = new PropMeshData[1];
            foreach (var cand in candidates)
            {
                int donorId = (int)cand;
                if (donorId <= 0 || donorId >= prefabs.Length) continue;
                var donor = WorldPropsResources.worldPropsIndex[donorId];
                var render = prefabs[donorId].renderData;
                if (donor == null || donor.Id != cand || !render.IsValid
                    || render.pass != RenderablePass.worldItemOpaque
                    || render.clusterStart < 0 || 3L * render.clusterStart + ClusterVertices > buffer.count)
                    continue;
                buffer.GetData(row, 0, render.clusterStart * 3, 1);
                if (row[0].materialType == WorldPropRenderType.diffuseWithAlphaEmissive)
                {
                    customDonorMaterial = row[0];
                    customDonorSubMaterialType = row[0].subMaterialType;
                    logInfo?.Invoke($"ItemVisualResources donor '{cand}': materialType={row[0].materialType} subMaterialType={row[0].subMaterialType} tex={row[0].textureID} spec={row[0].specularTexId} norm={row[0].normalTexId}");
                    return row[0];
                }
            }
            // Fallback to component_construction if present even if mode differs, logged explicitly.
            int ccId = (int)WorldPropCommon.WorldPropId.component_construction;
            if (ccId > 0 && ccId < prefabs.Length && prefabs[ccId].renderData.IsValid
                && 3L * prefabs[ccId].renderData.clusterStart + ClusterVertices <= buffer.count)
            {
                buffer.GetData(row, 0, prefabs[ccId].renderData.clusterStart * 3, 1);
                customDonorMaterial = row[0];
                customDonorSubMaterialType = row[0].subMaterialType;
                logInfo?.Invoke($"ItemVisualResources donor fallback 'component_construction': materialType={row[0].materialType} subMaterialType={row[0].subMaterialType} tex={row[0].textureID} spec={row[0].specularTexId} norm={row[0].normalTexId}");
                return row[0];
            }
            throw new InvalidOperationException("No valid opaque world-item donor row found for custom item materials.");
        }

        private readonly struct MaterialKey : IEquatable<MaterialKey>
        {
            private readonly string albedo;
            private readonly string normal;
            private readonly uint tint;
            private readonly byte metallic;
            private readonly byte smoothness;
            private readonly byte emission;
            private readonly bool mask;

            internal MaterialKey(ItemVisualMaterial mat, Color32[]? albedoPixels, Color32[]? normalPixels)
            {
                albedo = albedoPixels == null ? $"{mat.Color.r:X2}{mat.Color.g:X2}{mat.Color.b:X2}" : Digest(albedoPixels);
                normal = normalPixels == null ? "FLAT" : Digest(normalPixels);
                tint = (uint)(mat.Tint.r | (mat.Tint.g << 8) | (mat.Tint.b << 16));
                metallic = mat.Metallic;
                smoothness = mat.Smoothness;
                emission = mat.Emission;
                mask = mat.UseAlphaAsEmissionMask;
            }

            private static string Digest(Color32[] pixels)
            {
                using var sha = SHA256.Create();
                return Convert.ToBase64String(sha.ComputeHash(MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray()));
            }

            public bool Equals(MaterialKey other) =>
                tint == other.tint && metallic == other.metallic && smoothness == other.smoothness
                && emission == other.emission && mask == other.mask
                && albedo == other.albedo && normal == other.normal;

            public override bool Equals(object? obj) => obj is MaterialKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(albedo, normal, tint, metallic, smoothness, emission, mask);
        }

        private static bool IsSupportedAtlasFormat(GraphicsFormat fmt) => fmt is
            GraphicsFormat.RGBA_DXT5_UNorm or GraphicsFormat.RGBA_DXT5_SRGB
            or GraphicsFormat.RGBA_DXT1_UNorm or GraphicsFormat.RGBA_DXT1_SRGB
            or GraphicsFormat.R8G8B8A8_UNorm or GraphicsFormat.R8G8B8A8_SRGB;

        private static Texture2D EncodeSlice(Color32[] pixels, int width, int height, GraphicsFormat targetFormat, int targetMipCount)
        {
            bool isSrgb = GraphicsFormatUtility.IsSRGBFormat(targetFormat);
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: targetMipCount > 1, linear: !isSrgb);
            try
            {
                tex.SetPixels32(pixels);
                tex.Apply(updateMipmaps: targetMipCount > 1, makeNoLongerReadable: false);
                if (targetFormat is GraphicsFormat.RGBA_DXT5_UNorm or GraphicsFormat.RGBA_DXT5_SRGB
                    or GraphicsFormat.RGBA_DXT1_UNorm or GraphicsFormat.RGBA_DXT1_SRGB)
                {
                    tex.Compress(highQuality: true);
                }
                if (tex.graphicsFormat != targetFormat || tex.mipmapCount != targetMipCount)
                    throw new InvalidOperationException(
                        $"Encoded slice format/mips ({tex.graphicsFormat}/{tex.mipmapCount}) did not match atlas ({targetFormat}/{targetMipCount}).");
                return tex;
            }
            catch
            {
                UnityEngine.Object.Destroy(tex);
                throw;
            }
        }

        private static Texture2DArray ExpandArray(Texture2DArray stock, IReadOnlyList<Texture2D> extra, string label)
        {
            var flags = stock.mipmapCount > 1 ? TextureCreationFlags.MipChain : TextureCreationFlags.None;
            var mipLimit = new MipmapLimitDescriptor(!stock.ignoreMipmapLimit, stock.mipmapLimitGroup);
            var atlas = new Texture2DArray(stock.width, stock.height, stock.depth + extra.Count,
                stock.graphicsFormat, flags, stock.mipmapCount, mipLimit);
            try
            {
                atlas.name = "Keel_" + label;
                atlas.wrapModeU = stock.wrapModeU;
                atlas.wrapModeV = stock.wrapModeV;
                atlas.wrapModeW = stock.wrapModeW;
                atlas.anisoLevel = stock.anisoLevel;
                atlas.filterMode = stock.filterMode;
                atlas.mipMapBias = stock.mipMapBias;
                atlas.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                atlas.Apply(updateMipmaps: false, makeNoLongerReadable: false);

                for (int slice = 0; slice < stock.depth; slice++)
                    for (int mip = 0; mip < stock.mipmapCount; mip++)
                        Graphics.CopyTexture(stock, slice, mip, atlas, slice, mip);

                for (int i = 0; i < extra.Count; i++)
                    for (int mip = 0; mip < stock.mipmapCount; mip++)
                        Graphics.CopyTexture(extra[i], 0, mip, atlas, stock.depth + i, mip);

                return atlas;
            }
            catch
            {
                UnityEngine.Object.Destroy(atlas);
                throw;
            }
        }

        private static byte EmissionByte(byte emission, bool mask, byte alpha) =>
            (byte)((emission * (mask ? alpha : 255) + 127) / 255);

        private static Dictionary<int, (int Diff, int Spec, int Norm)[]>? ExpandCustomItemAtlases(
            IReadOnlyList<(int Id, MeshRow Mesh, PrefabData Stock)> visuals,
            out int resolvedFlatNormalSlice)
        {
            resolvedFlatNormalSlice = -1;
            if (!customMaterialsSupported) return null;

            bool needsCustom = false;
            bool needsSmooth = false;
            for (int i = 0; i < visuals.Count; i++)
            {
                if (visuals[i].Mesh.Surface == ItemSurfaceMode.CustomMaterials) needsCustom = true;
                else if (visuals[i].Mesh.Surface == ItemSurfaceMode.TintedSmooth) needsSmooth = true;
            }
            if (!needsCustom && !needsSmooth) return null;

            var stockDiff = Shader.GetGlobalTexture(DiffuseGlobalName) as Texture2DArray;
            var stockNorm = Shader.GetGlobalTexture(NormalGlobalName) as Texture2DArray;
            var stockSpec = Shader.GetGlobalTexture(SpecularGlobalName) as Texture2DArray;
            if (stockDiff == null || stockNorm == null || stockSpec == null)
            {
                logInfo?.Invoke("ItemVisualResources: WORLD_PROPS_* Texture2DArray globals missing; custom item materials skipped.");
                return null;
            }

            logInfo?.Invoke(
                $"ItemVisualResources WORLD_PROPS atlases: " +
                $"D={stockDiff.width}x{stockDiff.height}x{stockDiff.depth} mips={stockDiff.mipmapCount} fmt={stockDiff.graphicsFormat} read={stockDiff.isReadable} | " +
                $"N={stockNorm.width}x{stockNorm.height}x{stockNorm.depth} mips={stockNorm.mipmapCount} fmt={stockNorm.graphicsFormat} read={stockNorm.isReadable} | " +
                $"S={stockSpec.width}x{stockSpec.height}x{stockSpec.depth} mips={stockSpec.mipmapCount} fmt={stockSpec.graphicsFormat} read={stockSpec.isReadable}");

            if (customDonorMaterial.HasValue && stockDiff.isReadable && stockSpec.isReadable)
            {
                var d = customDonorMaterial.Value;
                if (d.textureID >= 0 && d.textureID < stockDiff.depth && d.specularTexId >= 0 && d.specularTexId < stockSpec.depth)
                {
                    var dp = stockDiff.GetPixels32(d.textureID, 0);
                    var sp = stockSpec.GetPixels32(d.specularTexId, 0);
                    int mid = (stockDiff.height / 2) * stockDiff.width + (stockDiff.width / 2);
                    logInfo?.Invoke($"ItemVisualResources donor center px: diffuse=({dp[mid].r},{dp[mid].g},{dp[mid].b},{dp[mid].a}) spec=({sp[mid].r},{sp[mid].g},{sp[mid].b},{sp[mid].a})");
                }
            }

            if (!IsSupportedAtlasFormat(stockDiff.graphicsFormat)
                || !IsSupportedAtlasFormat(stockNorm.graphicsFormat)
                || !IsSupportedAtlasFormat(stockSpec.graphicsFormat)
                || stockDiff.width != stockNorm.width || stockDiff.height != stockNorm.height
                || stockDiff.width != stockSpec.width || stockDiff.height != stockSpec.height)
            {
                logInfo?.Invoke("ItemVisualResources: unsupported WORLD_PROPS_* atlas format or mismatched dimensions; skipping atlas expansion.");
                return null;
            }

            int w = stockDiff.width;
            int h = stockDiff.height;
            int maxExtra = Math.Max(0, SystemInfo.maxTextureArraySlices - Math.Max(stockDiff.depth, Math.Max(stockNorm.depth, stockSpec.depth)));
            if (maxExtra < 1)
            {
                logInfo?.Invoke("ItemVisualResources: no free Texture2DArray slices remaining for custom item materials.");
                return null;
            }

            var extraDiff = new List<Texture2D>();
            var extraNorm = new List<Texture2D>();
            var extraSpec = new List<Texture2D>();
            var dedup = new Dictionary<MaterialKey, (int Diff, int Spec, int Norm)>();
            var normDedup = new Dictionary<string, int>(StringComparer.Ordinal);
            var perItemSlots = new Dictionary<int, (int Diff, int Spec, int Norm)[]>();

            try
            {
                // Slice 0 in extraNorm is always the clean flat tangent-space normal (0,0,+1) under both RGB & DXT5nm.
                var flatPixels = new Color32[w * h];
                Array.Fill(flatPixels, new Color32(128, 128, 255, 128));
                extraNorm.Add(EncodeSlice(flatPixels, w, h, stockNorm.graphicsFormat, stockNorm.mipmapCount));
                int flatIdx = stockNorm.depth;

                foreach (var row in visuals)
                {
                    if (row.Mesh.Surface != ItemSurfaceMode.CustomMaterials || row.Mesh.CustomMaterials == null)
                        continue;

                    var mats = row.Mesh.CustomMaterials;
                    var resolved = new (int Diff, int Spec, int Norm)[mats.Count];
                    for (int m = 0; m < mats.Count; m++)
                    {
                        var mat = mats[m];
                        Color32[]? albedoPx = null;
                        if (mat.Texture != null)
                        {
                            if (!mat.Texture.isReadable || mat.Texture.width != w || mat.Texture.height != h)
                                throw new InvalidOperationException($"Item texture '{mat.Texture.name}' must be readable {w}x{h}.");
                            albedoPx = mat.Texture.GetPixels32(0);
                        }
                        Color32[]? normPx = null;
                        if (mat.NormalMap != null)
                        {
                            if (!mat.NormalMap.isReadable || mat.NormalMap.width != w || mat.NormalMap.height != h)
                                throw new InvalidOperationException($"Item normal map '{mat.NormalMap.name}' must be readable {w}x{h}.");
                            normPx = mat.NormalMap.GetPixels32(0);
                        }

                        var key = new MaterialKey(mat, albedoPx, normPx);
                        if (dedup.TryGetValue(key, out var existing))
                        {
                            resolved[m] = existing;
                            continue;
                        }

                        if (extraDiff.Count >= maxExtra || extraSpec.Count >= maxExtra)
                            throw new InvalidOperationException("Exceeded maxTextureArraySlices while expanding WORLD_PROPS atlases.");

                        var diffPx = new Color32[w * h];
                        if (albedoPx != null)
                        {
                            int tr = mat.Tint.r, tg = mat.Tint.g, tb = mat.Tint.b;
                            for (int p = 0; p < diffPx.Length; p++)
                            {
                                var s = albedoPx[p];
                                diffPx[p] = new Color32(
                                    (byte)((s.r * tr + 127) / 255),
                                    (byte)((s.g * tg + 127) / 255),
                                    (byte)((s.b * tb + 127) / 255),
                                    EmissionByte(mat.Emission, mat.UseAlphaAsEmissionMask, s.a));
                            }
                        }
                        else
                        {
                            var c = new Color32(mat.Color.r, mat.Color.g, mat.Color.b,
                                EmissionByte(mat.Emission, mat.UseAlphaAsEmissionMask, 255));
                            Array.Fill(diffPx, c);
                        }

                        var specPx = new Color32[w * h];
                        Array.Fill(specPx, new Color32(mat.Metallic, mat.Smoothness, 0, 255));

                        int diffId = stockDiff.depth + extraDiff.Count;
                        int specId = stockSpec.depth + extraSpec.Count;
                        extraDiff.Add(EncodeSlice(diffPx, w, h, stockDiff.graphicsFormat, stockDiff.mipmapCount));
                        extraSpec.Add(EncodeSlice(specPx, w, h, stockSpec.graphicsFormat, stockSpec.mipmapCount));

                        int normId = flatIdx;
                        if (normPx != null)
                        {
                            string nHash;
                            using (var sha = SHA256.Create())
                                nHash = Convert.ToBase64String(sha.ComputeHash(MemoryMarshal.AsBytes(normPx.AsSpan()).ToArray()));
                            if (!normDedup.TryGetValue(nHash, out normId))
                            {
                                if (extraNorm.Count >= maxExtra)
                                    throw new InvalidOperationException("Exceeded maxTextureArraySlices for WORLD_PROPS_NORMAL_TEX.");
                                normId = stockNorm.depth + extraNorm.Count;
                                extraNorm.Add(EncodeSlice(normPx, w, h, stockNorm.graphicsFormat, stockNorm.mipmapCount));
                                normDedup.Add(nHash, normId);
                            }
                        }

                        var tuple = (diffId, specId, normId);
                        dedup.Add(key, tuple);
                        resolved[m] = tuple;
                    }
                    perItemSlots[row.Id] = resolved;
                }

                Texture2DArray? nextDiff = extraDiff.Count > 0 ? ExpandArray(stockDiff, extraDiff, "WorldPropsDiffuse") : null;
                Texture2DArray? nextSpec = extraSpec.Count > 0 ? ExpandArray(stockSpec, extraSpec, "WorldPropsSpecular") : null;
                Texture2DArray? nextNorm = extraNorm.Count > 0 ? ExpandArray(stockNorm, extraNorm, "WorldPropsNormal") : null;

                if (nextDiff != null)
                {
                    originalDiffuse = stockDiff;
                    expandedDiffuse = nextDiff;
                    Shader.SetGlobalTexture(DiffuseGlobalName, nextDiff);
                }
                if (nextSpec != null)
                {
                    originalSpecular = stockSpec;
                    expandedSpecular = nextSpec;
                    Shader.SetGlobalTexture(SpecularGlobalName, nextSpec);
                }
                if (nextNorm != null)
                {
                    originalNormal = stockNorm;
                    expandedNormal = nextNorm;
                    Shader.SetGlobalTexture(NormalGlobalName, nextNorm);
                }

                resolvedFlatNormalSlice = flatIdx;
                logInfo?.Invoke($"ItemVisualResources expanded WORLD_PROPS atlases: +{extraDiff.Count} diffuse/spec slices, +{extraNorm.Count} normal slices (flat={flatIdx}).");
                return perItemSlots;
            }
            catch (Exception ex)
            {
                logInfo?.Invoke("ItemVisualResources custom atlas expansion failed: " + ex.Message);
                return null;
            }
            finally
            {
                foreach (var t in extraDiff) UnityEngine.Object.Destroy(t);
                foreach (var t in extraNorm) UnityEngine.Object.Destroy(t);
                foreach (var t in extraSpec) UnityEngine.Object.Destroy(t);
            }
        }

        internal static void Bind(IReadOnlyList<(int Id, MeshRow Mesh, PrefabData Stock)> visuals)
        {
            if (visuals.Count == 0) return;
            var live = BufferField.GetValue(null) as ComputeBuffer;
            if (expandedBuffer != null)
            {
                if (!ReferenceEquals(live, expandedBuffer) || !expandedBuffer.IsValid())
                    throw new InvalidOperationException("The expanded item mesh buffer lost ownership.");
                return;
            }

            if (live == null || !live.IsValid() || live.stride != Marshal.SizeOf<PropMeshData>()
                || live.count == 0 || live.count % ClusterVertices != 0)
                throw new InvalidOperationException("The stock item mesh buffer is incompatible.");

            var customSlices = ExpandCustomItemAtlases(visuals, out int flatNormSlice);
            flatNormalSlice = flatNormSlice;

            int count = live.count;
            foreach (var row in visuals) count = checked(count + row.Mesh.PaddedVertexCount);
            var vertices = new PropMeshData[count];
            live.GetData(vertices, 0, 0, live.count);

            var cursor = live.count;
            foreach (var row in visuals)
            {
                row.Mesh.FirstTriangle = cursor / 3;
                if (row.Mesh.Surface == ItemSurfaceMode.CustomMaterials
                    && customSlices != null
                    && customSlices.TryGetValue(row.Id, out var slotMap)
                    && row.Mesh.TriangleMaterialSlots != null)
                {
                    var matType = customDonorMaterial?.materialType ?? WorldPropRenderType.diffuseWithAlphaEmissive;
                    for (var index = 0; index < row.Mesh.Mesh.triangles.Count; index++)
                    {
                        int slot = row.Mesh.TriangleMaterialSlots[index / 3];
                        var (dId, sId, nId) = slotMap[slot];
                        var tex = new WorldProp.TextureIds
                        {
                            textureId = dId,
                            specularTexId = sId,
                            normalTexId = nId
                        };
                        vertices[cursor + index] = new PropMeshData(row.Mesh.Mesh, index, tex, Vector3.zero, false,
                            matType, 0f, customDonorSubMaterialType, false);
                    }
                }
                else
                {
                    var material = row.Mesh.MaterialOverride ?? vertices[checked(row.Stock.renderData.clusterStart * 3)];
                    int normId = row.Mesh.Surface == ItemSurfaceMode.TintedSmooth && flatNormSlice >= 0
                        ? flatNormSlice
                        : material.normalTexId;
                    var tex = new WorldProp.TextureIds
                    {
                        textureId = material.textureID,
                        specularTexId = material.specularTexId,
                        normalTexId = normId
                    };
                    for (var index = 0; index < row.Mesh.Mesh.triangles.Count; index++)
                        vertices[cursor + index] = new PropMeshData(row.Mesh.Mesh, index, tex, Vector3.zero, false,
                            material.materialType, 0f, material.subMaterialType, false);
                }
                cursor += row.Mesh.PaddedVertexCount;
            }

            var replacement = new ComputeBuffer(count, live.stride);
            try
            {
                replacement.SetData(vertices);
                BufferField.SetValue(null, replacement);
                Shader.SetGlobalBuffer(BufferName, replacement);
            }
            catch
            {
                BufferField.SetValue(null, live);
                Shader.SetGlobalBuffer(BufferName, live);
                replacement.Dispose();
                throw;
            }
            originalBuffer = live;
            expandedBuffer = replacement;
            foreach (var row in visuals)
            {
                if (row.Mesh.Surface == ItemSurfaceMode.CustomMaterials)
                    CustomMaterialIds.Add(row.Id);
                else
                    Tints.Add(row.Id, (row.Mesh.Tint, row.Mesh.Surface));
            }
        }

        private static void ApplyTint(ref ItemInstanceData __instance, out (Color32 Primary, Color32 Secondary)? __state)
        {
            __state = null;
            if (__instance.itemType is WorldItemType.craftingParts or WorldItemType.ore or WorldItemType.ingot
                && CustomMaterialIds.Contains(__instance.prefabId) && ItemResources.Owns(__instance.prefabId))
            {
                __state = (__instance.color, __instance.colorSec);
                __instance.color = default;
                __instance.colorSec = default;
                return;
            }
            if (__instance.itemType is WorldItemType.craftingParts or WorldItemType.ore or WorldItemType.ingot
                && Tints.TryGetValue(__instance.prefabId, out var style) && ItemResources.Owns(__instance.prefabId))
            {
                __state = (__instance.color, __instance.colorSec);
                __instance.color = style.Tint;
                if (style.Surface is ItemSurfaceMode.Tinted or ItemSurfaceMode.TintedSmooth) __instance.colorSec = style.Tint;
            }
        }

        private static void RestoreTint(ref ItemInstanceData __instance, (Color32 Primary, Color32 Secondary)? __state)
        {
            if (!__state.HasValue) return;
            __instance.color = __state.Value.Primary;
            __instance.colorSec = __state.Value.Secondary;
        }

        private static void ReleaseBuffer()
        {
            if (expandedDiffuse != null)
            {
                if (originalDiffuse != null) Shader.SetGlobalTexture(DiffuseGlobalName, originalDiffuse);
                UnityEngine.Object.Destroy(expandedDiffuse);
                expandedDiffuse = null;
                originalDiffuse = null;
            }
            if (expandedNormal != null)
            {
                if (originalNormal != null) Shader.SetGlobalTexture(NormalGlobalName, originalNormal);
                UnityEngine.Object.Destroy(expandedNormal);
                expandedNormal = null;
                originalNormal = null;
            }
            if (expandedSpecular != null)
            {
                if (originalSpecular != null) Shader.SetGlobalTexture(SpecularGlobalName, originalSpecular);
                UnityEngine.Object.Destroy(expandedSpecular);
                expandedSpecular = null;
                originalSpecular = null;
            }
            flatNormalSlice = -1;
            if (expandedBuffer == null) return;
            // Stock owns the live buffer at quit. Dispose only the original buffer we retained.
            originalBuffer?.Dispose();
            originalBuffer = null;
            expandedBuffer = null;
            tintedMaterial = null;
            smoothTintedMaterial = null;
            customDonorMaterial = null;
            Tints.Clear();
            CustomMaterialIds.Clear();
        }
    }
}
