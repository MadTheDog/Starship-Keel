using System;
using System.Collections.Generic;
using System.Linq;
using Manager;
using Mirror;
using UnityEngine;
using VoxelEngine;
using Data = VoxelEngine.EntitySystemResources.EntitySystemData;

namespace Sevo.Framework.Runtime
{
    internal static class GridAccess
    {
        internal static bool Safe => GameloopManager.IsMainThread && !GameloopManager.IsNativeContainerAccessUnsafe
            && !PlayerState.InLoadingScreen && !PlayerState.IsQuittingToDesktopOrTitle;
        internal static bool Live(ParentEntity grid) => grid != null && grid.IsInitialized && !grid.WillBeUnspawned
            && grid.IndexID >= 0 && grid.Systems != null;
        internal static bool CanWrite(ParentEntity grid) => Safe && NetworkServer.active && Live(grid);
        internal static bool Valid(float value) => float.IsFinite(value) && value >= 0;
    }

    public readonly struct GridFlowSnapshot
    {
        public readonly float StockRatio, FlowIn, FlowOut, MaxStock;
        internal GridFlowSnapshot(FlowBalance balance)
        {
            StockRatio = balance.MaxStock > 0 ? balance.StockRatio : 0;
            FlowIn = balance.FlowIn;
            FlowOut = balance.FlowOut;
            MaxStock = balance.MaxStock;
        }
    }

    public sealed class GridFlowHandle : IDisposable
    {
        private readonly ParentEntity grid;
        private readonly FlowBalance balance;
        private readonly bool shield;
        private readonly Func<bool> attached;
        private readonly FlowStockEntry input, output, capacity;
        private bool disposed;

        internal GridFlowHandle(ParentEntity grid, FlowBalance balance, bool shield, Func<bool> attached)
        {
            this.grid = grid;
            this.balance = balance;
            this.shield = shield;
            this.attached = attached;
            input = new FlowStockEntry(balance, FlowStockEntry.Type.flowIn);
            output = new FlowStockEntry(balance, FlowStockEntry.Type.flowOut);
            capacity = new FlowStockEntry(balance, FlowStockEntry.Type.maxStock);
        }

        public bool TryUpdate(float flowIn, float maxStock, float flowOut = 0)
        {
            if (disposed || !GridAccess.CanWrite(grid) || !GridAccess.Valid(flowIn)
                || !GridAccess.Valid(flowOut) || !GridAccess.Valid(maxStock)
                || (shield && flowOut != 0) || !attached()) return false;
            if (!shield) GridTelemetryService.Track(grid);
            input.value = flowIn;
            output.value = flowOut;
            capacity.value = maxStock;
            return true;
        }

        public void Dispose()
        {
            if (disposed) return;
            if (!GameloopManager.IsMainThread) throw new InvalidOperationException("Release flows on the game thread.");
            disposed = true;
            input.EnsureStatus(false);
            output.EnsureStatus(false);
            capacity.EnsureStatus(false);
        }
    }

    public static class GridThermalService
    {
        internal static bool Enabled;
        public static GridFlowHandle? Allocate(ParentEntity grid)
        {
            if (!Enabled || !GridAccess.CanWrite(grid)) return null;
            var balance = grid.Systems.Heat;
            return balance == null ? null : new GridFlowHandle(grid, balance, false,
                () => Enabled && grid.Systems.Heat == balance);
        }

        public static bool TryAddHeat(ParentEntity grid, float amount)
        {
            if (!Enabled || !GridAccess.CanWrite(grid) || !float.IsFinite(amount) || grid.Systems.Heat == null) return false;
            GridTelemetryService.Track(grid);
            grid.Systems.AddHeat(amount);
            return true;
        }

        public static bool TryRead(ParentEntity grid, out GridFlowSnapshot snapshot)
        {
            snapshot = default;
            if (!Enabled || !GridAccess.Safe || !GridAccess.Live(grid) || grid.Systems.Heat == null) return false;
            snapshot = new GridFlowSnapshot(grid.Systems.Heat);
            return true;
        }
    }

    public static class GridShieldService
    {
        internal static bool Enabled;
        public static GridFlowHandle? Allocate(ParentEntity grid)
        {
            if (!Enabled || !GridAccess.CanWrite(grid)) return null;
            var balance = grid.Shield?.ShieldPoints;
            return balance == null ? null : new GridFlowHandle(grid, balance, true,
                () => Enabled && grid.Shield?.ShieldPoints == balance);
        }

        public static bool TryRead(ParentEntity grid, out GridFlowSnapshot snapshot, out bool online)
        {
            snapshot = default;
            online = false;
            if (!Enabled || !GridAccess.Safe || !GridAccess.Live(grid) || grid.Shield?.ShieldPoints == null) return false;
            snapshot = new GridFlowSnapshot(grid.Shield.ShieldPoints);
            online = grid.Shield.IsRaycastShieldOnline;
            return true;
        }
    }

    public sealed class GridPowerSource : IDisposable
    {
        internal readonly ParentEntity Grid;
        internal float Output, Capacity, Stored;
        internal bool Released;
        internal GridPowerSource(ParentEntity grid) => Grid = grid;
        public float PowerStored => Stored;

        public bool TryUpdate(float powerOutput, float powerCapacity, float? powerStored = null)
        {
            if (Released || !GridPowerService.Enabled || !GridAccess.CanWrite(Grid)
                || !GridAccess.Valid(powerOutput) || !GridAccess.Valid(powerCapacity)
                || (powerStored.HasValue && (!GridAccess.Valid(powerStored.Value) || powerStored.Value > powerCapacity))) return false;
            Output = powerOutput;
            Capacity = powerCapacity;
            Stored = powerStored ?? Math.Min(Stored, Capacity);
            return true;
        }

        public void Dispose()
        {
            if (!GameloopManager.IsMainThread) throw new InvalidOperationException("Release power sources on the game thread.");
            Released = true;
        }
    }

    public static class GridPowerService
    {
        private sealed class Bank
        {
            internal readonly List<GridPowerSource> Sources = new();
            internal float Output, Capacity, PreviousDrain, AppliedStored;
        }

        internal static bool Enabled;
        private static readonly Dictionary<ParentEntity, Bank> banks = new();

        public static GridPowerSource? Register(ParentEntity grid)
        {
            if (!Enabled || !GridAccess.CanWrite(grid)) return null;
            if (!banks.TryGetValue(grid, out var bank))
                banks.Add(grid, bank = new Bank { PreviousDrain = grid.Systems.Data.powerConsumedFromJobsPrevious });
            GridTelemetryService.Track(grid);
            var source = new GridPowerSource(grid);
            bank.Sources.Add(source);
            return source;
        }

        public static bool TryDrain(ParentEntity grid, float energy)
        {
            if (!Enabled || !GridAccess.CanWrite(grid) || !GridAccess.Valid(energy)) return false;
            var data = grid.Systems.Data;
            GridTelemetryService.Track(grid);
            data.powerConsumedFromJobs += energy;
            if (!float.IsFinite(data.powerConsumedFromJobs)) return false;
            grid.Systems.Data = data;
            return true;
        }

        public static bool TryRead(ParentEntity grid, out Data snapshot)
        {
            snapshot = default;
            if (!Enabled || !GridAccess.Safe || !GridAccess.Live(grid)) return false;
            snapshot = grid.Systems.Data;
            return true;
        }

        // The completed job replaces stored energy, but generators maintain output and capacity by delta.
        internal static void AfterJob()
        {
            if (!Enabled || banks.Count == 0) return;
            foreach (var grid in banks.Keys.ToArray())
            {
                var bank = banks[grid];
                if (!NetworkServer.active || !GridAccess.Live(grid))
                {
                    foreach (var source in bank.Sources) source.Released = true;
                    banks.Remove(grid);
                    continue;
                }
                var data = grid.Systems.Data;
                var nativeStored = data.powerStored;
                var consumption = data;
                consumption.powerConsumedFromJobsPrevious = bank.PreviousDrain;
                bank.PreviousDrain = data.powerConsumedFromJobsPrevious;
                bank.Sources.RemoveAll(source => source.Released);
                float output = 0, capacity = 0;
                foreach (var source in bank.Sources)
                {
                    var used = SystemsDataResources.ComputePowerConsumed(consumption, source.Stored, Time.deltaTime);
                    source.Stored = GridRules.Advance(source.Stored, used, source.Output, Time.deltaTime, source.Capacity);
                    data.powerStored += source.Stored;
                    output += source.Output;
                    capacity += source.Capacity;
                }
                data.powerOutput += output - bank.Output;
                data.powerCapacity += capacity - bank.Capacity;
                if (!GridAccess.Valid(data.powerStored) || !float.IsFinite(data.powerOutput) || !float.IsFinite(data.powerCapacity))
                {
                    Debug.LogWarning("Keel rejected non-finite grid power totals.");
                    foreach (var source in bank.Sources) source.Released = true;
                    continue;
                }
                bank.Output = output;
                bank.Capacity = capacity;
                bank.AppliedStored = data.powerStored - nativeStored;
                grid.Systems.Data = data;
                if (bank.Sources.Count == 0) banks.Remove(grid);
            }
        }

        internal static void Stop()
        {
            Enabled = false;
            foreach (var pair in banks)
            {
                foreach (var source in pair.Value.Sources) source.Released = true;
                if (!GridAccess.CanWrite(pair.Key)) continue;
                var data = pair.Key.Systems.Data;
                data.powerOutput -= pair.Value.Output;
                data.powerCapacity -= pair.Value.Capacity;
                data.powerStored = Math.Max(0, data.powerStored - pair.Value.AppliedStored);
                pair.Key.Systems.Data = data;
            }
            banks.Clear();
        }
    }
}
