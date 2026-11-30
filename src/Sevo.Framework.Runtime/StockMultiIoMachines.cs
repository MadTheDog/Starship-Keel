using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Logging;
using HarmonyLib;
using Manager;
using Mono.Cecil;
using Sevo.Framework.Sdk;
using UnityEngine;
using VoxelEngine;
using VoxelEngine.Crafting;

namespace Sevo.Framework.Runtime
{
    internal static class StockMultiIoMachines
    {
        private static readonly ManualLogSource Log = BepInEx.Logging.Logger.CreateLogSource("Keel multi-I/O machines");
        private static readonly Dictionary<(VoxelEntity Grid, int Instance), Job> Jobs = new Dictionary<(VoxelEntity, int), Job>();
        private static readonly Dictionary<Type, string> Classes = new Dictionary<Type, string>
        {
            { typeof(AssemblerCommandData), "stock:assembler" },
            { typeof(CrusherCommandData), "stock:crusher" },
            { typeof(FurnaceCommandData), "stock:furnace" }
        };
        private static readonly Dictionary<string, MultiIoMachineRecipe[]> Recipes = new Dictionary<string, MultiIoMachineRecipe[]>();
        private static class AssemblerSwitches
        {
            internal static readonly AccessTools.StructFieldRef<AssemblerCommandData, bool> Push =
                AccessTools.StructFieldRefAccess<AssemblerCommandData, bool>("pushUnusedCraftingComponents");
        }

        private static int frame = -1;
        private static bool ready;
        private static Harmony? hooks;

        private sealed class Job
        {
            internal string? Saved;
            internal MachineProcessRunner? Runner;
            internal bool Failed;
            internal NativeMachinePort? Port;
            internal bool Changed;
            internal int LastRoutedFrame = -1;
        }

        internal static void Install()
        {
            var patcher = new Harmony(Plugin.Id + ".stockMultiIo");
            try
            {
                var game = typeof(AssemblerCommandData).Assembly;
                using var assembly = ModuleDefinition.ReadModule(game.Location);
                using var codec = ModuleDefinition.ReadModule(Path.Combine(Path.GetDirectoryName(game.Location)!, "MessagePack.dll"));
                Audit(assembly, codec);
                foreach (var type in Classes.Keys)
                {
                    // The native commands are structs. Mono passes their instance by managed reference.
                    HarmonyMethod InstanceHook(string name) => new HarmonyMethod(AccessTools.DeclaredMethod(typeof(StockMultiIoMachines), name).MakeGenericMethod(type));
                    patcher.Patch(AccessTools.DeclaredMethod(type, "GetCustomData"), postfix: InstanceHook(nameof(Save)));
                    patcher.Patch(AccessTools.DeclaredMethod(type, "OnSaveLoaded"), prefix: Hook(nameof(BeforeLoad)), postfix: InstanceHook(nameof(AfterLoad)));
                    patcher.Patch(AccessTools.DeclaredMethod(type, "OnDelete"), prefix: InstanceHook(nameof(Remove)));
                }
                patcher.Patch(AccessTools.DeclaredMethod(typeof(GameloopManager), "ExecuteCommandsJob"), postfix: Hook(nameof(Tick)));
                patcher.Patch(AccessTools.DeclaredMethod(typeof(SaveManager), "ResetGame"), prefix: Hook(nameof(Reset)));
                hooks = patcher;
                ready = true;
                Log.LogInfo("Native stock multi-I/O hooks installed for Assembler, Crusher and Arc Furnace.");
            }
            catch (Exception ex)
            {
                try { patcher.UnpatchSelf(); }
                finally { Log.LogWarning("Stock multi-I/O adapters unavailable: " + ex); }
            }
        }

        private static HarmonyMethod Hook(string method) => new HarmonyMethod(typeof(StockMultiIoMachines), method);

        internal static void Audit(ModuleDefinition game, ModuleDefinition codec)
        {
            var serializer = codec.GetType("MessagePack.MessagePackSerializer")?.Methods.SingleOrDefault(m =>
                m.Name == "Deserialize" && m.GenericParameters.Count == 1 && m.Parameters.Count == 3 &&
                m.Parameters[0].ParameterType.FullName == "System.ReadOnlyMemory`1<System.Byte>" &&
                m.Parameters[1].ParameterType.FullName == "MessagePack.MessagePackSerializerOptions");
            // Check the read-one-value overload. A codec that enforces end-of-buffer is incompatible.
            var instructions = serializer?.Body?.Instructions;
            if (instructions == null || instructions.Count < 2 || instructions[instructions.Count - 1].OpCode.Name != "ret"
                || instructions[instructions.Count - 2].Operand is not MethodReference inner || inner.Name != "Deserialize"
                || inner.Parameters[0].ParameterType.FullName != "MessagePack.MessagePackReader&")
                throw new InvalidOperationException("Stock command codec no longer consumes a single MessagePack value.");
            foreach (var pair in Classes)
            {
                var type = game.GetType(pair.Key.FullName);
                var read = type?.Methods.SingleOrDefault(m => m.Name == "OnSaveLoaded" && m.Parameters.Count == 2);
                var write = type?.Methods.SingleOrDefault(m => m.Name == "GetCustomData" && m.Parameters.Count == 1);
                bool Calls(MethodDefinition? method, string name) => method?.Body?.Instructions.Any(ins =>
                    ins.Operand is GenericInstanceMethod call && call.DeclaringType.FullName == "MessagePack.MessagePackSerializer"
                    && call.Name == name && call.GenericArguments.Count == 1
                    && call.GenericArguments[0].DeclaringType?.FullName == type!.FullName) == true;
                if (!Calls(read, "Deserialize") || !Calls(write, "Serialize"))
                    throw new InvalidOperationException("Native machine command save contract changed for " + pair.Value);
            }
            var assembler = game.GetType("VoxelEngine.AssemblerCommandData");
            foreach (var field in new[] { "pushUnusedCraftingComponents" })
                if (assembler?.Fields.SingleOrDefault(f => f.Name == field && !f.IsStatic)?.FieldType.FullName != "System.Boolean")
                    throw new InvalidOperationException("Assembler conveyor switch changed: " + field);
            if (assembler?.Methods.Any(m => m.Name == "get_PullComponents" && !m.IsStatic && m.ReturnType.FullName == "System.Boolean") != true)
                throw new InvalidOperationException("Assembler pull switch changed.");
            if (!ContractAudit.EvaluateMachineRecipes(game).Available)
                throw new InvalidOperationException("Native machine schedule, inventory, command, or routing contract unavailable.");
        }

        private static void Reset()
        {
            MachineAssemblyModifierService.ResetWorld();
            foreach (var job in Jobs.Values) job.Port?.CancelRoutes();
            Jobs.Clear();
            Recipes.Clear();
            frame = -1;
        }
        internal static void Disable() { ready = false; hooks?.UnpatchSelf(); hooks = null; Reset(); }

        private static bool Key(ICommand command, out (VoxelEntity Grid, int Instance) key)
        {
            key = default;
            if (!FunctionalCommandState.IsSolo || !command.brickCoord.IsValid) return false;
            var placement = command.brickCoord;
            key = (placement.entity, placement.brickData.instanceId);
            return key.Grid != null && key.Instance > 0;
        }

        private static void Remove<T>(ref T __instance) where T : struct, ICommand
        {
            if (Key(__instance, out var key)) Discard(key);
        }

        private static void Discard((VoxelEntity Grid, int Instance) key)
        {
            if (Jobs.TryGetValue(key, out var job)) job.Port?.CancelRoutes();
            Jobs.Remove(key);
        }

        private static void Save<T>(ref T __instance, bool __0, ref byte[] __result) where T : struct, ICommand
        {
            if (__0 || !ready || !Key(__instance, out var key)
                || !Jobs.TryGetValue(key, out var job)) return;
            var snapshot = job.Changed && job.Runner != null ? job.Runner.SaveSnapshotJson() : job.Saved;
            if (snapshot != null) __result = MachineSaveExtension.Append(__result, snapshot);
        }

        private static void BeforeLoad(ref byte[] __0, out string? __state)
        {
            __state = null;
            if (ready && FunctionalCommandState.IsSolo && MachineSaveExtension.TryExtract(__0, out var native, out __state))
                __0 = native;
        }

        private static void AfterLoad<T>(ref T __instance, string? __state) where T : struct, ICommand
        {
            if (!ready || !Key(__instance, out var key)) return;
            Discard(key);
            if (__state != null) Jobs[key] = new Job { Saved = __state };
        }

        private static bool Has(string key)
        {
            if (!Recipes.TryGetValue(key, out var recipes))
                Recipes.Add(key, recipes = MultiIoMachineRegistration.GetRecipesForClass(key).ToArray());
            return recipes.Length != 0;
        }

        private static void Tick()
        {
            if (!ready || !MultiIoMachineRegistration.IsAvailable || !BlockAssemblyProvider.CanRead || frame == Time.frameCount) return;
            frame = Time.frameCount;
            if (Has("stock:assembler") && AssemblerCommandData.datas.IsCreated)
                for (int i = 1; i < AssemblerCommandData.datas.Length; i++)
                {
                    var assembler = AssemblerCommandData.datas[i];
                    if (assembler.CommandId == i && assembler.State > 0.5f && !assembler.schematic.IsValid && assembler.brickCoord.IsValid)
                        Process(assembler.brickCoord, "stock:assembler", assembler.PullComponents, AssemblerSwitches.Push(ref assembler));
                }
            if (Has("stock:furnace") && FurnaceCommandData.datas.IsCreated)
                TickMachines(MachineKind.Furnace, FurnaceCommandData.datas.Length, "stock:furnace");
            if (Has("stock:crusher") && CrusherCommandData.datas.IsCreated)
                TickMachines(MachineKind.Crusher, CrusherCommandData.datas.Length, "stock:crusher");
            foreach (var job in Jobs.Values)
                if (job.LastRoutedFrame != frame) job.Port?.CancelRoutes();
        }

        private static void TickMachines(MachineKind kind, int count, string key)
        {
            for (int i = 1; i < count; i++)
                if (MachineNativeState.TryRead(kind, i, out var machine) && machine.CanStart && machine.IsIdle && machine.AutoInput
                    && machine.InputItemId == 0) Process(machine.Placement, key, machine.PullInput, machine.PushOutput);
        }

        internal static bool BindPort(BrickCoord placement, NativeMachinePort port)
        {
            if (!ready || !BlockAssemblyProvider.CanRead || !placement.IsValid || !port.BelongsTo(placement)
                || placement.Command is not ICommand command || !Classes.ContainsKey(command.GetType()) || !Key(command, out var key))
                return false;
            if (!Jobs.TryGetValue(key, out var job)) Jobs.Add(key, job = new Job());
            if (job.Port != null && !ReferenceEquals(job.Port, port)) job.Port.Dispose();
            job.Port = port;
            return true;
        }

        private static void Process(BrickCoord placement, string classKey, bool pull, bool push)
        {
            if (!MultiIoMachineRegistration.IsGridPoweredAndUnstalled(placement)) return;
            var key = (placement.entity, placement.brickData.instanceId);
            if (!Jobs.TryGetValue(key, out var job)) Jobs.Add(key, job = new Job());
            if (job.Failed) return;
            try
            {
                if (job.Runner == null)
                {
                    var restored = new MachineProcessRunner(Recipes[classKey]);
                    if (job.Saved != null) restored.LoadSnapshotJson(job.Saved);
                    job.Runner = restored;
                }
                job.Port ??= new NativeMachinePort(placement, placement, placement);
                job.Port.RefreshRoutes(Recipes[classKey], pull, push);
                job.LastRoutedFrame = frame;
                var tick = MultiIoMachineRegistration.TickPlacement(job.Runner, placement, job.Port, Time.deltaTime);
                if (tick.State is MachineProcessState.Running or MachineProcessState.CompletedCycle or MachineProcessState.WaitingOutputSpace)
                    job.Changed = true;
            }
            catch (Exception ex)
            {
                job.Port?.CancelRoutes();
                job.Failed = true;
                Log.LogWarning("Paused " + classKey + " placement " + key.instanceId + ": " + ex.Message);
            }
        }
    }
}
