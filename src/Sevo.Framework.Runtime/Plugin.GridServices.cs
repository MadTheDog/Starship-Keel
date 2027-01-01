using System;
using System.Linq;
using HarmonyLib;
using Mono.Cecil;
using Sevo.Framework.Sdk;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    public sealed partial class Plugin
    {
        private static CapabilityResult[] AuditServices(ModuleDefinition game)
        {
            try
            {
                var path = typeof(Mirror.NetworkServer).Assembly.Location;
                using var mirror = ModuleDefinition.ReadModule(path);
                return ContractAudit.EvaluateGridServices(game, mirror);
            }
            catch (Exception error)
            {
                return new[] { "gridPower", "gridThermal", "gridShield", "repairHook", "functionalBlockHealth",
                    "gridRecovery", "gridTelemetry", "modNetwork" }.Select(key => new CapabilityResult(key, false, error.Message)).ToArray();
            }
        }

        private CapabilityResult InstallGridService(CapabilityResult result)
        {
            var key = result.Name;
            var setting = "Enable" + char.ToUpperInvariant(key[0]) + key.Substring(1);
            var flag = System.Text.RegularExpressions.Regex.Replace(key, "([A-Z])", "_$1").ToUpperInvariant();
            Action stop = key switch
            {
                "gridTelemetry" => () => { GridTelemetryService.Enabled = false; GridTelemetryService.Clear(); },
                "gridPower" => GridPowerService.Stop,
                "gridThermal" => () => GridThermalService.Enabled = false,
                "gridShield" => () => GridShieldService.Enabled = false,
                "functionalBlockHealth" => () => FunctionalBlockHealth.Enabled = false,
                "repairHook" => RepairHookService.Stop,
                "modNetwork" => ModNetworkService.Stop,
                "gridRecovery" => GridRecoveryService.Disable,
                _ => throw new ArgumentOutOfRangeException(nameof(result))
            };
            return InstallContentHook(result, setting, flag, () => InstallContentHookPatches(result, patches =>
            {
                switch (key)
                {
                    case "gridTelemetry": GridTelemetryService.Enabled = true; break;
                    case "gridPower":
                        patches.Patch(AccessTools.DeclaredMethod(typeof(SystemsDataResources), "DisposeJobCallback"),
                            postfix: new HarmonyMethod(typeof(GridPowerService), "AfterJob"));
                        GridPowerService.Enabled = true;
                        break;
                    case "gridThermal": GridThermalService.Enabled = true; break;
                    case "gridShield": GridShieldService.Enabled = true; break;
                    case "functionalBlockHealth":
                        patches.Patch(AccessTools.DeclaredMethod(typeof(Brick), "OnHealthUpdated"),
                            postfix: new HarmonyMethod(typeof(FunctionalBlockHealth), "Health"));
                        patches.Patch(AccessTools.DeclaredMethod(typeof(EntityBricks), "OnEntityIsGameplayDestroyed"),
                            postfix: new HarmonyMethod(typeof(FunctionalBlockHealth), "Destroyed"));
                        FunctionalBlockHealth.Enabled = true;
                        break;
                    case "repairHook":
                        patches.Patch(AccessTools.DeclaredMethod(typeof(Player_NetworkSetup), "UserCode_CmdRepair"),
                            prefix: new HarmonyMethod(typeof(RepairHookService), "Before") { priority = Priority.Last });
                        RepairHookService.Enabled = true;
                        break;
                    case "modNetwork": ModNetworkService.Enable(); break;
                    case "gridRecovery":
                        patches.Patch(AccessTools.DeclaredMethod(typeof(ParentEntity), "TryRecoverFromWreck"),
                            prefix: new HarmonyMethod(typeof(GridRecoveryService), "Before"),
                            postfix: new HarmonyMethod(typeof(GridRecoveryService), "After"));
                        GridRecoveryService.Enable();
                        break;
                }
            }, stop));
        }
    }
}
