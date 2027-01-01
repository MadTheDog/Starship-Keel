using Mono.Cecil;
using Mono.Cecil.Cil;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;

internal static class GridServiceTests
{
    private sealed class Probe : FunctionalBlockBehavior
    {
        internal readonly List<string> Events = new();
        public override void OnHealthUpdated(float damage, byte previous, byte current) => Events.Add($"{damage}/{previous}/{current}");
        public override void OnEntityIsGameplayDestroyed(bool destroyed) => Events.Add(destroyed.ToString());
    }

    internal static void Run(Action<bool, string> check)
    {
        check(GridRules.Advance(50, 10, 4, .5f, 100) == 42, "Generation integrates once after native consumption");
        check(GridRules.Advance(50, 100, 0, 1, 100) == 0, "Buffer never negative");
        check(GridRules.Advance(50, 0, 100, 1, 60) == 60, "Buffer respects capacity");
        check(GridRules.Authorize(20, 5, out var pulse) && pulse == -5, "Repair cap retains native repair sign");
        check(!GridRules.Authorize(20, 0, out _) && !GridRules.Authorize(20, 21, out _)
            && !GridRules.Authorize(20, -1, out _), "Repair veto, amplification and damage rejected");
        var probe = new Probe();
        var life = new FunctionalBlockLifetime<object>(new object(), _ => probe, error => throw error);
        life.HealthUpdated(1, 100, 90);
        life.Start(false);
        life.HealthUpdated(-1, 90, 100);
        life.GameplayDestroyed(true);
        life.GameplayDestroyed(false);
        life.Stop();
        life.GameplayDestroyed(true);
        check(probe.Events.SequenceEqual(new[] { "-1/90/100", "True", "False" }), "Health events respect placement lifetime");
        var packet = new GridTelemetry("grid", true, true, false, 2, 10, 5, true, 0.25f, 3, 4, 100).Encode();
        check(GridTelemetry.TryDecode(packet, out var value) && value.GridId == "grid" && value.HasHeat
            && value.HasPower && value.IsStalled && !value.AreSystemsOnline && value.PowerLevel == .5f
            && value.FlowIn == 3 && value.FlowOut == 4 && value.MaxStock == 100, "Server snapshot round trip");
        check(!GridTelemetry.TryDecode(packet[..^1], out _), "Truncated snapshot rejected");
        check(!GridTelemetry.TryDecode(packet.Append((byte)1).ToArray(), out _), "Extra snapshot data rejected");
        packet[0]++;
        check(!GridTelemetry.TryDecode(packet, out _), "Unknown protocol rejected");
        check(!GridTelemetry.TryDecode(new GridTelemetry("a", true, false, false, float.NaN, 0, 0,
            false, 0, 0, 0, 0).Encode(), out _), "Invalid server reading rejected");

        using var game = ModuleDefinition.ReadModule(".refs/game/Assembly-CSharp.dll");
        using var mirror = ModuleDefinition.ReadModule(".refs/game/Mirror.dll");
        var baseline = ContractAudit.EvaluateGridServices(game, mirror);
        foreach (var result in baseline) Console.WriteLine($"{result.Name} {result.Available} {result.Reason}");
        foreach (var result in baseline) check(result.Available, result.Name + " " + result.Reason);
        game.Mvid = Guid.NewGuid();
        mirror.Mvid = Guid.NewGuid();
        check(ContractAudit.EvaluateGridServices(game, mirror).All(c => c.Available), "MVID is diagnostic only");
        void Break(string key, MemberReference target)
        {
            string name = target.Name;
            target.Name += "_changed";
            try
            {
                var results = ContractAudit.EvaluateGridServices(game, mirror);
                check(!results.Single(c => c.Name == key).Available, key + " rejects " + name);
                check(results.Where(c => c.Name != key).All(c => c.Available), key + " failure isolated");
            }
            finally { target.Name = name; }
        }
        Break("gridPower", game.GetType("VoxelEngine.SystemsDataResources").Methods.Single(m => m.Name == "DisposeJobCallback"));
        Break("gridThermal", game.GetType("VoxelEngine.EntitySystems").Methods.Single(m => m.Name == "AddHeat"));
        Break("gridShield", game.GetType("VoxelEngine.EntityShield").Methods.Single(m => m.Name == "get_IsRaycastShieldOnline"));
        Break("functionalBlockHealth", game.GetType("VoxelEngine.Brick").Methods.Single(m => m.Name == "OnHealthUpdated"));
        Break("repairHook", game.GetType("Player_NetworkSetup").Methods.Single(m => m.Name == "UserCode_CmdRepair"));
        Break("gridRecovery", game.GetType("VoxelEngine.ParentEntity").Methods.Single(m => m.Name == "SetGameplayDestroyedState"));
        Break("modNetwork", mirror.GetType("Mirror.NetworkServer").Fields.Single(f => f.Name == "handlers"));
        Break("modNetwork", mirror.GetType("Mirror.NetworkClient").Methods.Single(m => m.Name == "Send" && m.HasGenericParameters));
        Break("gridPower", game.GetType("VoxelEngine.SystemsDataResources/UpdateJob").Fields.Single(f => f.Name == "turbineDatas"));
        Break("gridShield", game.GetType("VoxelEngine.EntityShield").Fields.Single(f => f.Name == "ShieldPoints"));
        var write = game.GetType("VoxelEngine.SystemsDataResources/UpdateJob").Methods.Single(m => m.Name == "Execute")
            .Body.Instructions.Single(i => i.OpCode.Code == Code.Stfld && i.Operand is FieldReference f && f.Name == "powerStored");
        write.OpCode = OpCodes.Nop;
        check(!ContractAudit.EvaluateGridServices(game, mirror).Single(c => c.Name == "gridPower").Available, "Missing storage rollover rejected");
    }
}
