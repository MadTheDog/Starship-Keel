using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Sevo.Framework.Sdk;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>
    /// Reusable registry and runtime grid-power/modifier helper for multi-input / multi-output machine processing.
    /// </summary>
    public static class MultiIoMachineRegistration
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, MultiIoMachineRecipe> Recipes =
            new Dictionary<string, MultiIoMachineRecipe>(StringComparer.Ordinal);
        private static bool sealedCatalog;
        private static bool enabled;
        private static Harmony? pendingPatches;

        public static bool IsAvailable => enabled;

        /// <summary>Registers a multi-I/O processing recipe during dependent plugin Awake.</summary>
        public static void RegisterRecipe(MultiIoMachineRecipe recipe)
        {
            if (recipe == null) throw new ArgumentNullException(nameof(recipe));
            lock (Gate)
            {
                if (sealedCatalog) throw new InvalidOperationException("Multi-I/O machine recipe registration is closed for this process.");
                if (!Recipes.TryAdd(recipe.Key, recipe))
                    throw new InvalidOperationException("Duplicate multi-I/O machine recipe key: " + recipe.Key);
            }
        }

        /// <summary>Returns all registered recipes scoped to a machine class key.</summary>
        public static IReadOnlyList<MultiIoMachineRecipe> GetRecipesForClass(string machineClassKey)
        {
            if (string.IsNullOrWhiteSpace(machineClassKey))
                throw new ArgumentException("Machine class key is required.", nameof(machineClassKey));
            lock (Gate)
            {
                return Recipes.Values
                    .Where(r => string.Equals(r.MachineClassKey, machineClassKey, StringComparison.Ordinal))
                    .OrderBy(r => r.Key, StringComparer.Ordinal)
                    .ToArray();
            }
        }

        /// <summary>Creates a save-safe <see cref="MachineProcessRunner"/> loaded with all recipes for a machine class.</summary>
        public static MachineProcessRunner CreateRunner(string machineClassKey)
            => new MachineProcessRunner(GetRecipesForClass(machineClassKey));

        /// <summary>Return a runner whose snapshot travels in this Keel functional command's native save payload.</summary>
        public static MachineProcessRunner BindFunctionalMachine(FunctionalBlockContext context, string machineClassKey)
        {
            if (!enabled || context == null || !context.TryGetPlacement(out var placement)
                || placement.Command is not KeelFunctionalCommand command)
                throw new InvalidOperationException("A live Keel functional machine placement is required.");
            return command.BindMachine(machineClassKey);
        }

        /// <summary>
        /// Checks whether the parent grid for <paramref name="placement"/> currently has live, unstalled system power.
        /// Safe to call on the game thread when native containers are unlocked.
        /// </summary>
        public static bool IsGridPoweredAndUnstalled(BrickCoord placement)
        {
            if (!enabled || !placement.IsValid || !BlockAssemblyProvider.CanRead) return false;
            var grid = placement.entity;
            if (!BlockAssemblyProvider.CanReadGrid(grid) || !BlockAssemblyProvider.TryRead(grid, placement, out _)) return false;
            var entityIndex = placement.entityID.indexID;
            var systems = EntitySystemResources.datas;
            if (entityIndex <= 0 || !systems.IsCreated || entityIndex >= systems.Length) return false;
            var data = systems[entityIndex];
            // IsOnline tracks vehicle control. A stationary factory can have power with no pilot.
            return MachineProcessRunner.GridHasPower(data.powerStored, data.IsStalled, data.isLoading, data.isDestroyed);
        }

        /// <summary>
        /// Advances a <see cref="MachineProcessRunner"/> for a live machine placement, automatically applying any
        /// active <see cref="MachineAssemblyModifierService"/> modifiers bound to that controller.
        /// </summary>
        public static MachineProcessTickResult TickPlacement(MachineProcessRunner runner, BrickCoord placement,
            IMachineProcessPort port, float deltaSeconds, string? selectedRecipeKey = null)
        {
            if (runner == null) throw new ArgumentNullException(nameof(runner));
            if (port is NativeMachinePort native && !native.BelongsTo(placement))
                throw new ArgumentException("Native machine storage belongs to another controller.", nameof(port));
            if (!IsGridPoweredAndUnstalled(placement))
                return new MachineProcessTickResult(MachineProcessState.PausedNoPower, runner.ActiveRecipeKey, runner.Progress, 0f, 0f);
            var modifiers = MachineAssemblyModifierService.GetEffectiveModifiers(placement);
            var result = runner.Tick(port, deltaSeconds, modifiers, selectedRecipeKey);
            if (result.WorkSeconds > 0f)
            {
                var systems = EntitySystemResources.datas;
                int index = placement.entityID.indexID;
                var system = systems[index];
                system.powerConsumedFromJobs += result.EffectivePowerWatts * result.WorkSeconds;
                system.heatProducedFromJobs += result.EffectiveHeatWatts * result.WorkSeconds;
                systems[index] = system;
            }
            return result;
        }

        /// <summary>Assign explicit input/output cargo and fluid tanks to a participating stock machine.</summary>
        public static bool TryBindStockPort(BrickCoord placement, NativeMachinePort port)
            => port != null && StockMultiIoMachines.BindPort(placement, port);

        internal static void Install(Harmony patches) => pendingPatches = patches;

        internal static void Activate()
        {
            var patches = pendingPatches;
            if (patches == null) return;
            pendingPatches = null;
            lock (Gate) sealedCatalog = true;
            enabled = true;
            // A stock-command detour can fail independently of an explicitly bound native port.
            try { StockMultiIoMachines.Install(); }
            catch (Exception ex) { UnityEngine.Debug.LogWarning("Stock multi-I/O machine installation failed: " + ex); }
        }

        internal static void Disable()
        {
            pendingPatches = null;
            enabled = false;
            StockMultiIoMachines.Disable();
            MachineAssemblyModifierService.Disable();
        }
    }
}
