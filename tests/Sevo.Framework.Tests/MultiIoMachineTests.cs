using Mono.Cecil;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;

internal static class MultiIoMachineTests
{
    private sealed class MockPort : IMachineProcessPort
    {
        public bool IsPoweredAndUnstalled { get; set; } = true;
        public bool OutputFull { get; set; }
        public Dictionary<string, int> Items { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, float> Fluids { get; } = new(StringComparer.Ordinal);

        public int GetAvailableItemCount(string itemKey) => Items.TryGetValue(itemKey, out int n) ? n : 0;
        public float GetAvailableFluidLiters(string fluidKey) => Fluids.TryGetValue(fluidKey, out float v) ? v : 0f;
        public bool CanAcceptItemOutput(string itemKey, int quantity) => !OutputFull;
        public bool CanAcceptFluidOutput(string fluidKey, float liters) => !OutputFull;

        public bool TryConsumeInputs(IReadOnlyList<MachineItemStack> items, IReadOnlyList<MachineFluidStack> fluids)
        {
            foreach (var i in items) if (GetAvailableItemCount(i.ItemKey) < i.Quantity) return false;
            foreach (var f in fluids) if (GetAvailableFluidLiters(f.FluidKey) + 1e-4f < f.Liters) return false;
            foreach (var i in items) Items[i.ItemKey] = GetAvailableItemCount(i.ItemKey) - i.Quantity;
            foreach (var f in fluids) Fluids[f.FluidKey] = GetAvailableFluidLiters(f.FluidKey) - f.Liters;
            return true;
        }

        public bool TryEmitOutputs(IReadOnlyList<MachineItemStack> items, IReadOnlyList<MachineFluidStack> fluids)
        {
            if (OutputFull) return false;
            foreach (var i in items) Items[i.ItemKey] = GetAvailableItemCount(i.ItemKey) + i.Quantity;
            foreach (var f in fluids) Fluids[f.FluidKey] = GetAvailableFluidLiters(f.FluidKey) + f.Liters;
            return true;
        }
    }

    internal static int Run(ModuleDefinition module)
    {
        int checks = 0;
        void Check(bool ok, string message) { checks++; if (!ok) throw new Exception("MultiIoMachineTests: " + message); }
        void Reject(Action action, string message)
        {
            checks++;
            try { action(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return; }
            throw new Exception("MultiIoMachineTests expected rejection: " + message);
        }

        // 1. Contract audit passes, survives MVID change, and rejects single missing field cleanly.
        var audit = ContractAudit.EvaluateMultiIoMachines(module);
        Check(audit.Available, "multiIoMachines contract audit passes: " + audit.Reason);
        var originalMvid = module.Mvid;
        module.Mvid = Guid.NewGuid();
        try { Check(ContractAudit.EvaluateMultiIoMachines(module).Available, "multiIoMachines survives MVID change"); }
        finally { module.Mvid = originalMvid; }

        var sysData = module.GetType("VoxelEngine.EntitySystemResources/EntitySystemData");
        var heatField = sysData.Fields.Single(f => f.Name == "heatProducedFromJobs");
        heatField.Name = "RenamedHeatProduced";
        try
        {
            Check(!ContractAudit.EvaluateMultiIoMachines(module).Available,
                "missing heatProducedFromJobs disables multiIoMachines");
            Check(ContractAudit.EvaluateBlockAssemblies(module).Available,
                "multiIoMachines failure stays isolated from blockAssemblies");
        }
        finally { heatField.Name = "heatProducedFromJobs"; }

        // 2. Generalized assembly modifier bounds & multiplicative composition.
        var speedMod = new MachineAssemblyModifiers(workRateMultiplier: 2f, powerConsumptionMultiplier: 1.5f, heatGenerationMultiplier: 1.4f, outputYieldMultiplier: 1f);
        var recoveryMod = new MachineAssemblyModifiers(workRateMultiplier: 0.8f, powerConsumptionMultiplier: 1.1f, heatGenerationMultiplier: 0.5f, outputYieldMultiplier: 1.25f);
        var combined = MachineAssemblyModifiers.Combine(new[] { speedMod, recoveryMod });
        Check(Math.Abs(combined.WorkRateMultiplier - 1.6f) < 0.001f
            && Math.Abs(combined.PowerConsumptionMultiplier - 1.65f) < 0.001f
            && Math.Abs(combined.HeatGenerationMultiplier - 0.7f) < 0.001f
            && Math.Abs(combined.OutputYieldMultiplier - 1.25f) < 0.001f,
            "assembly modifiers compose multiplicatively across all 4 axes");
        var clamped = MachineAssemblyModifiers.Combine(new[] { new MachineAssemblyModifiers(workRateMultiplier: 4f), new MachineAssemblyModifiers(workRateMultiplier: 4f) });
        Check(clamped.WorkRateMultiplier == MachineAssemblyModifiers.MaxWorkRate, "composed modifiers clamp to safe ceiling");
        Reject(() => new MachineAssemblyModifiers(workRateMultiplier: 0.1f), "work rate below floor rejected");
        Reject(() => new MachineAssemblyModifiers(heatGenerationMultiplier: -1f), "negative heat multiplier rejected");

        // 3. Multi-I/O recipe validation (items + fluids + byproducts).
        var reactorRecipe = new MultiIoMachineRecipe(
            "example.chem", "hydro-cracking", "example.chem:fractionator", durationSeconds: 4f,
            itemInputs: new[] { new MachineItemStack("example.chem:catalyst-pellet", 1), new MachineItemStack("example.chem:carbon-dust", 2) },
            fluidInputs: new[] { new MachineFluidStack("example.chem:crude-oil", 10f) },
            itemOutputs: new[] { new MachineItemStack("example.chem:polymer-pellet", 1), new MachineItemStack("example.chem:sulfur-slag", 1) },
            fluidOutputs: new[] { new MachineFluidStack("example.chem:light-fuel", 6f), new MachineFluidStack("example.chem:heavy-oil", 4f) },
            powerWatts: 500f, heatWatts: 250f);
        Check(reactorRecipe.ItemInputs.Count == 2 && reactorRecipe.FluidInputs.Count == 1
            && reactorRecipe.ItemOutputs.Count == 2 && reactorRecipe.FluidOutputs.Count == 2,
            "multi-I/O recipe preserves multiple item and fluid inputs/outputs");
        Reject(() => new MultiIoMachineRecipe("example.chem", "empty-in", "example.chem:fractionator", 1f,
            itemOutputs: new[] { new MachineItemStack("example.chem:a", 1) }), "recipe with zero inputs rejected");
        Reject(() => new MultiIoMachineRecipe("example.chem", "empty-out", "example.chem:fractionator", 1f,
            itemInputs: new[] { new MachineItemStack("example.chem:a", 1) }), "recipe with zero outputs rejected");

        // 4. MachineProcessRunner execution: stalled pause, output back-pressure, yield carryover, and JSON save/reload.
        var port = new MockPort();
        port.Items["example.chem:catalyst-pellet"] = 4;
        port.Items["example.chem:carbon-dust"] = 8;
        port.Fluids["example.chem:crude-oil"] = 40f;
        var runner = new MachineProcessRunner(new[] { reactorRecipe });

        // First tick starts job and runs halfway at 2x speed (1s * 2 / 4s = 0.5).
        var t1 = runner.Tick(port, 1f, new MachineAssemblyModifiers(workRateMultiplier: 2f, powerConsumptionMultiplier: 1.5f, heatGenerationMultiplier: 0.5f, outputYieldMultiplier: 1.25f));
        Check(t1.State == MachineProcessState.Running && Math.Abs(t1.Progress - 0.5f) < 0.001f
            && Math.Abs(t1.EffectivePowerWatts - 750f) < 0.01f && Math.Abs(t1.EffectiveHeatWatts - 125f) < 0.01f,
            "running job scales progress, power, and heat with assembly modifiers");
        Check(port.GetAvailableItemCount("example.chem:carbon-dust") == 6 && Math.Abs(port.GetAvailableFluidLiters("example.chem:crude-oil") - 30f) < 0.01f,
            "inputs consumed atomically when job starts");

        // Grid stall pauses without advancing or losing progress.
        port.IsPoweredAndUnstalled = false;
        var paused = runner.Tick(port, 2f, MachineAssemblyModifiers.Default);
        Check(paused.State == MachineProcessState.PausedNoPower && Math.Abs(paused.Progress - 0.5f) < 0.001f && paused.EffectivePowerWatts == 0f,
            "stalled grid pauses job with zero power draw and preserved progress");

        // Save/reload mid-job preserves active recipe and progress.
        var saved = runner.SaveSnapshotJson();
        var reloaded = new MachineProcessRunner(new[] { reactorRecipe });
        reloaded.LoadSnapshotJson(saved);
        Check(reloaded.ActiveRecipeKey == reactorRecipe.Key && Math.Abs(reloaded.Progress - 0.5f) < 0.001f,
            "snapshot round-trip restores in-flight multi-I/O job");

        // Output full holds completed job without dropping outputs.
        port.IsPoweredAndUnstalled = true;
        port.OutputFull = true;
        var blocked = reloaded.Tick(port, 2f, new MachineAssemblyModifiers(outputYieldMultiplier: 1.25f));
        Check(blocked.State == MachineProcessState.WaitingOutputSpace && blocked.Progress == 1f,
            "full output pauses completion without losing products");

        // Free output emits scaled fluids (6 * 1.25 = 7.5L) and accumulates 0.25 item carryover; after 4 cycles, 1.25x yields 5 items!
        port.OutputFull = false;
        var done1 = reloaded.Tick(port, 0f, new MachineAssemblyModifiers(outputYieldMultiplier: 1.25f));
        Check(done1.State == MachineProcessState.CompletedCycle
            && port.GetAvailableItemCount("example.chem:polymer-pellet") == 1
            && Math.Abs(port.GetAvailableFluidLiters("example.chem:light-fuel") - 7.5f) < 0.01f,
            "cycle 1 emits scaled fluid outputs and 1 polymer with 0.25 carryover");
        for (int cycle = 0; cycle < 3; cycle++)
            reloaded.Tick(port, 4f, new MachineAssemblyModifiers(outputYieldMultiplier: 1.25f));
        Check(port.GetAvailableItemCount("example.chem:polymer-pellet") == 5
            && port.GetAvailableItemCount("example.chem:sulfur-slag") == 5,
            "4 cycles at 1.25x yield deterministically produce 5 items via fractional carryover");

        Check(MachineProcessRunner.GridHasPower(8000f, false, false, false)
            && !MachineProcessRunner.GridHasPower(0f, false, false, false)
            && !MachineProcessRunner.GridHasPower(8000f, true, false, false)
            && !MachineProcessRunner.GridHasPower(8000f, false, true, false)
            && !MachineProcessRunner.GridHasPower(8000f, false, false, true),
            "unattended grid accepts stored energy and refuses stalled, empty, loading or destroyed grids");
        var changedRecipe = new MultiIoMachineRecipe("example.chem", "hydro-cracking", reactorRecipe.MachineClassKey, 4f,
            itemInputs: reactorRecipe.ItemInputs, fluidInputs: reactorRecipe.FluidInputs,
            itemOutputs: new[] { new MachineItemStack("example.chem:other-output", 10) });
        var incompatible = new MachineProcessRunner(new[] { changedRecipe });
        Reject(() => incompatible.LoadSnapshotJson(saved), "paid batch rejects changed recipe under the same key");
        Check(incompatible.ActiveRecipeKey == null && incompatible.Progress == 0f, "failed restore leaves runner unchanged");
        Reject(() => new MachineProcessRunner(Array.Empty<MultiIoMachineRecipe>()).LoadSnapshotJson(saved), "missing paid recipe rejected");
        Check(blocked.WorkSeconds == 2f && done1.WorkSeconds == 0f && done1.EffectiveHeatWatts == 0f,
            "finishing a blocked job charges only the interval spent working");

        var native = new byte[] { 0x92, 1, 2 };
        var extended = MachineSaveExtension.Append(native, saved);
        Check(extended.Take(native.Length).SequenceEqual(native) && MachineSaveExtension.TryExtract(extended, out var recovered, out var job)
            && recovered.SequenceEqual(native) && job == saved, "native save prefix and exact job survive extension roundtrip");
        Check(!MachineSaveExtension.TryExtract(native, out _, out _), "untagged stock commands pass through");
        var bad = (byte[])extended.Clone();
        bad[bad.Length - "KEEL-MACHINE-JOB-1".Length - 4] = 0xff;
        Reject(() => MachineSaveExtension.TryExtract(bad, out _, out _), "malformed tagged length rejected");

        using var runtime = ModuleDefinition.ReadModule(typeof(MachineSaveExtension).Assembly.Location);
        var service = runtime.GetType("Sevo.Framework.Runtime.MultiIoMachineRegistration");
        var tick = service.Methods.Single(m => m.Name == "TickPlacement").Body.Instructions;
        int CallIndex(string name) => tick.Select((ins, i) => (ins, i)).First(pair => pair.ins.Operand is MethodReference m && m.Name == name).i;
        Check(CallIndex("BelongsTo") < CallIndex("Tick") && CallIndex("IsGridPoweredAndUnstalled") < CallIndex("Tick"),
            "cross-controller and unpowered placement guards precede port mutations");
        var stock = runtime.GetType("Sevo.Framework.Runtime.StockMultiIoMachines");
        bool Calls(string method, string target) => stock.Methods.Single(m => m.Name == method).Body.Instructions.Any(ins =>
            ins.Operand is MethodReference call && call.Name == target);
        Check(Calls("Tick", "CancelRoutes") && Calls("Discard", "CancelRoutes") && Calls("Remove", "Discard")
            && Calls("AfterLoad", "Discard") && Calls("Reset", "CancelRoutes") && Calls("BindPort", "Dispose"),
            "idle, removed, reloaded and rebound stock machines cancel their owned routes");

        // 5. Vanilla stock ore/ingot/crystal keys accepted; invalid forms rejected.
        foreach (var validKey in new[]
        {
            "stock:ore:iron", "stock:ore:copper", "stock:ore:coal", "stock:ore:gold", "stock:ore:silver", "stock:ore:cobalt",
            "stock:ingot:iron", "stock:ingot:copper", "stock:ingot:gold", "stock:ingot:silver", "stock:ingot:cobalt", "stock:ingot:silicon",
            "stock:321"
        })
        {
            var stack = new MachineItemStack(validKey, 2);
            Check(stack.ItemKey == validKey && stack.Quantity == 2, "accepted stock key " + validKey);
        }
        foreach (var badKey in new[] { "stock:ore:unknown", "stock:ingot:coal", "stock:ore:", "stock:ingot:" })
            Reject(() => new MachineItemStack(badKey, 1), "rejected invalid stock key " + badKey);

        return checks;
    }
}
