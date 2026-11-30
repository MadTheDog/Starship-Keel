using System;
using System.Linq;
using System.Reflection;
using Game;
using Manager;
using Mirror;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;
using UnityEngine;
using VoxelEngine;
using VoxelEngine.Crafting;
using World;

namespace Sevo.Framework.ProgressionProbe
{
    public sealed partial class Plugin
    {
        private bool machineFixture;
        private ParentEntity? machineGrid;
        private BrickInstanceData furnaceData;
        private BrickInstanceData reactorData;
        private int machineStage;
        private float stageTime, nextReport;
        private string diagnostic = "";

        private static string Stock(WorldPropCommon.WorldPropId id) => "stock:" + (int)id;
        private static readonly WorldPropCommon.WorldPropId Frame = WorldPropCommon.WorldPropId.component_construction;
        private static readonly WorldPropCommon.WorldPropId Bearing = WorldPropCommon.WorldPropId.component_mechanical;
        private static readonly WorldPropCommon.WorldPropId Wire = WorldPropCommon.WorldPropId.component_electric;

        private void DeclareMachineFixture()
        {
            if (Environment.GetEnvironmentVariable("KEEL_REVIEW_MACHINE_BATCH") != "1" ||
                !Guid.TryParseExact(Environment.GetEnvironmentVariable("SEVO_PLATFORM_SESSION"), "N", out _)) return;
            machineFixture = true;
            MultiIoMachineRegistration.RegisterRecipe(new MultiIoMachineRecipe(Owner, "native-batch", "stock:furnace", 3f,
                itemInputs: new[] { new MachineItemStack(Stock(Frame), 2), new MachineItemStack(Stock(Bearing), 1) },
                itemOutputs: new[] { new MachineItemStack(Stock(Wire), 3), new MachineItemStack(Stock(Frame), 1) },
                powerWatts: 10f, heatWatts: 2f));
            Logger.LogInfo("POWER_BATCH declared recipe.");
        }

        private void RunMachineFixture()
        {
            if (!machineFixture || !MultiIoMachineRegistration.IsAvailable ||
                PlayerState.sessionMode != PlayerState.SessionMode.solo || PlayerState.InLoadingScreen ||
                !NetworkServer.active || !NetworkServer.dontListen || Dependency.PlayerManager == null ||
                !Dependency.PlayerManager.IsLocal || GameloopManager.IsNativeContainerAccessUnsafe) return;
            try
            {
                if (machineStage > 0 && Time.realtimeSinceStartup - stageTime > 50f)
                    throw new TimeoutException("stage " + machineStage + " " + diagnostic);
                switch (machineStage)
                {
                    case 0:
                        if (!Position(out var position)) return;
                        var hull = TabHull.HULL_A.PreviewBrickData;
                        hull.gridLevel = 3;
                        hull.scale = BrickInstanceData.PackScale(new Vector3i(7, 0, 2));
                        furnaceData = At(TabStorage.FURNACE, 4 * hull.GridSizeUnit, hull.GridSizeUnit);
                        reactorData = At(TabSystem.REACTOR, 0, hull.GridSizeUnit);
                        reactorData.scale = BrickInstanceData.PackScale(new Vector3i(1, 1, 1));
                        machineGrid = Dependency.PlayerManager.NetworkSetup.ServerCreateEntity(hull, position, EntityType.spaceship);
                        if (machineGrid == null) throw new InvalidOperationException("Stock builder refused the fixture hull.");
                        Step(1);
                        return;
                    case 1:
                        if (!machineGrid!.IsInitialized) return;
                        Place(reactorData);
                        Place(furnaceData);
                        Step(2);
                        return;
                }
                if (!Command(furnaceData, out FurnaceCommandData furnace) || !Command(reactorData, out SystemReactor reactor)) return;
                var storage = StorageCommon.CONTEXT;
                if (machineStage == 2)
                {
                    if (FuelCommon.GetFuel(reactor.StorageId, FuelCommon.FuelType.hydrogen, storage) < 1)
                        FuelCommon.FillTank(reactor.StorageId, 60, FuelCommon.FuelType.hydrogen, storage);
                    var settings = (FurnaceCommandData.FurnaceSaveData)typeof(FurnaceCommandData).GetMethod("GetSaveData", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(furnace, null)!;
                    settings.autoCraftInventory = true;
                    settings.pullComponents = false;
                    settings.pushBricks = false;
                    furnace.OnGenericParamsUpdated(settings, false, false);
                    Add(furnace.StorageId, Frame, 2);
                    Add(furnace.StorageId, Bearing, 1);
                    Logger.LogInfo("POWER_BATCH seeded exact native inputs=2,1 storage=" + furnace.StorageId);
                    Step(3);
                    return;
                }
                int frames = Count(furnace.StorageId, Frame), bearings = Count(furnace.StorageId, Bearing), wires = Count(furnace.StorageId, Wire);
                var power = EntitySystemResources.datas[machineGrid!.IndexID];
                bool powered = MultiIoMachineRegistration.IsGridPoweredAndUnstalled(furnace.brickCoord);
                diagnostic = "powered=" + powered + " online=" + power.IsOnline + " stalled=" + power.IsStalled +
                    " furnaceState=" + furnace.State +
                    " inventory=" + frames + "," + bearings + "," + wires + " nativePower=" + power.powerStored;
                if (Time.realtimeSinceStartup > nextReport)
                {
                    nextReport = Time.realtimeSinceStartup + 5f;
                    Logger.LogInfo("POWER_BATCH observe " + diagnostic);
                }
                if (frames == 1 && bearings == 0 && wires == 3 && powered)
                {
                    Cleanup();
                    Logger.LogInfo("POWER_BATCH PASS 2 construction + 1 mechanical -> 3 electric + 1 construction. " + diagnostic);
                }
            }
            catch (Exception ex)
            {
                Cleanup();
                Logger.LogError("POWER_BATCH FAIL " + ex);
            }
        }

        private void Step(int next)
        {
            machineStage = next;
            stageTime = Time.realtimeSinceStartup;
            Logger.LogInfo("POWER_BATCH stage=" + next);
        }

        private void Cleanup()
        {
            machineFixture = false;
            if (machineGrid != null && !machineGrid.WillBeUnspawned) Dependency.PlayerNetwork.ServerDestroyEntity(machineGrid);
        }

        private static bool Position(out WorldTransform position)
        {
            position = default;
            var player = Dependency.PlayerManager;
            if (player.TransformData.systemPosition.Equals(Vector3l.zero) || !player.SkyTransform.CurrentSystem.Equals(PlanetarySystem.CurrentStarData)
                || PlanetarySystem.SolarBodies.Count == 0) return false;
            foreach (float range in new[] { 250f, 5000f, 100000f })
                foreach (var direction in new[] { Vector3.up, Vector3.right, Vector3.forward, Vector3.down, Vector3.left, Vector3.back })
                {
                    var point = player.TransformData.systemPosition + new Vector3l(direction * range);
                    if (PlanetarySystem.SolarBodies.Any(body => body.IsShipTooClose(point))) continue;
                    position = new WorldTransform(point, Quaternion.identity);
                    return true;
                }
            return false;
        }

        private static BrickInstanceData At(Brick brick, int x, int y)
        {
            var data = brick.PreviewBrickData;
            data.gridLevel = 3;
            data.scale = 0;
            data.gridPosition = new Vector3i(x, y, 0);
            return data;
        }

        private void Place(BrickInstanceData data) => Dependency.PlayerManager.NetworkedBuilder.LocalVoxelAction(
            new VoxelActionData { entityID = machineGrid!.ID, brickData = data, type = VoxelActionType.build }, false, 0);

        private bool Command<T>(BrickInstanceData expected, out T command)
        {
            var live = machineGrid!.Bricks.GetBrickData(machineGrid.Bricks.GetBrickInstanceId(expected));
            if (live.brickId == expected.brickId && live.gridPosition.Equals(expected.gridPosition) &&
                new BrickCoord(machineGrid.ID, live).Command is T result) { command = result; return true; }
            command = default!;
            return false;
        }

        private static void Add(int slot, WorldPropCommon.WorldPropId id, int quantity)
        {
            if (!StorageCommon.InsertUnregisteredItemOrMerge(slot, new CraftingElement(id, quantity).ToItemData, StorageCommon.CONTEXT, 7625))
                throw new InvalidOperationException("Cannot insert stock input " + id);
        }

        private static int Count(int slot, WorldPropCommon.WorldPropId id)
        {
            var context = StorageCommon.CONTEXT;
            int count = 0, guard = context.ItemChainGuard;
            for (int current = context.GetStorageData(slot).rootItemId; current != 0;)
            {
                if (--guard < 0) throw new InvalidOperationException("Cyclic native inventory.");
                var item = context.GetItemData(current);
                if (item.itemType == WorldItemType.craftingParts && item.prefabId == (int)id) count += checked((int)item.quantity);
                current = item.nextElementId;
            }
            return count;
        }
    }
}
