using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        /// <summary>
        /// Validates the native transform hierarchy, GPU brick-instance submission, and Codex preview
        /// contracts required for animated block sub-parts. Independent of build IDs or assembly MVIDs.
        /// </summary>
        public static CapabilityResult EvaluateDynamicBlockVisuals(ModuleDefinition module)
        {
            const string capability = "dynamicBlockVisuals";
            const string sky = "Manager.SkyTransformData";
            const string container = "Manager.SkyTransformDataContainer";
            const string renderer = "VoxelEngine.EvoRenderer";
            const string renderData = "VoxelEngine.BrickRenderData";
            const string renderRes = "VoxelEngine.BrickRenderDataResources";
            const string brick = "VoxelEngine.Brick";
            const string data = "VoxelEngine.BrickInstanceData";
            const string preview = "VoxelEngine.ItemPreview";
            const string culling = "VoxelEngine.RenderableCullingData";
            try
            {
                void Require(bool ok, string reason)
                {
                    if (!ok) throw new InvalidOperationException(reason);
                }

                var visuals = EvaluateFunctionalBlockVisuals(module);
                Require(visuals.Available, "Requires functional block visuals: " + visuals.Reason);

                var skyType = module.GetType(sky);
                Require(skyType != null, "Missing native type: " + sky);
                Require(Field(module, sky, "datas", container, true), "Missing SkyTransformData.datas.");
                Require(Field(module, sky, "parentId", "System.Int32", false), "Missing SkyTransformData.parentId.");
                Require(Field(module, sky, "localPosition", "UnityEngine.Vector3", false), "Missing SkyTransformData.localPosition.");
                Require(Field(module, sky, "localRotation", "UnityEngine.Quaternion", false), "Missing SkyTransformData.localRotation.");
                Require(Field(module, sky, "localScale", "System.Single", false), "Missing SkyTransformData.localScale.");
                Require(Field(module, sky, "scale", "System.Single", false), "Missing SkyTransformData.scale.");
                Require(Method(module, sky, "RegisterAndUpdate", true, "System.Int32", sky, "System.Boolean")?.IsPublic == true,
                    "Missing public SkyTransformData.RegisterAndUpdate(SkyTransformData, bool).");
                Require(Method(module, sky, "UpdateFromParent", true, "System.Void", "System.Int32",
                        "Unity.Collections.NativeArray`1<" + sky + ">")?.IsPublic == true,
                    "Missing public SkyTransformData.UpdateFromParent(int, NativeArray<SkyTransformData>).");
                Require(Method(module, sky, "OnGameReload", true, "System.Void") != null,
                    "Missing SkyTransformData.OnGameReload().");

                Require(Method(module, container, "get_Item", false, sky, "System.Int32")?.IsPublic == true
                        && Method(module, container, "set_Item", false, "System.Void", "System.Int32", sky)?.IsPublic == true
                        && Method(module, container, "ReleaseId", false, "System.Void", "System.Int32")?.IsPublic == true
                        && Method(module, container, "OnGameReload", false, "System.Void") != null,
                    "Missing SkyTransformDataContainer indexer or ReleaseId contract.");

                Require(Method(module, "VoxelEngine.GlobalRenderer", "get_renderer", true, renderer)?.IsPublic == true,
                    "Missing public GlobalRenderer.renderer getter.");
                Require(Method(module, renderer, "AddElement", false, "System.Int32", culling, "System.Boolean")?.IsPublic == true
                        && Method(module, renderer, "RemoveElement", false, "System.Int32", "System.Int32")?.IsPublic == true,
                    "Missing EvoRenderer.AddElement / RemoveElement.");

                Require(Method(module, renderRes, "RegisterIndex", true, "System.Int32")?.IsPublic == true
                        && Method(module, renderRes, "FreeIndex", true, "System.Void", "System.Int32")?.IsPublic == true
                        && Method(module, renderRes, "SetData", true, "System.Void", "System.Int32", renderData)?.IsPublic == true,
                    "Missing BrickRenderDataResources index/write API.");
                Require(Method(module, renderData, ".ctor", false, "System.Void",
                        "System.UInt32", "System.UInt32", data, "System.Int32")?.IsPublic == true
                        && module.GetType(renderData)?.Fields.Any(f => f.Name == "position" && !f.IsStatic && f.FieldType.FullName == "UnityEngine.Vector3") == true
                        && module.GetType(renderData)?.Fields.Any(f => f.Name == "packedData" && !f.IsStatic && f.FieldType.FullName == "System.UInt32") == true,
                    "Missing BrickRenderData constructor or fields.");

                var setRender = Method(module, brick, "SetRenderData", true, "System.Int32",
                    culling, data, renderer, "System.Int32", "System.Int32", "System.Boolean", "System.Boolean");
                Require(setRender != null, "Missing Brick.SetRenderData signature.");
                Require(Field(module, "VoxelEngine.VoxelMesh", "renderData1", culling, false)
                        && Field(module, "VoxelEngine.VoxelMesh", "renderData2", culling, false)
                        && Field(module, "VoxelEngine.VoxelMesh", "renderData3", culling, false),
                    "Missing VoxelMesh.renderData1..3 fields.");

                var previewType = module.GetType(preview);
                Require(previewType != null
                        && Method(module, preview, "ComputeGeoItem", false, "System.Void") != null
                        && previewType.Fields.Any(f => f.Name == "evoRenderer" && !f.IsStatic && f.FieldType.FullName == renderer)
                        && previewType.Fields.Any(f => f.Name == "item" && !f.IsStatic && f.FieldType.FullName == "Item"),
                    "Missing ItemPreview.ComputeGeoItem or preview renderer/item fields.");

                Require(Method(module, "QuaternionExtensions", "ToByte", true, "System.Byte", "UnityEngine.Quaternion")?.IsPublic == true,
                    "Missing QuaternionExtensions.ToByte(Quaternion).");

                return new CapabilityResult(capability, true,
                    "Native SkyTransformData child transforms, GPU brick-part submission, and ItemPreview attachments validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }

        /// <summary>
        /// Validates the native deferred dynamic point-light contract for animated blocks.
        /// </summary>
        public static CapabilityResult EvaluateDynamicBlockLights(ModuleDefinition module)
        {
            const string capability = "dynamicBlockLights";
            const string lights = "VoxelEngine.LightRendererResources";
            const string dynData = "VoxelEngine.MaterialDynamicData";
            const string handle = "VoxelEngine.DynamicDataHandle";
            try
            {
                var registerLight = Method(module, lights, "RegisterLight", true, "System.Int32",
                        "UnityEngine.Vector3", "System.Single", "System.Int32", "System.Int32", "System.Boolean")
                    ?? Method(module, lights, "RegisterLight", true, "System.Int32",
                        "UnityEngine.Vector3", "System.Single", "System.Int32", "System.Int32", "System.Boolean", "System.Int32");
                if (registerLight?.IsPublic != true
                    || Method(module, lights, "ReleaseId", true, "System.Void", "System.Int32")?.IsPublic != true)
                    throw new InvalidOperationException("Missing LightRendererResources.RegisterLight / ReleaseId.");

                if (Method(module, dynData, "RegisterVector", true, handle)?.IsPublic != true
                    || !Field(module, handle, "id", "System.Int32", false)
                    || Method(module, handle, "Set", false, "System.Void", "UnityEngine.Vector4")?.IsPublic != true
                    || Method(module, handle, "Release", false, "System.Void")?.IsPublic != true)
                    throw new InvalidOperationException("Missing MaterialDynamicData.RegisterVector / DynamicDataHandle contract.");

                return new CapabilityResult(capability, true,
                    "Native deferred dynamic point lights and vector dynamic handles validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }

        /// <summary>
        /// Validates the native GPU particle instance contract and AssetRepo particle batch indices.
        /// </summary>
        public static CapabilityResult EvaluateBlockParticles(ModuleDefinition module)
        {
            const string capability = "blockParticles";
            const string particle = "Manager.Particles.ParticleInstanceData";
            const string systems = "Manager.AssetRepoSystems";
            const string surface = "Manager.AssetRepoSurfaceEffects";
            try
            {
                var particleGetId = Method(module, particle, "GetId", true, "System.Int32", particle, "System.Boolean")
                    ?? Method(module, particle, "GetId", true, "System.Int32", particle, "System.Boolean", "System.Int32");
                if (Method(module, particle, "MakeParticle", true, particle, "System.Int32", "System.Int32", "System.Single")?.IsPublic != true
                    || particleGetId?.IsPublic != true
                    || Method(module, particle, "SetActive", true, "System.Void", "System.Int32", "System.Boolean", "System.Single")?.IsPublic != true
                    || Method(module, particle, "SetColor", true, "System.Void", "System.Int32", "UnityEngine.Color32")?.IsPublic != true
                    || Method(module, particle, "SetLocalPosition", true, "System.Void", "System.Int32", "UnityEngine.Vector3")?.IsPublic != true
                    || Method(module, particle, "EmitBurst", true, "System.Void", particle, "System.Boolean", "System.Boolean")?.IsPublic != true
                    || Method(module, particle, "ReleaseId", true, "System.Void", "System.Int32&")?.IsPublic != true)
                    throw new InvalidOperationException("Missing ParticleInstanceData loop/burst API.");

                string[] requiredSystemBatches =
                {
                    "PS_furnaceLava", "PS_furnaceFire", "PS_assemblerCrafting", "PS_assemblerPrinting",
                    "PS_researchLoop", "PS_FluidHarvesterHarvest", "PS_FluidHarvesterExpel",
                    "PS_powerCell", "PS_SystemSmoke", "PS_lifeSupport"
                };
                foreach (string name in requiredSystemBatches)
                {
                    if (!Field(module, systems, name, "System.Int32", true))
                        throw new InvalidOperationException("Missing AssetRepoSystems." + name);
                }

                string[] requiredSurfaceBatches =
                {
                    "PS_impact_metal", "PS_impact_rock", "PS_impact_water",
                    "PS_impact_sand", "PS_impact_grass", "PS_smokePuff"
                };
                foreach (string name in requiredSurfaceBatches)
                {
                    if (!Field(module, surface, name, "System.Int32", true))
                        throw new InvalidOperationException("Missing AssetRepoSurfaceEffects." + name);
                }

                return new CapabilityResult(capability, true,
                    "Native GPU particle loops, bursts, and AssetRepo batch indices validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }
    }
}
