using System;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using Mirror;
using UnityEngine;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Sevo.Framework.Sdk;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>Requests stock recovery for an eligible loaded grid on the authoritative simulation.</summary>
    public static class GridRecoveryService
    {
        private static int gameThread;
        private static readonly Dictionary<string, byte[]> pending = new();
        private static bool evaluating;

        public static event Func<ParentEntity, bool>? AllowAutomatic;
        [ThreadStatic] private static ParentEntity? explicitGrid;
        internal static void Enable() => gameThread = Environment.CurrentManagedThreadId;
        internal static void Disable() { gameThread = 0; AllowAutomatic = null; pending.Clear(); }

        public static bool TryRecover(ParentEntity grid) => TryRecover(grid, false, false);

        public static bool TryRecover(ParentEntity grid, bool clearHeat, bool clearStall)
        {
            if (gameThread != Environment.CurrentManagedThreadId || evaluating || explicitGrid != null || !GridAccess.CanWrite(grid)
                || (!FunctionalCommandState.IsSolo && !ModNetworkService.ServerReady)
                || !(grid.Systems.HullIntegrity > 0) || !float.IsFinite(grid.Systems.HullPointPercent)
                || (clearHeat && !GridThermalService.Enabled) || (clearStall && !GridPowerService.Enabled)
                || !Loaded(grid)) return false;
            explicitGrid = grid;
            try
            {
                if (!grid.TryRecoverFromWreck()) return false;
                Reset(grid, clearHeat, clearStall);
                Publish(grid, clearHeat, clearStall);
                return true;
            }
            finally { explicitGrid = null; }
        }

        private static bool Loaded(ParentEntity grid) => !string.IsNullOrEmpty(grid.SGUID)
            && BlockEntityManager.instance != null && ReferenceEquals(BlockEntityManager.instance.GetEntityBySGUID(grid.SGUID), grid);

        internal static bool Before(ParentEntity __instance)
        {
            if (ReferenceEquals(explicitGrid, __instance)) return true;
            if (!FunctionalCommandState.IsSolo && !NetworkServer.active && ModNetworkService.ClientReady) return false;
            if (AllowAutomatic == null || !NetworkServer.active
                || (!FunctionalCommandState.IsSolo && !ModNetworkService.ServerReady)) return true;
            if (evaluating) return false;
            evaluating = true;
            try
            {
                foreach (Func<ParentEntity, bool> gate in AllowAutomatic.GetInvocationList())
                    if (!gate(__instance)) return false;
                return true;
            }
            catch (Exception error) { Debug.LogException(error); return false; }
            finally { evaluating = false; }
        }

        internal static void After(ParentEntity __instance, bool __result)
        {
            if (__result && !ReferenceEquals(explicitGrid, __instance)) Publish(__instance, false, false);
        }

        private static void Reset(ParentEntity grid, bool heat, bool stall)
        {
            if (heat && GridThermalService.Enabled) grid.Systems.Heat.AddStock(-grid.Systems.Heat.stock);
            if (stall && GridPowerService.Enabled)
            {
                var data = grid.Systems.Data;
                data.IsStalled = false;
                data.stallTime = 0;
                grid.Systems.Data = data;
            }
        }

        private static void Publish(ParentEntity grid, bool heat, bool stall)
        {
            if (!FunctionalCommandState.IsSolo && ModNetworkService.ServerReady && Loaded(grid))
                ModNetworkService.TryBroadcast("keel:recover", Encoding.UTF8.GetBytes((heat ? "1" : "0") + (stall ? "1" : "0") + grid.SGUID));
        }

        internal static void FlushPending()
        {
            if (pending.Count == 0) return;
            if (!ModNetworkService.ClientReady || NetworkServer.active || PlayerState.IsQuittingToDesktopOrTitle)
                pending.Clear();
            else if (GridAccess.Safe)
                foreach (var bytes in pending.Values.ToArray()) Receive(bytes);
        }

        internal static void Receive(byte[] bytes)
        {
            if (gameThread != Environment.CurrentManagedThreadId || bytes.Length < 3 || bytes.Length > 514
                || NetworkServer.active || PlayerState.IsQuittingToDesktopOrTitle) return;
            var id = Encoding.UTF8.GetString(bytes, 2, bytes.Length - 2);
            if (!GridAccess.Safe)
            {
                pending[id] = bytes;
                return;
            }
            pending.Remove(id);
            if (BlockEntityManager.instance == null) return;
            var grid = BlockEntityManager.instance.GetEntityBySGUID(id);
            if (!GridAccess.Live(grid) || !Loaded(grid)) return;
            if (grid.isDestroyed) grid.RecoverFromWreckStatus();
            Reset(grid, bytes[0] == '1', bytes[1] == '1');
        }
    }

    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluateGridRecovery(ModuleDefinition module)
        {
            const string capability = "gridRecovery";
            const string parent = "VoxelEngine.ParentEntity";
            try
            {
                var recover = Method(module, parent, "TryRecoverFromWreck", false, "System.Boolean");
                var eligible = Method(module, parent, "get_CanRecoverFromWreck", false, "System.Boolean");
                var state = Method(module, "PlayerState", "get_sessionMode", true, "PlayerState/SessionMode");
                var lookup = Method(module, "BlockEntityManager", "GetEntityBySGUID", false, parent, "System.String");
                var manager = module.GetType("BlockEntityManager");
                if (recover?.IsPublic != true || eligible?.IsPublic != true || state?.IsPublic != true
                    || lookup?.IsPublic != true || manager == null || !manager.Fields.Any(field =>
                        field.Name == "instance" && field.IsPublic && field.IsStatic && field.FieldType.FullName == manager.FullName)
                    || !RecoveryCalls(recover, "get_isDestroyed") || !RecoveryCalls(recover, "get_CanRecoverFromWreck")
                    || !RecoveryCalls(recover, "get_HullPointPercent") || !RecoveryCalls(recover, "RecoverFromWreckStatus")
                    || !RecoveryCalls(eligible, "get_IsPlayerOwned")
                    || !eligible.Body.Instructions.Any(instruction => instruction.OpCode.Code == Code.Ldfld
                        && instruction.Operand is FieldReference field && field.Name == "isWorldWreck"))
                    throw new InvalidOperationException("Native solo, hull or grid ownership recovery gates changed.");
                return new CapabilityResult(capability, true, "Native player grid eligibility and recovery validated.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }

        private static bool RecoveryCalls(MethodDefinition method, string name) => method.HasBody
            && method.Body.Instructions.Any(instruction => (instruction.OpCode.Code == Code.Call
                || instruction.OpCode.Code == Code.Callvirt) && instruction.Operand is MethodReference target && target.Name == name);
    }
}
