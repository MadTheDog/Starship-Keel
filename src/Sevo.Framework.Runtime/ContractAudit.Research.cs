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
        /// Validates the native schematic unlock gate and stock research lookup contracts.
        /// </summary>
        public static CapabilityResult EvaluateResearchUnlockGates(ModuleDefinition module)
        {
            const string capability = "researchUnlockGates";
            const string researchCommon = "VoxelEngine.Crafting.ResearchCommon";
            const string researchId = "VoxelEngine.Crafting.ResearchId";
            const string playerState = "PlayerState";
            try
            {
                var isAvailable = Method(module, researchCommon, "IsSchematicAvailable", true, "System.Boolean", "System.Int32")
                    ?? throw new InvalidOperationException("Missing native ResearchCommon.IsSchematicAvailable(int).");
                var isUnlocked = Method(module, researchCommon, "IsUnlocked", true, "System.Boolean", researchId)
                    ?? throw new InvalidOperationException("Missing native ResearchCommon.IsUnlocked(ResearchId).");
                var gameMode = Method(module, playerState, "get_gameMode", true, "PlayerState/GameMode")
                    ?? throw new InvalidOperationException("Missing native PlayerState.get_gameMode().");
                var enumType = module.GetType(researchId);
                if (enumType == null || !enumType.IsEnum)
                    throw new InvalidOperationException("Missing native ResearchId enum.");

                if (!isAvailable.HasBody || !isUnlocked.HasBody)
                    throw new InvalidOperationException("Native research method bodies are unavailable.");

                if (!HasManagedSaveIdentity(module) || !HasMachineCargoPort(module) || Method(module, "SaveManager", "ResetGame", true, "System.Void") == null
                    || Method(module, "NetworkedBuilder", "LocalVoxelAction", false, "System.Void", "VoxelEngine.VoxelActionData", "System.Boolean", "System.Int32") == null
                    || Method(module, "VoxelEngine.VoxelActionData", "get_type", false, "VoxelEngine.VoxelActionType") == null
                    || Method(module, "VoxelEngine.VoxelActionData", "get_brickData", false, "VoxelEngine.BrickInstanceData") == null
                    || !Field(module, "VoxelEngine.BrickInstanceData", "brickId", "System.UInt16", false)
                    || !Field(module, "VoxelEngine.CraftingSchematic", "Index", "VoxelEngine.CraftingSchematic[]", true)
                    || !Field(module, "VoxelEngine.CraftingSchematic", "id", "System.Int32", false)
                    || !Field(module, "VoxelEngine.CraftingSchematic", "output", "VoxelEngine.CraftingElement", false)
                    || !Field(module, "VoxelEngine.CraftingElement", "id", "System.Int32", false)
                    || !Field(module, "VoxelEngine.CraftingElement", "itemType", "Game.WorldItemType", false))
                    throw new InvalidOperationException("Research save lifecycle or schematic output identity changed.");
                var body = isAvailable.Body.Instructions;
                bool checksGameMode = body.Any(ins => (ins.OpCode.Code == Code.Call || ins.OpCode.Code == Code.Callvirt)
                    && ins.Operand is MethodReference mr && mr.FullName == gameMode.FullName);
                bool callsIsUnlocked = body.Any(ins => (ins.OpCode.Code == Code.Call || ins.OpCode.Code == Code.Callvirt)
                    && ins.Operand is MethodReference mr && mr.FullName == isUnlocked.FullName);
                if (!checksGameMode || !callsIsUnlocked)
                    throw new InvalidOperationException("ResearchCommon.IsSchematicAvailable no longer checks gameMode and ResearchCommon.IsUnlocked.");

                return new CapabilityResult(capability, true,
                    "Native schematic unlock gate, Creative-mode bypass, and stock research lookup validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }
    }
}
