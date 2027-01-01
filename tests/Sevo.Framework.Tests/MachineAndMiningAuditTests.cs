using Mono.Cecil;
using Mono.Cecil.Cil;
using Sevo.Framework.Runtime;

internal static class MachineAndMiningAuditTests
{
    internal static void Run(ModuleDefinition module, Action<bool, string> check)
    {
        var machine = ContractAudit.EvaluateMachineRecipes(module);
        check(machine.Available, "machineRecipes contract audit passes: " + machine.Reason);
        var mining = ContractAudit.EvaluateTerrainMiningDrops(module);
        check(mining.Available, "terrainMiningDrops contract audit passes: " + mining.Reason);

        var originalMvid = module.Mvid;
        module.Mvid = Guid.NewGuid();
        try
        {
            check(ContractAudit.EvaluateMachineRecipes(module).Available,
                "machineRecipes survives unrelated assembly MVID change");
            check(ContractAudit.EvaluateTerrainMiningDrops(module).Available,
                "terrainMiningDrops survives unrelated assembly MVID change");
        }
        finally
        {
            module.Mvid = originalMvid;
        }

        // Verify breaking UI_Furnace.OnInputSlotUpdated rejects machineRecipes without affecting terrainMiningDrops.
        var uiFurnace = module.GetType("UI.UI_Furnace");
        var onInput = uiFurnace.Methods.Single(m => m.Name == "OnInputSlotUpdated");
        var publishIns = onInput.Body.Instructions.First(ins =>
            (ins.OpCode.Code == Code.Stfld && ins.Operand is FieldReference f && f.Name == "inputItemId")
            || ((ins.OpCode.Code == Code.Call || ins.OpCode.Code == Code.Callvirt)
                && ins.Operand is MethodReference mr && mr.Name == "SetItemIdInSlot"));
        var savedOp = publishIns.OpCode;
        var savedOperand = publishIns.Operand;
        publishIns.OpCode = OpCodes.Nop;
        publishIns.Operand = null;
        try
        {
            check(!ContractAudit.EvaluateMachineRecipes(module).Available,
                "breaking UI_Furnace input publication rejects machineRecipes");
            check(ContractAudit.EvaluateTerrainMiningDrops(module).Available,
                "machineRecipes failure stays isolated from terrainMiningDrops");
        }
        finally
        {
            publishIns.OpCode = savedOp;
            publishIns.Operand = savedOperand;
        }

        // Verify breaking CheckIfDropRock SpawnRandomItem rejects terrainMiningDrops without affecting machineRecipes.
        var octree = module.GetType("World.Terrain.OctreeNodeResources");
        var drop = octree.Methods.Single(m => m.Name is "CheckIfDropRock" or "RollMiningDrops");
        var spawnCall = drop.Body.Instructions.Single(ins =>
            ins.Operand is MethodReference mr && mr.Name == "SpawnRandomItem");
        var savedSpawnOp = spawnCall.OpCode;
        spawnCall.OpCode = OpCodes.Nop;
        try
        {
            check(!ContractAudit.EvaluateTerrainMiningDrops(module).Available,
                "removing SpawnRandomItem rejects terrainMiningDrops");
            check(ContractAudit.EvaluateMachineRecipes(module).Available,
                "terrainMiningDrops failure stays isolated from machineRecipes");
        }
        finally
        {
            spawnCall.OpCode = savedSpawnOp;
        }
    }
}
