using System;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        /// <summary>
        /// Validates the native grid power/heat/stall accounting and block-assembly contracts required by
        /// multi-I/O machine processing and generalized assembly modifiers.
        /// </summary>
        public static CapabilityResult EvaluateMultiIoMachines(ModuleDefinition module)
        {
            const string capability = "multiIoMachines";
            const string systemResources = "VoxelEngine.EntitySystemResources";
            const string systemData = systemResources + "/EntitySystemData";
            try
            {
                var assemblies = EvaluateBlockAssemblies(module);
                if (!assemblies.Available)
                    throw new InvalidOperationException("Block assemblies unavailable: " + assemblies.Reason);

                if (!Field(module, systemResources, "datas", "Unity.Collections.NativeList`1<" + systemData + ">", true)
                    || !Field(module, systemData, "powerConsumedFromJobs", "System.Single", false)
                    || !Field(module, systemData, "heatProducedFromJobs", "System.Single", false)
                    || !Field(module, systemData, "IsOnline", "System.Boolean", false)
                    || !Field(module, systemData, "isDestroyed", "System.Boolean", false)
                    || Method(module, systemData, "get_IsStalled", false, "System.Boolean") == null
                    || Method(module, "VoxelEngine.StorageCommon", "get_CONTEXT", true, "VoxelEngine.StorageContext") == null)
                    throw new InvalidOperationException("Native entity system power/heat/stall or storage context contracts changed.");

                return new CapabilityResult(capability, true,
                    "Native grid power/heat/stall state, storage context, and generalized block assembly modifier contracts validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }
    }
}
