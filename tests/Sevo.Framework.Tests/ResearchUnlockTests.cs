using Mono.Cecil;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;

internal static class ResearchUnlockTests
{
    internal static int Run(ModuleDefinition module)
    {
        int checks = 0;
        void Check(bool ok, string message) { checks++; if (!ok) throw new Exception("ResearchUnlockTests: " + message); }
        void Reject(Action action, string message)
        {
            checks++;
            try { action(); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { return; }
            throw new Exception("ResearchUnlockTests expected rejection: " + message);
        }

        // 1. Contract audit passes on current game assembly, survives MVID change, and isolates failures.
        var audit = ContractAudit.EvaluateResearchUnlockGates(module);
        Check(audit.Available, "researchUnlockGates contract audit passes: " + audit.Reason);
        var originalMvid = module.Mvid;
        module.Mvid = Guid.NewGuid();
        try
        {
            Check(ContractAudit.EvaluateResearchUnlockGates(module).Available,
                "researchUnlockGates survives unrelated MVID change");
        }
        finally { module.Mvid = originalMvid; }

        var researchCommon = module.GetType("VoxelEngine.Crafting.ResearchCommon");
        var isAvail = researchCommon.Methods.Single(m => m.Name == "IsSchematicAvailable");
        isAvail.Name = "RenamedIsSchematicAvailable";
        try
        {
            Check(!ContractAudit.EvaluateResearchUnlockGates(module).Available,
                "missing ResearchCommon.IsSchematicAvailable disables researchUnlockGates");
            Check(ContractAudit.EvaluateRecipes(module).Available,
                "researchUnlockGates failure stays isolated from recipes");
        }
        finally { isAvail.Name = "IsSchematicAvailable"; }

        // 2. ResearchGraph registration, prerequisite gating, item consumption, hardware analysis, repeatable levels, and unlock gates.
        var lineage = Guid.NewGuid();
        var graph = new ResearchGraph(lineage);
        var tier1 = new ResearchNodeDefinition(
            "example.tech", "basic-metallurgy", "Basic Metallurgy", "Starter smelting tech.",
            requirements: new[] { new ResearchRequirement("example.tech:pack-red", 4, ResearchRequirementKind.ItemConsumption) },
            gatedSchematicKeys: new[] { "example.tech:foundry-recipe" },
            gatedStockSchematicIds: new[] { 42 },
            gatedBrickKeys: new[] { "example.tech:foundry-block" },
            tier: 1);
        var tier2 = new ResearchNodeDefinition(
            "example.tech", "advanced-optics", "Advanced Optics", "Requires Basic Metallurgy and stock research.",
            requirements: new[]
            {
                new ResearchRequirement("example.tech:pack-blue", 2, ResearchRequirementKind.ItemConsumption),
                new ResearchRequirement("example.tech:lens-prototype", 1, ResearchRequirementKind.HardwareAnalysis)
            },
            prerequisiteKeys: new[] { "example.tech:basic-metallurgy", "stock:WeaponsTier1" },
            gatedSchematicKeys: new[] { "example.tech:laser-recipe" },
            tier: 2,
            repeatable: true,
            maxLevel: 3);

        graph.RegisterNode(tier1);
        graph.RegisterNode(tier2);
        graph.ValidateGraph();

        Check(!graph.IsUnlocked("example.tech:basic-metallurgy"), "tier1 starts locked");
        Check(graph.IsSchematicLocked("example.tech:foundry-recipe", 0), "mod schematic gated by locked node");
        Check(graph.IsSchematicLocked(null, 42), "stock schematic ID gated by locked node");
        Check(graph.IsBrickLocked("example.tech:foundry-block"), "brick key gated by locked node");
        Check(!graph.IsSchematicLocked("example.tech:unrelated", 99), "ungated schematic stays available");

        // Tier2 blocked by prerequisites.
        var blocked = graph.FeedItem("example.tech:advanced-optics", "example.tech:pack-blue", 2, _ => true);
        Check(blocked.AcceptedQuantity == 0 && !blocked.CompletedLevelNow, "tier2 rejects feeding before tier1 unlocks");

        // Feed partial then remaining packs into tier1 (over-delivery clamped).
        var partial = graph.FeedItem("example.tech:basic-metallurgy", "example.tech:pack-red", 2);
        Check(partial.AcceptedQuantity == 2 && !partial.CompletedLevelNow, "partial delivery accepted");
        var snap = graph.GetProgress("example.tech:basic-metallurgy");
        Check(Math.Abs(snap.FractionComplete - 0.5f) < 0.001f && !snap.Unlocked, "partial progress fraction accurate");

        var finish = graph.FeedItem("example.tech:basic-metallurgy", "example.tech:pack-red", 10);
        Check(finish.AcceptedQuantity == 2 && finish.CompletedLevelNow && finish.CompletedLevel == 1,
            "completing delivery clamps excess and unlocks level 1");
        Check(graph.IsUnlocked("example.tech:basic-metallurgy"), "tier1 is now unlocked");
        Check(!graph.IsSchematicLocked("example.tech:foundry-recipe", 0), "mod schematic unlocks after tier1");
        Check(!graph.IsSchematicLocked(null, 42), "stock schematic unlocks after tier1");
        Check(!graph.IsBrickLocked("example.tech:foundry-block"), "brick key unlocks after tier1");

        // Stock prerequisite gate check.
        var stockBlocked = graph.FeedItem("example.tech:advanced-optics", "example.tech:pack-blue", 1, _ => false);
        Check(stockBlocked.AcceptedQuantity == 0, "stock prerequisite blocks tier2 when stock research is locked");

        // Repeatable tier2 level 1 & 2 completion.
        var r1 = graph.FeedItem("example.tech:advanced-optics", "example.tech:pack-blue", 2, s => s == "WeaponsTier1");
        var r2 = graph.FeedItem("example.tech:advanced-optics", "example.tech:lens-prototype", 1, s => s == "WeaponsTier1");
        Check(r1.AcceptedQuantity == 2 && !r1.CompletedLevelNow && r2.AcceptedQuantity == 1 && r2.CompletedLevelNow && r2.CompletedLevel == 1,
            "multi-requirement research completes when both pack and hardware analysis arrive");
        Check(!graph.IsSchematicLocked("example.tech:laser-recipe", 0), "tier2 schematic unlocks at level 1");

        // Partial progress toward repeatable level 2 survives JSON save/reload.
        var r3 = graph.FeedItem("example.tech:advanced-optics", "example.tech:pack-blue", 1, s => s == "WeaponsTier1");
        Check(r3.AcceptedQuantity == 1 && !r3.CompletedLevelNow, "repeatable node accepts level 2 progress");
        var json = graph.SaveToJson();
        var restored = new ResearchGraph(lineage);
        restored.RegisterNode(tier1);
        restored.RegisterNode(tier2);
        restored.LoadFromJson(json);
        var restoredSnap = restored.GetProgress("example.tech:advanced-optics", s => s == "WeaponsTier1");
        Check(restored.IsUnlocked("example.tech:basic-metallurgy")
            && restoredSnap.CompletedLevel == 1 && restoredSnap.DeliveredCounts["example.tech:pack-blue"] == 1,
            "durable JSON round-trip preserves unlocked levels and partial delivery counts");

        var incompatible = json.Replace("\"completedLevel\":1", "\"completedLevel\":999");
        Reject(() => restored.LoadFromJson(incompatible), "incompatible saved level rejected");
        Check(restored.SaveToJson() == json, "invalid state leaves existing progress intact");

        // Wrong lineage rejected.
        var wrongLineage = new ResearchGraph(Guid.NewGuid());
        Reject(() => wrongLineage.LoadFromJson(json), "mismatched lineage research JSON rejected");

        // 3. Cycle detection and missing prerequisite validation.
        var cyclic = new ResearchGraph();
        cyclic.RegisterNode(new ResearchNodeDefinition("example.cyc", "a", "A", "", new[] { new ResearchRequirement("stock:1", 1) }, prerequisiteKeys: new[] { "example.cyc:b" }));
        cyclic.RegisterNode(new ResearchNodeDefinition("example.cyc", "b", "B", "", new[] { new ResearchRequirement("stock:1", 1) }, prerequisiteKeys: new[] { "example.cyc:a" }));
        Reject(() => cyclic.ValidateGraph(), "cyclic prerequisites rejected");

        var missingPrereq = new ResearchGraph();
        missingPrereq.RegisterNode(new ResearchNodeDefinition("example.miss", "a", "A", "", new[] { new ResearchRequirement("stock:1", 1) }, prerequisiteKeys: new[] { "example.miss:unknown" }));
        Reject(() => missingPrereq.ValidateGraph(), "missing prerequisite rejected");

        // 4. ProfileSession atomic persistence for research-state.json.
        var temp = Path.GetFullPath(Path.Combine("tests", "Sevo.Framework.Tests", "test-output", "research-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(temp);
        try
        {
            var stateDir = Path.Combine(temp, "state");
            Directory.CreateDirectory(stateDir);
            File.WriteAllText(Path.Combine(stateDir, "sevo-runtime-profile.json"),
                "{\"schemaVersion\":1,\"profileId\":\"" + lineage.ToString("D") + "\",\"gameDirectory\":\"" + temp.Replace("\\", "\\\\") + "\"}");
            var session = ProfileProtocol.Open(stateDir, temp, "research-nonce");
            Check(session.ReadResearchState(lineage.ToString("D")) == null, "fresh profile has no research state file");
            session.WriteResearchState(lineage.ToString("D"), json);
            Check(session.ReadResearchState(lineage.ToString("D")) == json, "profile persists and reloads research-state.json atomically");
            Check(session.ReadResearchState(Guid.NewGuid().ToString("D")) == null, "characters have independent research state");
            Reject(() => session.WriteResearchState(lineage.ToString("D"), new ResearchGraph(Guid.NewGuid()).SaveToJson()),
                "profile rejects research state with another lineage");
        }
        finally { Directory.Delete(temp, true); }

        return checks;
    }
}
