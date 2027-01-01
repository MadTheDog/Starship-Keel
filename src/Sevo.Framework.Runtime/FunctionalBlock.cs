using System;
using System.Collections.Generic;
using System.Reflection;
using Game;
using HarmonyLib;
using Sevo.Framework.Sdk;
using UnityEngine;
using UnityEngine.Rendering;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>A single live native placement. Keep the context only for this placement's lifetime.</summary>
    public sealed class FunctionalBlockContext
    {
        private FunctionalCommandState? state;

        internal FunctionalBlockContext(FunctionalCommandState state, FunctionalBinding binding)
        {
            this.state = state;
            Key = binding.Key;
            ContentId = binding.Id;
        }

        public string Key { get; }
        public int ContentId { get; }

        /// <summary>Gets the current native placement on the game thread while it remains usable in solo play.</summary>
        public bool TryGetPlacement(out BrickCoord placement)
        {
            if (state?.CanRun == true)
            {
                placement = state.Command.brickCoord;
                return true;
            }
            placement = default;
            return false;
        }

        /// <summary>Gets the native storage container ID when this functional block opted into <see cref="FunctionalBlockOptions.NativeStorageType"/>.</summary>
        public bool TryGetStorageId(out int storageId)
        {
            if (state?.CanRun == true && state.StorageId > 0)
            {
                storageId = state.StorageId;
                return true;
            }
            storageId = 0;
            return false;
        }

        /// <summary>Reads the current native weapon side slots for this placement on the game thread.</summary>
        public IReadOnlyList<WeaponAttachmentSlot> GetWeaponAttachmentSlots() =>
            state?.GetAttachmentSlots() ?? Array.Empty<WeaponAttachmentSlot>();

        internal KeelLogicOutputCommand? LogicOutput => state?.CanRun == true ? state.Command as KeelLogicOutputCommand : null;

        internal void Invalidate() => state = null;
    }

    internal sealed class FunctionalBinding
    {
        public FunctionalBinding(string key, int id, Func<FunctionalBlockContext, FunctionalBlockBehavior> factory,
            IReadOnlyCollection<string>? compatibleAttachmentKeys = null,
            bool allowMultipleInputs = false,
            bool allowManualActivation = false,
            ItemStorageType? nativeStorageType = null,
            float nativeStorageCapacity = 4000f)
        {
            Key = key;
            Id = id;
            Factory = factory;
            CompatibleAttachmentKeys = compatibleAttachmentKeys;
            AllowMultipleInputs = allowMultipleInputs;
            AllowManualActivation = allowManualActivation;
            NativeStorageType = nativeStorageType;
            NativeStorageCapacity = nativeStorageCapacity > 0f ? nativeStorageCapacity : 4000f;
        }

        public string Key { get; }
        public int Id { get; }
        public Func<FunctionalBlockContext, FunctionalBlockBehavior> Factory { get; }
        public IReadOnlyCollection<string>? CompatibleAttachmentKeys { get; }
        public bool AllowMultipleInputs { get; }
        public bool AllowManualActivation { get; }
        public ItemStorageType? NativeStorageType { get; }
        public float NativeStorageCapacity { get; }
    }

    internal interface IFunctionalCommand
    {
        FunctionalCommandState FunctionalState { get; }
    }

    internal static class WeaponAttachmentAvailability
    {
        internal static bool Enabled { get; set; }
    }

    /// <summary>Native command implementation constructed by the game. Register through ContentRegistration.</summary>
    public partial class KeelFunctionalCommand : Command, ICommandOnEntityInitializedCallback, IFunctionalCommand
    {
        internal static bool Enabled { get; set; }
        private readonly BlockInspectionService.KeelGizmoSummaryDto gizmoDto = new BlockInspectionService.KeelGizmoSummaryDto();
        private readonly BlockInspectionReport gizmoReport = new BlockInspectionReport();
        private FunctionalCommandState FunctionalState { get; }
        FunctionalCommandState IFunctionalCommand.FunctionalState => FunctionalState;

        public KeelFunctionalCommand() => FunctionalState = new FunctionalCommandState(this);
        public override bool CanBeLinkSource => false;
        public override bool CanBeLinkTarget => true;
        public override bool AllowMultipleInputs => FunctionalState.Binding?.AllowMultipleInputs == true;
        public override bool CanActivateManually(PlayerCommandManager playerManager) =>
            FunctionalState.Binding?.AllowManualActivation == true && FunctionalState.CanRun;
        public override bool CanBeLinkTargetFromCommand(ICommand predecessor) =>
            FunctionalCommandState.SupportsSource(predecessor);

        public override object? GetGizmo(CommandBuffer commandBuffer)
        {
            if (!BlockInspectionService.IsAvailable || !FunctionalState.CanRun)
                return null;
            gizmoReport.Clear();
            if (!FunctionalState.PopulateInspection(gizmoReport) || !gizmoReport.HasContent)
                return null;
            gizmoDto.Summary = gizmoReport.BuildText();
            return gizmoDto;
        }

        protected override void OnInitialize(BrickIds ids, bool onLoad, object[] args)
        {
            FunctionalState.Stop();
            base.OnInitialize(ids, onLoad, args);
            FunctionalState.Initialize(onLoad, args);
        }

        public void OnEntityInitialized(bool onLoad) => FunctionalState.Start();

        // Native Activate carries manual actions and non-manual logic activations from stock Logic Gates, Timers, Delays, Relays, Sensors, etc.
        public override void Activate(bool manualActivation, PlayerCommandManager playerManager, float state)
        {
            if (!FunctionalState.CanRun)
                return;
            if (!manualActivation)
            {
                FunctionalState.SyncGenericLogicInputs(state);
                return;
            }
            if (FunctionalState.Binding?.AllowManualActivation != true)
                return;
            Vector3 localHit = Vector3.zero;
            try
            {
                if (playerManager != null)
                {
                    var ray = playerManager.GetComponent<PlayerActions>()?.ActionRay ?? default;
                    if (ray.direction.sqrMagnitude > 1e-6f)
                    {
                        var worldPos = brickCoord.WorldPosition;
                        float t = Mathf.Max(0f, Vector3.Dot(worldPos - ray.origin, ray.direction));
                        var hitWorld = ray.origin + ray.direction * t;
                        localHit = brickCoord.TransformData.WorldToLocal(hitWorld) - brickCoord.brickData.Position;
                    }
                }
            }
            catch { }
            FunctionalState.NotifyManualActivate(localHit);
        }

        public override void OnPredecessorAdded(ICommand predecessor, bool onLoad, bool onInit)
        {
            base.OnPredecessorAdded(predecessor, onLoad, onInit);
            FunctionalState.PredecessorAdded(predecessor, onLoad, onInit);
        }

        public override void OnPredecessorRemoved(ICommand predecessor)
        {
            base.OnPredecessorRemoved(predecessor);
            FunctionalState.PredecessorRemoved();
        }

        internal static void BeforeSwitch(CommandSwitch __instance, out float __state) => __state = __instance.State;

        internal static void InstallSwitchHook(Harmony harmony, Assembly game)
        {
            const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
            var activate=game.GetType("VoxelEngine.CommandSwitch",true)!.GetMethod("Activate",
                BindingFlags.Public|BindingFlags.Instance|BindingFlags.DeclaredOnly,null,
                new[] { typeof(bool),typeof(PlayerCommandManager),typeof(float) },null)
                ?? throw new InvalidOperationException("Live stock switch activation method is missing.");
            harmony.Patch(activate,
                prefix:new HarmonyMethod(typeof(KeelFunctionalCommand).GetMethod(nameof(BeforeSwitch),flags)),
                postfix:new HarmonyMethod(typeof(KeelFunctionalCommand).GetMethod(nameof(AfterSwitch),flags)));
        }

        internal static void AfterSwitch(CommandSwitch __instance, float __state)
        {
            if (!Enabled || !FunctionalCommandState.IsSolo || __instance.GetType() != typeof(CommandSwitch)
                || __instance.State == __state || (__instance.State != 0f && __instance.State != 1f)) return;
            DeliverInput(__instance,__instance.State==1f);
        }

        internal static void DeliverInput(Command source,bool enabled,bool verifiedGateLevel=false)
        {
            if(!Enabled || !FunctionalCommandState.IsSolo || source.targets.Count==0) return;
            // Snapshot targets before calling a mod, which may change links during its callback.
            var sinks = new List<FunctionalCommandState>();
            foreach (var link in source.targets.Items)
                if (link.Command is IFunctionalCommand sink) sinks.Add(sink.FunctionalState);
            foreach (var sink in sinks) sink.SetInputFrom(source,enabled,verifiedGateLevel);
        }

        internal static void DeliverPulse(Command source)
        {
            if (!Enabled || !FunctionalCommandState.IsSolo || source.targets.Count == 0) return;
            var sinks = new List<FunctionalCommandState>();
            foreach (var link in source.targets.Items)
                if (link.Command is IFunctionalCommand sink) sinks.Add(sink.FunctionalState);
            foreach (var sink in sinks) sink.EmitPulseFrom(source);
        }

        internal static void DeliverAnalog(Command source, float normalizedValue)
        {
            if (!Enabled || !FunctionalCommandState.IsSolo || source.targets.Count == 0) return;
            var sinks = new List<FunctionalCommandState>();
            foreach (var link in source.targets.Items)
                if (link.Command is IFunctionalCommand sink) sinks.Add(sink.FunctionalState);
            foreach (var sink in sinks) sink.SetAnalogFrom(source, normalizedValue);
        }

        public override void OnDestroy(BrickUnspawnMode mode)
        {
            try { FunctionalState.Stop(mode); }
            finally { base.OnDestroy(mode); }
        }

        public override void ReleaseResources()
        {
            try { FunctionalState.Stop(BrickUnspawnMode.global); }
            finally { base.ReleaseResources(); }
        }

        internal static void StopAll() => FunctionalCommandState.StopAll();

        internal static void StopOutsideSolo()
        {
            if (!FunctionalCommandState.IsSolo) StopAll();
        }
    }

    internal sealed class FunctionalCommandState
    {
        private static readonly HashSet<FunctionalCommandState> Live = new HashSet<FunctionalCommandState>();
        private readonly Func<IReadOnlyList<WeaponAttachmentSlot>>? attachmentSlots;
        private readonly HashSet<Command> activeSustainedSources = new HashSet<Command>();
        private FunctionalBlockContext? context;
        private FunctionalBlockLifetime<FunctionalBlockContext>? lifetime;
        private bool fromLoad;
        private bool gateWaitingForLow;
        private int storageId;
        private ItemStorageType storageType;
        private bool storageRegisteredWithConnections;

        internal FunctionalCommandState(Command command, Func<IReadOnlyList<WeaponAttachmentSlot>>? attachmentSlots = null)
        {
            Command = command;
            this.attachmentSlots = attachmentSlots;
        }

        internal Command Command { get; }
        internal FunctionalBinding? Binding { get; private set; }
        internal int StorageId => storageId;
        internal static bool IsSolo => PlayerState.sessionMode == PlayerState.SessionMode.solo;

        internal bool CanRun
        {
            get
            {
                if (!KeelFunctionalCommand.Enabled || Command.IsRemoved || !IsSolo ||
                    attachmentSlots != null && !WeaponAttachmentAvailability.Enabled) return false;
                var parent = Command.parentEntity;
                return parent != null && parent.IsInitialized && !parent.WillBeUnspawned;
            }
        }

        internal IReadOnlyList<WeaponAttachmentSlot> GetAttachmentSlots() =>
            attachmentSlots != null && CanRun ? attachmentSlots() : Array.Empty<WeaponAttachmentSlot>();

        internal static bool SupportsSource(ICommand predecessor)
        {
            if (predecessor == null) return false;
            var t = predecessor.GetType();
            if (t == typeof(CommandSwitch) || FunctionalEventGate.IsSource(predecessor))
                return true;
            if (PhysicalWiringService.IsAvailable && (t == typeof(CommandButton) || t == typeof(CommandManualController) || predecessor is IFunctionalCommand))
                return true;
            // Allow any stock or modded logic source (AND/OR/NOT/XOR Gates, Timers, Delays, Sequencers, Sensors, Relays, EvoCore, etc.).
            return predecessor is Command cmd && cmd.CanBeLinkSource;
        }

        private static bool IsDedicatedHookSource(ICommand cmd)
        {
            var t = cmd.GetType();
            return t == typeof(CommandSwitch)
                || FunctionalEventGate.IsSource(cmd)
                || t == typeof(CommandButton)
                || t == typeof(CommandManualController);
        }

        internal void Initialize(bool onLoad, object[] args)
        {
            if (args?.Length != 1 || args[0] is not FunctionalBinding binding ||
                binding.Id != Command.brickCoord.brickData.brickId) return;
            Binding = binding;
            fromLoad = onLoad;
            gateWaitingForLow = onLoad;
            activeSustainedSources.Clear();
            if (binding.NativeStorageType is { } st && st != ItemStorageType.none)
            {
                try
                {
                    var coord = Command.brickCoord;
                    if (coord.entity != null && coord.entity.Parent != null)
                    {
                        storageType = st;
                        storageId = StorageResources.RegisterStorageData(new StorageContainerData
                        {
                            maximumVolume = binding.NativeStorageCapacity,
                            transferMode = TransferMode.store,
                            type = st,
                            brickInstanceId = coord.brickData.instanceId,
                            childrenEntityId = coord.entity.ChildrenID,
                            parentEntityId = coord.entity.Parent.IndexID
                        }, onLoad);
                    }
                }
                catch
                {
                    storageId = 0;
                    storageType = ItemStorageType.none;
                }
            }
        }

        internal void Start()
        {
            var definition = Binding;
            if (lifetime != null || definition == null || !CanRun) return;
            if (storageId > 0 && !storageRegisteredWithConnections && storageType != ItemStorageType.none)
            {
                storageRegisteredWithConnections = true;
                try { StorageConnectionLogic.OnBrickAdded(storageId, Command.brickCoord, storageType, fromLoad); }
                catch { }
            }
            var placement = new FunctionalBlockContext(this, definition);
            context = placement;
            var created = new FunctionalBlockLifetime<FunctionalBlockContext>(placement, definition.Factory, exception =>
            {
                LogicOutputProvider.Reset(Command);
                placement.Invalidate();
                Plugin.ReportFunctionalFailure(definition.Key, exception);
            });
            lifetime = created;
            Live.Add(this);
            created.Start(fromLoad);
        }

        internal bool PopulateInspection(BlockInspectionReport report)
        {
            if (lifetime?.Behavior is not IBlockInspectionProvider provider) return false;
            provider.PopulateInspection(report);
            return report.HasContent;
        }

        internal bool TryReadDeviceFields(IDictionary<string, string> destination)
        {
            if (lifetime?.Behavior is not IBlockDeviceFieldProvider provider) return false;
            provider.ReadDeviceFields(destination);
            return true;
        }

        internal bool TryWriteDeviceField(string fieldName, string value)
        {
            if (lifetime?.Behavior is not IBlockDeviceFieldProvider provider) return false;
            return provider.TryWriteDeviceField(fieldName, value);
        }

        internal void PredecessorAdded(ICommand predecessor, bool onLoad, bool onInit)
        {
            if (onLoad || onInit) return;
            if (FunctionalEventGate.IsSource(predecessor)) gateWaitingForLow = false;
            if (predecessor is CommandSwitch source && source.GetType() == typeof(CommandSwitch))
                SetInputFrom(source, source.State == 1f);
            else if (predecessor is Command genericCmd && !IsDedicatedHookSource(genericCmd))
                SyncGenericLogicInputs(genericCmd.State);
        }

        internal void SyncGenericLogicInputs(float activateState)
        {
            if (lifetime == null || !CanRun) return;
            bool anyGeneric = false;
            int genericCount = 0;
            Command? singleGeneric = null;
            foreach (var link in Command.predecessors.Items)
            {
                if (link.Command is Command cmd && !cmd.IsRemoved && !IsDedicatedHookSource(cmd))
                {
                    anyGeneric = true;
                    genericCount++;
                    singleGeneric = cmd;
                    if (cmd.State > 0.5f) activeSustainedSources.Add(cmd);
                    else activeSustainedSources.Remove(cmd);
                }
            }
            if (!anyGeneric) return;
            if (genericCount == 1 && singleGeneric != null)
            {
                if (activateState > 0.5f || singleGeneric.State > 0.5f) activeSustainedSources.Add(singleGeneric);
                else activeSustainedSources.Remove(singleGeneric);
            }
            activeSustainedSources.RemoveWhere(s => s == null || s.IsRemoved || !HasPredecessor(s));
            lifetime.SetSustainedInput(activeSustainedSources.Count > 0);
        }

        internal void PredecessorRemoved()
        {
            if (Binding?.AllowMultipleInputs != true)
            {
                activeSustainedSources.Clear();
                lifetime?.SetSustainedInput(false);
                return;
            }
            activeSustainedSources.RemoveWhere(s => s == null || s.IsRemoved || !HasPredecessor(s));
            lifetime?.SetSustainedInput(activeSustainedSources.Count > 0);
        }

        private bool HasPredecessor(Command source)
        {
            foreach (var link in Command.predecessors.Items)
                if (ReferenceEquals(link.Command, source)) return true;
            return false;
        }

        internal void SetInputFrom(Command source, bool enabled, bool verifiedGateLevel = false)
        {
            if (lifetime == null) return;
            if (!CanRun)
            {
                Stop();
                return;
            }
            bool multi = Binding?.AllowMultipleInputs == true;
            var links = Command.predecessors;
            if (!multi)
            {
                if (links.Count != 1 || !ReferenceEquals(links.Command, source) || source.parentEntity != Command.parentEntity) return;
                if (verifiedGateLevel && !source.IsRemoved && gateWaitingForLow)
                {
                    if (enabled) return;
                    gateWaitingForLow = false;
                }
                lifetime.SetSustainedInput(enabled && !source.IsRemoved);
                return;
            }

            if (source.parentEntity != Command.parentEntity || !HasPredecessor(source)) return;
            if (verifiedGateLevel && !source.IsRemoved && gateWaitingForLow)
            {
                if (enabled) return;
                gateWaitingForLow = false;
            }
            if (enabled && !source.IsRemoved) activeSustainedSources.Add(source);
            else activeSustainedSources.Remove(source);
            activeSustainedSources.RemoveWhere(s => s == null || s.IsRemoved || !HasPredecessor(s));
            lifetime.SetSustainedInput(activeSustainedSources.Count > 0);
        }

        internal void EmitPulseFrom(Command source)
        {
            if (lifetime == null || !CanRun) return;
            if (source.parentEntity != Command.parentEntity || !HasPredecessor(source)) return;
            lifetime.EmitPulseInput();
        }

        internal void HealthUpdated(float damage, byte previous, byte current)
        {
            if (CanRun) lifetime?.HealthUpdated(damage, previous, current);
        }

        internal static void GameplayDestroyed(EntityBricks bricks, bool destroyed)
        {
            foreach (var state in new List<FunctionalCommandState>(Live))
                if (state.CanRun && state.Command.brickCoord.entity.Bricks == bricks)
                    state.lifetime?.GameplayDestroyed(destroyed);
        }

        internal void SetAnalogFrom(Command source, float normalizedValue)
        {
            if (lifetime == null || !CanRun) return;
            if (source.parentEntity != Command.parentEntity || !HasPredecessor(source)) return;
            lifetime.SetAnalogInput(normalizedValue);
        }

        internal void NotifyManualActivate(Vector3 localHit)
        {
            if (lifetime == null || !CanRun) return;
            lifetime.NotifyManualActivate(localHit.x, localHit.y, localHit.z);
        }

        internal void Stop(BrickUnspawnMode unspawnMode = BrickUnspawnMode.global)
        {
            LogicOutputProvider.Reset(Command);
            activeSustainedSources.Clear();
            if (storageId > 0)
            {
                int sid = storageId;
                storageId = 0;
                storageType = ItemStorageType.none;
                storageRegisteredWithConnections = false;
                try { StorageConnectionLogic.OnBrickRemoved(sid, Command.brickCoord, unspawnMode); }
                catch { }
            }
            var existing = lifetime;
            lifetime = null;
            Binding = null;
            context?.Invalidate();
            context = null;
            Live.Remove(this);
            existing?.Stop();
        }

        internal static void StopAll()
        {
            foreach (var command in new List<FunctionalCommandState>(Live)) command.Stop();
        }
    }
}
