using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    internal sealed class PreparedAttachmentVisual
    {
        internal PreparedAttachmentVisual(Mesh mesh,WeaponAttachmentVisual? paintSource,Bounds? renderEnvelope,bool shiftToEnvelopeCenter=true)
        {
            Mesh = mesh;
            DefaultPaint = paintSource?.DefaultPaint;
            PreviewPaint = paintSource?.PreviewPaint;
            PaintRequiresCustomPalette = paintSource?.Materials != null;
            RenderEnvelope=renderEnvelope;
            ShiftToEnvelopeCenter=shiftToEnvelopeCenter;
        }

        internal PreparedAttachmentVisual(Mesh mesh,Color32? defaultPaint,Color32? previewPaint,Bounds? renderEnvelope)
        {
            Mesh = mesh;
            DefaultPaint = defaultPaint;
            PreviewPaint = previewPaint;
            PaintRequiresCustomPalette = false;
            RenderEnvelope = renderEnvelope;
            ShiftToEnvelopeCenter = false;
        }

        internal Mesh Mesh { get; set; }
        internal VoxelMaterial[]? Palette { get; set; }
        internal Color32? DefaultPaint { get; }
        internal Color32? PreviewPaint { get; }
        internal bool PaintRequiresCustomPalette { get; }
        internal Bounds? RenderEnvelope { get; }
        internal bool ShiftToEnvelopeCenter { get; }
    }

    internal static class AttachmentVisualResources
    {
        private const int MaxVertices = 4096;
        internal const int MaxTriangles = 2048;
        internal const int MaxBlockVertices = 16384;
        internal const int MaxBlockTriangles = 8192;

        internal static bool WithinBudget(bool block,int vertices,uint indices) =>
            vertices >= 3 && vertices <= (block ? MaxBlockVertices : MaxVertices)
            && indices >= 3 && indices % 3 == 0 && indices <= (block ? MaxBlockTriangles : MaxTriangles) * 3;

        private const float UvInset = 0.0001f;
        [ThreadStatic] private static Binding? active;
        private static FieldInfo? colliderMesh;

        internal static Mesh Prepare(WeaponAttachmentVisual visual,Brick template,string key,int[]? customSlots=null,Bounds? renderEnvelope=null,bool shiftToEnvelopeCenter=true)
        {
            var mesh = visual.Mesh;
            if (mesh == null || !mesh.isReadable || mesh.subMeshCount != 1
                || mesh.GetTopology(0) != MeshTopology.Triangles || !WithinBudget(visual.IsBlock,mesh.vertexCount,mesh.GetIndexCount(0)))
                throw new InvalidOperationException("Expected a readable triangle mesh with one submesh within the vertex and triangle limits.");

            var positions = mesh.vertices;
            var normals = mesh.normals;
            var tangents = mesh.tangents;
            var uv = mesh.uv;
            var uv2 = mesh.uv2;
            var colors = mesh.colors32;
            var indices = mesh.triangles;
            var slots = visual.TriangleMaterialSlots;
            if (normals.Length != positions.Length || tangents.Length != positions.Length || uv.Length != positions.Length
                || uv2.Length != 0 && uv2.Length != positions.Length || colors.Length != 0 && colors.Length != positions.Length
                || indices.Length % 3 != 0 || slots.Count != indices.Length / 3)
                throw new InvalidOperationException("Mesh channels or per-triangle material slots are incomplete.");

            var bounds = template.VoxelMesh.Mesh.bounds;
            // Section inputs are centered in authoring space. General block visuals are authored in brick-local space.
            var renderOffset = renderEnvelope.HasValue && shiftToEnvelopeCenter ? renderEnvelope.Value.center : Vector3.zero;
            var toleratedBounds = renderEnvelope is { } bay
                ? (shiftToEnvelopeCenter ? new Bounds(Vector3.zero, bay.size) : bay)
                : bounds;
            if(renderEnvelope==null || !shiftToEnvelopeCenter) toleratedBounds.Expand(0.0002f);
            for (int index = 0; index < positions.Length; index++)
            {
                var tangent = tangents[index];
                if (!Finite(positions[index]) || !toleratedBounds.Contains(positions[index])
                    || !Finite(normals[index]) || !UnitLength(normals[index].sqrMagnitude)
                    || !Finite(new Vector3(tangent.x,tangent.y,tangent.z))
                    || !UnitLength(tangent.x*tangent.x+tangent.y*tangent.y+tangent.z*tangent.z)
                    || tangent.w != -1f && tangent.w != 1f || !NormalizedUv(uv[index])
                    || uv2.Length != 0 && (!Finite(uv2[index].x) || !Finite(uv2[index].y)))
                    throw new InvalidOperationException("A vertex has invalid channels or exceeds the permitted render envelope.");
            }

            var materials = template.VoxelMaterials;
            var baked = VoxelMaterialResources.materialParamDatas;
            int[]? fallbackSlots = null;
            if (visual.Materials is { } palette)
            {
                if (palette.Count is < 1 or > AttachmentMaterialResources.MaxPaletteSize)
                    throw new InvalidOperationException("The custom material palette is empty or exceeds the per-visual limit.");
                fallbackSlots = new int[palette.Count];
                for (int index = 0; index < palette.Count; index++)
                {
                    var mat = palette[index];
                    int slot = mat?.FallbackMaterialSlot ?? -1;
                    if ((uint)slot >= materials.Length || (mat?.UseTemplateMaterial != true && !IsStaticOpaque(materials[slot],baked)))
                        throw new InvalidOperationException("A custom material does not declare a supported baked fallback slot.");
                    fallbackSlots[index] = slot;
                }
            }
            for (int triangle = 0; triangle < slots.Count; triangle++)
            {
                int start = triangle * 3;
                int a = indices[start], b = indices[start+1], c = indices[start+2];
                if ((uint)a >= positions.Length || (uint)b >= positions.Length || (uint)c >= positions.Length
                    || Vector3.Cross(positions[b]-positions[a],positions[c]-positions[a]).sqrMagnitude <= 1e-16f)
                    throw new InvalidOperationException("A triangle has invalid indices or zero area.");
                int slot = slots[triangle];
                if (fallbackSlots!=null ? (uint)slot >= fallbackSlots.Length
                    : (uint)slot >= materials.Length || !IsStaticOpaque(materials[slot],baked))
                    throw new InvalidOperationException("A triangle requests an unavailable or unsupported baked opaque material slot.");
            }

            var vertices = new List<Vector3>(positions.Length);
            var newNormals = new List<Vector3>(positions.Length);
            var newTangents = new List<Vector4>(positions.Length);
            var newUv = new List<Vector2>(positions.Length);
            var newUv2 = new List<Vector2>(positions.Length);
            var newColors = new List<Color32>(positions.Length);
            var verticesBySlot = new Dictionary<(int vertex,int slot),int>();
            for (int corner = 0; corner < indices.Length; corner++)
            {
                int index = indices[corner];
                int slot = slots[corner/3];
                if (fallbackSlots!=null) slot = (customSlots ?? fallbackSlots)[slot];
                if (!verticesBySlot.TryGetValue((index,slot),out int encoded))
                {
                    encoded = vertices.Count;
                    verticesBySlot.Add((index,slot),encoded);
                    vertices.Add(positions[index]+renderOffset);
                    newNormals.Add(normals[index]);
                    newTangents.Add(tangents[index]);
                    newUv.Add(new Vector2(slot+Mathf.Lerp(UvInset,1f-UvInset,uv[index].x),uv[index].y));
                    newUv2.Add(uv2.Length==0 ? Vector2.zero : uv2[index]);
                    newColors.Add(colors.Length==0 ? new Color32(255,255,255,255) : colors[index]);
                }
                indices[corner] = encoded;
            }

            var owned = new Mesh { name = "Keel attachment visual " + key };
            try
            {
                owned.SetVertices(vertices);
                owned.SetNormals(newNormals);
                owned.SetTangents(newTangents);
                owned.SetUVs(0,newUv);
                owned.SetUVs(1,newUv2);
                owned.SetColors(newColors);
                owned.SetTriangles(indices,0,calculateBounds:false);
                // The native collider fallback and BrickProperties both consume these bounds.
                owned.bounds = renderEnvelope.HasValue && !shiftToEnvelopeCenter ? renderEnvelope.Value : bounds;
                return owned;
            }
            catch
            {
                UnityEngine.Object.Destroy(owned);
                throw;
            }
        }

        internal static Mesh PrepareTemplateMesh(Mesh mesh,Brick template,string key,Bounds renderEnvelope)
        {
            if (mesh == null || !mesh.isReadable || mesh.subMeshCount != 1
                || mesh.GetTopology(0) != MeshTopology.Triangles || !WithinBudget(true,mesh.vertexCount,mesh.GetIndexCount(0)))
                throw new InvalidOperationException("Expected a readable template triangle mesh with one submesh within the block vertex and triangle limits.");

            var positions = mesh.vertices;
            var normals = mesh.normals;
            var tangents = mesh.tangents;
            var uv = mesh.uv;
            var uv2 = mesh.uv2;
            var colors = mesh.colors32;
            var indices = mesh.triangles;
            if (normals.Length != positions.Length || tangents.Length != positions.Length || uv.Length != positions.Length
                || uv2.Length != 0 && uv2.Length != positions.Length || colors.Length != 0 && colors.Length != positions.Length
                || indices.Length % 3 != 0)
                throw new InvalidOperationException("Template mesh channels are incomplete.");

            var toleratedBounds = renderEnvelope;
            toleratedBounds.Expand(0.0002f);
            for (int index = 0; index < positions.Length; index++)
            {
                var tangent = tangents[index];
                if (!Finite(positions[index]) || !toleratedBounds.Contains(positions[index])
                    || !Finite(normals[index]) || !UnitLength(normals[index].sqrMagnitude)
                    || !Finite(new Vector3(tangent.x,tangent.y,tangent.z))
                    || !UnitLength(tangent.x*tangent.x+tangent.y*tangent.y+tangent.z*tangent.z)
                    || tangent.w != -1f && tangent.w != 1f
                    || !Finite(uv[index].x) || !Finite(uv[index].y)
                    || uv2.Length != 0 && (!Finite(uv2[index].x) || !Finite(uv2[index].y)))
                    throw new InvalidOperationException("A template mesh vertex has invalid channels or exceeds the permitted render envelope.");
            }

            var materials = template.VoxelMaterials;
            if (materials == null || materials.Length == 0)
                throw new InvalidOperationException("The stock template does not expose any voxel materials.");
            int triangleCount = indices.Length / 3;
            for (int triangle = 0; triangle < triangleCount; triangle++)
            {
                int start = triangle * 3;
                int a = indices[start], b = indices[start+1], c = indices[start+2];
                if ((uint)a >= positions.Length || (uint)b >= positions.Length || (uint)c >= positions.Length
                    || Vector3.Cross(positions[b]-positions[a],positions[c]-positions[a]).sqrMagnitude <= 1e-16f)
                    throw new InvalidOperationException("A template mesh triangle has invalid indices or zero area.");
                int faceId = Mathf.FloorToInt((uv[a].x + uv[b].x + uv[c].x) / 3f);
                if (faceId < 0 || faceId >= materials.Length)
                    throw new InvalidOperationException($"A template mesh triangle requests out-of-range face ID {faceId} (template has {materials.Length} materials).");
            }

            var owned = new Mesh { name = "Keel connector visual " + key };
            try
            {
                var newUv2 = uv2.Length == 0 ? new Vector2[positions.Length] : uv2;
                var newColors = colors.Length == 0 ? Enumerable.Repeat(new Color32(255,255,255,255), positions.Length).ToArray() : colors;
                owned.SetVertices(positions);
                owned.SetNormals(normals);
                owned.SetTangents(tangents);
                owned.SetUVs(0, uv);
                owned.SetUVs(1, newUv2);
                owned.SetColors(newColors);
                owned.SetTriangles(indices, 0, calculateBounds:false);
                owned.bounds = renderEnvelope;
                return owned;
            }
            catch
            {
                UnityEngine.Object.Destroy(owned);
                throw;
            }
        }

        private static bool IsStaticOpaque(VoxelMaterial material,VoxelMaterial[] baked) =>
            (uint)material.Id < baked.Length && baked[material.Id].Id==material.Id
            && material.dynDataVert==DynData_Vert.none && material.dynDataPixel==DynData_Pixel.none
            && material.AlphaMode is AlphaMode.noAlpha or AlphaMode.glowPaint or AlphaMode.glowDiffuse;

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        private static bool UnitLength(float square) => square >= 0.98f && square <= 1.02f;
        private static bool NormalizedUv(Vector2 uv) => uv.x >= 0f && uv.x <= 1f && uv.y >= 0f && uv.y <= 1f;

        internal static void Install(Harmony harmony)
        {
            colliderMesh = AccessTools.Field(typeof(VoxelItemCollider),"Mesh")
                ?? throw new InvalidOperationException("The native collider mesh field is unavailable.");
            var constructor = typeof(VoxelMesh).GetConstructor(new[]
            {
                typeof(string),typeof(Brick),typeof(float),typeof(ResizeMode),typeof(bool),typeof(bool)
            }) ?? throw new InvalidOperationException("The native mesh constructor is unavailable.");
            harmony.Patch(constructor,transpiler:new HarmonyMethod(typeof(AttachmentVisualResources),nameof(SubstituteRenderMeshes)));
        }

        private static IEnumerable<CodeInstruction> SubstituteRenderMeshes(IEnumerable<CodeInstruction> instructions)
        {
            var body = instructions.ToList();
            var main = AccessTools.Field(typeof(VoxelMesh),nameof(VoxelMesh.Mesh));
            var preview = AccessTools.Field(typeof(VoxelMesh),nameof(VoxelMesh.MeshPreview));
            var mainStores = body.Where(i=>i.opcode==OpCodes.Stfld && Equals(i.operand,main)).ToArray();
            var previewStores = body.Where(i=>i.opcode==OpCodes.Stfld && Equals(i.operand,preview)).ToArray();
            if (mainStores.Length!=1 || previewStores.Length!=2 || body.IndexOf(mainStores[0])>=body.IndexOf(previewStores[0]))
                throw new InvalidOperationException("The live native mesh stores are incompatible.");

            InsertBeforeStore(body,previewStores[0],nameof(SelectPreview));
            InsertBeforeStore(body,mainStores[0],nameof(SelectMesh));
            return body;
        }

        private static void InsertBeforeStore(List<CodeInstruction> body,CodeInstruction store,string selector)
        {
            // Harmony's label list exposes a Mono mscorlib type outside the runtime's netstandard surface.
            var labels = AccessTools.Field(typeof(CodeInstruction),"labels")?.GetValue(store) as System.Collections.ICollection;
            if (labels?.Count!=0 || store.blocks.Count!=0)
                throw new InvalidOperationException("Native control flow enters a mesh store directly.");
            int index = body.IndexOf(store);
            body.Insert(index,new CodeInstruction(OpCodes.Ldarg_2));
            body.Insert(index+1,new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(AttachmentVisualResources),selector)));
        }

        private static Mesh? SelectMesh(Mesh? native,Brick owner) =>
            active is { } binding && ReferenceEquals(binding.Brick,owner) ? binding.Mesh : native;
        private static Mesh? SelectPreview(Mesh? native,Brick owner) =>
            active is { } binding && ReferenceEquals(binding.Brick,owner) ? null : native;

        internal static void Load(Brick brick,Brick template,PreparedAttachmentVisual visual,StockRepeatUse repeatUse,Brick? ownedRepeat,bool allowCustomCollider=false)
        {
            if (active!=null) throw new InvalidOperationException("Managed mesh resource loads cannot be nested.");
            var mesh=visual.Mesh;
            if(visual.Palette!=null && Array.Exists(visual.Palette,material=>material.paintMode==PaintMode.on))
            {
                brick.canPaint=true;
                // Keel palettes use diffuse-colored emission. Use the ordinary paint tool color.
                brick.hasGlowPaint=false;
            }
            active = new Binding(brick,mesh);
            try { StockTemplateResources.Load(brick,template,repeatUse:repeatUse,ownedRepeat:ownedRepeat,visualMaterials:visual.Palette,allowCustomGeometry:allowCustomCollider); }
            finally { active = null; }

            if (!ReferenceEquals(brick.VoxelMesh.Mesh,mesh) || brick.VoxelMesh.MeshPreview==null
                || ReferenceEquals(brick.VoxelMesh.MeshPreview,mesh)
                || colliderMesh==null
                || !ReferenceEquals(colliderMesh.GetValue(brick.VoxelCollider),colliderMesh.GetValue(template.VoxelCollider))
                || !brick.VoxelCollider.bounds.Equals(FunctionalStockTemplate.ExpectedColliderBounds(brick) ?? StorageConnectorRegistration.ExpectedColliderBounds(brick) ?? template.VoxelCollider.bounds))
                throw new InvalidOperationException("Native loading did not preserve the managed render and stock collider contracts.");

            if (visual.RenderEnvelope is { } previewBounds) brick.VoxelMesh.MeshPreview.bounds=previewBounds;

            if (!visual.PaintRequiresCustomPalette || visual.Palette != null)
            {
                if (visual.DefaultPaint is { } defaultPaint) brick.defaultPaint = defaultPaint;
                if (visual.PreviewPaint is { } previewPaint) brick.PreviewPaint = previewPaint;
            }
        }

        private sealed class Binding
        {
            internal Binding(Brick brick,Mesh mesh) { Brick=brick; Mesh=mesh; }
            internal Brick Brick { get; }
            internal Mesh Mesh { get; }
        }
    }
}
