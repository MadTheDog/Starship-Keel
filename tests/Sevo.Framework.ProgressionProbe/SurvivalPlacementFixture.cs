using System;
using System.IO;
using System.Linq;
using Game;
using Manager;
using Mirror;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;
using UnityEngine;
using VoxelEngine;
using VoxelEngine.Crafting;

namespace Sevo.Framework.ProgressionProbe
{
    public sealed partial class Plugin
    {
        private const string TestBrick = "example.keel.blockgeometry:compound";
        private const string TestNode = Owner + ":placement-test";
        private const string TestRecipe = Owner + ":placement-recipe";
        private bool placementFixture;
        private ParentEntity? placementGrid;
        private BrickInstanceData allowedControl, gatedTarget;
        private float placementStarted;
        private int gateStage;
        private int recipeId;

        private void DeclarePlacementFixture()
        {
            if (Environment.GetEnvironmentVariable("KEEL_REVIEW_BRICK_GATE") != "1" ||
                !Guid.TryParseExact(Environment.GetEnvironmentVariable("SEVO_PLATFORM_SESSION"), "N", out _)) return;
            placementFixture = true;
            ResearchRegistration.Register(new ResearchNodeDefinition(Owner, "placement-test", "Placement fixture", "",
                new[] { new ResearchRequirement(Input, 1) }, gatedSchematicKeys: new[] { TestRecipe }, gatedBrickKeys: new[] { TestBrick }));
            RecipeRegistration.Register(Owner, "placement-recipe", 1, () =>
            {
                var stock = TabSchematics.STONE_SLAB;
                return new RecipeDefinition(CraftingLevel.craftingBench, 7f, stock.output, stock.element0);
            });
        }

        private void RunPlacementFixture()
        {
            if (!placementFixture || !ResearchRegistration.IsAvailable || PlayerState.InLoadingScreen ||
                PlayerState.gameMode != PlayerState.GameMode.survival || PlayerState.sessionMode != PlayerState.SessionMode.solo ||
                !NetworkServer.active || !NetworkServer.dontListen || Dependency.PlayerManager == null ||
                !Dependency.PlayerManager.IsLocal || GameloopManager.IsNativeContainerAccessUnsafe) return;
            try
            {
                if (gateStage > 0 && Time.realtimeSinceStartup - placementStarted > 30f)
                    throw new TimeoutException("Stage " + gateStage);
                switch (gateStage)
                {
                    case 0:
                        if (!ResearchRegistration.PlacementGateAvailable || !Position(out var position)) return;
                        if (!RecipeRegistration.TryGetSchematicId(TestRecipe, out recipeId))
                            throw new InvalidOperationException("Native fixture recipe was not published.");
                        if (ResearchRegistration.IsUnlocked(TestNode) || ResearchCommon.IsSchematicAvailable(recipeId))
                            throw new InvalidOperationException("Placement fixture needs a clean locked test node.");
                        var state = Environment.GetEnvironmentVariable("SEVO_PLATFORM_STATE_DIR")!;
                        int id = RegistryJson.Read(File.ReadAllText(Path.Combine(state, "registry.json"))).Mappings
                            .Single(entry => entry.Key == TestBrick && !entry.Tombstone && entry.Kind == ResourceKind.Brick).Id;
                        var hull = TabHull.HULL_A.PreviewBrickData;
                        hull.gridLevel = 3;
                        hull.scale = BrickInstanceData.PackScale(new Vector3i(7, 0, 2));
                        allowedControl = At(TabHull.HULL_A, hull.GridSizeUnit, hull.GridSizeUnit);
                        gatedTarget = At(Brick.BRICK_INDEX[id], 4 * hull.GridSizeUnit, hull.GridSizeUnit);
                        placementGrid = Dependency.PlayerManager.NetworkSetup.ServerCreateEntity(hull, position, EntityType.spaceship);
                        if (placementGrid == null) throw new InvalidOperationException("Could not create stock fixture hull.");
                        Logger.LogInfo("BRICK_GATE fixture created brick=" + id + " recipe=" + recipeId);
                        gateStage = 1;
                        placementStarted = Time.realtimeSinceStartup;
                        return;
                    case 1:
                        if (!placementGrid!.IsInitialized) return;
                        PlaceOnFixture(gatedTarget);
                        PlaceOnFixture(allowedControl);
                        gateStage = 2;
                        return;
                    case 2:
                        // Receipt of the later control request proves the native command queue advanced.
                        if (!Exists(allowedControl)) return;
                        if (Exists(gatedTarget)) throw new InvalidOperationException("The locked native placement succeeded.");
                        if (!ResearchRegistration.TryFeedItem(TestNode, Input, 1, out var feed) || !feed.CompletedLevelNow ||
                            !ResearchCommon.IsSchematicAvailable(recipeId))
                            throw new InvalidOperationException("The registered recipe did not unlock with the test node.");
                        PlaceOnFixture(gatedTarget);
                        gateStage = 3;
                        return;
                    case 3:
                        if (!Exists(gatedTarget)) return;
                        FinishPlacement();
                        Logger.LogInfo("BRICK_GATE PASS survival locked request absent, control placed, unlocked same target placed; registered recipe false -> true.");
                        return;
                }
            }
            catch (Exception ex)
            {
                FinishPlacement();
                Logger.LogError("BRICK_GATE FAIL " + ex);
            }
        }

        private void PlaceOnFixture(BrickInstanceData data) => Dependency.PlayerManager.NetworkedBuilder.LocalVoxelAction(
            new VoxelActionData { entityID = placementGrid!.ID, brickData = data, type = VoxelActionType.build }, false, 0);

        private bool Exists(BrickInstanceData data)
        {
            var live = placementGrid!.Bricks.GetBrickData(placementGrid.Bricks.GetBrickInstanceId(data));
            return live.IsValid && live.brickId == data.brickId && live.gridPosition.Equals(data.gridPosition);
        }

        private void FinishPlacement()
        {
            placementFixture = false;
            if (placementGrid != null && !placementGrid.WillBeUnspawned) Dependency.PlayerNetwork.ServerDestroyEntity(placementGrid);
        }
    }
}
