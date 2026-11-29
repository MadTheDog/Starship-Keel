using System;
using System.Collections.Generic;
using System.Linq;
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

        /// <summary>
        /// Checks whether the parent grid for <paramref name="placement"/> currently has live, unstalled system power.
        /// Safe to call on the game thread when native containers are unlocked.
        /// </summary>
        public static bool IsGridPoweredAndUnstalled(BrickCoord placement)
        {
            if (!enabled || !placement.IsValid || !BlockAssemblyProvider.CanRead) return false;
            var entityIndex = placement.entityID.indexID;
            var systems = EntitySystemResources.datas;
            if (entityIndex <= 0 || !systems.IsCreated || entityIndex >= systems.Length) return false;
            var data = systems[entityIndex];
            return data.IsOnline && !data.IsStalled && !data.isDestroyed;
        }

        /// <summary>
        /// Advances a <see cref="MachineProcessRunner"/> for a live machine placement, automatically applying any
        /// active <see cref="MachineAssemblyModifierService"/> modifiers bound to that controller.
        /// </summary>
        public static MachineProcessTickResult TickPlacement(MachineProcessRunner runner, BrickCoord placement,
            IMachineProcessPort port, float deltaSeconds, string? selectedRecipeKey = null)
        {
            if (runner == null) throw new ArgumentNullException(nameof(runner));
            var modifiers = MachineAssemblyModifierService.GetEffectiveModifiers(placement);
            return runner.Tick(port, deltaSeconds, modifiers, selectedRecipeKey);
        }

        internal static void Install()
        {
            lock (Gate) sealedCatalog = true;
            enabled = true;
        }

        internal static void Disable() => enabled = false;
    }
}
