using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UI.Codex;
using Unity.Collections;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>Configuration for registering a multi-port (1..6) custom-geometry or stock-template-material native <see cref="BrickPipe"/> connector.</summary>
    public sealed class CustomStorageConnectorOptions
    {
        public IReadOnlyList<StorageAttachmentPoint> Ports { get; }
        public Func<BlockVisualDefinition?>? SelectVisual { get; }
        public Func<Mesh?>? SelectTemplateMesh { get; set; }
        public bool PreserveTemplateResizeMode { get; set; }
        public Color32? DefaultPaint { get; set; }
        public Color32? PreviewPaint { get; set; }
        public bool DynamicGridSize { get; set; } = true;
        public bool AddToTemplateMultiShapes { get; set; }
        public string? Description { get; set; }
        public Bounds? ColliderBounds { get; set; }

        public CustomStorageConnectorOptions(
            IReadOnlyList<StorageAttachmentPoint> ports,
            Func<BlockVisualDefinition?> selectVisual)
        {
            if (selectVisual == null) throw new ArgumentNullException(nameof(selectVisual));
            Ports = ValidatePorts(ports);
            SelectVisual = selectVisual;
        }

        public CustomStorageConnectorOptions(IReadOnlyList<StorageAttachmentPoint> ports)
        {
            Ports = ValidatePorts(ports);
            SelectVisual = null;
        }

        private static IReadOnlyList<StorageAttachmentPoint> ValidatePorts(IReadOnlyList<StorageAttachmentPoint> ports)
        {
            if (ports == null) throw new ArgumentNullException(nameof(ports));
            if (ports.Count is < 1 or > 6)
                throw new ArgumentOutOfRangeException(nameof(ports), "Custom storage connectors require between 1 and 6 ports.");
            for (int i = 0; i < ports.Count; i++)
            {
                var p = ports[i];
                if (!BlockVisualDefinition.IsFinite(p.point) || !BlockVisualDefinition.IsFinite(p.normal)
                    || p.normal.sqrMagnitude < 0.5f)
                    throw new ArgumentException($"Port {i} requires a finite position and unit normal.", nameof(ports));
            }
            return Array.AsReadOnly(ports.ToArray());
        }
    }

    /// <summary>Registers independently identified fittings with stock pipe placement and native transport.</summary>
    public static class StorageConnectorRegistration
    {
        private static readonly Dictionary<int, Binding> Bindings = new Dictionary<int, Binding>();
        private static readonly Dictionary<Brick, int[]> SharedMultiShapes = new Dictionary<Brick, int[]>();
        private static bool enabled;

        /// <summary>Registers a multi-port (1..6) custom-geometry native <see cref="BrickPipe"/> connector.</summary>
        public static void RegisterCustomConnector(
            string ownerId,
            string localName,
            int revision,
            string displayName,
            Func<Brick?> selectTemplate,
            ItemStorageType transportType,
            CustomStorageConnectorOptions options)
        {
            if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("A display name is required.", nameof(displayName));
            if (selectTemplate == null) throw new ArgumentNullException(nameof(selectTemplate));
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (transportType != ItemStorageType.tube && transportType != ItemStorageType.fuelPipe)
                throw new ArgumentOutOfRangeException(nameof(transportType), "Only item tubes and fluid pipes are supported.");

            var colliderBounds = options.ColliderBounds ?? new Bounds(new Vector3(0f, 0.5f, 0f), Vector3.one);
            BlockVisualDefinition.ValidateBounds(colliderBounds, nameof(options));

            bool preserveResize = options.PreserveTemplateResizeMode
                && options.SelectVisual == null
                && options.SelectTemplateMesh == null;
            bool customCollider = !(preserveResize && options.ColliderBounds == null);

            BrickPipe? source = null;
            ResizeMode? templateResizeMode = null;
            object[]? recipe = null;
            PreparedAttachmentVisual? preparedVisual = null;
            string key = ownerId + ":" + localName;

            ContentRegistration.Catalog.Register(ownerId, localName, revision, id =>
            {
                var template = source ?? throw new InvalidOperationException("Custom storage connector was not prepared.");
                var effectiveResize = preserveResize ? templateResizeMode! : ResizeMode.None;
                var brick = new BrickPipe(id, displayName, template.nameMesh, effectiveResize, transportType, recipe!)
                {
                    colliderShape = customCollider ? Manager.ColliderShapeCommon.Shape.box : template.colliderShape,
                    boundsOverride = customCollider ? colliderBounds : template.boundsOverride,
                    boundsCulling = customCollider ? colliderBounds : template.boundsCulling,
                    CollisionWidth = template.CollisionWidth,
                    CollisionScaleFactor = template.CollisionScaleFactor,
                    isDynamicGridSize = options.DynamicGridSize,
                    forceLocalGrid = false,
                    gridLevel = template.gridLevel,
                    minGridSize = template.minGridSize,
                    maxGridSize = template.maxGridSize,
                    gridLockOffset = template.gridLockOffset,
                    IsFacingForward = template.IsFacingForward,
                    NoMirroring = false,
                    scaleUV = template.scaleUV,
                    massForUnitShape = template.massForUnitShape,
                    useMaterial = template.useMaterial,
                    canPaint = true,
                    hasGlowPaint = false,
                    defaultPaint = options.DefaultPaint ?? template.defaultPaint,
                    PreviewPaint = options.PreviewPaint ?? template.PreviewPaint,
                    functionType = transportType == ItemStorageType.tube
                        ? BrickFunctionType.itemTransport
                        : BrickFunctionType.fluidTransport,
                    systemProfile = template.systemProfile,
                    allowPipeOverlap = template.allowPipeOverlap
                };
                if (options.Ports.Count > 4)
                    AccessTools.Field(typeof(BrickPipe), "is6Way")?.SetValue(brick, true);
                if (!string.IsNullOrWhiteSpace(options.Description))
                    brick.Desc(options.Description);
                brick.Tab(CodexTab.PIPES);
                Bindings[id] = new Binding(
                    brick,
                    template,
                    transportType,
                    new List<StorageAttachmentPoint>(options.Ports),
                    isCustom: true,
                    visual: preparedVisual,
                    colliderBounds: customCollider ? colliderBounds : null,
                    addToTemplateMultiShapes: options.AddToTemplateMultiShapes,
                    preserveTemplateResizeMode: preserveResize,
                    customCollider: customCollider);
                return brick;
            }, () =>
            {
                if (!enabled) return "Native storage connectors are unavailable or disabled.";
                if (selectTemplate() is not BrickPipe template || template.GetType() != typeof(BrickPipe)
                    || (uint)template.brickID >= Brick.BRICK_INDEX.Length
                    || !ReferenceEquals(Brick.BRICK_INDEX[template.brickID], template))
                    return "The selector must return a registered stock pipe.";
                if (!StockTemplateResources.IsTemplateAvailable(template, out var reason)) return reason;
                (templateResizeMode, recipe) = StockTemplateResources.CopyRecipe(template);
                if (options.SelectVisual != null)
                {
                    preparedVisual = Plugin.PrepareBlockVisual(key, template, options.SelectVisual, colliderBounds);
                    if (preparedVisual == null)
                        return "Custom storage connector requires a valid custom visual definition.";
                }
                else if (options.SelectTemplateMesh != null)
                {
                    preparedVisual = Plugin.PrepareTemplateMeshVisual(key, template, options.SelectTemplateMesh,
                        colliderBounds, options.DefaultPaint, options.PreviewPaint);
                    if (preparedVisual == null)
                        return "Custom storage connector requires a valid template-compatible mesh.";
                }
                else
                {
                    preparedVisual = null;
                }
                source = template;
                return null;
            }, ContentKind.StorageConnector);
        }

        /// <summary>Call during the dependent plugin's Awake with a read-only stock pipe selector.</summary>
        public static void Register(string ownerId, string localName, int revision, string displayName,
            Func<Brick?> selectTemplate)
            => RegisterCore(ownerId, localName, revision, displayName, selectTemplate, null);

        /// <summary>Uses the stock fitting's geometry and ports with an explicit item tube or fluid pipe role.</summary>
        public static void Register(string ownerId, string localName, int revision, string displayName,
            Func<Brick?> selectTemplate, ItemStorageType transportType)
        {
            if (transportType != ItemStorageType.tube && transportType != ItemStorageType.fuelPipe)
                throw new ArgumentOutOfRangeException(nameof(transportType), "Only item tubes and fluid pipes are supported.");
            RegisterCore(ownerId, localName, revision, displayName, selectTemplate, transportType);
        }

        /// <summary>Declares an opt-in flush cargo fitting for the solo placement adapter.</summary>
        public static void RegisterFlushItemFitting(string ownerId, string localName, int revision, string displayName,
            Func<Brick?> selectTemplate)
            => RegisterCore(ownerId, localName, revision, displayName, selectTemplate, ItemStorageType.tube, flush: true);

        /// <summary>Declares a fitting with stock placement and selection, and without physical contact.</summary>
        public static void RegisterPassThrough(string ownerId, string localName, int revision, string displayName,
            Func<Brick?> selectTemplate, ItemStorageType transportType)
        {
            if (transportType != ItemStorageType.tube && transportType != ItemStorageType.fuelPipe)
                throw new ArgumentOutOfRangeException(nameof(transportType), "Only item tubes and fluid pipes are supported.");
            RegisterCore(ownerId, localName, revision, displayName, selectTemplate, transportType, passThrough: true);
        }

        /// <summary>Declares a solo flush item fitting with optional selectable pass-through geometry.</summary>
        public static void RegisterFlushItemFitting(string ownerId, string localName, int revision, string displayName,
            Func<Brick?> selectTemplate, bool passThrough)
            => RegisterCore(ownerId, localName, revision, displayName, selectTemplate, ItemStorageType.tube,
                flush: true, passThrough: passThrough);

        private static void RegisterCore(string ownerId, string localName, int revision, string displayName,
            Func<Brick?> selectTemplate, ItemStorageType? transportType, bool flush = false, bool passThrough = false)
        {
            if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("A display name is required.", nameof(displayName));
            if (selectTemplate == null) throw new ArgumentNullException(nameof(selectTemplate));

            BrickPipe? source = null;
            ItemStorageType sourceType = default;
            ItemStorageType type = default;
            List<StorageAttachmentPoint>? ports = null;
            ResizeMode? resizeMode = null;
            object[]? recipe = null;
            ContentRegistration.Catalog.Register(ownerId, localName, revision, id =>
            {
                var template = source ?? throw new InvalidOperationException("Storage connector was not prepared.");
                var brick = new BrickPipe(id, displayName, template.nameMesh, resizeMode!, type, recipe!)
                {
                    colliderShape = template.colliderShape,
                    boundsOverride = template.boundsOverride,
                    boundsCulling = template.boundsCulling,
                    CollisionWidth = template.CollisionWidth,
                    CollisionScaleFactor = template.CollisionScaleFactor,
                    isDynamicGridSize = template.isDynamicGridSize,
                    forceLocalGrid = template.forceLocalGrid,
                    gridLevel = template.gridLevel,
                    minGridSize = template.minGridSize,
                    maxGridSize = template.maxGridSize,
                    gridLockOffset = template.gridLockOffset,
                    IsFacingForward = template.IsFacingForward,
                    NoMirroring = flush || template.NoMirroring,
                    scaleUV = template.scaleUV,
                    massForUnitShape = template.massForUnitShape,
                    useMaterial = template.useMaterial,
                    canPaint = template.canPaint,
                    hasGlowPaint = template.hasGlowPaint,
                    defaultPaint = template.defaultPaint,
                    PreviewPaint = template.PreviewPaint,
                    functionType = type == sourceType ? template.functionType : type == ItemStorageType.tube
                        ? BrickFunctionType.itemTransport : BrickFunctionType.fluidTransport,
                    systemProfile = type == sourceType ? template.systemProfile : default,
                    allowPipeOverlap = template.allowPipeOverlap
                };
                brick.Tab(CodexTab.PIPES);
                if (passThrough) SelectablePassThrough.Configure(brick);
                Bindings[id] = new Binding(brick, template, type, ports!);
                if (flush) FlushStoragePlacement.Bind(brick);
                return brick;
            }, () =>
            {
                if (!enabled) return "Native storage connectors are unavailable or disabled.";
                if (passThrough && !SelectablePassThrough.Enabled) return "Selectable pass-through geometry is unavailable or disabled.";
                if (selectTemplate() is not BrickPipe template || template.GetType() != typeof(BrickPipe)
                    || (uint)template.brickID >= Brick.BRICK_INDEX.Length
                    || !ReferenceEquals(Brick.BRICK_INDEX[template.brickID], template)
                    || Bindings.ContainsKey(template.brickID))
                    return "The selector must return a registered stock pipe.";
                if (!StockTemplateResources.IsTemplateAvailable(template, out var reason)) return reason;
                sourceType = template.GetItemStorageType(null!, 0);
                if (sourceType != ItemStorageType.tube && sourceType != ItemStorageType.fuelPipe)
                    return "The stock pipe is outside the supported item and fluid transport types.";
                type = transportType ?? sourceType;
                if (flush && !FlushStoragePlacement.CanRegister(template, type))
                    return "The audited solo flush-placement adapter or its stock template is unavailable.";
                var nativePorts = StorageAttachmentPoint.GetPoints(template.brickID, sourceType);
                (resizeMode, recipe) = StockTemplateResources.CopyRecipe(template);
                if (nativePorts.Count != 2 || resizeMode.canResize || !flush && (template.isTankJoin || template.forceLocalGrid)
                    || !template.skipHullCollisions || template.VoxelMaterials.Any(material =>
                        material.dynDataVert != DynData_Vert.none || material.dynDataPixel != DynData_Pixel.none))
                    return "Only fixed-size passive two-port fittings with static materials are supported.";
                ports = new List<StorageAttachmentPoint>(nativePorts);
                source = template;
                return null;
            }, ContentKind.StorageConnector);
        }

        internal static void Install(Harmony harmony)
        {
            if (!ItemStorageType.tube.IsItemStorage() || ItemStorageType.fuelPipe.IsItemStorage()
                || !ItemStorageType.tube.IsTubeOrHose() || !ItemStorageType.fuelPipe.IsTubeOrHose()
                || StorageConnectionLogic.AreTypeCompatible(ItemStorageType.tube, ItemStorageType.fuelPipe))
                throw new InvalidOperationException("Native storage no longer separates item and fluid connectors.");
            harmony.Patch(AccessTools.Method(typeof(StorageAttachmentPoint), nameof(StorageAttachmentPoint.GetPoints),
                new[] { typeof(int), typeof(ItemStorageType) }),
                postfix: new HarmonyMethod(typeof(StorageConnectorRegistration), nameof(ResolvePorts)));
            var setColor = AccessTools.Method(typeof(StorageConnectionLogic), nameof(StorageConnectionLogic.SetColor),
                new[] { typeof(int), typeof(Color), typeof(int), typeof(NativeArray<Vector4>) });
            if (setColor != null)
                harmony.Patch(setColor, prefix: new HarmonyMethod(typeof(StorageConnectorRegistration), nameof(SkipZeroPixelData)));
            enabled = true;
        }

        internal static void Disable()
        {
            enabled = false;
            Bindings.Clear();
            SharedMultiShapes.Clear();
        }

        internal static bool MatchesCustomConnector(Brick brick, Brick template, ResizeMode mode)
            => TryGetBinding(brick.brickID, out var binding)
                && binding.IsCustom
                && ReferenceEquals(brick, binding.Brick)
                && ReferenceEquals(template, binding.Template)
                && (binding.PreserveTemplateResizeMode ? mode.Equals(template.VoxelMesh.ResizeMode) : !mode.canResize);

        internal static bool UsesCustomCollider(Brick brick)
            => TryGetBinding(brick.brickID, out var binding) && binding.IsCustom && binding.CustomCollider;

        internal static Bounds? ExpectedColliderBounds(Brick brick)
            => TryGetBinding(brick.brickID, out var binding) && binding.IsCustom && binding.CustomCollider ? binding.ColliderBounds : null;

        internal static bool IsSupported(Brick brick)
            => TryGetBinding(brick.brickID, out var binding) && ReferenceEquals(brick, binding.Brick)
                && (binding.IsCustom || StockTemplateResources.IsSupported(brick, binding.Template));

        internal static bool TryLoad(Brick brick)
        {
            if (!TryGetBinding(brick.brickID, out var binding) || !ReferenceEquals(brick, binding.Brick)) return false;
            if (binding.IsCustom && binding.Visual != null)
                AttachmentVisualResources.Load(brick, binding.Template, binding.Visual, StockRepeatUse.None, null, allowCustomCollider: binding.CustomCollider);
            else
                StockTemplateResources.Load(brick, binding.Template, allowCustomGeometry: binding.CustomCollider);
            if (binding.IsCustom && binding.AddToTemplateMultiShapes && binding.Template.multiShapes != null)
                AppendToTemplateMultiShapes(brick, binding.Template);
            return true;
        }

        private static void AppendToTemplateMultiShapes(Brick addedBrick, Brick template)
        {
            int[] current = SharedMultiShapes.TryGetValue(template, out var shared)
                ? shared
                : template.multiShapes;
            if (current == null || Array.IndexOf(current, addedBrick.brickID) >= 0)
            {
                addedBrick.multiShapes = current;
                return;
            }
            var oldRef = template.multiShapes;
            var updated = new int[current.Length + 1];
            Array.Copy(current, updated, current.Length);
            updated[current.Length] = addedBrick.brickID;
            SharedMultiShapes[template] = updated;

            for (int i = 0; i < Brick.BRICK_INDEX.Length; i++)
            {
                var other = Brick.BRICK_INDEX[i];
                if (other != null && (ReferenceEquals(other.multiShapes, oldRef) || ReferenceEquals(other.multiShapes, current)))
                    other.multiShapes = updated;
            }
            addedBrick.multiShapes = updated;
        }

        private static bool SkipZeroPixelData(int __0) => __0 != 0;

        private static void ResolvePorts(int __0, ItemStorageType __1, ref List<StorageAttachmentPoint> __result)
        {
            if (TryGetBinding(__0, out var binding) && binding.Type == __1) __result = binding.Ports;
        }

        private static bool TryGetBinding(int id, out Binding binding)
        {
            if (enabled && Bindings.TryGetValue(id, out var candidate)
                && (uint)id < Brick.BRICK_INDEX.Length && ReferenceEquals(Brick.BRICK_INDEX[id], candidate.Brick))
            {
                binding = candidate;
                return true;
            }
            binding = null!;
            return false;
        }

        private sealed class Binding
        {
            internal BrickPipe Brick { get; }
            internal BrickPipe Template { get; }
            internal ItemStorageType Type { get; }
            internal List<StorageAttachmentPoint> Ports { get; }
            internal bool IsCustom { get; }
            internal PreparedAttachmentVisual? Visual { get; }
            internal Bounds? ColliderBounds { get; }
            internal bool AddToTemplateMultiShapes { get; }
            internal bool PreserveTemplateResizeMode { get; }
            internal bool CustomCollider { get; }

            internal Binding(
                BrickPipe brick,
                BrickPipe template,
                ItemStorageType type,
                List<StorageAttachmentPoint> ports,
                bool isCustom = false,
                PreparedAttachmentVisual? visual = null,
                Bounds? colliderBounds = null,
                bool addToTemplateMultiShapes = false,
                bool preserveTemplateResizeMode = false,
                bool customCollider = false)
            {
                Brick = brick;
                Template = template;
                Type = type;
                Ports = ports;
                IsCustom = isCustom;
                Visual = visual;
                ColliderBounds = colliderBounds;
                AddToTemplateMultiShapes = addToTemplateMultiShapes;
                PreserveTemplateResizeMode = preserveTemplateResizeMode;
                CustomCollider = customCollider;
            }
        }
    }
}
