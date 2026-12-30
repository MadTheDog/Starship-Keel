using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Sevo.Framework.Sdk;
using UI;
using UnityEngine.Rendering;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    /// <summary>
    /// Reusable Link Tool inspection service backed by native UI_BrickGizmoDisplay.
    /// Allows both Keel functional blocks (via IBlockInspectionProvider on Command.GetGizmo)
    /// and arbitrary native/command blocks (via RegisterInspector) to display live telemetry.
    /// </summary>
    public static class BlockInspectionService
    {
        public sealed class KeelGizmoSummaryDto
        {
            [CommandInfoProperty("", "", false, false)]
            public string Summary { get; set; } = "";
        }

        private sealed class RegisteredInspector
        {
            internal string OwnerId { get; }
            internal Action<BrickCoord, ICommand, BlockInspectionReport> Callback { get; }
            internal RegisteredInspector(string ownerId, Action<BrickCoord, ICommand, BlockInspectionReport> callback)
            {
                OwnerId = ownerId;
                Callback = callback;
            }
        }

        private sealed class InspectorLease : IDisposable
        {
            private readonly RegisteredInspector entry;
            private bool disposed;
            internal InspectorLease(RegisteredInspector entry) => this.entry = entry;
            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                lock (Gate) Inspectors.Remove(entry);
            }
        }

        private sealed class CommandGizmoAdapter : IBrickGizmoDisplayable
        {
            internal ICommand Command { get; }
            internal BrickCoord Coord { get; }

            internal CommandGizmoAdapter(ICommand command, BrickCoord coord)
            {
                Command = command;
                Coord = coord;
            }

            public Brick GetBrick() => Coord.IsValid ? Coord.brickData.Brick : null!;
            public object? GetGizmo(CommandBuffer commandBuffer) => null;
            public void OnNewGizmoDisplayed() { }
        }

        private static readonly object Gate = new object();
        private static readonly List<RegisteredInspector> Inspectors = new List<RegisteredInspector>();
        private static readonly BlockInspectionReport ScratchReport = new BlockInspectionReport();
        private static readonly HashSet<string> LoggedErrors = new HashSet<string>(StringComparer.Ordinal);

        private static FieldInfo? gizmoDisplayableField;
        private static FieldInfo? gizmoSbField;
        private static Action<IBrickGizmoDisplayable?>? setGizmoDisplayable;
        private static bool enabled;
        private static Action<string>? warnLog;

        public static bool IsAvailable => enabled;

        public static IDisposable RegisterInspector(string ownerId, Action<BrickCoord, ICommand, BlockInspectionReport> inspector)
        {
            if (string.IsNullOrWhiteSpace(ownerId)) throw new ArgumentException("Owner ID is required.", nameof(ownerId));
            if (inspector == null) throw new ArgumentNullException(nameof(inspector));
            var entry = new RegisteredInspector(ownerId, inspector);
            lock (Gate) Inspectors.Add(entry);
            return new InspectorLease(entry);
        }

        /// <summary>Reads key/value device fields from a live Keel functional block placement.</summary>
        public static bool TryReadDeviceFields(ICommand? command, IDictionary<string, string> destination)
        {
            if (command is not IFunctionalCommand fc || destination == null) return false;
            return fc.FunctionalState.TryReadDeviceFields(destination);
        }

        /// <summary>Writes a device field on a live Keel functional block placement.</summary>
        public static bool TryWriteDeviceField(ICommand? command, string fieldName, string value)
        {
            if (command is not IFunctionalCommand fc || string.IsNullOrEmpty(fieldName)) return false;
            return fc.FunctionalState.TryWriteDeviceField(fieldName, value);
        }

        /// <summary>Returns all live commands targeted by <paramref name="source"/> via Link Tool.</summary>
        public static IReadOnlyList<ICommand> GetLinkedTargets(ICommand? source)
        {
            if (source is not Command cmd || cmd.IsRemoved || cmd.targets.Count == 0)
                return Array.Empty<ICommand>();
            var list = new List<ICommand>(cmd.targets.Count);
            foreach (var link in cmd.targets.Items)
            {
                if (link.Command is Command target && !target.IsRemoved)
                    list.Add(target);
            }
            return list;
        }

        /// <summary>Returns all live commands whose outgoing Link Tool targets include <paramref name="target"/>.</summary>
        public static IReadOnlyList<ICommand> GetLinkedSources(ICommand? target)
        {
            if (target == null) return Array.Empty<ICommand>();
            var datas = CommandManager.commands.Datas;
            if (datas == null || datas.Count == 0) return Array.Empty<ICommand>();
            var list = new List<ICommand>(4);
            for (int i = 0; i < datas.Count; i++)
            {
                if (datas[i] is not Command cmd || cmd.IsRemoved || cmd.targets.Count == 0) continue;
                foreach (var link in cmd.targets.Items)
                {
                    if (ReferenceEquals(link.Command, target))
                    {
                        list.Add(cmd);
                        break;
                    }
                }
            }
            return list;
        }

        /// <summary>
        /// Cleans missing custom-brick sprite tags (&lt;sprite=-1&gt;) and ensures a newline before Status: lines.
        /// </summary>
        public static void SanitizeGizmoText(StringBuilder sb)
        {
            if (sb == null || sb.Length == 0) return;
            string s = sb.ToString();
            bool changed = false;
            if (s.IndexOf("<sprite=-1>", StringComparison.Ordinal) >= 0)
            {
                s = s.Replace(" <sprite=-1>", "").Replace("<sprite=-1>", "");
                changed = true;
            }
            int statusIdx = s.IndexOf("Status:", StringComparison.Ordinal);
            if (statusIdx > 0 && s[statusIdx - 1] != '\n' && s[statusIdx - 1] != '>')
            {
                s = s.Substring(0, statusIdx) + "\n" + s.Substring(statusIdx);
                changed = true;
            }
            else if (statusIdx > 0 && s[statusIdx - 1] == '>')
            {
                // Ensure newline precedes <size=80%>Status: if glued to the brick header line.
                int openTag = s.LastIndexOf("<size=", statusIdx, StringComparison.Ordinal);
                if (openTag > 0 && s[openTag - 1] != '\n')
                {
                    s = s.Substring(0, openTag) + "\n" + s.Substring(openTag);
                    changed = true;
                }
            }
            if (changed)
            {
                sb.Clear();
                sb.Append(s.TrimEnd(' '));
            }
        }

        internal static void Install(Harmony harmony, Action<string> warn)
        {
            warnLog = warn;
            var displayType = typeof(UI_BrickGizmoDisplay);
            gizmoDisplayableField = displayType.GetField("BrickGizmoDisplayable", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Missing UI_BrickGizmoDisplay.BrickGizmoDisplayable.");
            gizmoSbField = displayType.GetField("sb", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Missing UI_BrickGizmoDisplay.sb.");
            var setMethod = displayType.GetMethod("SetNewGizmoDisplayable", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(IBrickGizmoDisplayable) }, null)
                ?? throw new InvalidOperationException("Missing UI_BrickGizmoDisplay.SetNewGizmoDisplayable.");
            setGizmoDisplayable = (Action<IBrickGizmoDisplayable?>)setMethod.CreateDelegate(typeof(Action<IBrickGizmoDisplayable?>));

            var setText = displayType.GetMethod("SetText", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null)
                ?? throw new InvalidOperationException("Missing UI_BrickGizmoDisplay.SetText().");
            harmony.Patch(setText, prefix: new HarmonyMethod(typeof(BlockInspectionService), nameof(BeforeSetText)));

            var onIsSelected = typeof(ActionLink).GetMethod("OnIsSelected", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null)
                ?? throw new InvalidOperationException("Missing ActionLink.OnIsSelected().");
            harmony.Patch(onIsSelected, postfix: new HarmonyMethod(typeof(BlockInspectionService), nameof(AfterLinkOnIsSelected)));

            enabled = true;
        }

        internal static void Disable()
        {
            enabled = false;
            lock (Gate) Inspectors.Clear();
            LoggedErrors.Clear();
        }

        private static void BeforeSetText(UI_BrickGizmoDisplay __instance)
        {
            if (!enabled || gizmoDisplayableField == null || gizmoSbField == null) return;
            try
            {
                var preSb = gizmoSbField.GetValue(__instance) as StringBuilder;
                if (preSb != null) SanitizeGizmoText(preSb);
            }
            catch { }

            RegisteredInspector[] snapshot;
            lock (Gate)
            {
                if (Inspectors.Count == 0) return;
                snapshot = Inspectors.ToArray();
            }

            try
            {
                var current = gizmoDisplayableField.GetValue(null) as IBrickGizmoDisplayable;
                if (current == null) return;

                ICommand? cmd = null;
                BrickCoord coord = default;
                if (current is CommandGizmoAdapter adapter)
                {
                    cmd = adapter.Command;
                    coord = adapter.Coord;
                }
                else if (current is ICommand c)
                {
                    cmd = c;
                    if (c is Command cc) coord = cc.brickCoord;
                    else if (c is ICommandData cd) coord = cd.brickCoord;
                }
                if (cmd == null || !coord.IsValid) return;

                ScratchReport.Clear();
                for (int i = 0; i < snapshot.Length; i++)
                {
                    try { snapshot[i].Callback(coord, cmd, ScratchReport); }
                    catch (Exception ex)
                    {
                        if (LoggedErrors.Add(snapshot[i].OwnerId))
                            warnLog?.Invoke($"BlockInspectionService inspector '{snapshot[i].OwnerId}' failed: {ex.GetBaseException().Message}");
                    }
                }

                if (!ScratchReport.HasContent) return;
                var sb = gizmoSbField.GetValue(__instance) as StringBuilder;
                if (sb == null) return;
                SanitizeGizmoText(sb);
                if (sb.Length > 0 && sb[sb.Length - 1] != '\n')
                    sb.Append('\n');
                sb.Append("<size=80%>");
                sb.Append(ScratchReport.BuildText());
                sb.Append("</size>");
                SanitizeGizmoText(sb);
            }
            catch
            {
                // Keep Link Tool rendering non-fatal.
            }
        }

        private static void AfterLinkOnIsSelected()
        {
            if (!enabled || gizmoDisplayableField == null || setGizmoDisplayable == null) return;
            lock (Gate) { if (Inspectors.Count == 0) return; }

            try
            {
                var selected = ActionLink.CommandSelected.Value;
                if (selected == null || selected is IBrickGizmoDisplayable) return;

                BrickCoord coord = default;
                if (selected is ICommandData cd) coord = cd.brickCoord;
                else if (selected is Command cc) coord = cc.brickCoord;
                if (!coord.IsValid) return;

                if (gizmoDisplayableField.GetValue(null) is CommandGizmoAdapter existing && ReferenceEquals(existing.Command, selected))
                    return;

                // Ensure we only swap in an adapter if an inspector actually produces output for this command.
                RegisteredInspector[] snapshot;
                lock (Gate) snapshot = Inspectors.ToArray();
                ScratchReport.Clear();
                for (int i = 0; i < snapshot.Length; i++)
                {
                    try { snapshot[i].Callback(coord, selected, ScratchReport); }
                    catch { }
                }
                if (!ScratchReport.HasContent) return;

                setGizmoDisplayable(new CommandGizmoAdapter(selected, coord));
            }
            catch
            {
                // Never interrupt native Link Tool interaction.
            }
        }
    }
}
