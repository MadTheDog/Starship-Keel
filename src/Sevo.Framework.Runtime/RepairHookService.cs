using System;
using Manager;
using Mirror;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    // Return the authorized number of hit points per hit. Zero vetoes the whole pulse.
    public delegate int RepairPolicy(Player_NetworkSetup player, ParentEntity grid, Vector3 localPoint, int requested);

    public static class RepairHookService
    {
        internal static bool Enabled;
        private static RepairPolicy? policy;

        public static bool TryRegister(RepairPolicy handler)
        {
            if (!Enabled || handler == null || policy != null) return false;
            policy = handler;
            return true;
        }

        public static void Remove(RepairPolicy handler)
        {
            if (policy == handler) policy = null;
        }

        internal static void Stop() { Enabled = false; policy = null; }

        internal static bool Before(Player_NetworkSetup __instance, VoxelEntityID __0, Vector3 __1, ref float __2)
        {
            var handler = policy;
            if (handler == null) return true;
            try
            {
                if (!NetworkServer.active || !GridAccess.Safe || !float.IsFinite(__1.sqrMagnitude)
                    || !float.IsFinite(__2) || __2 > -1 || __2 <= int.MinValue
                    || !(__0.Entity is ParentEntity grid) || !GridAccess.Live(grid)) return false;
                int requested = (int)-__2;
                var allowed = handler(__instance, grid, __1, requested);
                return GridRules.Authorize(requested, allowed, out __2);
            }
            catch (Exception error) { Debug.LogException(error); return false; }
        }
    }

    public static class FunctionalBlockHealth
    {
        internal static bool Enabled;

        private static bool Resolve(FunctionalBlockContext context, out BrickCoord placement, out BrickInstanceData data)
        {
            placement = default;
            data = default;
            if (!Enabled || !GridAccess.Safe || context == null || !context.TryGetPlacement(out placement)
                || !placement.IsValid || placement.entity == null) return false;
            data = placement.entity.Bricks.GetBrickData(placement.brickData.instanceId);
            return data.IsValid && data.brickId == placement.brickData.brickId;
        }

        public static bool TryRead(FunctionalBlockContext context, out float healthFactor)
        {
            healthFactor = 0;
            if (!Resolve(context, out _, out var data)) return false;
            healthFactor = data.healthScore / 255f;
            return true;
        }

        /// <summary>Positive points damage, negative points repair.</summary>
        public static bool TryDamage(FunctionalBlockContext context, int points)
        {
            if (points == 0 || !Resolve(context, out var placement, out var data) || !NetworkServer.active
                || Math.Abs((long)points) > data.MaximumHealthPoint) return false;
            placement.entity.Bricks.DamageBrick(data.instanceId, points, false, default);
            return true;
        }

        internal static void Health(BrickCoord __0, float __1, byte __2, byte __3)
        {
            if (!FunctionalCommandState.IsSolo || !KeelFunctionalCommand.Enabled) return;
            try
            {
                if (__0.Command is IFunctionalCommand command)
                    command.FunctionalState.HealthUpdated(__1, __2, __3);
            }
            catch (Exception error) { Debug.LogException(error); }
        }

        internal static void Destroyed(EntityBricks __instance, bool __0)
        {
            try { FunctionalCommandState.GameplayDestroyed(__instance, __0); }
            catch (Exception error) { Debug.LogException(error); }
        }
    }
}
