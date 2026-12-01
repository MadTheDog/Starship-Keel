using System;
using System.Collections.Generic;
using Sevo.Framework.Sdk;
using UnityEngine;
using VoxelEngine;
using NVector3 = System.Numerics.Vector3;

namespace Sevo.Framework.Runtime
{
    public sealed class ArticulatedHitchBreakEvent
    {
        public ArticulatedHitchHandle Handle { get; }
        public string Reason { get; }
        public float StretchMeters { get; }

        public ArticulatedHitchBreakEvent(ArticulatedHitchHandle handle, string reason, float stretchMeters)
        {
            Handle = handle;
            Reason = reason;
            StretchMeters = stretchMeters;
        }
    }

    /// <summary>Live handle for a two-body articulated hitch constraint coupling two independent parent grids.</summary>
    public sealed class ArticulatedHitchHandle : IDisposable
    {
        private readonly ArticulatedHitchService.HitchEntry entry;

        internal ArticulatedHitchHandle(ArticulatedHitchService.HitchEntry entry) => this.entry = entry;

        public ParentEntity GridA => entry.GridA;
        public ParentEntity GridB => entry.GridB;
        public Vector3 LocalAnchorA => entry.LocalAnchorA;
        public Vector3 LocalAnchorB => entry.LocalAnchorB;
        public ArticulatedHitchConfig Config => entry.Config;
        public bool IsActive => entry.Active;
        public float LastSeparationMeters => entry.LastSeparationMeters;
        public float LastStretchMeters => entry.LastStretchMeters;
        public float LastForceMagnitude => entry.LastForceMagnitude;

        public void UpdateConfig(ArticulatedHitchConfig config)
        {
            entry.Config = config ?? throw new ArgumentNullException(nameof(config));
        }

        public void Dispose() => ArticulatedHitchService.Release(entry, notifyBreak: false, reason: null, stretch: 0f);
    }

    /// <summary>
    /// Opt-in two-body articulated hitch service coupling independent <see cref="ParentEntity"/> grids via
    /// equal-and-opposite spring/damper forces in <see cref="GridPhysicsStep"/> with zero rotational resistance
    /// around the hitch pivot point.
    /// </summary>
    public static class ArticulatedHitchService
    {
        public const int MaxActiveHitches = 64;

        private static readonly object Gate = new object();
        private static readonly List<HitchEntry> Active = new List<HitchEntry>();
        private static Action<string>? warn;
        private static bool enabled;

        public static bool IsAvailable => enabled;

        /// <summary>
        /// Creates a free-pivoting hitch constraint between <paramref name="gridA"/> at <paramref name="localAnchorA"/>
        /// and <paramref name="gridB"/> at <paramref name="localAnchorB"/>.
        /// </summary>
        public static bool TryCreateHitch(
            ParentEntity gridA, Vector3 localAnchorA,
            ParentEntity gridB, Vector3 localAnchorB,
            ArticulatedHitchConfig config,
            out ArticulatedHitchHandle? handle,
            Action<ArticulatedHitchBreakEvent>? onBroken = null)
        {
            handle = null;
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (!enabled || gridA == null || gridB == null || ReferenceEquals(gridA, gridB))
                return false;
            if (!IsValidAnchor(localAnchorA) || !IsValidAnchor(localAnchorB))
                return false;

            lock (Gate)
            {
                if (Active.Count >= MaxActiveHitches)
                    return false;
                var entry = new HitchEntry(gridA, localAnchorA, gridB, localAnchorB, config, onBroken);
                var created = new ArticulatedHitchHandle(entry);
                entry.Handle = created;
                Active.Add(entry);
                handle = created;
                return true;
            }
        }

        internal static void Enable(Action<string> logWarning)
        {
            warn = logWarning;
            enabled = true;
        }

        internal static void Disable()
        {
            enabled = false;
            lock (Gate)
            {
                foreach (var entry in Active) entry.Active = false;
                Active.Clear();
            }
            warn = null;
        }

        internal static void Release(HitchEntry entry, bool notifyBreak, string? reason, float stretch)
        {
            Action<ArticulatedHitchBreakEvent>? callback = null;
            lock (Gate)
            {
                if (!entry.Active) return;
                entry.Active = false;
                Active.Remove(entry);
                if (notifyBreak) callback = entry.OnBroken;
            }
            if (callback != null && entry.Handle != null)
            {
                try { callback(new ArticulatedHitchBreakEvent(entry.Handle, reason ?? "Hitch broken.", stretch)); }
                catch (Exception ex) { warn?.Invoke("Articulated hitch break callback failed: " + ex.Message); }
            }
        }

        internal static void StepAll(in GridPhysicsContext context)
        {
            if (!enabled) return;
            HitchEntry[] snapshot;
            lock (Gate)
            {
                if (Active.Count == 0) return;
                snapshot = Active.ToArray();
            }

            foreach (var entry in snapshot)
            {
                if (!entry.Active) continue;
                try
                {
                    if (!GridForceService.TryReadPointMotion(context, entry.GridA, entry.LocalAnchorA, out var posA, out var velA)
                        || !GridForceService.TryReadPointMotion(context, entry.GridB, entry.LocalAnchorB, out var posB, out var velB))
                    {
                        Release(entry, notifyBreak: true, reason: "Coupled grid became unavailable or non-dynamic.", stretch: entry.LastStretchMeters);
                        continue;
                    }

                    var a = posA.ToDouble3();
                    var b = posB.ToDouble3();
                    var solved = ArticulatedHitchSolver.Solve(
                        a.x, a.y, a.z, new NVector3(velA.x, velA.y, velA.z),
                        b.x, b.y, b.z, new NVector3(velB.x, velB.y, velB.z),
                        entry.Config);

                    entry.LastSeparationMeters = solved.SeparationMeters;
                    entry.LastStretchMeters = solved.StretchMeters;

                    if (solved.Broken)
                    {
                        entry.LastForceMagnitude = 0f;
                        Release(entry, notifyBreak: true, reason: "Hitch exceeded configured break distance.", stretch: solved.StretchMeters);
                        continue;
                    }

                    var fA = new Vector3(solved.ForceOnGridA.X, solved.ForceOnGridA.Y, solved.ForceOnGridA.Z);
                    var fB = new Vector3(solved.ForceOnGridB.X, solved.ForceOnGridB.Y, solved.ForceOnGridB.Z);
                    entry.LastForceMagnitude = fA.magnitude;
                    if (entry.LastForceMagnitude > 1e-6f)
                    {
                        GridForceService.TryApplyAtGridPoint(context, entry.GridA, entry.LocalAnchorA, fA);
                        GridForceService.TryApplyAtGridPoint(context, entry.GridB, entry.LocalAnchorB, fB);
                    }
                }
                catch (Exception ex)
                {
                    warn?.Invoke("Released articulated hitch after runtime error: " + ex.Message);
                    Release(entry, notifyBreak: true, reason: ex.Message, stretch: entry.LastStretchMeters);
                }
            }
        }

        private static bool IsValidAnchor(Vector3 point)
        {
            float sq = point.sqrMagnitude;
            return float.IsFinite(sq) && sq <= GridForceService.MaximumLocalPointDistance * GridForceService.MaximumLocalPointDistance;
        }

        internal sealed class HitchEntry
        {
            internal ParentEntity GridA { get; }
            internal Vector3 LocalAnchorA { get; }
            internal ParentEntity GridB { get; }
            internal Vector3 LocalAnchorB { get; }
            internal ArticulatedHitchConfig Config { get; set; }
            internal Action<ArticulatedHitchBreakEvent>? OnBroken { get; }
            internal ArticulatedHitchHandle? Handle { get; set; }
            internal bool Active { get; set; } = true;
            internal float LastSeparationMeters { get; set; }
            internal float LastStretchMeters { get; set; }
            internal float LastForceMagnitude { get; set; }

            internal HitchEntry(ParentEntity gridA, Vector3 localAnchorA, ParentEntity gridB, Vector3 localAnchorB,
                ArticulatedHitchConfig config, Action<ArticulatedHitchBreakEvent>? onBroken)
            {
                GridA = gridA;
                LocalAnchorA = localAnchorA;
                GridB = gridB;
                LocalAnchorB = localAnchorB;
                Config = config;
                OnBroken = onBroken;
            }
        }
    }
}
