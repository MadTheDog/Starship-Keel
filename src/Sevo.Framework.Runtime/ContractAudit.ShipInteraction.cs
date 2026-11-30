using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluateShipInteraction(ModuleDefinition module)
        {
            const string capability = "shipInteraction";
            const string targetManager = "UI.HUD_TargetManager";
            const string trackingResources = "UI.HUD_TrackingWidgetResources";
            const string trackingData = "UI.TrackingData";
            const string targetMenu = "UI.HUD_TargetMenu";
            const string hudSpaceship = "UI.HUD_Spaceship";
            const string holomap = "UI.UI_Holomap";
            const string uiCommon = "UI.UI_Common";
            const string spaceship = "Spaceship";
            const string baseVehicle = "BaseVehicle";
            const string dependency = "Manager.Dependency";

            try
            {
                if (!Field(module, targetManager, "IsActive", "Common.BoolEventVariable", true)
                    || Method(module, targetManager, "get_Spaceship", true, spaceship) is not { IsPublic: true }
                    || Method(module, targetManager, "get_PlayerEntity", true, "VoxelEngine.ParentEntity") is not { IsPublic: true }
                    || Method(module, targetManager, "get_CurrentTargetId", true, "System.Int32") is not { IsPublic: true }
                    || Method(module, targetManager, "get_CurrentTarget", true, trackingData) is not { IsPublic: true }
                    || Method(module, targetManager, "OnNewHolomapTarget", true, "System.Void", "System.Int32", spaceship) is not { IsPublic: true })
                    throw new InvalidOperationException("Native HUD_TargetManager targeting contract changed.");

                if (!Field(module, trackingResources, "datas", "Common.NativeRecyclableContainer`1<UI.TrackingData>", true))
                    throw new InvalidOperationException("Native HUD_TrackingWidgetResources.datas array changed.");

                if (!Field(module, trackingData, "transformId", "System.Int32", false)
                    || !Field(module, trackingData, "elementId", "System.Int32", false)
                    || !Field(module, trackingData, "starDataSeed", "Unity.Mathematics.uint2", false)
                    || !Field(module, trackingData, "starDataSector", "Vector3i", false)
                    || !Field(module, trackingData, "targetType", "UI.TargetType", false)
                    || !Field(module, trackingData, "isWaypoint", "System.Int32", false)
                    || !Field(module, trackingData, "isDistress", "System.Int32", false)
                    || Method(module, trackingData, "get_IsValid", false, "System.Boolean") is not { IsPublic: true }
                    || Method(module, trackingData, "get_IsHidden", false, "System.Boolean") is not { IsPublic: true }
                    || Method(module, trackingData, "get_IsEntity", false, "System.Boolean") is not { IsPublic: true }
                    || Method(module, trackingData, "get_Range", false, "System.Single") is not { IsPublic: true }
                    || Method(module, trackingData, "get_SystemPosition", false, "Vector3l") is not { IsPublic: true }
                    || Method(module, trackingData, "GetEntity", false, "VoxelEngine.ParentEntity") is not { IsPublic: true }
                    || Method(module, trackingData, "GetName", false, "System.String") is not { IsPublic: true }
                    || Method(module, trackingData, "BuildContextualMenu", false, "System.Void",
                        "System.Collections.Generic.List`1<System.Action>", "System.Text.StringBuilder", spaceship) is not { IsPublic: true, HasBody: true })
                    throw new InvalidOperationException("Native TrackingData target inspection or BuildContextualMenu contract changed.");

                if (!Field(module, targetMenu, "IsMenuOpened", "Common.BoolEventVariable", true))
                    throw new InvalidOperationException("Native HUD_TargetMenu.IsMenuOpened changed.");

                if (Method(module, uiCommon, "TryGetWidgetPosition", true, "System.Boolean",
                        "UnityEngine.Camera", "UnityEngine.Vector3", "UnityEngine.Vector3", "UnityEngine.Vector3&") is not { IsPublic: true })
                    throw new InvalidOperationException("Native UI_Common.TryGetWidgetPosition projection signature changed.");

                if (Method(module, "PositionManager", "ToWorldPosition", true, "UnityEngine.Vector3", "Vector3l") is not { IsPublic: true })
                    throw new InvalidOperationException("Native PositionManager.ToWorldPosition changed.");

                if (!Field(module, dependency, "RenderPipeline", "Common.Rendering.RenderingPipeline", true)
                    || Method(module, dependency, "get_PlayerManager", true, "Game.PlayerCommandManager") is not { IsPublic: true })
                    throw new InvalidOperationException("Native Dependency camera or player manager accessor changed.");

                var shipType = module.GetType(spaceship)
                    ?? throw new InvalidOperationException("Missing native Spaceship type.");
                if (Method(module, spaceship, "CheckPlayerViewInput", false, "System.Void") is not { HasBody: true })
                    throw new InvalidOperationException("Native Spaceship.CheckPlayerViewInput hook point changed.");

                var vehicleType = module.GetType(baseVehicle)
                    ?? throw new InvalidOperationException("Missing native BaseVehicle type.");
                if (!vehicleType.Fields.Any(f => f.Name == "ViewLocked" && f.IsStatic && f.FieldType.FullName == "System.Boolean"))
                    throw new InvalidOperationException("Native BaseVehicle.ViewLocked field changed.");

                if (!Field(module, hudSpaceship, "IsActive", "Common.BoolEventVariable", true)
                    || Method(module, holomap, "Open", true, "System.Void", "VoxelEngine.ComputerSpaceship") is not { IsPublic: true })
                    throw new InvalidOperationException("Native Holomap open contract changed.");

                if (Method(module, "VoxelEngine.ActionActivate", "ExitYoke", false, "System.Void") is not { IsPublic: true })
                    throw new InvalidOperationException("Native ActionActivate.ExitYoke contract changed.");

                var driveType = module.GetType("SpaceshipDrive")
                    ?? throw new InvalidOperationException("Missing native SpaceshipDrive type.");
                if (Method(module, "SpaceshipDrive", "UpdateShipTransform", false, "System.Void", "Game.VehicleControlInput") is not { IsPublic: true, HasBody: true }
                    || !driveType.Fields.Any(f => f.Name == "spaceship" && !f.IsStatic && f.FieldType.FullName == spaceship))
                    throw new InvalidOperationException("Native SpaceshipDrive.UpdateShipTransform flight input hook changed.");

                if (Method(module, "VoxelEngine.EntitySubSystems", "SetNewSubSystemTarget", false, "System.Void", "VoxelEngine.SubSystemTarget") is not { IsPublic: true }
                    || !Field(module, "VoxelEngine.EntitySubSystems", "SubSystemTarget", "VoxelEngine.SubSystemTarget", false))
                    throw new InvalidOperationException("Native EntitySubSystems targeting contract changed.");

                return new CapabilityResult(capability, true,
                    "Validated ship crosshair targeting (grids, ships, stations, gas clouds), contextual F-menu actions, subsystem selection, Holomap, keyboard flight during modals, and Free Look hook.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }
    }
}
