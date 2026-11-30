using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        /// <summary>
        /// Validates the native SubShape compound collider, grid override, and custom visual contracts
        /// used by functional and ordinary managed blocks.
        /// </summary>
        public static CapabilityResult EvaluateFunctionalBlockVisuals(ModuleDefinition module)
        {
            const string capability = "functionalBlockVisuals";
            const string brick = "VoxelEngine.Brick";
            const string subShape = "VoxelEngine.SubShape";
            const string subShapes = subShape + "[]";
            const string collider = "VoxelEngine.VoxelItemCollider";
            const string bounds = "UnityEngine.Bounds";
            const string shape = "Manager.ColliderShapeCommon/Shape";
            try
            {
                var load = Method(module, brick, "LoadResourcesRuntime", false, "System.Void")
                    ?? throw new InvalidOperationException("Missing native Brick.LoadResourcesRuntime.");
                var colliderCtor = Method(module, collider, ".ctor", false, "System.Void",
                        "VoxelEngine.VoxelMesh", shape, bounds, subShapes)
                    ?? throw new InvalidOperationException("Missing native VoxelItemCollider compound SubShape constructor.");

                if (!Field(module, brick, "SubShapes", subShapes, false)
                    || !Field(module, brick, "boundsOverride", bounds, false)
                    || !Field(module, brick, "boundsCulling", bounds, false)
                    || !Field(module, brick, "gridLevel", "System.Int32", false)
                    || !Field(module, brick, "minGridSize", "System.Int32", false)
                    || !Field(module, brick, "maxGridSize", "System.Int32", false)
                    || !Field(module, brick, "isDynamicGridSize", "System.Boolean", false)
                    || !Field(module, collider, "subShapes", subShapes, false)
                    || !Field(module, subShape, "shape", shape, false)
                    || !Field(module, subShape, "bounds", bounds, false)
                    || !Field(module, subShape, "isDynDataActive", "System.Boolean", false)
                    || !Field(module, subShape, "collisionsOff", "System.Boolean", false))
                    throw new InvalidOperationException("Native Brick/SubShape compound collider or grid fields changed.");

                if (!load.HasBody || !colliderCtor.HasBody)
                    throw new InvalidOperationException("Native collider loader method bodies are unavailable.");

                var loadBody = load.Body.Instructions;
                bool passesSubShapes = loadBody.Any(ins => ins.OpCode.Code == Code.Ldfld
                        && ins.Operand is FieldReference f && f.DeclaringType.FullName == brick && f.Name == "SubShapes")
                    && loadBody.Any(ins => ins.OpCode.Code == Code.Newobj
                        && ins.Operand is MethodReference m && m.FullName == colliderCtor.FullName);
                if (!passesSubShapes)
                    throw new InvalidOperationException("Brick.LoadResourcesRuntime no longer constructs VoxelItemCollider from Brick.SubShapes.");

                bool storesSubShapes = colliderCtor.Body.Instructions.Any(ins => ins.OpCode.Code == Code.Stfld
                    && ins.Operand is FieldReference f && f.DeclaringType.FullName == collider && f.Name == "subShapes");
                if (!storesSubShapes)
                    throw new InvalidOperationException("VoxelItemCollider constructor no longer populates subShapes.");

                var visualAudit = EvaluateAttachmentVisuals(module);
                if (!visualAudit.Available)
                    throw new InvalidOperationException("Underlying custom mesh substitution unavailable: " + visualAudit.Reason);

                return new CapabilityResult(capability, true,
                    "Native custom render meshes, compound SubShape colliders, and grid/resize overrides validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }
    }
}
