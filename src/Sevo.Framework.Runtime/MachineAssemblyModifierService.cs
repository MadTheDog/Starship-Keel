using System;
using System.Collections.Generic;
using System.Linq;
using Sevo.Framework.Sdk;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>
    /// Generalized block-assembly modifier service supporting independent work rate, power consumption,
    /// heat generation, and output yield multipliers on any participating stock or mod-owned machine.
    /// </summary>
    public static class MachineAssemblyModifierService
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<(VoxelEntityID Entity, int Instance), List<Attachment>> Attached =
            new Dictionary<(VoxelEntityID, int), List<Attachment>>();
        private static bool enabled;

        public static bool IsAvailable => enabled;

        /// <summary>
        /// Attaches bounded assembly modifiers to any live controller block backed by a <see cref="BlockAssemblyBinding"/>.
        /// Multiple independent upgrade assemblies compose multiplicatively and automatically fall back when incomplete or disposed.
        /// </summary>
        public static bool TryAttach(BlockAssemblyBinding assembly, MachineAssemblyModifiers modifiers, out IDisposable? handle)
        {
            handle = null;
            if (assembly == null) throw new ArgumentNullException(nameof(assembly));
            if (modifiers.WorkRateMultiplier == 0f) throw new ArgumentException("Use MachineAssemblyModifiers.Default for unmodified axes.", nameof(modifiers));
            if (!enabled || !assembly.TryGetController(out var controller) || !assembly.IsComplete())
                return false;

            var key = (controller.entityID, controller.brickData.instanceId);
            lock (Gate)
            {
                if (!Attached.TryGetValue(key, out var list))
                    Attached[key] = list = new List<Attachment>();
                var entry = new Attachment(key, assembly, modifiers);
                list.Add(entry);
                handle = entry;
                return true;
            }
        }

        /// <summary>Returns the live composed modifiers for a controller placement, or <see cref="MachineAssemblyModifiers.Default"/>.</summary>
        public static MachineAssemblyModifiers GetEffectiveModifiers(BrickCoord controller)
        {
            if (!enabled || !controller.IsValid) return MachineAssemblyModifiers.Default;
            var key = (controller.entityID, controller.brickData.instanceId);
            Attachment[] snapshot;
            lock (Gate)
            {
                if (!Attached.TryGetValue(key, out var list) || list.Count == 0)
                    return MachineAssemblyModifiers.Default;
                snapshot = list.ToArray();
            }

            var active = new List<MachineAssemblyModifiers>(snapshot.Length);
            foreach (var item in snapshot)
            {
                if (item.Assembly.IsComplete() && item.Assembly.MatchesController(controller))
                    active.Add(item.Modifiers);
            }
            return active.Count == 0 ? MachineAssemblyModifiers.Default : MachineAssemblyModifiers.Combine(active);
        }

        internal static void Install() => enabled = true;

        internal static void Disable()
        {
            enabled = false;
            ResetWorld();
        }

        internal static void ResetWorld()
        {
            lock (Gate) Attached.Clear();
        }

        private sealed class Attachment : IDisposable
        {
            private readonly (VoxelEntityID Entity, int Instance) key;

            internal Attachment((VoxelEntityID Entity, int Instance) key, BlockAssemblyBinding assembly, MachineAssemblyModifiers modifiers)
            {
                this.key = key;
                Assembly = assembly;
                Modifiers = modifiers;
            }

            internal BlockAssemblyBinding Assembly { get; }
            internal MachineAssemblyModifiers Modifiers { get; }

            public void Dispose()
            {
                lock (Gate)
                {
                    if (Attached.TryGetValue(key, out var list))
                    {
                        list.Remove(this);
                        if (list.Count == 0) Attached.Remove(key);
                    }
                }
            }
        }
    }
}
