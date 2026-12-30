using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluatePhysicalWiring(ModuleDefinition module)
        {
            const string capability = "physicalWiring";
            try
            {
                void Require(bool ok, string reason)
                {
                    if (!ok) throw new InvalidOperationException(reason);
                }

                var btn = module.GetType("VoxelEngine.CommandButton");
                Require(btn != null && btn.Methods.Any(m => m.Name == "Activate" && m.Parameters.Count == 3),
                    "Missing CommandButton.Activate(bool, PlayerCommandManager, float).");

                var slider = module.GetType("VoxelEngine.CommandManualController");
                Require(slider != null, "Missing VoxelEngine.CommandManualController.");
                Require(slider!.Methods.Any(m => m.Name == "CanLinkToCommand" && m.Parameters.Count == 1),
                    "Missing CommandManualController.CanLinkToCommand.");
                Require(slider.Methods.Any(m => m.Name == "OnDataUpdated" && m.Parameters.Count == 0),
                    "Missing CommandManualController.OnDataUpdated.");
                Require(slider.Methods.Any(m => m.Name == "get_value" && m.ReturnType.FullName == "System.Single"),
                    "Missing CommandManualController.get_value.");
                Require(slider.Fields.Any(f => f.Name == "positionPct"),
                    "Missing CommandManualController.positionPct.");

                var gauge = module.GetType("VoxelEngine.CommandGauge");
                Require(gauge != null && gauge.Methods.Any(m => m.Name == "CanBeLinkTargetFromCommand" && m.Parameters.Count == 1),
                    "Missing CommandGauge.CanBeLinkTargetFromCommand.");

                var ind = module.GetType("VoxelEngine.CommandIndicator");
                Require(ind != null && ind.Methods.Any(m => m.Name == "OnStateUpdated" && m.Parameters.Count == 1),
                    "Missing CommandIndicator.OnStateUpdated.");

                var stateSrc = module.GetType("VoxelEngine.ICommandDisplayableStateSource");
                Require(stateSrc != null && stateSrc.Properties.Any(p => p.Name == "StateDataDefaultPercent"),
                    "Missing ICommandDisplayableStateSource.StateDataDefaultPercent.");

                return new CapabilityResult(capability, true, "Native button, slider, gauge, and indicator wiring hooks validated.");
            }
            catch (Exception ex)
            {
                return new CapabilityResult(capability, false, ex.Message);
            }
        }
    }
}
