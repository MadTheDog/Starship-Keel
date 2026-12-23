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
                    || module.GetType(collider)?.Fields.Any(f => f.Name == "subShape" && !f.IsStatic && f.FieldType.FullName == subShape) != true
                    || !Field(module, collider, "bounds", bounds, false)
                    || module.GetType("VoxelEngine.BrickCollider")?.Fields.Any(f => f.Name == "ShapeCount" && f.IsStatic && f.FieldType.FullName == "System.Int32") != true
                    || !Field(module, "VoxelEngine.BrickCollider/Data", "shape", shape, false)
                    || !Field(module, "VoxelEngine.BrickCollider/Data", "bounds", bounds, false)
                    || !Field(module, "VoxelEngine.BrickCollider/Data", "skipCollision", "System.Boolean", false)
                    || !Field(module, "VoxelEngine.BrickCollider/Data", "isDynDataActive", "System.Boolean", false)
                    || !Field(module, "VoxelEngine.BrickCollider/Data", "applyTranform", "System.Boolean", false)
                    || !Field(module, "VoxelEngine.BrickCollider/Data", "nextShapeId", "System.Int32", false)
                    || !Field(module, subShape, "minScaleFactor", "UnityEngine.Vector3", false)
                    || !Field(module, subShape, "maxScaleFactor", "UnityEngine.Vector3", false)
                    || !Field(module, subShape, "shape", shape, false)
                    || !Field(module, subShape, "bounds", bounds, false)
                    || !Field(module, subShape, "isDynDataActive", "System.Boolean", false)
                    || !Field(module, subShape, "collisionsOff", "System.Boolean", false))
                    throw new InvalidOperationException("Native Brick/SubShape compound collider or grid fields changed.");

                if (!load.HasBody || !colliderCtor.HasBody)
                    throw new InvalidOperationException("Native collider loader method bodies are unavailable.");

                bool Member(Instruction? i, Code op, string owner, string name) =>
                    i?.OpCode.Code == op && i.Operand is MemberReference m && m.DeclaringType.FullName == owner && m.Name == name;
                bool ShapesArgument(Instruction? i) => i != null && (i.OpCode.Code == Code.Ldarg || i.OpCode.Code == Code.Ldarg_S)
                    && i.Operand is ParameterDefinition arg && arg.Index == 3;
                var construct = load.Body.Instructions.SingleOrDefault(i => i.OpCode.Code == Code.Newobj
                    && i.Operand is MethodReference m && m.FullName == colliderCtor.FullName);
                if (!Member(construct?.Previous, Code.Ldfld, brick, "SubShapes")
                    || !Member(construct?.Previous?.Previous?.Previous, Code.Ldfld, brick, "boundsOverride")
                    || !Member(construct?.Previous?.Previous?.Previous?.Previous?.Previous, Code.Ldfld, brick, "colliderShape")
                    || !Member(construct?.Next, Code.Call, brick, "set_VoxelCollider"))
                    throw new InvalidOperationException("Native loader stopped passing the declared shape, bounds, and primitives to VoxelItemCollider.");

                var body = colliderCtor.Body.Instructions;
                bool storeShape = body.Any(i => Member(i, Code.Stfld, subShape, "shape")
                    && i.Previous?.OpCode.Code == Code.Ldarg_2 && Member(i.Previous.Previous, Code.Ldflda, collider, "subShape"));
                bool storeBounds = body.Any(i => Member(i, Code.Stfld, subShape, "bounds")
                    && Member(i.Previous, Code.Ldfld, collider, "bounds") && Member(i.Previous.Previous?.Previous, Code.Ldflda, collider, "subShape"));
                bool storeParts = body.Any(i => Member(i, Code.Stfld, collider, "subShapes") && ShapesArgument(i.Previous));
                if (!storeShape || !storeBounds || !storeParts)
                    throw new InvalidOperationException("Native root primitive or compound-array input changed.");

                var setBrick = Method(module, "VoxelEngine.BrickCollider", "SetBrick", true, "System.Void", brick);
                if (setBrick?.HasBody != true || !load.Body.Instructions.Any(i => Member(i,Code.Call,"VoxelEngine.BrickCollider","SetBrick"))
                    || !setBrick.Body.Instructions.Any(i => Member(i,Code.Ldfld,collider,"subShapes"))
                    || !setBrick.Body.Instructions.Any(i => Member(i,Code.Stsfld,"VoxelEngine.BrickCollider","ShapeCount")
                        && i.Previous?.OpCode.Code == Code.Add && i.Previous.Previous?.OpCode.Code == Code.Ldc_I4_1
                        && Member(i.Previous.Previous.Previous,Code.Ldsfld,"VoxelEngine.BrickCollider","ShapeCount")))
                    throw new InvalidOperationException("Native compound collider row allocation changed.");

                var visualAudit = EvaluateAttachmentVisuals(module);
                if (!visualAudit.Available)
                    throw new InvalidOperationException("Underlying custom mesh substitution unavailable: " + visualAudit.Reason);

                foreach (var dir in new[] { "Forward", "Up", "Right", "Left" })
                {
                    if (Method(module, brick, "get_GizmoDisplay" + dir, false, "System.Boolean")?.IsPublic != true
                        || Method(module, brick, "set_GizmoDisplay" + dir, false, "System.Void", "System.Boolean")?.IsPublic != true)
                        throw new InvalidOperationException("Native Brick placement gizmo arrow properties changed.");
                }

                return new CapabilityResult(capability, true,
                    "Native custom render meshes, compound SubShape colliders, placement gizmos, and grid/resize overrides validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }
    }
}
