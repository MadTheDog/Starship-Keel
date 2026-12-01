using System;
using System.Collections.Generic;
using HarmonyLib;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine;
using World;
using World.Terrain;

namespace Sevo.Framework.Runtime
{
    public enum TerrainEditOperation { CutAbove, FillBelow }
    public enum TerrainEditResult
    {
        Unavailable, InvalidBrush, NoTerrainHit, TerrainNotReady, FrameBudgetUsed, NoChange, Queued, Failed,
        MaterialUnavailable
    }

    /// <summary>Bounded planar edits of resident native terrain in a managed solo world.</summary>
    public static class TerrainEditService
    {
        public const float MaximumRadius = 4f;
        private const int MaximumNodes = 8;
        private static Action<string>? warn;
        private static bool enabled;
        private static bool asteroidsEnabled;
        private static bool reportPreflight;
        private static int lastEditFrame = -1;
        private static Action<OctreeNodeData, float3, float>? accumulateDamage;
        private static RemoveGrassAction? removeGrass;

        private delegate void RemoveGrassAction(Vector3l systemPoint, ref OctreeNodeData node);

        public static bool IsAvailable => enabled && WorldSurfaceQuery.IsAvailable;
        public static bool IsAsteroidEditingAvailable => IsAvailable && asteroidsEnabled;

        internal static void EnableAsteroids() => asteroidsEnabled = true;
        internal static void DisableAsteroids() => asteroidsEnabled = false;

        internal static void Enable(Action<string> logWarning)
        {
            warn = logWarning;
            var damageMethod = AccessTools.DeclaredMethod(typeof(OctreeNodeResources), "AccumulateDamage",
                new[] { typeof(OctreeNodeData), typeof(float3), typeof(float) });
            accumulateDamage = damageMethod != null
                ? (Action<OctreeNodeData, float3, float>)Delegate.CreateDelegate(typeof(Action<OctreeNodeData, float3, float>), damageMethod)
                : null;
            var grassMethod = AccessTools.DeclaredMethod(typeof(PropNodeItems), nameof(PropNodeItems.RemoveGrassAndPlants),
                new[] { typeof(Vector3l), typeof(OctreeNodeData).MakeByRefType() });
            if (grassMethod?.ReturnType == typeof(void))
                removeGrass = (RemoveGrassAction)Delegate.CreateDelegate(typeof(RemoveGrassAction), grassMethod);
            else if (grassMethod?.ReturnType == typeof(bool))
            {
                var typed = (RemoveGrassBoolFunc)Delegate.CreateDelegate(typeof(RemoveGrassBoolFunc), grassMethod);
                removeGrass = (Vector3l point, ref OctreeNodeData node) => _ = typed(point, ref node);
            }
            else
                removeGrass = null;
            enabled = true;
            reportPreflight = Environment.GetEnvironmentVariable("SEVO_KEEL_TERRAIN_EDIT_DIAGNOSTICS") == "1";
            lastEditFrame = -1;
        }

        private delegate bool RemoveGrassBoolFunc(Vector3l systemPoint, ref OctreeNodeData node);

        internal static void Disable()
        {
            enabled = false;
            asteroidsEnabled = false;
            accumulateDamage = null;
            removeGrass = null;
            warn = null;
        }

        /// <summary>Uses a fresh stock ray hit as the brush centre. The plane offset is in metres along its normal.</summary>
        /// <remarks>Queued means the density was changed and the native geometry and save work were scheduled.
        /// Call from the main thread in a native-container-safe phase. Positive offset moves the plane along its normal.
        /// Only resident mixed-geometry nodes can be edited by this preview.</remarks>
        public static TerrainEditResult ApplyPlane(Vector3 rayOrigin, Vector3 rayDirection, float rayDistance,
            Vector3 planeNormal, float planeOffset, float radius, TerrainEditOperation operation,
            ParentEntity? ignoreGrid = null)
            => ApplyPlaneCore(rayOrigin, rayDirection, rayDistance, planeNormal, planeOffset, radius, operation, null, ignoreGrid);

        /// <summary>Fills below a plane and uses the registered material for newly solid samples.</summary>
        public static TerrainEditResult ApplyPlaneFillWithMaterial(Vector3 rayOrigin, Vector3 rayDirection, float rayDistance,
            Vector3 planeNormal, float planeOffset, float radius, string materialKey, ParentEntity? ignoreGrid = null)
            => string.IsNullOrWhiteSpace(materialKey) ? TerrainEditResult.MaterialUnavailable
                : ApplyPlaneCore(rayOrigin, rayDirection, rayDistance, planeNormal, planeOffset, radius,
                    TerrainEditOperation.FillBelow, materialKey, ignoreGrid);

        private static TerrainEditResult ApplyPlaneCore(Vector3 rayOrigin, Vector3 rayDirection, float rayDistance,
            Vector3 planeNormal, float planeOffset, float radius, TerrainEditOperation operation, string? materialKey,
            ParentEntity? ignoreGrid)
        {
            if (!IsAvailable) return TerrainEditResult.Unavailable;
            float normalLength = planeNormal.magnitude;
            if (!float.IsFinite(normalLength) || normalLength < 0.00001f || !float.IsFinite(radius)
                || radius <= 0f || radius > MaximumRadius || !float.IsFinite(planeOffset)
                || Mathf.Abs(planeOffset) >= radius
                || operation is not (TerrainEditOperation.CutAbove or TerrainEditOperation.FillBelow))
                return TerrainEditResult.InvalidBrush;

            var query = WorldSurfaceQuery.RaycastNative(rayOrigin, rayDirection, rayDistance, false,
                out var hit, out _, ignoreGrid);
            if (query == WorldSurfaceQueryResult.Unavailable) return TerrainEditResult.Unavailable;
            if (query == WorldSurfaceQueryResult.InvalidRay) return TerrainEditResult.InvalidBrush;
            if (query != WorldSurfaceQueryResult.Hit || hit.type != VoxelRaycastHit.Type.newTerrain)
                return TerrainEditResult.NoTerrainHit;

            byte? registeredMaterial = null;
            if (materialKey != null)
            {
                if (!TerrainMaterialRegistration.TryGetId(materialKey, out byte id))
                    return TerrainEditResult.MaterialUnavailable;
                registeredMaterial = id;
            }

            if (lastEditFrame == Time.frameCount) return TerrainEditResult.FrameBudgetUsed;
            lastEditFrame = Time.frameCount;

            try
            {
                return ApplyResidentPlane(hit, planeNormal / normalLength, planeOffset, radius,
                    operation == TerrainEditOperation.FillBelow, registeredMaterial);
            }
            catch (Exception exception)
            {
                enabled = false;
                warn?.Invoke("Terrain edits disabled after a native operation failed: " + exception.Message);
                return TerrainEditResult.Failed;
            }
        }

        private static TerrainEditResult ApplyResidentPlane(VoxelRaycastHit hit, Vector3 worldNormal,
            float planeOffset, float radius, bool fill, byte? registeredMaterial)
        {
            var table = OctreeNodeResources.OctreeNodeDatas;
            if (!OctreeNodeResources.saveParsed || !table.IsCreated || hit.elementId <= 0 || hit.elementId >= table.Length)
                return TerrainEditResult.TerrainNotReady;

            var selected = table[hit.elementId];
            bool asteroid = selected.planetGenerationId == 0 && selected.asteroidId > 0;
            if (selected.transformId != hit.transformId
                || (asteroid ? !IsAsteroidEditingAvailable || !IsEditableAsteroid(selected)
                    : selected.planetGenerationId == 0 || selected.asteroidId != 0)
                || !IsResident(selected) || selected.ultimateParentId <= 0 || selected.ultimateParentId >= table.Length
                || hit.TransformData.scale != 1f)
                return TerrainEditResult.TerrainNotReady;

            var root = table[selected.ultimateParentId];
            Vector3 centre = (Vector3)selected.position + hit.localPoint;
            Vector3 normal = Quaternion.Inverse(hit.TransformData.rotation) * worldNormal;
            var radiusVector = radius * Vector3.one;
            if (!root.DensityBoundsTight.Contains(centre - radiusVector)
                || !root.DensityBoundsTight.Contains(centre + radiusVector))
                return TerrainEditResult.TerrainNotReady;

            using var ids = new NativeList<int>(Allocator.Temp);
            root.GetOverlappingNodes(centre, ids, selected.ultimateParentId, radius);
            var nodes = new List<PreparedNode>(MaximumNodes);
            var densityIds = new HashSet<int>();
            try
            {
                VoxelNodeData fillMaterial = fill
                    ? ReadFillMaterial(selected, hit.localPoint, hit.localNormal)
                    : default;
                if (registeredMaterial is byte materialId) fillMaterial.texId0 = fillMaterial.texId1 = materialId;
                if (fill && (fillMaterial.Density >= 0f || !IsMaterialAvailable(fillMaterial)))
                    return TerrainEditResult.TerrainNotReady;

                foreach (int id in ids)
                {
                    if (id <= 0 || id >= table.Length) return TerrainEditResult.TerrainNotReady;
                    var node = table[id];
                    if (!float.IsFinite(node.VoxelSize) || node.VoxelSize <= 0f) return TerrainEditResult.TerrainNotReady;
                    if (!OctreeNodeResources.ShouldSaveNode((int)node.VoxelSize)) continue;
                    if (!DensityLatticeTouches(node, centre, radius)) continue;
                    if (nodes.Count == MaximumNodes || !IsResident(node) || (id != selected.ultimateParentId && node.ultimateParentId != selected.ultimateParentId)
                        || node.planetGenerationId != selected.planetGenerationId || node.asteroidId != selected.asteroidId
                        || (asteroid && node.transformId != selected.transformId) || !densityIds.Add(node.densitiesId))
                    {
                        if (reportPreflight)
                        {
                            reportPreflight = false;
                            warn?.Invoke($"Terrain edit preflight rejected node {id} (selected {hit.elementId}, voxel {node.VoxelSize}, state {node.geoState}, density slot {node.densitiesId}, computed {node.densityComputed}, busy {node.isJobStarted}, accepted nodes {nodes.Count}).");
                        }
                        return TerrainEditResult.TerrainNotReady;
                    }
                    var prepared = new PreparedNode(id, node);
                    nodes.Add(prepared);
                    prepared.Stage(centre, normal, planeOffset, radius, fill, fillMaterial);
                }

                if (!densityIds.Contains(selected.densitiesId))
                    return TerrainEditResult.TerrainNotReady;

                var changed = nodes.FindAll(node => node.Changed);
                if (changed.Count == 0) return TerrainEditResult.NoChange;

                // The stock queues consume the live density only later on the game thread.
                TerrainEditBatch.Commit(changed, node => node.Queue(), node => node.Write(),
                    node => node.Restore(), node => node.Description);
                foreach (var prepared in changed)
                    prepared.PersistDamage();
                foreach (var prepared in changed)
                {
                    try { prepared.RefreshProps(hit.SystemPosition); }
                    catch (Exception exception)
                    {
                        enabled = false;
                        warn?.Invoke("Terrain density committed and scheduled. Terrain edits disabled after stock prop refresh failed at "
                            + prepared.Description + ": " + exception.Message);
                        break;
                    }
                }
                return TerrainEditResult.Queued;
            }
            finally
            {
                foreach (var node in nodes) node.Dispose();
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool IsEditableAsteroid(OctreeNodeData node)
        {
            var rows = AsteroidResources.datas;
            if (!rows.IsCreated || node.asteroidId >= rows.Length) return false;
            var asteroid = rows[node.asteroidId];
            return asteroid.guid != 0 && !asteroid.isBaked
                && asteroid.transformId == node.transformId && asteroid.parentNodeId == node.ultimateParentId;
        }

        private static bool DensityLatticeTouches(OctreeNodeData node, Vector3 centre, float radius)
        {
            Vector3 relativeCentre = (Vector3)node.position - centre;
            Vector3 first = relativeCentre + (Vector3)node.GetPosition(0, 0, 0);
            int width = TerrainDensityLayout.DensityWidth;
            float spacing = node.VoxelSize;
            int x = TerrainEditMath.ClosestLatticeIndex(-first.x, spacing, width);
            int y = TerrainEditMath.ClosestLatticeIndex(-first.y, spacing, width);
            int z = TerrainEditMath.ClosestLatticeIndex(-first.z, spacing, width);
            Vector3 offset = relativeCentre + (Vector3)node.GetPosition(x, y, z);
            return offset.sqrMagnitude < radius * radius;
        }

        private static bool IsResident(OctreeNodeData node)
            => node.densityComputed && !node.isJobStarted && node.geoState == NodeGeoState.hasGeo
                && node.densitiesId > 0 && node.densitiesId < OctreeNodeResources.voxelNodeDatas.Length / TerrainDensityLayout.DensityCount
                && float.IsFinite(node.VoxelSize) && node.VoxelSize > 0f && node.treeGuid != 0;

        private static VoxelNodeData ReadFillMaterial(OctreeNodeData node, Vector3 hit, Vector3 normal)
        {
            Vector3 sample = hit / node.VoxelSize - normal * 0.5f;
            int GridIndex(float value) => Mathf.Clamp(Mathf.FloorToInt(value) + TerrainDensityLayout.DensityHalfWidth,
                0, TerrainDensityLayout.DensityWidth - 1);
            int index = VoxelNodeData.ToDensityId(GridIndex(sample.x), GridIndex(sample.y), GridIndex(sample.z));
            return OctreeNodeResources.voxelNodeDatas[node.densitiesId * TerrainDensityLayout.DensityCount + index];
        }

        private static bool IsMaterialAvailable(VoxelNodeData material)
            => material.texId0 < World.WorldTerrainResources.TerrainMaterialDatas.Length
                && material.texId1 < World.WorldTerrainResources.TerrainMaterialDatas.Length;

        private sealed class PreparedNode : IDisposable
        {
            private readonly int id;
            private OctreeNodeData node;
            private NativeArray<VoxelNodeData> samples;
            private NativeArray<VoxelNodeData> originals;
            private List<(float3 Position, float Delta)>? damageDeltas;
            internal string Description => $"node {id} tree={node.treeGuid:x16} density={node.densitiesId}";
            internal bool Changed { get; private set; }

            internal PreparedNode(int id, OctreeNodeData node)
            {
                this.id = id;
                this.node = node;
                samples = new NativeArray<VoxelNodeData>(TerrainDensityLayout.DensityCount, Allocator.Temp);
            }

            internal void Stage(Vector3 centre, Vector3 normal, float planeOffset, float radius,
                bool fill, VoxelNodeData fillMaterial)
            {
                OctreeNodeResources.CopyDensityDataToArray(node.densitiesId, samples);
                float scale = node.VoxelSize;
                Vector3 relativeCentre = (Vector3)node.position - centre;
                int width = TerrainDensityLayout.DensityWidth;
                for (int z = 0; z < width; z++)
                for (int y = 0; y < width; y++)
                for (int x = 0; x < width; x++)
                {
                    float3 localSample = node.GetPosition(x, y, z);
                    Vector3 offset = relativeCentre + (Vector3)localSample;
                    if (offset.sqrMagnitude >= radius * radius) continue;
                    int index = VoxelNodeData.ToDensityId(x, y, z);
                    var original = samples[index];
                    var next = original;
                    float density = TerrainEditMath.Combine(original.Density,
                        (offset.magnitude - radius) / scale, (Vector3.Dot(offset, normal) - planeOffset) / scale, fill);
                    next.Density = density;
                    if (next.density == original.density) continue;
                    if (fill && original.density >= 0 && next.density < 0)
                    {
                        short packedDensity = next.density;
                        next = fillMaterial;
                        next.density = packedDensity;
                    }
                    if (!Changed) originals = new NativeArray<VoxelNodeData>(samples, Allocator.Temp);
                    samples[index] = next;
                    if (accumulateDamage != null)
                        (damageDeltas ??= new List<(float3, float)>()).Add((node.position + localSample, (next.Density - original.Density) * scale));
                    Changed = true;
                }
            }

            internal void PersistDamage()
            {
                if (accumulateDamage == null || damageDeltas == null) return;
                foreach (var entry in damageDeltas)
                    accumulateDamage(node, entry.Position, entry.Delta);
            }

            internal void Queue()
            {
                OctreeNodeResources.QueueNodeSave(ref node, id);
                if (node.fadeState == NodeFadeState.fadeIn)
                {
                    OctreeNodeJobs.toGeoCompute.Add(id);
                }
                else
                {
                    node.isGeoDirty = true;
                    OctreeNodeResources.OctreeNodeDatas[id] = node;
                }
            }

            internal void Write() => CopyToResidentSlot(samples);
            internal void Restore() => CopyToResidentSlot(originals);

            private void CopyToResidentSlot(NativeArray<VoxelNodeData> source)
            {
                int densityId = node.densitiesId;
                OctreeNodeResources.SetVoxelData(ref densityId, source);
                if (densityId != node.densitiesId)
                    throw new InvalidOperationException("The resident density slot changed during copy.");
            }

            internal void RefreshProps(Vector3l systemPoint)
            {
                try { removeGrass?.Invoke(systemPoint, ref node); }
                finally { OctreeNodeResources.OctreeNodeDatas[id] = node; }
            }

            public void Dispose()
            {
                if (originals.IsCreated) originals.Dispose();
                samples.Dispose();
            }
        }
    }
}
