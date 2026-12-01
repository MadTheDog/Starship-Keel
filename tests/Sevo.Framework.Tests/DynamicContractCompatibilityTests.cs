using Mono.Cecil;
using Sevo.Framework.Runtime;

internal static class DynamicContractCompatibilityTests
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            checks++;
        }

        const string assemblyPath = ".refs/game/Assembly-CSharp.dll";

        // 1. Unrelated MVID change must not break any dynamic terrain/render/connector audit.
        using (var asm = AssemblyDefinition.ReadAssembly(assemblyPath))
        {
            var mod = asm.MainModule;
            mod.Mvid = Guid.NewGuid();
            Check(ContractAudit.EvaluateTerrainPlacement(mod).Available, "terrainPlacement admits unrelated MVID change.");
            Check(ContractAudit.EvaluateTerrainRadialPlacement(mod).Available, "terrainRadialPlacement admits unrelated MVID change.");
            Check(ContractAudit.EvaluateTerrainAuthoredSurfacePlacement(mod).Available, "terrainAuthoredSurfacePlacement admits unrelated MVID change.");
            Check(ContractAudit.EvaluateTerrainDepositScanner(mod).Available, "terrainDepositScanner admits unrelated MVID change.");
            Check(ContractAudit.EvaluateTerrainDepositNativeHighlights(mod).Available, "terrainDepositNativeHighlights admits unrelated MVID change.");
            Check(ContractAudit.EvaluateTerrainEdits(mod).Available, "terrainEdits admits unrelated MVID change.");
            Check(ContractAudit.EvaluateAsteroidTerrainEdits(mod).Available, "asteroidTerrainEdits admits unrelated MVID change.");
            Check(ContractAudit.EvaluateTerrainMiningDrops(mod).Available, "terrainMiningDrops admits unrelated MVID change.");
            Check(ContractAudit.EvaluateStockWreckSources(mod).Available, "stockWreckSourceInputs admits unrelated MVID change.");
            Check(ContractAudit.EvaluateStorageConnectors(mod).Available, "storageConnectors admits unrelated MVID change.");
            Check(ContractAudit.EvaluateAttachmentVisuals(mod).Available, "attachmentVisuals admits unrelated MVID change.");
            Check(ContractAudit.EvaluateModularReceiverRendering(mod).Available, "modularReceiverRendering admits unrelated MVID change.");
            Check(ContractAudit.EvaluatePlanetTerrainGeneration(mod).Available, "planetTerrainGeneration admits unrelated MVID change.");
            Check(ContractAudit.EvaluateAsteroidTerrainGeneration(mod).Available, "asteroidTerrainGeneration admits unrelated MVID change.");
            Check(ContractAudit.EvaluateAsteroidDepositCoordinates(mod).Available, "asteroidDepositCoordinates admits unrelated MVID change.");
        }

        // 2. Broken density lattice invariant must be rejected across all dependent audits.
        using (var asm = AssemblyDefinition.ReadAssembly(assemblyPath))
        {
            var mod = asm.MainModule;
            var node = mod.GetType("World.Terrain.OctreeNodeData");
            var count = node.Fields.Single(f => f.Name == "DENSITY_COUNT" && f.IsLiteral);
            count.Constant = 1234;
            Check(!ContractAudit.EvaluateTerrainPlacement(mod).Available, "terrainPlacement rejects invalid DENSITY_COUNT invariant.");
            Check(!ContractAudit.EvaluateTerrainRadialPlacement(mod).Available, "terrainRadialPlacement rejects invalid DENSITY_COUNT invariant.");
            Check(!ContractAudit.EvaluateTerrainDepositScanner(mod).Available, "terrainDepositScanner rejects invalid DENSITY_COUNT invariant.");
            Check(!ContractAudit.EvaluateTerrainEdits(mod).Available, "terrainEdits rejects invalid DENSITY_COUNT invariant.");
        }

        // 3. Broken render culling type contract must be rejected.
        using (var asm = AssemblyDefinition.ReadAssembly(assemblyPath))
        {
            var mod = asm.MainModule;
            var mesh = mod.GetType("VoxelEngine.VoxelMesh");
            var renderField = mesh.Fields.Single(f => f.Name == "renderData1");
            var renderType = mod.GetType(renderField.FieldType.FullName);
            renderType.Fields.Single(f => f.Name == "clusterStart").Name = "ChangedClusterStart";
            Check(!ContractAudit.EvaluateAttachmentVisuals(mod).Available, "attachmentVisuals rejects missing clusterStart on render culling record.");
            Check(!ContractAudit.EvaluateModularReceiverRendering(mod).Available, "modularReceiverRendering rejects missing clusterStart on render culling record.");
        }

        // 4. Broken terrain edit persistence path (region damage tree or legacy payload) must be rejected.
        using (var asm = AssemblyDefinition.ReadAssembly(assemblyPath))
        {
            var mod = asm.MainModule;
            var resources = mod.GetType("World.Terrain.OctreeNodeResources");
            var accumulate = resources.Methods.SingleOrDefault(m => m.Name == "AccumulateDamage");
            if (accumulate != null)
            {
                accumulate.Name = "ChangedAccumulateDamage";
            }
            else
            {
                var req = resources.NestedTypes.Single(t => t.Name == "NodeSaveRequest");
                req.Methods.Single(m => m.Name == "BuildPayload").Name = "ChangedBuildPayload";
            }
            Check(!ContractAudit.EvaluateTerrainEdits(mod).Available, "terrainEdits rejects broken persistence path.");
            Check(!ContractAudit.EvaluateAsteroidTerrainEdits(mod).Available, "asteroidTerrainEdits rejects broken persistence path.");
        }

        // 5. Missing StorageConnectionLogic.SetConnector must be rejected.
        using (var asm = AssemblyDefinition.ReadAssembly(assemblyPath))
        {
            var mod = asm.MainModule;
            var storage = mod.GetType("VoxelEngine.StorageConnectionLogic");
            foreach (var m in storage.Methods.Where(m => m.Name == "SetConnector").ToArray())
                m.Name = "ChangedSetConnector";
            Check(!ContractAudit.EvaluateStorageConnectors(mod).Available, "storageConnectors rejects missing SetConnector.");
        }

        // 6. Missing stock wreck saved-props / density-from-save guard must be rejected.
        using (var asm = AssemblyDefinition.ReadAssembly(assemblyPath))
        {
            var mod = asm.MainModule;
            var node = mod.GetType("World.Terrain.OctreeNodeData");
            foreach (var f in node.Fields.Where(f => f.Name is "hasSavedProps" or "isDensityFromSave").ToArray())
                f.Name = "ChangedSavedFlag";
            Check(!ContractAudit.EvaluateStockWreckSources(mod).Available, "stockWreckSourceInputs rejects missing saved-node flag.");
        }

        return checks;
    }
}
