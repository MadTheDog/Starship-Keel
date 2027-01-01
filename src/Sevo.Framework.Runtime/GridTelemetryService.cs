using System.Collections.Generic;
using System.Linq;
using Sevo.Framework.Sdk;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>Server snapshots for displays. Never copy a remote native structure into a client's job buffers.</summary>
    public static class GridTelemetryService
    {
        private static readonly HashSet<ParentEntity> tracked = new();
        private static readonly Dictionary<string, (float Time, GridTelemetry Sample)> cache = new();
        private static float next;
        internal static bool Enabled;

        internal static void Track(ParentEntity grid)
        {
            if (Enabled && ModNetworkService.ServerReady && !FunctionalCommandState.IsSolo) tracked.Add(grid);
        }

        internal static void Receive(byte[] bytes)
        {
            if (Enabled && GridTelemetry.TryDecode(bytes, out var sample)) cache[sample.GridId] = (Time.unscaledTime, sample);
        }

        public static bool TryReadServer(ParentEntity grid, out GridTelemetry sample)
        {
            sample = default;
            if (!Enabled || !GridAccess.Safe || !GridAccess.Live(grid) || string.IsNullOrEmpty(grid.SGUID)) return false;
            if (ModNetworkService.ServerReady)
            {
                bool power = GridPowerService.TryRead(grid, out var data);
                bool heat = GridThermalService.TryRead(grid, out var flow);
                if (!power && !heat) return false;
                sample = new GridTelemetry(grid.SGUID, power, data.IsStalled, data.AreSystemOnline, data.powerOutput,
                    data.powerCapacity, data.powerStored, heat, flow.StockRatio, flow.FlowIn, flow.FlowOut, flow.MaxStock);
                return true;
            }
            if (!ModNetworkService.ClientReady || !cache.TryGetValue(grid.SGUID, out var entry)
                || Time.unscaledTime - entry.Time > 2) return false;
            sample = entry.Sample;
            return true;
        }

        internal static void Tick()
        {
            if (!Enabled) return;
            if (!ModNetworkService.ServerReady) tracked.Clear();
            if (!ModNetworkService.ClientReady) cache.Clear();
            if (Time.unscaledTime < next || !GridAccess.Safe) return;
            next = Time.unscaledTime + 0.5f;
            foreach (var key in cache.Keys.ToArray())
                if (Time.unscaledTime - cache[key].Time > 2) cache.Remove(key);
            foreach (var grid in tracked.ToArray())
            {
                if (!GridAccess.Live(grid)) tracked.Remove(grid);
                else if (TryReadServer(grid, out var sample))
                    ModNetworkService.TryBroadcast("keel:grid", sample.Encode());
            }
        }

        internal static void Clear() { tracked.Clear(); cache.Clear(); next = 0; }
    }
}
