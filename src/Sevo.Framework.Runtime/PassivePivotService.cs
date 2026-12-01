using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Manager;
using Sevo.Framework.Sdk;
using UnityEngine;
using VoxelEngine;
using NVector3 = System.Numerics.Vector3;

namespace Sevo.Framework.Runtime
{
    /// <summary>Live handle owning passive free-pivot mode on a single stock Rotor or Hinge.</summary>
    public sealed class PassivePivotHandle : IDisposable
    {
        private readonly PassivePivotService.PivotEntry entry;

        internal PassivePivotHandle(PassivePivotService.PivotEntry entry) => this.entry = entry;

        public BrickCoord Placement => entry.Rotator.brickCoord;
        public PassivePivotConfig Config => entry.Config;
        public bool IsActive => entry.Active;
        public float CurrentAngleDegrees => entry.LastAngleDegrees;
        public float AngularVelocityDegreesPerSecond => entry.AngularVelocityDegPerSec;

        public void UpdateConfig(PassivePivotConfig config)
        {
            entry.Config = config ?? throw new ArgumentNullException(nameof(config));
        }

        /// <summary>Queues an external torque impulse (N*m) about the joint axis for the next simulation step.</summary>
        public void ApplyExternalTorque(float torqueNm)
        {
            if (entry.Active && float.IsFinite(torqueNm))
                entry.PendingExternalTorqueNm += torqueNm;
        }

        public void Dispose() => PassivePivotService.Release(entry);
    }

    /// <summary>
    /// Opt-in passive / free-pivot joint mode for stock Rotors and Hinges on solo grids.
    /// Suppresses motorized drive and integrates inertial, gravitational, and mod-supplied external torques
    /// around the mechanism axis with configurable damping and angle limits.
    /// </summary>
    public static class PassivePivotService
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<RotatorSystem, PivotEntry> Active = new Dictionary<RotatorSystem, PivotEntry>();
        private static readonly Dictionary<(VoxelEntityID Entity, int Instance), PivotEntry> ByPlacement =
            new Dictionary<(VoxelEntityID, int), PivotEntry>();

        private static MethodInfo? stopMovement;
        private static MethodInfo? applyTransform;
        private static FieldInfo? isFullCircleField;
        private static FieldInfo? rotatorDataField;
        private static FieldInfo? rangeField;
        private static FieldInfo? startAngleField;
        private static Action<string>? warn;
        private static bool enabled;
        private static int lastFrame = -1;

        public static bool IsAvailable => enabled;

        /// <summary>Switches a live stock Rotor or Hinge at <paramref name="placement"/> into passive free-pivot mode.</summary>
        public static bool TryEnablePassiveMode(BrickCoord placement, PassivePivotConfig config, out PassivePivotHandle? handle)
        {
            handle = null;
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (!enabled || !placement.IsValid || placement.Command is not RotatorSystem rotator)
                return false;
            return TryEnablePassiveMode(rotator, config, out handle);
        }

        /// <summary>Switches a live <see cref="RotatorSystem"/> (Rotor or Hinge) into passive free-pivot mode.</summary>
        public static bool TryEnablePassiveMode(RotatorSystem rotator, PassivePivotConfig config, out PassivePivotHandle? handle)
        {
            handle = null;
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (!enabled || !IsSafeMainThread || rotator == null || !rotator.brickCoord.IsValid)
                return false;

            var key = (rotator.brickCoord.entityID, rotator.brickCoord.brickData.instanceId);
            lock (Gate)
            {
                if (Active.ContainsKey(rotator))
                    return false;
                var entry = new PivotEntry(rotator, key, config)
                {
                    LastAngleDegrees = rotator.CurrentAngle
                };
                Active.Add(rotator, entry);
                ByPlacement[key] = entry;
                try { stopMovement?.Invoke(rotator, null); }
                catch (Exception ex) { warn?.Invoke("Passive pivot could not stop prior motor motion: " + ex.Message); }
                handle = new PassivePivotHandle(entry);
                return true;
            }
        }

        public static bool IsPassive(BrickCoord placement)
        {
            if (!enabled || !placement.IsValid) return false;
            lock (Gate) return ByPlacement.ContainsKey((placement.entityID, placement.brickData.instanceId));
        }

        public static bool IsPassive(RotatorSystem rotator)
        {
            if (!enabled || rotator == null) return false;
            lock (Gate) return Active.ContainsKey(rotator);
        }

        /// <summary>Queues an external torque (N*m) about the passive joint axis for the next physics step.</summary>
        public static bool TryApplyExternalTorque(BrickCoord placement, float torqueNm)
        {
            if (!enabled || !placement.IsValid || !float.IsFinite(torqueNm)) return false;
            lock (Gate)
            {
                if (!ByPlacement.TryGetValue((placement.entityID, placement.brickData.instanceId), out var entry) || !entry.Active)
                    return false;
                entry.PendingExternalTorqueNm += torqueNm;
                return true;
            }
        }

        internal static void Release(PivotEntry entry)
        {
            lock (Gate)
            {
                if (!entry.Active) return;
                entry.Active = false;
                Active.Remove(entry.Rotator);
                if (ByPlacement.TryGetValue(entry.Key, out var existing) && ReferenceEquals(existing, entry))
                    ByPlacement.Remove(entry.Key);
            }
        }

        internal static void Install(Harmony harmony, Action<string> logWarning)
        {
            const BindingFlags anyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var startMoving = AccessTools.DeclaredMethod(typeof(ChildrenEntitySystem), "StartMoving", Type.EmptyTypes)
                ?? throw new MissingMethodException("ChildrenEntitySystem.StartMoving");
            var onDestroy = AccessTools.DeclaredMethod(typeof(ChildrenEntitySystem), "OnDestroy", new[] { typeof(BrickUnspawnMode) })
                ?? throw new MissingMethodException("ChildrenEntitySystem.OnDestroy");
            var schedule = AccessTools.DeclaredMethod(typeof(SkyRigidbody), nameof(SkyRigidbody.ScheduleJob), Type.EmptyTypes)
                ?? throw new MissingMethodException("SkyRigidbody.ScheduleJob");

            stopMovement = AccessTools.DeclaredMethod(typeof(ChildrenEntitySystem), "StopMovement", Type.EmptyTypes)
                ?? throw new MissingMethodException("ChildrenEntitySystem.StopMovement");
            applyTransform = typeof(RotatorSystem).GetMethod("ApplyTransform", anyInstance, null, Type.EmptyTypes, null)
                ?? throw new MissingMethodException("RotatorSystem.ApplyTransform");
            isFullCircleField = typeof(RotatorSystem).GetField("isFullCircle", anyInstance)
                ?? throw new MissingFieldException("RotatorSystem", "isFullCircle");
            rotatorDataField = typeof(RotatorSystem).GetField("data", anyInstance)
                ?? throw new MissingFieldException("RotatorSystem", "data");
            rangeField = rotatorDataField.FieldType.GetField("range", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(rotatorDataField.FieldType.FullName, "range");
            startAngleField = rotatorDataField.FieldType.GetField("startAngle", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(rotatorDataField.FieldType.FullName, "startAngle");

            harmony.Patch(startMoving, prefix: new HarmonyMethod(typeof(PassivePivotService), nameof(SuppressMotorizedMove)));
            harmony.Patch(onDestroy, postfix: new HarmonyMethod(typeof(PassivePivotService), nameof(OnMechanismDestroyed)));
            harmony.Patch(schedule, prefix: new HarmonyMethod(typeof(PassivePivotService), nameof(BeforePhysicsSchedule)));

            warn = logWarning;
            lastFrame = -1;
            enabled = true;
        }

        internal static void Disable()
        {
            enabled = false;
            lock (Gate)
            {
                foreach (var entry in Active.Values) entry.Active = false;
                Active.Clear();
                ByPlacement.Clear();
            }
            warn = null;
        }

        private static bool IsSafeMainThread => enabled && GameloopManager.IsMainThread
            && !GameloopManager.IsNativeContainerAccessUnsafe && FunctionalCommandState.IsSolo
            && !PlayerState.InLoadingScreen && !PlayerState.IsQuittingToDesktopOrTitle && !PlayerState.InMenu;

        private static bool SuppressMotorizedMove(ChildrenEntitySystem __instance)
        {
            if (!enabled || __instance is not RotatorSystem rotator) return true;
            lock (Gate) return !Active.ContainsKey(rotator);
        }

        private static void OnMechanismDestroyed(ChildrenEntitySystem __instance)
        {
            if (__instance is not RotatorSystem rotator) return;
            PivotEntry? entry;
            lock (Gate) Active.TryGetValue(rotator, out entry);
            if (entry != null) Release(entry);
        }

        private static void BeforePhysicsSchedule()
        {
            if (!IsSafeMainThread || Time.frameCount == lastFrame) return;
            float dt = Time.deltaTime;
            if (!float.IsFinite(dt) || dt <= 1e-6f) return;
            lastFrame = Time.frameCount;

            PivotEntry[] snapshot;
            lock (Gate)
            {
                if (Active.Count == 0) return;
                snapshot = new PivotEntry[Active.Count];
                Active.Values.CopyTo(snapshot, 0);
            }

            foreach (var entry in snapshot)
            {
                if (!entry.Active) continue;
                try { StepEntry(entry, dt); }
                catch (Exception ex)
                {
                    warn?.Invoke("Disabled passive pivot after runtime error: " + ex.Message);
                    Release(entry);
                }
            }
        }

        private static void StepEntry(PivotEntry entry, float dt)
        {
            var rotator = entry.Rotator;
            var parent = rotator.parentEntity;
            var child = rotator.ChildrenEntity;
            if (parent == null || child == null || !rotator.brickCoord.IsValid)
            {
                Release(entry);
                return;
            }

            // Read parent rigidbody motion for inertial & gravitational coupling.
            var parentLinVel = NVector3.Zero;
            var parentAngVel = NVector3.Zero;
            var worldGravity = NVector3.Zero;
            if (parent.Rigidbody is { } body && body.OwnSkyRigidbody.IsValid)
            {
                var data = body.OwnSkyRigidbody.Data;
                parentLinVel = new NVector3(data.linearVelocity.x, data.linearVelocity.y, data.linearVelocity.z);
                parentAngVel = new NVector3(data.angularVelocity.x, data.angularVelocity.y, data.angularVelocity.z);
                var g = data.gravityVector * data.gravityFactor;
                worldGravity = new NVector3(g.x, g.y, g.z);
            }

            var parentLinAccel = entry.HasMotionSample ? (parentLinVel - entry.PrevLinearVelocity) / dt : NVector3.Zero;
            var parentAngAccel = entry.HasMotionSample ? (parentAngVel - entry.PrevAngularVelocity) / dt : NVector3.Zero;
            entry.PrevLinearVelocity = parentLinVel;
            entry.PrevAngularVelocity = parentAngVel;
            entry.HasMotionSample = true;

            // Compute world pivot axis and child lever arm.
            var parentRot = parent.TransformData.rotation;
            var worldAxisUnity = parentRot * rotator.LocalAxis;
            var worldAxis = new NVector3(worldAxisUnity.x, worldAxisUnity.y, worldAxisUnity.z);
            var pivotWorld = rotator.axisCenterWorldPos;
            var childWorld = PositionManager.ToWorldPosition(child.TransformData.systemPosition);
            var leverUnity = childWorld - pivotWorld;
            var leverArm = new NVector3(leverUnity.x, leverUnity.y, leverUnity.z);

            float externalTorque = entry.PendingExternalTorqueNm;
            entry.PendingExternalTorqueNm = 0f;

            float childMass = float.IsFinite(child.Mass) && child.Mass > 0.01f ? child.Mass : 1f;
            float alpha = PassivePivotSolver.ComputeAngularAccelerationRadPerSecSq(
                worldAxis, leverArm, worldGravity, parentLinAccel, parentAngAccel,
                externalTorque, childMass, effectiveInertiaKgM2: 0f, entry.Config);

            var save = rotator.saveData;
            bool isFullCircle = isFullCircleField != null && isFullCircleField.GetValue(rotator) is true;
            float nativeMin = save.minimumAngle;
            float nativeMax = save.maximumAngle;
            if (nativeMax <= nativeMin && rotatorDataField?.GetValue(rotator) is object rawData)
            {
                float start = startAngleField != null && startAngleField.GetValue(rawData) is float s ? s : 0f;
                float range = rangeField != null && rangeField.GetValue(rawData) is float r ? r : 360f;
                nativeMin = Math.Min(start, start + range);
                nativeMax = Math.Max(start, start + range);
            }

            float currentAngle = rotator.CurrentAngle;
            var next = PassivePivotSolver.Step(
                currentAngle, entry.AngularVelocityDegPerSec, alpha, dt,
                entry.Config, isFullCircle, nativeMin, nativeMax);

            entry.LastAngleDegrees = next.AngleDegrees;
            entry.AngularVelocityDegPerSec = next.AngularVelocityDegreesPerSecond;

            float state = rotator.ComputeStateFromAngle(next.AngleDegrees);
            if (save.isReversed) state = 1f - state;
            rotator.ForceState(state);
            applyTransform?.Invoke(rotator, null);

            save.currentAngle = next.AngleDegrees;
            rotator.saveData = save;
        }

        internal sealed class PivotEntry
        {
            internal RotatorSystem Rotator { get; }
            internal (VoxelEntityID Entity, int Instance) Key { get; }
            internal PassivePivotConfig Config { get; set; }
            internal bool Active { get; set; } = true;
            internal float LastAngleDegrees { get; set; }
            internal float AngularVelocityDegPerSec { get; set; }
            internal float PendingExternalTorqueNm { get; set; }
            internal bool HasMotionSample { get; set; }
            internal NVector3 PrevLinearVelocity { get; set; }
            internal NVector3 PrevAngularVelocity { get; set; }

            internal PivotEntry(RotatorSystem rotator, (VoxelEntityID, int) key, PassivePivotConfig config)
            {
                Rotator = rotator;
                Key = key;
                Config = config;
            }
        }
    }
}
