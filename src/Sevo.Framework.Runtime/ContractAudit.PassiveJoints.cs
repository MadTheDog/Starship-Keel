using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        /// <summary>
        /// Validates the native Rotor/Hinge kinematic state, movement suppression, and parent rigidbody motion contracts
        /// used by <see cref="PassivePivotService"/>.
        /// </summary>
        public static CapabilityResult EvaluatePassivePivots(ModuleDefinition module)
        {
            const string capability = "passivePivots";
            const string rotator = "VoxelEngine.RotatorSystem";
            const string rotatorData = rotator + "/RotatorData";
            const string saveData = rotator + "/RotatorSaveData";
            const string childSystem = "VoxelEngine.ChildrenEntitySystem";
            const string sky = "Manager.SkyRigidbody";
            const string skyData = sky + "/Data";
            const string f32 = "System.Single";
            const string boolean = "System.Boolean";
            const string none = "System.Void";
            const string vec3 = "UnityEngine.Vector3";
            const string float3 = "Unity.Mathematics.float3";
            try
            {
                MethodDefinition Require(string type, string name, bool isStatic, string returns, params string[] args)
                    => Method(module, type, name, isStatic, returns, args) is { HasBody: true } method
                        ? method
                        : throw new InvalidOperationException("Missing native passive-pivot method: " + type + "." + name);

                Require(rotator, "get_CurrentAngle", false, f32);
                Require(rotator, "ComputeStateFromAngle", false, f32, f32);
                Require(rotator, "ForceState", false, none, f32);
                Require(rotator, "ApplyTransform", false, none);
                Require(rotator, "get_LocalAxis", false, vec3);
                Require(rotator, "get_axisCenterWorldPos", false, vec3);
                Require(rotator, "get_saveData", false, saveData);
                Require(rotator, "set_saveData", false, none, saveData);
                Require(childSystem, "get_ChildrenEntity", false, "VoxelEngine.ChildrenEntity");
                Require(childSystem, "StartMoving", false, none);
                Require(childSystem, "StopMovement", false, none);
                Require(childSystem, "OnDestroy", false, none, "VoxelEngine.BrickUnspawnMode");
                Require(saveData, "get_minimumAngle", false, f32);
                Require(saveData, "get_maximumAngle", false, f32);
                Require(saveData, "get_isReversed", false, boolean);
                Require(saveData, "set_currentAngle", false, none, f32);
                Require(sky, "ScheduleJob", true, none);

                bool AnyField(string type, string name, string fieldType) =>
                    module.GetType(type)?.Fields.Any(field => field.Name == name && !field.IsStatic
                        && field.FieldType.FullName == fieldType) == true;

                if (!AnyField(rotator, "data", rotatorData)
                    || !AnyField(rotator, "isFullCircle", boolean)
                    || !Field(module, rotatorData, "range", f32, false)
                    || !Field(module, rotatorData, "startAngle", f32, false)
                    || !Field(module, rotatorData, "isHinge", boolean, false)
                    || !Field(module, "VoxelEngine.VoxelEntity", "Mass", f32, false)
                    || !Field(module, skyData, "linearVelocity", float3, false)
                    || !Field(module, skyData, "angularVelocity", float3, false)
                    || !Field(module, skyData, "gravityVector", vec3, false)
                    || !Field(module, skyData, "gravityFactor", f32, false))
                    throw new InvalidOperationException("Native Rotor/Hinge or parent rigidbody fields changed.");

                return new CapabilityResult(capability, true,
                    "Native Rotor/Hinge state control, movement suppression, and parent motion contracts validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }

        /// <summary>
        /// Validates the two-body force and point-motion contracts required by <see cref="ArticulatedHitchService"/>.
        /// </summary>
        public static CapabilityResult EvaluateArticulatedHitches(ModuleDefinition module)
        {
            const string capability = "articulatedHitches";
            var physics = EvaluateGridPhysics(module);
            if (!physics.Available)
                return new CapabilityResult(capability, false, "Grid physics unavailable: " + physics.Reason);
            var pointMotion = EvaluateGridPointMotion(module);
            if (!pointMotion.Available)
                return new CapabilityResult(capability, false, "Grid point motion unavailable: " + pointMotion.Reason);
            return new CapabilityResult(capability, true,
                "Validated two-body grid physics and point-motion contracts for articulated hitches.");
        }
    }
}
