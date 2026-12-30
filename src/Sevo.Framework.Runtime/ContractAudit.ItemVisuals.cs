using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluateItemVisuals(ModuleDefinition module)
        {
            const string capability = "itemVisuals";
            try
            {
                var preview = RequireItemMethod(module, "VoxelEngine.ItemPreview", "ComputeGeoItem", false, "System.Void");
                var allocate = RequireItemMethod(module, ItemDataType, "AllocateAllComponents", false, "System.Void",
                    "Manager.SkyTransformData", "System.Boolean", "System.Boolean", "System.Single", "System.Int32", "System.Boolean");
                var render = RequireItemMethod(module, ItemDataType, "SetRenderData", false, "System.Void",
                    "VoxelEngine.EvoRenderer", "System.Single", "System.Int32", "System.Boolean");
                var collider = RequireItemMethod(module, ItemDataType, "AllocateCollider", false, "System.Void", "System.Boolean");
                var bounds = RequireItemMethod(module, PrefabDataType, "get_GetColliderBounds", false, "Common.Aabb");
                if (!CallsOnce(preview, render) || !CallsOnce(allocate, render) || !CallsOnce(allocate, collider)
                    || !CallsOnce(collider, bounds) || !ItemFieldAccess(render, ItemDataType, "color")
                    || !ItemFieldAccess(render, PrefabDataType, "renderData")
                    || !ItemFieldAccess(collider, PrefabDataType, "shape")
                    || !ItemFieldAccess(collider, PrefabDataType, "triangleTreeId")
                    || !ItemFieldAccess(collider, PrefabDataType, "collisionPointsTreeId")
                    || !ItemFieldAccess(bounds, PrefabDataType, "useColliderBounds")
                    || !ItemFieldAccess(bounds, PrefabDataType, "colliderBounds"))
                    throw new InvalidOperationException("Native item tint or independent collider bounds changed.");

                const string resources = "World.WorldPropsResources";
                var load = RequireItemMethod(module, resources, "LoadResources", false, "System.Void", "System.Boolean");
                var quit = RequireItemMethod(module, resources, "OnApplicationQuit", false, "System.Void");
                if (module.GetType(resources)?.Fields.Count(field => field.IsStatic
                        && field.Name == "propMeshDataBuffer" && field.FieldType.FullName == "UnityEngine.ComputeBuffer") != 1
                    || !ItemFieldAccess(load, resources, "propMeshDataBuffer")
                    || !ItemFieldAccess(quit, resources, "propMeshDataBuffer")
                    || !load.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldstr
                        && Equals(i.Operand, "WorldPropMeshDataBuffer")))
                    throw new InvalidOperationException("Native world prop GPU buffer ownership changed.");

                var data = module.GetType("World.PropMeshData");
                if (data == null || !data.IsSequentialLayout
                    || !data.Fields.Where(field => !field.IsStatic).Select(field => field.Name + ":" + field.FieldType.FullName)
                        .SequenceEqual(new[] { "position:UnityEngine.Vector3", "normal:UnityEngine.Vector3",
                            "tangent:UnityEngine.Vector4", "binormal:UnityEngine.Vector3", "uv:UnityEngine.Vector2",
                            "textureID:System.Int32", "specularTexId:System.Int32", "normalTexId:System.Int32",
                            "useGrassColor:System.Int32", "materialType:Game.WorldPropRenderType", "subMaterialType:System.Int32" }))
                    throw new InvalidOperationException("Native prop mesh vertex layout changed.");

                return new CapabilityResult(capability, true, "Native item preview, render buffer, tint and box collider contracts validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }

        private static bool CallsOnce(MethodDefinition caller, MethodDefinition target) =>
            caller.Body.Instructions.Count(instruction => (instruction.OpCode.Code == Code.Call
                || instruction.OpCode.Code == Code.Callvirt) && instruction.Operand is MethodReference called
                && called.FullName == target.FullName) == 1;

        public static CapabilityResult EvaluateTintedItemSurface(ModuleDefinition module)
        {
            const string capability = "tintedItemSurface";
            try
            {
                if (!EnumCode(module, "Game.WorldPropRenderType", "rock", 0)
                    || !EnumCode(module, "VoxelEngine.WorldItemShaderPass", "deferred", 0)
                    || !EnumCode(module, "VoxelEngine.WorldItemShaderPass", "forward", 1)
                    || !EnumCode(module, "World.WorldPropCommon/WorldPropId", "ingot", 1)
                    || Method(module, "World.WorldProp", "GetRenderablePass", true, "VoxelEngine.RenderablePass", "Game.WorldPropRenderType") == null)
                    throw new InvalidOperationException("Native tinted surface or shader pass codes changed.");
                var render = RequireItemMethod(module, ItemDataType, "SetRenderData", false, "System.Void",
                    "VoxelEngine.EvoRenderer", "System.Single", "System.Int32", "System.Boolean");
                var draw = module.GetType("VoxelEngine.EvoRenderer/DrawPass")?.Methods.SingleOrDefault(method =>
                    method.Name == "DrawWorldItem" && method.HasBody);
                if (!ItemFieldAccess(render, ItemDataType, "color") || !ItemFieldAccess(render, ItemDataType, "colorSec")
                    || draw == null || !ItemFieldAccess(draw, "Manager.AssetRepoStarSystem", "Mat_WorldItem"))
                    throw new InvalidOperationException("Native item tint channels or world-item shader binding changed.");
                return new CapabilityResult(capability, true, "Opaque native rock material and item tint channels validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }

        public static CapabilityResult EvaluateCustomItemMaterials(ModuleDefinition module)
        {
            const string capability = "customItemMaterials";
            try
            {
                if (!EnumCode(module, "Game.WorldPropRenderType", "diffuseWithAlphaEmissive", 1)
                    || !EnumCode(module, "World.WorldPropCommon/WorldPropId", "component_construction", (int)World.WorldPropCommon.WorldPropId.component_construction))
                    throw new InvalidOperationException("Native diffuse-emissive item material mode or donor ID changed.");
                var awake = RequireItemMethod(module, "ResourcesLoader", "Awake", false, "System.Void");
                bool hasDiffuse = awake.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldstr && Equals(i.Operand, "WORLD_PROPS_DIFFUSE_TEX"));
                bool hasNormal = awake.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldstr && Equals(i.Operand, "WORLD_PROPS_NORMAL_TEX"));
                bool hasSpec = awake.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldstr && Equals(i.Operand, "WORLD_PROPS_SPECULAR_TEX"));
                if (!hasDiffuse || !hasNormal || !hasSpec)
                    throw new InvalidOperationException("Native WORLD_PROPS_* global texture array bindings changed.");
                return new CapabilityResult(capability, true, "Native world-item texture arrays and diffuseWithAlphaEmissive mode validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }

        private static bool EnumCode(ModuleDefinition module, string type, string member, int value) =>
            module.GetType(type) is { IsEnum: true } definition
            && definition.Fields.Any(field => field.Name == member && field.HasConstant
                && Convert.ToInt32(field.Constant) == value);
    }
}
