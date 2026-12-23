using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Sevo.Framework.Sdk
{
    /// <summary>
    /// Bounded performance/resource multipliers supplied by an attached block assembly for any participating machine.
    /// </summary>
    public readonly struct MachineAssemblyModifiers : IEquatable<MachineAssemblyModifiers>
    {
        public const float MinWorkRate = 0.25f, MaxWorkRate = 4.0f;
        public const float MinPowerConsumption = 0.10f, MaxPowerConsumption = 8.0f;
        public const float MinHeatGeneration = 0.0f, MaxHeatGeneration = 8.0f;
        public const float MinOutputYield = 0.25f, MaxOutputYield = 4.0f;

        public static readonly MachineAssemblyModifiers Default = new MachineAssemblyModifiers(1f, 1f, 1f, 1f);

        public float WorkRateMultiplier { get; }
        public float PowerConsumptionMultiplier { get; }
        public float HeatGenerationMultiplier { get; }
        public float OutputYieldMultiplier { get; }

        public MachineAssemblyModifiers(
            float workRateMultiplier = 1f,
            float powerConsumptionMultiplier = 1f,
            float heatGenerationMultiplier = 1f,
            float outputYieldMultiplier = 1f)
        {
            if (!float.IsFinite(workRateMultiplier) || workRateMultiplier < MinWorkRate || workRateMultiplier > MaxWorkRate)
                throw new ArgumentOutOfRangeException(nameof(workRateMultiplier), $"Work rate multiplier must be within [{MinWorkRate}, {MaxWorkRate}].");
            if (!float.IsFinite(powerConsumptionMultiplier) || powerConsumptionMultiplier < MinPowerConsumption || powerConsumptionMultiplier > MaxPowerConsumption)
                throw new ArgumentOutOfRangeException(nameof(powerConsumptionMultiplier), $"Power multiplier must be within [{MinPowerConsumption}, {MaxPowerConsumption}].");
            if (!float.IsFinite(heatGenerationMultiplier) || heatGenerationMultiplier < MinHeatGeneration || heatGenerationMultiplier > MaxHeatGeneration)
                throw new ArgumentOutOfRangeException(nameof(heatGenerationMultiplier), $"Heat multiplier must be within [{MinHeatGeneration}, {MaxHeatGeneration}].");
            if (!float.IsFinite(outputYieldMultiplier) || outputYieldMultiplier < MinOutputYield || outputYieldMultiplier > MaxOutputYield)
                throw new ArgumentOutOfRangeException(nameof(outputYieldMultiplier), $"Yield multiplier must be within [{MinOutputYield}, {MaxOutputYield}].");

            WorkRateMultiplier = workRateMultiplier;
            PowerConsumptionMultiplier = powerConsumptionMultiplier;
            HeatGenerationMultiplier = heatGenerationMultiplier;
            OutputYieldMultiplier = outputYieldMultiplier;
        }

        /// <summary>Composes multiple assembly modifiers multiplicatively and clamps each axis to Keel's safe bounds.</summary>
        public static MachineAssemblyModifiers Combine(IEnumerable<MachineAssemblyModifiers> modifiers)
        {
            if (modifiers == null) throw new ArgumentNullException(nameof(modifiers));
            double work = 1d, power = 1d, heat = 1d, yield = 1d;
            foreach (var m in modifiers)
            {
                work *= m.WorkRateMultiplier;
                power *= m.PowerConsumptionMultiplier;
                heat *= m.HeatGenerationMultiplier;
                yield *= m.OutputYieldMultiplier;
            }
            return new MachineAssemblyModifiers(
                (float)Math.Clamp(work, MinWorkRate, MaxWorkRate),
                (float)Math.Clamp(power, MinPowerConsumption, MaxPowerConsumption),
                (float)Math.Clamp(heat, MinHeatGeneration, MaxHeatGeneration),
                (float)Math.Clamp(yield, MinOutputYield, MaxOutputYield));
        }

        public bool Equals(MachineAssemblyModifiers other) =>
            WorkRateMultiplier == other.WorkRateMultiplier
            && PowerConsumptionMultiplier == other.PowerConsumptionMultiplier
            && HeatGenerationMultiplier == other.HeatGenerationMultiplier
            && OutputYieldMultiplier == other.OutputYieldMultiplier;

        public override bool Equals(object? obj) => obj is MachineAssemblyModifiers other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(WorkRateMultiplier, PowerConsumptionMultiplier, HeatGenerationMultiplier, OutputYieldMultiplier);
    }

    public sealed class MachineItemStack
    {
        private static readonly Regex StockPattern = new Regex(
            @"\Astock:(?:[1-9][0-9]*|ore:(?:iron|copper|coal|gold|silver|cobalt)|ingot:(?:iron|copper|gold|silver|cobalt|silicon))\z",
            RegexOptions.CultureInvariant);

        public string ItemKey { get; }
        public int Quantity { get; }

        public MachineItemStack(string itemKey, int quantity)
        {
            if (string.IsNullOrWhiteSpace(itemKey)) throw new ArgumentException("Item key is required.", nameof(itemKey));
            if (!StockPattern.IsMatch(itemKey)) ContentAllocator.ValidateKey(itemKey);
            if (quantity < 1 || quantity > 4_000_000)
                throw new ArgumentOutOfRangeException(nameof(quantity), "Item quantity must be between 1 and 4,000,000.");
            ItemKey = itemKey;
            Quantity = quantity;
        }
    }

    public sealed class MachineFluidStack
    {
        private static readonly Regex StockPattern = new Regex(@"\Astock:[A-Za-z0-9_]+\z", RegexOptions.CultureInvariant);

        public string FluidKey { get; }
        public float Liters { get; }

        public MachineFluidStack(string fluidKey, float liters)
        {
            if (string.IsNullOrWhiteSpace(fluidKey)) throw new ArgumentException("Fluid key is required.", nameof(fluidKey));
            if (!StockPattern.IsMatch(fluidKey)) ContentAllocator.ValidateKey(fluidKey);
            if (!float.IsFinite(liters) || liters <= 0f || liters > 4_000_000f)
                throw new ArgumentOutOfRangeException(nameof(liters), "Fluid volume must be finite and within (0, 4,000,000].");
            FluidKey = fluidKey;
            Liters = liters;
        }
    }

    /// <summary>
    /// Multi-input / multi-output processing recipe supporting item and fluid streams, duration, power, and heat metadata.
    /// </summary>
    public sealed class MultiIoMachineRecipe
    {
        public const int MaxItemSlots = 8;
        public const int MaxFluidSlots = 4;
        private static readonly Regex StockClassPattern = new Regex(@"\Astock:(crusher|furnace|assembler)\z", RegexOptions.CultureInvariant);

        public string Key { get; }
        public string MachineClassKey { get; }
        internal string ContractFingerprint { get; }
        public float DurationSeconds { get; }
        public float PowerWatts { get; }
        public float HeatWatts { get; }
        public IReadOnlyList<MachineItemStack> ItemInputs { get; }
        public IReadOnlyList<MachineFluidStack> FluidInputs { get; }
        public IReadOnlyList<MachineItemStack> ItemOutputs { get; }
        public IReadOnlyList<MachineFluidStack> FluidOutputs { get; }

        public MultiIoMachineRecipe(
            string ownerId,
            string localName,
            string machineClassKey,
            float durationSeconds,
            IEnumerable<MachineItemStack>? itemInputs = null,
            IEnumerable<MachineFluidStack>? fluidInputs = null,
            IEnumerable<MachineItemStack>? itemOutputs = null,
            IEnumerable<MachineFluidStack>? fluidOutputs = null,
            float powerWatts = 0f,
            float heatWatts = 0f)
        {
            Key = ownerId + ":" + localName;
            ContentAllocator.ValidateKey(Key);
            if (string.IsNullOrWhiteSpace(machineClassKey))
                throw new ArgumentException("Machine class key is required.", nameof(machineClassKey));
            if (!StockClassPattern.IsMatch(machineClassKey))
                ContentAllocator.ValidateKey(machineClassKey);
            if (!float.IsFinite(durationSeconds) || durationSeconds < 0.05f || durationSeconds > 3600f)
                throw new ArgumentOutOfRangeException(nameof(durationSeconds), "Duration must be within [0.05, 3600] seconds.");
            if (!float.IsFinite(powerWatts) || powerWatts < 0f || powerWatts > 1e9f)
                throw new ArgumentOutOfRangeException(nameof(powerWatts), "Power demand must be finite and non-negative.");
            if (!float.IsFinite(heatWatts) || heatWatts < 0f || heatWatts > 1e9f)
                throw new ArgumentOutOfRangeException(nameof(heatWatts), "Heat generation must be finite and non-negative.");

            var inItems = ValidateItems(itemInputs, nameof(itemInputs));
            var inFluids = ValidateFluids(fluidInputs, nameof(fluidInputs));
            var outItems = ValidateItems(itemOutputs, nameof(itemOutputs));
            var outFluids = ValidateFluids(fluidOutputs, nameof(fluidOutputs));

            if (inItems.Length == 0 && inFluids.Length == 0)
                throw new ArgumentException("A multi-I/O machine recipe requires at least one item or fluid input.");
            if (outItems.Length == 0 && outFluids.Length == 0)
                throw new ArgumentException("A multi-I/O machine recipe requires at least one item or fluid output.");

            MachineClassKey = machineClassKey;
            DurationSeconds = durationSeconds;
            PowerWatts = powerWatts;
            HeatWatts = heatWatts;
            ItemInputs = Array.AsReadOnly(inItems);
            FluidInputs = Array.AsReadOnly(inFluids);
            ItemOutputs = Array.AsReadOnly(outItems);
            FluidOutputs = Array.AsReadOnly(outFluids);
            ContractFingerprint = Fingerprint();
        }

        private string Fingerprint()
        {
            using var data = new MemoryStream();
            using (var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(Key);
                writer.Write(MachineClassKey);
                writer.Write(DurationSeconds);
                writer.Write(PowerWatts);
                writer.Write(HeatWatts);
                void Items(IReadOnlyList<MachineItemStack> stacks)
                {
                    writer.Write(stacks.Count);
                    foreach (var stack in stacks.OrderBy(value => value.ItemKey, StringComparer.Ordinal))
                    { writer.Write(stack.ItemKey); writer.Write(stack.Quantity); }
                }
                void Fluids(IReadOnlyList<MachineFluidStack> stacks)
                {
                    writer.Write(stacks.Count);
                    foreach (var stack in stacks.OrderBy(value => value.FluidKey, StringComparer.Ordinal))
                    { writer.Write(stack.FluidKey); writer.Write(stack.Liters); }
                }
                Items(ItemInputs);
                Fluids(FluidInputs);
                Items(ItemOutputs);
                Fluids(FluidOutputs);
            }
            using var hash = SHA256.Create();
            return Convert.ToBase64String(hash.ComputeHash(data.ToArray()));
        }

        private static MachineItemStack[] ValidateItems(IEnumerable<MachineItemStack>? list, string param)
        {
            var items = (list ?? Array.Empty<MachineItemStack>()).ToArray();
            if (items.Length > MaxItemSlots || items.Any(i => i == null || i.Quantity > 1_000_000))
                throw new ArgumentException($"Item slot count must be 0..{MaxItemSlots} with no null entries.", param);
            if (items.Select(i => i.ItemKey).Distinct(StringComparer.Ordinal).Count() != items.Length)
                throw new ArgumentException("Duplicate item keys in a single I/O list are not allowed.", param);
            return items;
        }

        private static MachineFluidStack[] ValidateFluids(IEnumerable<MachineFluidStack>? list, string param)
        {
            var fluids = (list ?? Array.Empty<MachineFluidStack>()).ToArray();
            if (fluids.Length > MaxFluidSlots || fluids.Any(f => f == null || f.Liters > 1_000_000f))
                throw new ArgumentException($"Fluid slot count must be 0..{MaxFluidSlots} with no null entries.", param);
            if (fluids.Select(f => f.FluidKey).Distinct(StringComparer.Ordinal).Count() != fluids.Length)
                throw new ArgumentException("Duplicate fluid keys in a single I/O list are not allowed.", param);
            return fluids;
        }
    }

    /// <summary>Port abstraction connecting a <see cref="MachineProcessRunner"/> to native or mod-owned cargo/fluid/power storage.</summary>
    public interface IMachineProcessPort
    {
        bool IsPoweredAndUnstalled { get; }
        int GetAvailableItemCount(string itemKey);
        float GetAvailableFluidLiters(string fluidKey);
        bool CanAcceptItemOutput(string itemKey, int quantity);
        bool CanAcceptFluidOutput(string fluidKey, float liters);
        bool TryConsumeInputs(IReadOnlyList<MachineItemStack> items, IReadOnlyList<MachineFluidStack> fluids);
        bool TryEmitOutputs(IReadOnlyList<MachineItemStack> items, IReadOnlyList<MachineFluidStack> fluids);
    }

    public enum MachineProcessState
    {
        Idle = 0,
        Running = 1,
        PausedNoPower = 2,
        WaitingOutputSpace = 3,
        CompletedCycle = 4
    }

    public readonly struct MachineProcessTickResult
    {
        public MachineProcessState State { get; }
        public string? ActiveRecipeKey { get; }
        public float Progress { get; }
        public float EffectivePowerWatts { get; }
        public float EffectiveHeatWatts { get; }
        public float WorkSeconds { get; }

        public MachineProcessTickResult(MachineProcessState state, string? activeRecipeKey, float progress,
            float effectivePowerWatts, float effectiveHeatWatts, float workSeconds = 0f)
        {
            State = state;
            ActiveRecipeKey = activeRecipeKey;
            Progress = progress;
            EffectivePowerWatts = workSeconds == 0f ? 0f : effectivePowerWatts;
            EffectiveHeatWatts = workSeconds == 0f ? 0f : effectiveHeatWatts;
            WorkSeconds = workSeconds;
        }
    }

    [DataContract]
    public sealed class MachineYieldCarryoverRecord
    {
        [DataMember(Name = "key", IsRequired = true, Order = 1)] public string Key { get; set; } = "";
        [DataMember(Name = "fraction", IsRequired = true, Order = 2)] public double Fraction { get; set; }
    }

    [DataContract]
    public sealed class MachineJobSnapshot
    {
        [DataMember(Name = "schemaVersion", IsRequired = true, Order = 1)] public int SchemaVersion { get; set; } = 1;
        [DataMember(Name = "activeRecipeKey", IsRequired = false, Order = 2)] public string? ActiveRecipeKey { get; set; }
        [DataMember(Name = "progress", IsRequired = true, Order = 3)] public float Progress { get; set; }
        [DataMember(Name = "activeRecipeFingerprint", EmitDefaultValue = false, Order = 5)] public string? ActiveRecipeFingerprint { get; set; }
        [DataMember(Name = "yieldCarryover", IsRequired = true, Order = 4)] public List<MachineYieldCarryoverRecord> YieldCarryover { get; set; } = new List<MachineYieldCarryoverRecord>();
    }

    /// <summary>
    /// Save-safe, deterministic multi-I/O machine processor that enforces input reservation, stalled-grid pausing,
    /// output back-pressure, and generalized work/power/heat/yield modifiers.
    /// </summary>
    public sealed class MachineProcessRunner
    {
        private readonly Dictionary<string, MultiIoMachineRecipe> recipesByKey;
        private readonly MultiIoMachineRecipe[] orderedRecipes;
        private readonly Dictionary<string, double> yieldCarryover = new Dictionary<string, double>(StringComparer.Ordinal);
        private MultiIoMachineRecipe? activeRecipe;
        private float progress;

        internal static bool GridHasPower(float stored, bool stalled, bool loading, bool destroyed) =>
            float.IsFinite(stored) && stored > 0f && !stalled && !loading && !destroyed;

        public string? ActiveRecipeKey => activeRecipe?.Key;
        public float Progress => progress;

        public MachineProcessRunner(IEnumerable<MultiIoMachineRecipe> recipes)
        {
            if (recipes == null) throw new ArgumentNullException(nameof(recipes));
            orderedRecipes = recipes.OrderBy(r => r.Key, StringComparer.Ordinal).ToArray();
            recipesByKey = new Dictionary<string, MultiIoMachineRecipe>(StringComparer.Ordinal);
            foreach (var r in orderedRecipes)
            {
                if (r == null) throw new ArgumentException("Recipe list cannot contain null.", nameof(recipes));
                if (!recipesByKey.TryAdd(r.Key, r))
                    throw new InvalidOperationException("Duplicate machine recipe key: " + r.Key);
            }
        }

        public MachineProcessTickResult Tick(IMachineProcessPort port, float deltaSeconds, MachineAssemblyModifiers modifiers,
            string? selectedRecipeKey = null)
        {
            if (modifiers.WorkRateMultiplier == 0f) throw new ArgumentException("Use MachineAssemblyModifiers.Default for an unmodified machine.", nameof(modifiers));
            if (port == null) throw new ArgumentNullException(nameof(port));
            if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0f)
                throw new ArgumentOutOfRangeException(nameof(deltaSeconds));

            if (activeRecipe == null)
            {
                if (deltaSeconds == 0f) return new MachineProcessTickResult(MachineProcessState.Idle, null, 0f, 0f, 0f);
                if (!port.IsPoweredAndUnstalled)
                    return new MachineProcessTickResult(MachineProcessState.PausedNoPower, null, 0f, 0f, 0f);

                var candidate = FindRunnableRecipe(port, selectedRecipeKey);
                if (candidate == null)
                    return new MachineProcessTickResult(MachineProcessState.Idle, null, 0f, 0f, 0f);

                if (!port.TryConsumeInputs(candidate.ItemInputs, candidate.FluidInputs))
                    return new MachineProcessTickResult(MachineProcessState.Idle, null, 0f, 0f, 0f);

                activeRecipe = candidate;
                progress = 0f;
            }

            if (!port.IsPoweredAndUnstalled)
                return new MachineProcessTickResult(MachineProcessState.PausedNoPower, activeRecipe.Key, progress, 0f, 0f);

            float effectivePower = activeRecipe.PowerWatts * modifiers.PowerConsumptionMultiplier;
            float effectiveHeat = activeRecipe.HeatWatts * modifiers.HeatGenerationMultiplier;

            float workSeconds = Math.Min(deltaSeconds, (1f - progress) * activeRecipe.DurationSeconds / modifiers.WorkRateMultiplier);
            if (progress < 1f && deltaSeconds > 0f)
            {
                double next = progress + deltaSeconds * (double)modifiers.WorkRateMultiplier / activeRecipe.DurationSeconds;
                progress = (float)Math.Min(1d, next);
            }

            if (progress < 1f)
                return new MachineProcessTickResult(MachineProcessState.Running, activeRecipe.Key, progress, effectivePower, effectiveHeat, workSeconds);

            var scaledItems = ComputeScaledItemOutputs(activeRecipe, modifiers.OutputYieldMultiplier, out var nextCarryover);
            var scaledFluids = activeRecipe.FluidOutputs
                .Select(f => new MachineFluidStack(f.FluidKey, f.Liters * modifiers.OutputYieldMultiplier))
                .ToArray();

            foreach (var item in scaledItems)
                if (!port.CanAcceptItemOutput(item.ItemKey, item.Quantity))
                    return new MachineProcessTickResult(MachineProcessState.WaitingOutputSpace, activeRecipe.Key, 1f, effectivePower, effectiveHeat, workSeconds);
            foreach (var fluid in scaledFluids)
                if (!port.CanAcceptFluidOutput(fluid.FluidKey, fluid.Liters))
                    return new MachineProcessTickResult(MachineProcessState.WaitingOutputSpace, activeRecipe.Key, 1f, effectivePower, effectiveHeat, workSeconds);

            if (!port.TryEmitOutputs(scaledItems, scaledFluids))
                return new MachineProcessTickResult(MachineProcessState.WaitingOutputSpace, activeRecipe.Key, 1f, effectivePower, effectiveHeat, workSeconds);

            foreach (var pair in nextCarryover)
                yieldCarryover[pair.Key] = pair.Value;

            var completedKey = activeRecipe.Key;
            activeRecipe = null;
            progress = 0f;
            return new MachineProcessTickResult(MachineProcessState.CompletedCycle, completedKey, 1f, effectivePower, effectiveHeat, workSeconds);
        }

        private MultiIoMachineRecipe? FindRunnableRecipe(IMachineProcessPort port, string? selectedRecipeKey)
        {
            if (selectedRecipeKey != null)
            {
                return recipesByKey.TryGetValue(selectedRecipeKey, out var selected) && HasInputs(port, selected)
                    ? selected : null;
            }
            foreach (var recipe in orderedRecipes)
                if (HasInputs(port, recipe)) return recipe;
            return null;
        }

        private static bool HasInputs(IMachineProcessPort port, MultiIoMachineRecipe recipe)
        {
            foreach (var item in recipe.ItemInputs)
                if (port.GetAvailableItemCount(item.ItemKey) < item.Quantity) return false;
            foreach (var fluid in recipe.FluidInputs)
                if (port.GetAvailableFluidLiters(fluid.FluidKey) + 1e-4f < fluid.Liters) return false;
            return true;
        }

        private MachineItemStack[] ComputeScaledItemOutputs(MultiIoMachineRecipe recipe, float yieldMultiplier,
            out Dictionary<string, double> updatedCarryover)
        {
            updatedCarryover = new Dictionary<string, double>(StringComparer.Ordinal);
            var outputs = new List<MachineItemStack>(recipe.ItemOutputs.Count);
            foreach (var item in recipe.ItemOutputs)
            {
                yieldCarryover.TryGetValue(item.ItemKey, out double carry);
                double exact = item.Quantity * (double)yieldMultiplier + carry;
                int whole = (int)Math.Floor(exact + 1e-9);
                double remainder = Math.Max(0d, exact - whole);
                if (whole < 1 && item.Quantity >= 1 && yieldMultiplier >= 1f) whole = 1;
                updatedCarryover[item.ItemKey] = remainder;
                if (whole > 0) outputs.Add(new MachineItemStack(item.ItemKey, whole));
            }
            return outputs.ToArray();
        }

        public string SaveSnapshotJson()
        {
            var snapshot = new MachineJobSnapshot
            {
                SchemaVersion = 2,
                ActiveRecipeKey = activeRecipe?.Key,
                ActiveRecipeFingerprint = activeRecipe?.ContractFingerprint,
                Progress = progress,
                YieldCarryover = yieldCarryover.OrderBy(p => p.Key, StringComparer.Ordinal)
                    .Select(p => new MachineYieldCarryoverRecord { Key = p.Key, Fraction = p.Value }).ToList()
            };
            using var stream = new MemoryStream();
            new DataContractJsonSerializer(typeof(MachineJobSnapshot)).WriteObject(stream, snapshot);
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        public void LoadSnapshotJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 256 * 1024)
                throw new InvalidOperationException("Missing or oversized machine job snapshot JSON.");
            using var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(json), XmlDictionaryReaderQuotas.Max);
            var snapshot = (MachineJobSnapshot?)new DataContractJsonSerializer(typeof(MachineJobSnapshot)).ReadObject(reader)
                ?? throw new InvalidOperationException("Null machine job snapshot.");
            if ((snapshot.SchemaVersion != 1 && snapshot.SchemaVersion != 2) || !float.IsFinite(snapshot.Progress) || snapshot.Progress < 0f || snapshot.Progress > 1f)
                throw new InvalidOperationException("Invalid machine job snapshot schema or progress.");

            MultiIoMachineRecipe? restored = null;
            if (!string.IsNullOrEmpty(snapshot.ActiveRecipeKey))
            {
                if (!recipesByKey.TryGetValue(snapshot.ActiveRecipeKey!, out restored)) throw new InvalidOperationException("Missing reserved recipe " + snapshot.ActiveRecipeKey);
                if (snapshot.SchemaVersion != 2 || snapshot.ActiveRecipeFingerprint != restored.ContractFingerprint)
                    throw new InvalidOperationException("Paid recipe contract changed or cannot be verified: " + snapshot.ActiveRecipeKey);
            }
            else if (snapshot.Progress != 0f) throw new InvalidOperationException("Idle snapshot has work progress.");

            var carry = new Dictionary<string, double>(StringComparer.Ordinal);
            if (snapshot.YieldCarryover == null) throw new InvalidOperationException("Missing yield carryover.");
            foreach (var entry in snapshot.YieldCarryover)
            {
                if (entry == null || string.IsNullOrEmpty(entry.Key) || !double.IsFinite(entry.Fraction)
                    || entry.Fraction < 0d || entry.Fraction >= 1d || !carry.TryAdd(entry.Key, entry.Fraction))
                    throw new InvalidOperationException("Invalid yield carryover.");
            }
            activeRecipe = restored;
            progress = snapshot.Progress;
            yieldCarryover.Clear();
            foreach (var entry in carry) yieldCarryover.Add(entry.Key, entry.Value);
        }
    }
}
