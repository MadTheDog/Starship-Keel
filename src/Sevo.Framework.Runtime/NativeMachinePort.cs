using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Game;
using Manager;
using Sevo.Framework.Sdk;
using VoxelEngine;
using World;
using World.Terrain;

namespace Sevo.Framework.Runtime
{
    /// <summary>A placement-bound native machine port. Configure the selected cargo's native conveyor filters and transfer modes in game.</summary>
    public sealed class NativeMachinePort : IMachineProcessPort, IDisposable
    {
        private const int Operation = 7623;
        private readonly BrickCoord controller;
        private readonly BrickCoord input;
        private readonly BrickCoord output;
        private readonly Dictionary<string, BrickCoord> tanks;
        private readonly VoxelEntity grid;
        private readonly Dictionary<BrickCoord, Dictionary<int, ItemRequestData>> ownedRoutes = new Dictionary<BrickCoord, Dictionary<int, ItemRequestData>>();

        public NativeMachinePort(BrickCoord controller, BrickCoord inputStorage, BrickCoord outputStorage,
            IReadOnlyDictionary<string, BrickCoord>? fluidTanks = null)
        {
            if (!MultiIoMachineRegistration.IsAvailable || !BlockAssemblyProvider.CanRead || !controller.IsValid)
                throw new InvalidOperationException("A live solo machine controller is required.");
            this.controller = controller;
            grid = controller.entity;
            input = inputStorage;
            output = outputStorage;
            tanks = new Dictionary<string, BrickCoord>(StringComparer.Ordinal);
            if (fluidTanks != null)
                foreach (var pair in fluidTanks) tanks.Add(pair.Key, pair.Value);
        }

        internal bool BelongsTo(BrickCoord placement) => placement.IsValid && placement.entityID == controller.entityID && ReferenceEquals(grid, placement.entity)
            && BlockAssemblyProvider.SamePlacement(controller.brickData, placement.brickData);

        public bool IsPoweredAndUnstalled => MultiIoMachineRegistration.IsGridPoweredAndUnstalled(controller);

        private bool TryStorage(BrickCoord location, out StorageContainerData storage)
        {
            storage = default;
            return MultiIoMachineRegistration.IsAvailable && BlockAssemblyProvider.CanReadGrid(grid) &&
                BlockAssemblyProvider.TryRead(grid, controller, out _) && BlockAssemblyProvider.TryRead(grid, location, out var placement)
                && TryStorageAt(placement, out storage);
        }

        internal static bool TryStorageAt(BrickCoord location, out StorageContainerData storage)
        {
            storage = default;
            if (!GameloopManager.IsMainThread || !FunctionalCommandState.IsSolo || GameloopManager.IsNativeContainerAccessUnsafe
                || PlayerState.InLoadingScreen || PlayerState.IsQuittingToDesktopOrTitle || !location.IsValid
                || location.Command is not ICommandDataStorage command || command.StorageId <= 0) return false;
            var entity = location.entity;
            if (entity == null || !ReferenceEquals(entity.ID.Entity, entity) || !BlockAssemblyProvider.TryRead(entity, location, out _)) return false;
            var context = StorageCommon.CONTEXT;
            if (command.StorageId >= context.StorageLength) return false;
            storage = context.GetStorageData(command.StorageId);
            return storage.id == command.StorageId && storage.type == command.ItemStorageType
                && storage.brickInstanceId == location.brickData.instanceId && storage.childrenEntityId == location.entity.ChildrenID
                && storage.parentEntityId == location.entity.Parent.IndexID && float.IsFinite(storage.capacityAvailable);
        }

        private static bool Cargo(StorageContainerData slot) => slot.type is ItemStorageType.storageUnit or ItemStorageType.cargoBay
            or ItemStorageType.assembler or ItemStorageType.furnace or ItemStorageType.crusher or ItemStorageType.researchStation;

        internal static bool TryItem(string key, float quantity, out ItemInstanceData item)
        {
            if (ItemRegistration.TryCreateItemData(key, quantity, out item)) return true;
            if (!key.StartsWith("stock:", StringComparison.Ordinal)) return false;
            var prefabs = ItemInstanceRenderResources.PrefabDatas;
            if (!prefabs.IsCreated) return false;
            string token = key.Substring(6);
            if (token.StartsWith("ore:", StringComparison.Ordinal))
            {
                if (!TryStockMetal(token.Substring(4), out var mat)) return false;
                int orePrefab = (int)WorldPropCommon.WorldPropId.rockSmallA;
                if (orePrefab <= 0 || orePrefab >= prefabs.Length) return false;
                var color = MaterialGradientGenerator.GetMetalColor(mat);
                item = new ItemInstanceData
                {
                    prefabId = orePrefab,
                    itemType = WorldItemType.ore,
                    contextualDataId = (int)mat,
                    scale = 1f,
                    color = color,
                    colorSec = color,
                    quantity = quantity
                };
                return true;
            }
            if (token.StartsWith("ingot:", StringComparison.Ordinal))
            {
                string metal = token.Substring(6);
                if (metal == "silicon")
                {
                    int siPrefab = (int)WorldPropCommon.WorldPropId.ingot_silicon;
                    if (siPrefab <= 0 || siPrefab >= prefabs.Length) return false;
                    var siColor = MaterialGradientGenerator.COLOR_SILICON;
                    item = new ItemInstanceData
                    {
                        prefabId = siPrefab,
                        itemType = WorldItemType.ingot,
                        contextualDataId = 0,
                        scale = 1f,
                        color = siColor,
                        colorSec = siColor,
                        quantity = quantity
                    };
                    return true;
                }
                if (!TryStockMetal(metal, out var mat)) return false;
                int ingotPrefab = (int)WorldPropCommon.WorldPropId.ingot;
                if (ingotPrefab <= 0 || ingotPrefab >= prefabs.Length) return false;
                var color = MaterialGradientGenerator.GetMetalColor(mat);
                item = new ItemInstanceData
                {
                    prefabId = ingotPrefab,
                    itemType = WorldItemType.ingot,
                    contextualDataId = (int)mat,
                    scale = 1f,
                    color = color,
                    colorSec = color,
                    quantity = quantity
                };
                return true;
            }
            if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                || id <= 0 || !Enum.IsDefined(typeof(WorldPropCommon.WorldPropId), (WorldPropCommon.WorldPropId)id)) return false;
            if (id >= prefabs.Length || prefabs[id].itemType is not (WorldItemType.craftingParts or WorldItemType.crystal)) return false;
            item = new ItemInstanceData { prefabId = id, itemType = prefabs[id].itemType, quantity = quantity };
            return true;
        }

        private static bool TryStockMetal(string name, out MaterialGradientType material)
        {
            switch (name)
            {
                case "iron": material = MaterialGradientType.iron; return true;
                case "copper": material = MaterialGradientType.copper; return true;
                case "coal": material = MaterialGradientType.coal; return true;
                case "gold": material = MaterialGradientType.gold; return true;
                case "silver": material = MaterialGradientType.silver; return true;
                case "cobalt": material = MaterialGradientType.cobalt; return true;
                default: material = default; return false;
            }
        }

        private bool Resolve(string key, float quantity, bool fluid, bool emitting, out StorageContainerData slot, out ItemInstanceData item)
        {
            slot = default;
            item = default;
            if (!fluid)
                return TryStorage(emitting ? output : input, out slot) && Cargo(slot) && TryItem(key, quantity, out item);
            if (!tanks.TryGetValue(key, out var placement) || !TryStorage(placement, out slot) || slot.type != ItemStorageType.tank)
                return false;
            if (!FluidRegistration.TryResolve(key, out var fuel) && !(key.StartsWith("stock:", StringComparison.Ordinal)
                && Enum.TryParse(key.Substring(6), false, out fuel) && Enum.GetName(typeof(FuelCommon.FuelType), fuel) == key.Substring(6)))
                return false;
            if (fuel == FuelCommon.FuelType.none || slot.fuelType != fuel || slot.transferMode != TransferMode.store) return false;
            item = new ItemInstanceData { itemType = WorldItemType.fuel, contextualDataId = (int)fuel, quantity = quantity };
            return true;
        }

        private static bool IsStockOre(ItemInstanceData value) =>
            value.itemType == WorldItemType.ore && value.contextualDataId > 0 && !ItemResources.Owns(value.prefabId);

        private static bool Matches(ItemInstanceData a, ItemInstanceData b) =>
            a.itemType == b.itemType
            && (a.prefabId == b.prefabId || (IsStockOre(a) && IsStockOre(b)))
            && a.contextualDataId == b.contextualDataId
            && a.itemFlags == b.itemFlags && a.additionalData == b.additionalData && !a.HasLiveReleaseComponents();

        internal static List<ItemInstanceData> Stacks(StorageContainerData slot, ItemInstanceData identity)
        {
            var matches = new List<ItemInstanceData>();
            var seen = new HashSet<int>();
            var context = StorageCommon.CONTEXT;
            for (int id = slot.rootItemId; id != 0;)
            {
                if (id < 0 || id >= context.ItemLength || !seen.Add(id)) throw new InvalidOperationException("Invalid native cargo item chain.");
                var item = context.GetItemData(id);
                if (item.id != id || !float.IsFinite(item.quantity) || item.quantity <= 0)
                    throw new InvalidOperationException("Invalid native cargo stack.");
                if (Matches(item, identity)) matches.Add(item);
                id = item.nextElementId;
            }
            return matches;
        }

        private float Available(string key, bool fluid)
        {
            if (!Resolve(key, 1, fluid, false, out var slot, out var item)) return 0;
            float total = 0;
            foreach (var stack in Stacks(slot, item)) total += stack.quantity;
            return total;
        }

        public int GetAvailableItemCount(string itemKey) => (int)Math.Min(4_000_000f, Available(itemKey, false));
        public float GetAvailableFluidLiters(string fluidKey) => Available(fluidKey, true);
        public bool CanAcceptItemOutput(string itemKey, int quantity) => Fits(itemKey, quantity, false);
        public bool CanAcceptFluidOutput(string fluidKey, float liters) => Fits(fluidKey, liters, true);

        private bool Fits(string key, float quantity, bool fluid) =>
            Resolve(key, quantity, fluid, true, out var slot, out var item) && quantity > 0
            && item.GetVolumeInLiter(StorageCommon.CONTEXT) <= slot.capacityAvailable;

        public bool TryConsumeInputs(IReadOnlyList<MachineItemStack> items, IReadOnlyList<MachineFluidStack> fluids)
            => Transfer(items, fluids, false);

        public bool TryEmitOutputs(IReadOnlyList<MachineItemStack> items, IReadOnlyList<MachineFluidStack> fluids)
            => Transfer(items, fluids, true);

        /// <summary>Maintain pull requests for missing ingredients and push requests for completed products.
        /// Native conveyors and pipes resolve paths, filters and transfer modes.</summary>
        public void RefreshRoutes(IReadOnlyList<MultiIoMachineRecipe> recipes, bool pullInputs, bool pushOutputs)
        {
            var wanted = new Dictionary<BrickCoord, List<ItemRequestData>>();
            void Want(string key, float amount, bool fluid, bool push)
            {
                if (!Resolve(key, amount, fluid, push, out var storage, out var item)) return;
                float have = Stacks(storage, item).Sum(value => value.quantity);
                float count = push ? have : Math.Max(0f, amount - have);
                if (count <= 0f || (!push && storage.capacityAvailable < item.GetUnitaryVolumeInLiter(StorageCommon.CONTEXT))) return;
                var location = fluid ? tanks[key] : push ? output : input;
                if (!wanted.TryGetValue(location, out var requests)) wanted.Add(location, requests = new List<ItemRequestData>());
                var route = new ItemRequestData { itemType = item.itemType, prefabId = IsStockOre(item) ? 0 : item.prefabId, contextualDataId = item.contextualDataId,
                    itemFlags = item.itemFlags, quantity = count, requestType = push ? RequestType.push : RequestType.pull, targetType = RequestTargetType.any };
                var index = requests.FindIndex(existing => existing.IsMatching(route) && existing.requestType == route.requestType);
                if (index < 0) requests.Add(route);
                else if (route.quantity > requests[index].quantity) requests[index] = route;
            }
            foreach (var recipe in recipes)
            {
                if (pullInputs)
                {
                    foreach (var item in recipe.ItemInputs) Want(item.ItemKey, item.Quantity, false, false);
                    foreach (var fluid in recipe.FluidInputs) Want(fluid.FluidKey, fluid.Liters, true, false);
                }
                if (pushOutputs)
                {
                    foreach (var item in recipe.ItemOutputs) Want(item.ItemKey, item.Quantity, false, true);
                    foreach (var fluid in recipe.FluidOutputs) Want(fluid.FluidKey, fluid.Liters, true, true);
                }
            }
            foreach (var location in ownedRoutes.Keys.Concat(wanted.Keys).Distinct().ToArray())
            {
                if (!TryStorage(location, out var storage)) continue;
                if (!ownedRoutes.TryGetValue(location, out var owned))
                    ownedRoutes.Add(location, owned = new Dictionary<int, ItemRequestData>());
                wanted.TryGetValue(location, out var requests);
                MachineRecipeResources.ReconcileStorageRoutes(storage, (IReadOnlyList<ItemRequestData>?)requests ?? Array.Empty<ItemRequestData>(),
                    StorageCommon.CONTEXT, owned);
                if (owned.Count == 0) ownedRoutes.Remove(location);
            }
        }

        internal void CancelRoutes()
        {
            // Neighbouring tanks/cargo can survive removal or replacement of the controller.
            foreach (var pair in ownedRoutes.ToArray())
            {
                if (BlockAssemblyProvider.CanReadGrid(grid) && BlockAssemblyProvider.TryRead(grid, pair.Key, out var placement)
                    && TryStorageAt(placement, out var storage))
                {
                    MachineRecipeResources.ReconcileStorageRoutes(storage, Array.Empty<ItemRequestData>(), StorageCommon.CONTEXT, pair.Value);
                    if (pair.Value.Count != 0) continue;
                }
                ownedRoutes.Remove(pair.Key);
            }
        }

        public void Dispose() => CancelRoutes();

        private bool Transfer(IReadOnlyList<MachineItemStack> items, IReadOnlyList<MachineFluidStack> fluids, bool emitting)
        {
            if (!IsPoweredAndUnstalled) return false;
            var context = StorageCommon.CONTEXT;
            var batch = new List<(int Storage, ItemInstanceData Item)>();
            var volume = new Dictionary<int, float>();
            var reserved = new Dictionary<int, float>();
            bool Plan(string key, float quantity, bool fluid)
            {
                if (!Resolve(key, quantity, fluid, emitting, out var slot, out var item)) return false;
                if (emitting)
                {
                    volume.TryGetValue(slot.id, out float prior);
                    float used = prior + item.GetVolumeInLiter(context);
                    if (!float.IsFinite(used) || used <= prior || used > slot.capacityAvailable) return false;
                    volume[slot.id] = used;
                    batch.Add((slot.id, item));
                    return true;
                }
                foreach (var stack in Stacks(slot, item))
                {
                    reserved.TryGetValue(stack.id, out var held);
                    float take = Math.Min(quantity, stack.quantity - held);
                    if (take <= 0) continue;
                    var part = stack;
                    part.quantity = take;
                    reserved[stack.id] = held + take;
                    batch.Add((slot.id, part));
                    quantity -= take;
                    if (quantity <= 0) return true;
                }
                return false;
            }
            foreach (var item in items) if (!Plan(item.ItemKey, item.Quantity, false)) return false;
            foreach (var fluid in fluids) if (!Plan(fluid.FluidKey, fluid.Liters, true)) return false;

            // Temporarily retain every native identity. This permits reversing an ordinary refused insertion or removal.
            var moved = new List<(int Storage, ItemInstanceData Item)>();
            bool committed = false;
            try
            {
                foreach (var entry in batch)
                {
                    var part = entry.Item;
                    if (emitting)
                    {
                        part.RegisterAndPushItself(context, checkIfAlreadyRegistered: false);
                        if (!StorageCommon.InsertItem(entry.Storage, part.id, context, Operation,
                            StorageInsertCapacityPolicy.checkCapacity, StorageInsertMergePolicy.dontTryMerge))
                        {
                            context.ReleaseItemData(part, Operation, ItemOperationType.releaseData);
                            return false;
                        }
                    }
                    else
                    {
                        part = StorageCommon.PopupItemQuantity(entry.Storage, part.id, part.quantity, context);
                        if (part.id <= 0) return false;
                    }
                    moved.Add((entry.Storage, part));
                    if (part.quantity != entry.Item.quantity) return false;
                }
                committed = true;
            }
            finally
            {
                for (int i = moved.Count - 1; i >= 0; i--)
                {
                    var entry = moved[i];
                    if (emitting && !committed)
                        StorageCommon.PopupItemQuantityAndRelease(entry.Storage, entry.Item.id, entry.Item.quantity, context);
                    if (!emitting && committed)
                        context.ReleaseItemData(entry.Item, Operation, ItemOperationType.releaseData);
                    if (!emitting && !committed && !Restore(entry.Storage, entry.Item, context))
                        throw new InvalidOperationException("Native cargo reservation could not be restored.");
                }
            }
            return true;
        }

        internal static bool Restore(int storageId, ItemInstanceData stack, StorageContext context) =>
            StorageCommon.InsertItem(storageId, stack.id, context, Operation, StorageInsertCapacityPolicy.ignoreCapacity,
                StorageInsertMergePolicy.tryMerge);
    }
}
