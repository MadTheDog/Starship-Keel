using System;
using System.Collections.Generic;
using System.Linq;
using Manager;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>
    /// Reusable custom render mesh and optional <see cref="VoxelVisualMaterial"/> palette for functional and ordinary blocks.
    /// Falls back safely to the stock template's baked materials if custom atlases are unavailable.
    /// </summary>
    public sealed class BlockVisualDefinition
    {
        public BlockVisualDefinition(Mesh mesh, IEnumerable<int> triangleMaterialSlots, Bounds? renderEnvelope = null)
        {
            Mesh = mesh != null ? mesh : throw new ArgumentNullException(nameof(mesh));
            if (triangleMaterialSlots == null) throw new ArgumentNullException(nameof(triangleMaterialSlots));
            TriangleMaterialSlots = Array.AsReadOnly(triangleMaterialSlots.Take(AttachmentVisualResources.MaxBlockTriangles + 1).ToArray());
            RenderEnvelope = ValidateOptionalBounds(renderEnvelope, nameof(renderEnvelope));
        }

        public BlockVisualDefinition(Mesh mesh, IEnumerable<int> triangleMaterialSlots,
            IEnumerable<VoxelVisualMaterial> materials, Bounds? renderEnvelope = null)
            : this(mesh, triangleMaterialSlots, renderEnvelope)
        {
            if (materials == null) throw new ArgumentNullException(nameof(materials));
            Materials = Array.AsReadOnly(materials.Take(AttachmentMaterialResources.MaxPaletteSize + 1).ToArray());
        }

        private BlockVisualDefinition(BlockVisualDefinition source, Color32? defaultPaint, Color32? previewPaint)
        {
            Mesh = source.Mesh;
            TriangleMaterialSlots = source.TriangleMaterialSlots;
            Materials = source.Materials;
            RenderEnvelope = source.RenderEnvelope;
            DefaultPaint = defaultPaint;
            PreviewPaint = previewPaint;
        }

        public BlockVisualDefinition WithPaint(Color32? defaultPaint = null, Color32? previewPaint = null)
            => new BlockVisualDefinition(this, defaultPaint, previewPaint);

        public Mesh Mesh { get; }
        public IReadOnlyList<int> TriangleMaterialSlots { get; }
        public IReadOnlyList<VoxelVisualMaterial>? Materials { get; }
        public Bounds? RenderEnvelope { get; }
        public Color32? DefaultPaint { get; }
        public Color32? PreviewPaint { get; }

        internal WeaponAttachmentVisual ToAttachmentVisual() => new WeaponAttachmentVisual(this);

        internal static Bounds? ValidateOptionalBounds(Bounds? bounds, string paramName)
        {
            if (!bounds.HasValue) return null;
            ValidateBounds(bounds.Value, paramName);
            return bounds.Value;
        }

        internal static void ValidateBounds(Bounds bounds, string paramName)
        {
            CompoundColliderValidation.ValidateBounds(
                bounds.center.x, bounds.center.y, bounds.center.z,
                bounds.size.x, bounds.size.y, bounds.size.z, paramName);
        }

        internal static bool IsFinite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    }

    internal static class CompoundColliderValidation
    {
        internal const int MaxSubShapes = 16;
        internal const float MaxExtent = 64f;

        internal static void ValidateCount(int count, string paramName)
        {
            if (count < 1 || count > MaxSubShapes)
                throw new ArgumentOutOfRangeException(paramName, $"Compound colliders require between 1 and {MaxSubShapes} sub-shapes.");
        }

        internal static void ValidateBounds(float cx, float cy, float cz, float sx, float sy, float sz, string paramName)
        {
            if (!float.IsFinite(cx) || !float.IsFinite(cy) || !float.IsFinite(cz)
                || !float.IsFinite(sx) || !float.IsFinite(sy) || !float.IsFinite(sz)
                || sx <= 0f || sy <= 0f || sz <= 0f
                || sx > MaxExtent || sy > MaxExtent || sz > MaxExtent)
                throw new ArgumentOutOfRangeException(paramName, "Bounds must have finite center and positive bounded extents.");
        }
    }

    /// <summary>One validated native primitive sub-collider belonging to a <see cref="CompoundColliderDefinition"/>.</summary>
    public sealed class CompoundColliderSubShape
    {
        public CompoundColliderSubShape(ColliderShapeCommon.Shape shape, Bounds bounds, bool collisionsOff = false)
        {
            if (!Enum.IsDefined(typeof(ColliderShapeCommon.Shape), shape) || (int)shape < 0)
                throw new ArgumentOutOfRangeException(nameof(shape), "Sub-shape must use a defined stock collider primitive.");
            BlockVisualDefinition.ValidateBounds(bounds, nameof(bounds));
            Shape = shape;
            Bounds = bounds;
            CollisionsOff = collisionsOff;
        }

        public ColliderShapeCommon.Shape Shape { get; }
        public Bounds Bounds { get; }
        public bool CollisionsOff { get; }

        internal SubShape ToNative() => new SubShape
        {
            shape = Shape,
            bounds = Bounds,
            isDynDataActive = false,
            collisionsOff = CollisionsOff,
            minScaleFactor = Vector3.zero,
            maxScaleFactor = Vector3.one
        };
    }

    /// <summary>Validated compound <see cref="SubShape"/> collider layout for a managed block.</summary>
    public sealed class CompoundColliderDefinition
    {
        public const int MaxSubShapes = 16;
        public const float MaxExtent = 64f;

        public CompoundColliderDefinition(IEnumerable<CompoundColliderSubShape> subShapes,
            Bounds? boundsOverride = null, Bounds? boundsCulling = null)
        {
            if (subShapes == null) throw new ArgumentNullException(nameof(subShapes));
            var list = subShapes.Take(MaxSubShapes + 1).ToArray();
            CompoundColliderValidation.ValidateCount(list.Length, nameof(subShapes));
            if (list.Any(item => item == null))
                throw new ArgumentException("Compound collider sub-shapes cannot contain null entries.", nameof(subShapes));
            SubShapes = Array.AsReadOnly(list);
            BoundsOverride = BlockVisualDefinition.ValidateOptionalBounds(boundsOverride, nameof(boundsOverride));
            BoundsCulling = BlockVisualDefinition.ValidateOptionalBounds(boundsCulling, nameof(boundsCulling));
            var envelope = list[0].Bounds;
            for (int index = 1; index < list.Length; index++) envelope.Encapsulate(list[index].Bounds);
            ColliderBounds = BoundsOverride ?? envelope;
            BlockVisualDefinition.ValidateBounds(ColliderBounds, nameof(boundsOverride));
            if (list.Length == 1 && !ColliderBounds.Equals(list[0].Bounds))
                throw new ArgumentException("A single primitive uses its own bounds as the native root bounds.", nameof(boundsOverride));
            if (list.Any(part => !ColliderBounds.Contains(part.Bounds.min) || !ColliderBounds.Contains(part.Bounds.max)))
                throw new ArgumentException("The collider bounds must enclose all declared primitives.", nameof(boundsOverride));
        }

        public IReadOnlyList<CompoundColliderSubShape> SubShapes { get; }
        public Bounds? BoundsOverride { get; }
        public Bounds? BoundsCulling { get; }

        internal Bounds ColliderBounds { get; }
        internal ColliderShapeCommon.Shape RootShape(ColliderShapeCommon.Shape templateShape) =>
            SubShapes.Count == 1 ? SubShapes[0].Shape : templateShape;

        internal bool MatchesPrimitives(SubShape[]? parts)
        {
            if (parts == null || parts.Length != SubShapes.Count) return false;
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                var expected = SubShapes[i];
                if (part.shape != expected.Shape || !part.bounds.Equals(expected.Bounds)
                    || part.isDynDataActive || part.collisionsOff != expected.CollisionsOff) return false;
            }
            return true;
        }

        internal void VerifyNative(Brick brick, int primaryCapacity)
        {
            var parts = brick.VoxelCollider.subShapes;
            if (!MatchesPrimitives(parts) || !brick.VoxelCollider.bounds.Equals(ColliderBounds))
                throw new InvalidOperationException("Managed collider root bounds or primitive count changed: " + brick.brickID);
            int row = brick.brickID;
            for (int index = 0; index < parts.Length; index++)
            {
                var expected = SubShapes[index];
                var published = BrickCollider.Datas[row];
                if (published.shape != expected.Shape || !published.bounds.Equals(expected.Bounds)
                    || published.skipCollision != (expected.CollisionsOff || brick.IsCollisionOff)
                    || published.isDynDataActive || published.applyTranform != (parts.Length > 1))
                    throw new InvalidOperationException($"Managed brick {brick.brickID} has a mismatched native collider row at {row}.");
                int next = published.nextShapeId;
                if (index == parts.Length - 1 ? next != -1 : next < primaryCapacity || next <= row || next >= BrickCollider.Datas.Length)
                    throw new InvalidOperationException("Invalid managed collider row chain: " + brick.brickID);
                row = next;
            }
        }

        internal SubShape[] ToNativeSubShapes() => SubShapes.Select(shape => shape.ToNative()).ToArray();
    }

    /// <summary>Optional single-axis or biaxial resize bounds for a managed block.</summary>
    public sealed class BlockResizeOptions
    {
        public const int MaxAxisScale = 64;

        public BlockResizeOptions(bool canResize, bool vertical = false, int maxScaleX = 0, int maxScaleY = 0, int maxScaleZ = 0, float? unit = null)
        {
            if (maxScaleX < 0 || maxScaleX > MaxAxisScale || maxScaleY < 0 || maxScaleY > MaxAxisScale || maxScaleZ < 0 || maxScaleZ > MaxAxisScale)
                throw new ArgumentOutOfRangeException(nameof(maxScaleX), $"Resize axis bounds must be within 0..{MaxAxisScale}.");
            if (unit.HasValue && (!float.IsFinite(unit.Value) || unit.Value <= 0f || unit.Value > 16f))
                throw new ArgumentOutOfRangeException(nameof(unit), "Resize unit must be finite and within (0, 16].");
            CanResize = canResize;
            Vertical = vertical;
            MaxScaleX = maxScaleX;
            MaxScaleY = maxScaleY;
            MaxScaleZ = maxScaleZ;
            Unit = unit;
        }

        public bool CanResize { get; }
        public bool Vertical { get; }
        public int MaxScaleX { get; }
        public int MaxScaleY { get; }
        public int MaxScaleZ { get; }
        public float? Unit { get; }
    }

    internal static class BlockResizeExtensions
    {
        internal static ResizeMode ApplyTo(this BlockResizeOptions options, ResizeMode baseMode)
        {
            return new ResizeMode(options.Unit ?? baseMode.unit)
            {
                canResize = options.CanResize,
                vertical = options.Vertical,
                maxScale = new Vector3i(options.MaxScaleX, options.MaxScaleY, options.MaxScaleZ),
                thresholdHigh = baseMode.thresholdHigh,
                thresholdLow = baseMode.thresholdLow,
                overSize = baseMode.overSize,
                linkMode = baseMode.linkMode
            };
        }
    }

    /// <summary>Optional grid-size and resize bounds overrides for a managed functional or ordinary block.</summary>
    public sealed class BlockGridOptions
    {
        public BlockGridOptions(int? gridLevel = null, int? minGridSize = null, int? maxGridSize = null,
            bool? isDynamicGridSize = null, BlockResizeOptions? resize = null)
        {
            if (minGridSize.HasValue && (minGridSize.Value < 0 || minGridSize.Value > 8))
                throw new ArgumentOutOfRangeException(nameof(minGridSize), "Grid sizes must be within 0..8.");
            if (maxGridSize.HasValue && (maxGridSize.Value < 0 || maxGridSize.Value > 8))
                throw new ArgumentOutOfRangeException(nameof(maxGridSize), "Grid sizes must be within 0..8.");
            if (minGridSize.HasValue && maxGridSize.HasValue && maxGridSize.Value < minGridSize.Value)
                throw new ArgumentOutOfRangeException(nameof(maxGridSize), "maxGridSize cannot be smaller than minGridSize.");
            if (gridLevel.HasValue && (gridLevel.Value < 0 || gridLevel.Value > 8))
                throw new ArgumentOutOfRangeException(nameof(gridLevel), "gridLevel must be within 0..8.");
            if (gridLevel.HasValue && minGridSize.HasValue && gridLevel.Value < minGridSize.Value)
                throw new ArgumentOutOfRangeException(nameof(gridLevel), "gridLevel cannot be smaller than minGridSize.");
            if (gridLevel.HasValue && maxGridSize.HasValue && gridLevel.Value > maxGridSize.Value)
                throw new ArgumentOutOfRangeException(nameof(gridLevel), "gridLevel cannot be greater than maxGridSize.");
            GridLevel = gridLevel;
            MinGridSize = minGridSize;
            MaxGridSize = maxGridSize;
            IsDynamicGridSize = isDynamicGridSize;
            Resize = resize;
        }

        public int? GridLevel { get; }
        public int? MinGridSize { get; }
        public int? MaxGridSize { get; }
        public bool? IsDynamicGridSize { get; }
        public BlockResizeOptions? Resize { get; }
    }

    /// <summary>One fixed host and a hidden, fixed-size visual at each selected resize step.</summary>
    public sealed class BlockRepeatVisualOptions
    {
        public BlockRepeatVisualOptions(string repeatLocalName, Func<BlockVisualDefinition?> selectRepeatVisual,
            int repeatStart = 1, int repeatEndOffset = 0)
        {
            if (string.IsNullOrWhiteSpace(repeatLocalName)) throw new ArgumentException("A permanent section key is required.", nameof(repeatLocalName));
            if (repeatStart is < 1 or > 15) throw new ArgumentOutOfRangeException(nameof(repeatStart));
            if (repeatEndOffset is < -14 or > 0) throw new ArgumentOutOfRangeException(nameof(repeatEndOffset));
            RepeatLocalName = repeatLocalName;
            SelectRepeatVisual = selectRepeatVisual ?? throw new ArgumentNullException(nameof(selectRepeatVisual));
            RepeatStart = repeatStart;
            RepeatEndOffset = repeatEndOffset;
        }

        public string RepeatLocalName { get; }
        public Func<BlockVisualDefinition?> SelectRepeatVisual { get; }
        public int RepeatStart { get; }
        public int RepeatEndOffset { get; }
    }

    /// <summary>Native placement-only directional gizmo arrows shown while placing a block.</summary>
    public sealed class BlockPlacementGizmoOptions
    {
        public BlockPlacementGizmoOptions(bool forward = false, bool up = false, bool right = false, bool left = false)
        {
            Forward = forward;
            Up = up;
            Right = right;
            Left = left;
        }

        public bool Forward { get; }
        public bool Up { get; }
        public bool Right { get; }
        public bool Left { get; }
    }

    /// <summary>Optional visual, compound collider, grid/resize, placement gizmo, physical wiring, and Codex category settings for managed blocks.</summary>
    public sealed class FunctionalBlockOptions
    {
        public string? CodexCategory { get; set; }
        public Func<BlockVisualDefinition?>? SelectVisual { get; set; }
        public CompoundColliderDefinition? Collider { get; set; }
        public BlockGridOptions? Grid { get; set; }
        public BlockRepeatVisualOptions? RepeatVisual { get; set; }
        public BlockPlacementGizmoOptions? PlacementGizmo { get; set; }
        /// <summary>When true, accepts multiple same-entity switches, event gates, buttons, and sliders simultaneously (OR-aggregated sustained level).</summary>
        public bool AllowMultipleInputs { get; set; }
        /// <summary>When true, allows direct manual activation ([E]/[F]) and invokes FunctionalBlockBehavior.OnManualActivate with local hit coordinates.</summary>
        public bool AllowManualActivation { get; set; }
        /// <summary>Optional native <see cref="ItemStorageType"/> that enables physical conveyor tube / pipe attachment on any flat surface of this block.</summary>
        public ItemStorageType? NativeStorageType { get; set; }
        /// <summary>Volume capacity registered for <see cref="NativeStorageType"/> when set (defaults to 4000).</summary>
        public float NativeStorageCapacity { get; set; } = 4000f;
    }
}
