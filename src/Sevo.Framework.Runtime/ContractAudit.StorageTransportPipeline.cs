using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluateStorageTransportPipeline(ModuleDefinition module)
        {
            const string capability = "storageTransportPipeline";
            try
            {
                void Require(bool ok, string reason)
                {
                    if (!ok) throw new InvalidOperationException(reason);
                }

                var jobs = module.GetType("VoxelEngine.StorageJobs");
                Require(jobs != null, "Missing VoxelEngine.StorageJobs.");
                Require(jobs!.Methods.Any(m => m.Name == "ScheduleFromGraph" && m.IsStatic && m.Parameters.Count == 1
                        && m.ReturnType.FullName == "Unity.Jobs.JobHandle"),
                    "Missing StorageJobs.ScheduleFromGraph(JobHandle).");
                Require(jobs.Fields.Any(f => f.Name == "handle" && f.IsStatic), "Missing StorageJobs.handle.");
                Require(jobs.Fields.Any(f => f.Name == "DebugStorageId" && f.IsStatic), "Missing StorageJobs.DebugStorageId.");

                var common = module.GetType("VoxelEngine.StorageCommon");
                Require(common != null && common.Methods.Any(m => m.Name == "get_CONTEXT" && m.IsStatic), "Missing StorageCommon.CONTEXT.");
                Require(common!.Methods.Any(m => m.Name == "IsConnectedToStorage" && m.IsStatic), "Missing StorageCommon.IsConnectedToStorage.");
                Require(common.Methods.Any(m => m.Name == "FetchConnectedStorageIds" && m.IsStatic), "Missing StorageCommon.FetchConnectedStorageIds.");

                var ctx = module.GetType("VoxelEngine.StorageContext");
                Require(ctx != null, "Missing VoxelEngine.StorageContext.");
                foreach (var fn in new[] { "entityStorageDatas", "filterDatas", "prefabDatas", "stateDatas", "deltaTime", "time", "frameCount" })
                    Require(ctx!.Fields.Any(f => f.Name == fn), "Missing StorageContext." + fn);

                var data = module.GetType("VoxelEngine.StorageContainerData");
                Require(data != null, "Missing VoxelEngine.StorageContainerData.");
                foreach (var fn in new[] { "type", "linkCount", "neighbors", "transferMode", "lastTransferTime", "lastInvalidQueryTime", "transferCooldown", "requestId", "rootFilterId", "brickInstanceId", "parentEntityId" })
                    Require(data!.Fields.Any(f => f.Name == fn), "Missing StorageContainerData." + fn);

                var invSync = module.GetType("Network.InventorySynchronization");
                Require(invSync != null && invSync.Methods.Any(m => m.Name == "get_StorageBatch" && m.IsStatic), "Missing InventorySynchronization.StorageBatch.");

                var mdd = module.GetType("VoxelEngine.MaterialDynamicData");
                Require(mdd != null && mdd.Fields.Any(f => f.Name == "job" && f.IsStatic), "Missing MaterialDynamicData.job.");

                var sysRes = module.GetType("VoxelEngine.EntitySystemResources");
                Require(sysRes != null && sysRes.Fields.Any(f => f.Name == "datas" && f.IsStatic), "Missing EntitySystemResources.datas.");

                return new CapabilityResult(capability, true, "Native StorageJobs.ScheduleFromGraph pipeline contract validated.");
            }
            catch (Exception ex)
            {
                return new CapabilityResult(capability, false, ex.Message);
            }
        }
    }
}
