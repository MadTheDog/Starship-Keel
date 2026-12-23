using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using Manager;
using Manager.Particles;
using Sevo.Framework.Sdk;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>Mod-agnostic presets mapped safely onto Starship EVO's native GPU particle batches.</summary>
    public enum BlockParticlePreset
    {
        FurnaceLava,
        FurnaceFire,
        AssemblerCrafting,
        AssemblerPrinting,
        ResearchLoop,
        FluidHarvest,
        FluidExpel,
        PowerEnergy,
        SystemSmoke,
        LifeSupport,
        ImpactMetalSparks,
        ImpactRockDebris,
        ImpactWaterSpray,
        ImpactSandDust,
        ImpactFoliageChaff,
        SmokePuff
    }

    /// <summary>Live handle to a child GPU-rendered moving sub-part attached to a placed brick.</summary>
    public sealed class DynamicVisualPartHandle : IDisposable
    {
        private readonly int generation;
        private readonly int transformId;
        private readonly int dataId;
        private readonly int renderId1;
        private readonly int renderId2;
        private readonly int renderId3;
        private readonly Brick partBrick;
        private Color32 lastColor;
        private int disposed;

        internal DynamicVisualPartHandle(
            int generation,
            int transformId,
            int dataId,
            int renderId1,
            int renderId2,
            int renderId3,
            Brick partBrick,
            Color32 initialColor)
        {
            this.generation = generation;
            this.transformId = transformId;
            this.dataId = dataId;
            this.renderId1 = renderId1;
            this.renderId2 = renderId2;
            this.renderId3 = renderId3;
            this.partBrick = partBrick;
            lastColor = initialColor;
        }

        public bool IsValid => Volatile.Read(ref disposed) == 0 && generation == DynamicBlockVisualService.SessionGeneration;

        public void SetLocalTransform(BrickCoord host, Vector3 localPosition, Quaternion localRotation, float localScale = 1f)
        {
            if (!IsValid || GameloopManager.IsNativeContainerAccessUnsafe || !host.IsValid)
                return;
            if (!SkyTransformData.datas.IsCreated || transformId <= 0 || transformId >= SkyTransformData.datas.Length)
                return;

            float gridScale = host.brickData.GridSize;
            float scaled = localScale * gridScale;
            SkyTransformData st = SkyTransformData.datas[transformId];
            st.parentId = host.TransformId;
            st.localPosition = host.BlockToEntity(localPosition * gridScale);
            st.localRotation = host.quaternion * localRotation;
            st.localScale = scaled;
            st.scale = scaled;
            SkyTransformData.datas[transformId] = st;
        }

        public void SyncColor(BrickCoord host)
        {
            if (!IsValid || GameloopManager.IsNativeContainerAccessUnsafe || !host.IsValid || dataId <= 0)
                return;
            Color32 current = host.brickData.color;
            if (current.r == lastColor.r && current.g == lastColor.g && current.b == lastColor.b && current.a == lastColor.a)
                return;
            lastColor = current;
            var subBd = new BrickInstanceData
            {
                brickId = checked((ushort)partBrick.brickID),
                gridLevel = 3,
                healthScore = 255,
                color = current,
                material = host.brickData.material,
                gridPosition = default,
                rotation = 0,
                scale = 0
            };
            BrickRenderDataResources.SetData(dataId, new BrickRenderData(0u, 0u, subBd, transformId));
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            DynamicBlockVisualService.ReleasePart(generation, transformId, dataId, renderId1, renderId2, renderId3);
        }
    }

    /// <summary>Live handle to a native deferred dynamic point light attached to a placed brick.</summary>
    public sealed class DynamicBlockLightHandle : IDisposable
    {
        private readonly int generation;
        private readonly int lightId;
        private DynamicDataHandle vectorHandle;
        private int disposed;

        internal DynamicBlockLightHandle(int generation, int lightId, DynamicDataHandle vectorHandle)
        {
            this.generation = generation;
            this.lightId = lightId;
            this.vectorHandle = vectorHandle;
        }

        public bool IsValid => Volatile.Read(ref disposed) == 0 && generation == DynamicBlockVisualService.SessionGeneration;

        public void SetColor(Color color, float intensity)
        {
            if (!IsValid || GameloopManager.IsNativeContainerAccessUnsafe || vectorHandle.id <= 0)
                return;
            vectorHandle.Set(new Vector4(color.r * intensity, color.g * intensity, color.b * intensity, 1f));
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            DynamicBlockVisualService.ReleaseLight(generation, lightId, ref vectorHandle);
        }
    }

    /// <summary>Live handle to a continuous native GPU particle loop attached to a placed brick.</summary>
    public sealed class BlockParticleHandle : IDisposable
    {
        private readonly int generation;
        private int particleId;
        private int disposed;

        internal BlockParticleHandle(int generation, int particleId)
        {
            this.generation = generation;
            this.particleId = particleId;
        }

        public bool IsValid => Volatile.Read(ref disposed) == 0 && particleId > 0 && generation == DynamicBlockVisualService.SessionGeneration;

        public void SetActive(bool active, float intensity = 1f)
        {
            if (!IsValid || GameloopManager.IsNativeContainerAccessUnsafe)
                return;
            ParticleInstanceData.SetActive(particleId, active, intensity);
        }

        public void SetLocalPosition(BrickCoord host, Vector3 localPosition)
        {
            if (!IsValid || GameloopManager.IsNativeContainerAccessUnsafe || !host.IsValid)
                return;
            ParticleInstanceData.SetLocalPosition(particleId, host.BlockToEntity(localPosition * host.brickData.GridSize));
        }

        public void SetColor(Color32 color)
        {
            if (!IsValid || GameloopManager.IsNativeContainerAccessUnsafe)
                return;
            ParticleInstanceData.SetColor(particleId, color);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            DynamicBlockVisualService.ReleaseParticle(generation, ref particleId);
        }
    }

    /// <summary>
    /// Reusable runtime service for animating hidden GPU-compiled block sub-parts, native deferred
    /// dynamic point lights, native GPU particles, and Codex icon resting-pose part attachments.
    /// </summary>
    public static class DynamicBlockVisualService
    {
        private readonly struct PreviewPartSpec
        {
            internal readonly string VisualPartKey;
            internal readonly Vector3 RestLocalPosition;
            internal readonly Quaternion RestLocalRotation;

            internal PreviewPartSpec(string visualPartKey, Vector3 restLocalPosition, Quaternion restLocalRotation)
            {
                VisualPartKey = visualPartKey;
                RestLocalPosition = restLocalPosition;
                RestLocalRotation = restLocalRotation;
            }
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Brick> VisualPartsByKey = new Dictionary<string, Brick>(StringComparer.Ordinal);
        private static readonly Dictionary<string, List<PreviewPartSpec>> PreviewPartsByHostKey = new Dictionary<string, List<PreviewPartSpec>>(StringComparer.Ordinal);
        private static readonly Dictionary<int, List<PreviewPartSpec>> PreviewPartsByBrickId = new Dictionary<int, List<PreviewPartSpec>>();
        private static readonly ConditionalWeakTable<ItemPreview, List<int>> PreviewAllocatedDataIds = new ConditionalWeakTable<ItemPreview, List<int>>();

        private static MethodInfo? setRenderDataMethod;
        private static FieldInfo? previewRendererField;
        private static FieldInfo? previewItemField;
        private static FieldInfo? useNewInstanceIdField;
        private static FieldInfo? renderDataPositionField;
        private static Action<string>? warn;
        private static bool visualsEnabled;
        private static bool lightsEnabled;
        private static bool particlesEnabled;
        private static int sessionGeneration = 1;

        internal static int SessionGeneration => Volatile.Read(ref sessionGeneration);

        public static bool IsAvailable => visualsEnabled;
        public static bool IsLightsAvailable => lightsEnabled;
        public static bool IsParticlesAvailable => particlesEnabled;

        internal static void Install(
            Harmony harmony,
            Assembly game,
            bool allowVisuals,
            bool allowLights,
            bool allowParticles,
            Action<string> warning)
        {
            warn = warning;
            visualsEnabled = false;
            lightsEnabled = allowLights;
            particlesEnabled = allowParticles;

            if (!allowVisuals)
                return;

            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            setRenderDataMethod = typeof(Brick).GetMethod(
                "SetRenderData",
                any,
                null,
                new[] { typeof(RenderableCullingData), typeof(BrickInstanceData), typeof(EvoRenderer), typeof(int), typeof(int), typeof(bool), typeof(bool) },
                null);
            previewRendererField = typeof(ItemPreview).GetField("evoRenderer", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            previewItemField = typeof(ItemPreview).GetField("item", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            useNewInstanceIdField = typeof(EvoRenderer).GetField("UseNewInstanceId", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            renderDataPositionField = typeof(BrickRenderData).GetField("position", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

            if (setRenderDataMethod == null || previewRendererField == null || previewItemField == null)
            {
                warn?.Invoke("DynamicBlockVisualService: live render/preview bindings missing; dynamic parts disabled.");
                return;
            }

            var computeGeo = typeof(ItemPreview).GetMethod("ComputeGeoItem", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var onGameReload = typeof(SkyTransformData).GetMethod("OnGameReload", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (computeGeo != null)
            {
                harmony.Patch(
                    computeGeo,
                    prefix: new HarmonyMethod(typeof(DynamicBlockVisualService), nameof(BeforePreviewCompute)),
                    postfix: new HarmonyMethod(typeof(DynamicBlockVisualService), nameof(AfterPreviewCompute)));
            }
            if (onGameReload != null)
            {
                harmony.Patch(
                    onGameReload,
                    postfix: new HarmonyMethod(typeof(DynamicBlockVisualService), nameof(AfterSkyTransformReload)));
            }

            visualsEnabled = true;
        }

        internal static void Disable()
        {
            visualsEnabled = false;
            lightsEnabled = false;
            particlesEnabled = false;
            ResetSession();
        }

        internal static void ResetSession()
        {
            Interlocked.Increment(ref sessionGeneration);
        }

        internal static void PublishVisualParts(ContentAllocator allocator, NativeRegistrationSession registration)
        {
            lock (Gate)
            {
                VisualPartsByKey.Clear();
                PreviewPartsByBrickId.Clear();

                var snapshot = RegistryJson.Read(allocator.ToJson());
                foreach (var mapping in snapshot.Mappings)
                {
                    if (mapping.Kind != ResourceKind.Brick || mapping.Tombstone)
                        continue;
                    if (registration.Owned.TryGetValue(mapping.Id, out var obj) && obj is Brick brick
                        && FunctionalStockTemplate.IsVisualPart(brick))
                    {
                        VisualPartsByKey[mapping.Key] = brick;
                    }
                }

                foreach (var mapping in snapshot.Mappings)
                {
                    if (mapping.Kind != ResourceKind.Brick || mapping.Tombstone)
                        continue;
                    if (PreviewPartsByHostKey.TryGetValue(mapping.Key, out var specs) && specs.Count > 0)
                        PreviewPartsByBrickId[mapping.Id] = specs;
                }
            }
        }

        /// <summary>
        /// Associates a hidden visual part with a host block so Codex and hotbar 3D icons display
        /// the resting assembled machine. Safe to call in Awake before resource registration.
        /// </summary>
        public static void RegisterPreviewPart(
            string hostBlockKey,
            string visualPartKey,
            Vector3 restLocalPosition,
            Quaternion restLocalRotation)
        {
            ContentAllocator.ValidateKey(hostBlockKey);
            ContentAllocator.ValidateKey(visualPartKey);
            lock (Gate)
            {
                if (!PreviewPartsByHostKey.TryGetValue(hostBlockKey, out var list))
                    PreviewPartsByHostKey[hostBlockKey] = list = new List<PreviewPartSpec>(4);
                list.Add(new PreviewPartSpec(visualPartKey, restLocalPosition, restLocalRotation));
            }
        }

        /// <summary>Spawns a live animated GPU sub-part parented to the given brick placement.</summary>
        public static bool TrySpawnPart(
            string visualPartKey,
            BrickCoord host,
            Vector3 localPosition,
            Quaternion localRotation,
            float localScale,
            out DynamicVisualPartHandle? handle)
        {
            handle = null;
            if (!visualsEnabled || setRenderDataMethod == null || GameloopManager.IsNativeContainerAccessUnsafe || !host.IsValid)
                return false;

            Brick? partBrick;
            lock (Gate)
                VisualPartsByKey.TryGetValue(visualPartKey, out partBrick);

            if (partBrick == null || partBrick.VoxelMesh == null)
                return false;

            var renderer = GlobalRenderer.renderer;
            if (renderer == null || !SkyTransformData.datas.IsCreated)
                return false;

            int gen = SessionGeneration;
            int transformId = 0;
            int dataId = 0;
            int r1 = 0, r2 = 0, r3 = 0;
            try
            {
                float gridScale = host.brickData.GridSize;
                float scaled = localScale * gridScale;
                var st = new SkyTransformData
                {
                    parentId = host.TransformId,
                    localPosition = host.BlockToEntity(localPosition * gridScale),
                    localRotation = host.quaternion * localRotation,
                    localScale = scaled,
                    scale = scaled
                };
                transformId = SkyTransformData.RegisterAndUpdate(st, true);
                if (transformId <= 0)
                    return false;

                dataId = BrickRenderDataResources.RegisterIndex();
                if (dataId <= 0)
                {
                    SkyTransformData.datas.ReleaseId(transformId);
                    return false;
                }

                var subBd = new BrickInstanceData
                {
                    brickId = checked((ushort)partBrick.brickID),
                    gridLevel = 3,
                    healthScore = 255,
                    color = host.brickData.color,
                    material = host.brickData.material,
                    gridPosition = default,
                    rotation = 0,
                    scale = 0
                };
                BrickRenderDataResources.SetData(dataId, new BrickRenderData(0u, 0u, subBd, transformId));

                r1 = SubmitCullingPass(partBrick.VoxelMesh.renderData1, subBd, renderer, transformId, dataId);
                r2 = SubmitCullingPass(partBrick.VoxelMesh.renderData2, subBd, renderer, transformId, dataId);
                r3 = SubmitCullingPass(partBrick.VoxelMesh.renderData3, subBd, renderer, transformId, dataId);

                handle = new DynamicVisualPartHandle(gen, transformId, dataId, r1, r2, r3, partBrick, host.brickData.color);
                return true;
            }
            catch (Exception ex)
            {
                ReleasePart(gen, transformId, dataId, r1, r2, r3);
                warn?.Invoke($"DynamicBlockVisualService.TrySpawnPart failed for '{visualPartKey}': {ex.GetBaseException().Message}");
                return false;
            }
        }

        /// <summary>Spawns a deferred dynamic point light parented to the given brick placement.</summary>
        public static bool TrySpawnLight(
            BrickCoord host,
            Vector3 localPosition,
            float range,
            Color initialColor,
            out DynamicBlockLightHandle? handle)
        {
            handle = null;
            if (!lightsEnabled || GameloopManager.IsNativeContainerAccessUnsafe || !host.IsValid || range <= 0f)
                return false;

            int gen = SessionGeneration;
            DynamicDataHandle vec = default;
            int lightId = 0;
            try
            {
                vec = MaterialDynamicData.RegisterVector();
                if (vec.id <= 0)
                    return false;
                vec.Set(new Vector4(initialColor.r, initialColor.g, initialColor.b, 1f));
                Vector3 entityPos = host.BlockToEntity(localPosition * host.brickData.GridSize);
                lightId = LightRendererResources.RegisterLight(entityPos, range, host.TransformId, vec.id, false);
                if (lightId <= 0)
                {
                    vec.Release();
                    return false;
                }
                handle = new DynamicBlockLightHandle(gen, lightId, vec);
                return true;
            }
            catch (Exception ex)
            {
                ReleaseLight(gen, lightId, ref vec);
                warn?.Invoke($"DynamicBlockVisualService.TrySpawnLight failed: {ex.GetBaseException().Message}");
                return false;
            }
        }

        /// <summary>Spawns a continuous native GPU particle loop attached to the given brick placement.</summary>
        public static bool TrySpawnParticleLoop(
            BrickCoord host,
            BlockParticlePreset preset,
            Vector3 localPosition,
            Quaternion localRotation,
            float radius,
            float scale,
            Color32? tint,
            out BlockParticleHandle? handle)
        {
            handle = null;
            if (!particlesEnabled || GameloopManager.IsNativeContainerAccessUnsafe || !host.IsValid)
                return false;
            int batchId = ResolveBatchId(preset);
            if (batchId <= 0)
                return false;

            int gen = SessionGeneration;
            try
            {
                var p = ParticleInstanceData.MakeParticle(host.TransformId, batchId, radius);
                p.localPosition = host.BlockToEntity(localPosition * host.brickData.GridSize);
                p.rotation = host.quaternion * localRotation;
                p.scale = scale;
                p.color = tint ?? new Color32(255, 255, 255, 255);
                p.baseFade = 1f;
                p.currentFactor = 1f;

                int psId = ParticleInstanceData.GetId(p, false);
                if (psId <= 0)
                    return false;
                ParticleInstanceData.SetActive(psId, true, 1f);
                handle = new BlockParticleHandle(gen, psId);
                return true;
            }
            catch (Exception ex)
            {
                warn?.Invoke($"DynamicBlockVisualService.TrySpawnParticleLoop failed ({preset}): {ex.GetBaseException().Message}");
                return false;
            }
        }

        /// <summary>Emits a one-shot native GPU particle burst (sparks, debris, water spray, dust, chaff).</summary>
        public static bool TryEmitParticleBurst(
            BrickCoord host,
            BlockParticlePreset preset,
            Vector3 localPosition,
            Quaternion localRotation,
            float radius,
            float scale,
            Color32? tint = null)
        {
            if (!particlesEnabled || GameloopManager.IsNativeContainerAccessUnsafe || !host.IsValid)
                return false;
            int batchId = ResolveBatchId(preset);
            if (batchId <= 0)
                return false;

            try
            {
                var p = ParticleInstanceData.MakeParticle(host.TransformId, batchId, radius);
                p.localPosition = host.BlockToEntity(localPosition * host.brickData.GridSize);
                p.rotation = host.quaternion * localRotation;
                p.scale = scale;
                p.color = tint ?? new Color32(255, 255, 255, 255);
                p.baseFade = 1f;
                p.currentFactor = 1f;
                ParticleInstanceData.EmitBurst(p, checkForMerge: false, skipSFX: true);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static void ReleasePart(int generation, int transformId, int dataId, int r1, int r2, int r3)
        {
            if (generation != SessionGeneration || GameloopManager.IsNativeContainerAccessUnsafe)
                return;
            try
            {
                var renderer = GlobalRenderer.renderer;
                if (renderer != null)
                {
                    if (r1 > 0) renderer.RemoveElement(r1);
                    if (r2 > 0) renderer.RemoveElement(r2);
                    if (r3 > 0) renderer.RemoveElement(r3);
                }
                if (dataId > 0)
                    BrickRenderDataResources.FreeIndex(dataId);
                if (transformId > 0 && SkyTransformData.datas.IsCreated && transformId < SkyTransformData.datas.Length)
                    SkyTransformData.datas.ReleaseId(transformId);
            }
            catch
            {
                // Teardown must never throw during unload or quit.
            }
        }

        internal static void ReleaseLight(int generation, int lightId, ref DynamicDataHandle vec)
        {
            if (generation != SessionGeneration || GameloopManager.IsNativeContainerAccessUnsafe)
                return;
            try
            {
                if (lightId > 0)
                    LightRendererResources.ReleaseId(lightId);
                if (vec.id > 0)
                    vec.Release();
                vec = default;
            }
            catch
            {
                // Teardown must never throw during unload or quit.
            }
        }

        internal static void ReleaseParticle(int generation, ref int particleId)
        {
            if (generation != SessionGeneration || GameloopManager.IsNativeContainerAccessUnsafe)
            {
                particleId = 0;
                return;
            }
            try
            {
                if (particleId > 0)
                    ParticleInstanceData.ReleaseId(ref particleId);
            }
            catch
            {
                particleId = 0;
            }
        }

        private static int SubmitCullingPass(
            RenderableCullingData culling,
            BrickInstanceData subBd,
            EvoRenderer renderer,
            int transformId,
            int dataId)
        {
            if (culling.clusterCount <= 0 || setRenderDataMethod == null)
                return 0;
            object result = setRenderDataMethod.Invoke(null, new object[] { culling, subBd, renderer, transformId, dataId, false, false });
            return result is int id ? id : 0;
        }

        private static int ResolveBatchId(BlockParticlePreset preset) => preset switch
        {
            BlockParticlePreset.FurnaceLava => AssetRepoSystems.PS_furnaceLava,
            BlockParticlePreset.FurnaceFire => AssetRepoSystems.PS_furnaceFire,
            BlockParticlePreset.AssemblerCrafting => AssetRepoSystems.PS_assemblerCrafting,
            BlockParticlePreset.AssemblerPrinting => AssetRepoSystems.PS_assemblerPrinting,
            BlockParticlePreset.ResearchLoop => AssetRepoSystems.PS_researchLoop,
            BlockParticlePreset.FluidHarvest => AssetRepoSystems.PS_FluidHarvesterHarvest,
            BlockParticlePreset.FluidExpel => AssetRepoSystems.PS_FluidHarvesterExpel,
            BlockParticlePreset.PowerEnergy => AssetRepoSystems.PS_powerCell,
            BlockParticlePreset.SystemSmoke => AssetRepoSystems.PS_SystemSmoke,
            BlockParticlePreset.LifeSupport => AssetRepoSystems.PS_lifeSupport,
            BlockParticlePreset.ImpactMetalSparks => AssetRepoSurfaceEffects.PS_impact_metal,
            BlockParticlePreset.ImpactRockDebris => AssetRepoSurfaceEffects.PS_impact_rock,
            BlockParticlePreset.ImpactWaterSpray => AssetRepoSurfaceEffects.PS_impact_water,
            BlockParticlePreset.ImpactSandDust => AssetRepoSurfaceEffects.PS_impact_sand,
            BlockParticlePreset.ImpactFoliageChaff => AssetRepoSurfaceEffects.PS_impact_grass,
            BlockParticlePreset.SmokePuff => AssetRepoSurfaceEffects.PS_smokePuff,
            _ => 0
        };

        private static void BeforePreviewCompute(ItemPreview __instance)
        {
            if (!visualsEnabled || __instance == null)
                return;
            if (PreviewAllocatedDataIds.TryGetValue(__instance, out var list) && list.Count > 0)
            {
                bool autoReleased = previewRendererField?.GetValue(__instance) is EvoRenderer r
                    && useNewInstanceIdField?.GetValue(r) is true;
                if (!autoReleased && !GameloopManager.IsNativeContainerAccessUnsafe)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] > 0)
                            BrickRenderDataResources.FreeIndex(list[i]);
                    }
                }
                list.Clear();
            }
        }

        private static void AfterPreviewCompute(ItemPreview __instance)
        {
            if (!visualsEnabled || __instance == null || setRenderDataMethod == null)
                return;
            if (previewItemField?.GetValue(__instance) is not Brick hostBrick)
                return;
            if (previewRendererField?.GetValue(__instance) is not EvoRenderer evoRenderer)
                return;

            List<PreviewPartSpec>? specs;
            lock (Gate)
                PreviewPartsByBrickId.TryGetValue(hostBrick.brickID, out specs);

            if (specs == null || specs.Count == 0)
                return;

            var allocated = PreviewAllocatedDataIds.GetOrCreateValue(__instance);
            const byte gridLevel = 3;

            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                Brick? partBrick;
                lock (Gate)
                    VisualPartsByKey.TryGetValue(spec.VisualPartKey, out partBrick);

                if (partBrick?.VoxelMesh == null)
                    continue;

                try
                {
                    int dataId = BrickRenderDataResources.RegisterIndex();
                    if (dataId <= 0)
                        continue;
                    allocated.Add(dataId);

                    var subBd = new BrickInstanceData
                    {
                        brickId = checked((ushort)partBrick.brickID),
                        gridLevel = gridLevel,
                        healthScore = 255,
                        color = hostBrick.PreviewPaint,
                        material = 0,
                        gridPosition = default,
                        rotation = QuaternionExtensions.ToByte(spec.RestLocalRotation),
                        scale = 0
                    };
                    object boxedBrd = new BrickRenderData(0u, 0u, subBd, 0);
                    renderDataPositionField?.SetValue(boxedBrd, spec.RestLocalPosition);
                    BrickRenderDataResources.SetData(dataId, (BrickRenderData)boxedBrd);

                    SubmitCullingPass(partBrick.VoxelMesh.renderData1, subBd, evoRenderer, 0, dataId);
                    SubmitCullingPass(partBrick.VoxelMesh.renderData2, subBd, evoRenderer, 0, dataId);
                    SubmitCullingPass(partBrick.VoxelMesh.renderData3, subBd, evoRenderer, 0, dataId);
                }
                catch (Exception ex)
                {
                    warn?.Invoke($"DynamicBlockVisualService: preview part '{spec.VisualPartKey}' skipped: {ex.GetBaseException().Message}");
                }
            }
        }

        private static void AfterSkyTransformReload()
        {
            ResetSession();
        }
    }
}
