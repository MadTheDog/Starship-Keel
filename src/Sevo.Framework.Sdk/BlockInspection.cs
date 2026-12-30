using System;
using System.Collections.Generic;
using System.Text;

namespace Sevo.Framework.Sdk
{
    /// <summary>Structured telemetry payload rendered in Starship EVO's Link Tool HUD (UI_BrickGizmoDisplay).</summary>
    public sealed class BlockInspectionReport
    {
        private readonly List<string> lines = new List<string>(16);

        public bool HasContent => lines.Count > 0;
        public IReadOnlyList<string> Lines => lines;

        public void Clear() => lines.Clear();

        public void AddLine(string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                lines.Add(text);
        }

        public void AddMetric(string label, string value, string? hexColor = null)
        {
            if (string.IsNullOrWhiteSpace(label)) return;
            string safeVal = value ?? "";
            if (!string.IsNullOrWhiteSpace(hexColor))
                lines.Add($"{label}: <color={hexColor}>{safeVal}</color>");
            else
                lines.Add($"{label}: {safeVal}");
        }

        public void AddCheck(string label, bool passed)
        {
            if (string.IsNullOrWhiteSpace(label)) return;
            string tag = passed ? "<color=#5CE07A>[OK]</color>" : "<color=#F05A5A>[X]</color>";
            lines.Add($"{tag} {label}");
        }

        public void AddWarning(string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                lines.Add($"<color=#F5B841>[!]</color> {text}");
        }

        public void AddError(string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                lines.Add($"<color=#F05A5A>[ERR]</color> {text}");
        }

        public string BuildText()
        {
            if (lines.Count == 0) return "";
            var sb = new StringBuilder(lines.Count * 40);
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(lines[i]);
            }
            return sb.ToString();
        }
    }

    /// <summary>Opt-in interface implemented by a FunctionalBlockBehavior to publish Link Tool telemetry.</summary>
    public interface IBlockInspectionProvider
    {
        void PopulateInspection(BlockInspectionReport report);
    }

    /// <summary>
    /// Opt-in key/value device field interface for linked interactive displays, diagnostics,
    /// and programmable controllers (e.g. Lua / node-graph automation).
    /// </summary>
    public interface IBlockDeviceFieldProvider
    {
        void ReadDeviceFields(IDictionary<string, string> fields);
        bool TryWriteDeviceField(string fieldName, string value);
    }

    /// <summary>ARGB32 color helper used by Keel's Loader-safe InteractiveDisplayCanvas.</summary>
    public readonly struct DisplayColor32 : IEquatable<DisplayColor32>
    {
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
        public byte A { get; }

        public DisplayColor32(byte r, byte g, byte b, byte a = 255)
        {
            R = r; G = g; B = b; A = a;
        }

        public bool Equals(DisplayColor32 other) => R == other.R && G == other.G && B == other.B && A == other.A;
        public override bool Equals(object? obj) => obj is DisplayColor32 other && Equals(other);
        public override int GetHashCode() => (R << 24) | (G << 16) | (B << 8) | A;
    }

    /// <summary>Hit-testable rectangular button emitted onto an interactive display canvas.</summary>
    public readonly struct DisplayButtonRect
    {
        public string Name { get; }
        public float X { get; }
        public float Y { get; }
        public float Width { get; }
        public float Height { get; }

        public DisplayButtonRect(string name, float x, float y, float width, float height)
        {
            Name = name ?? "";
            X = x; Y = y; Width = width; Height = height;
        }

        public bool Contains(float px, float py) =>
            px >= X && px <= X + Width && py >= Y && py <= Y + Height;
    }

    /// <summary>Software-rasterized 2D canvas API for linked world-space interactive displays (top-left origin, Y down).</summary>
    public interface IInteractiveDisplayCanvas
    {
        int Width { get; }
        int Height { get; }
        string? HoveredButton { get; }
        void Clear(DisplayColor32 color);
        void FillRect(float x, float y, float width, float height, DisplayColor32 color);
        void DrawRectOutline(float x, float y, float width, float height, float thickness, DisplayColor32 color);
        void DrawBar(float x, float y, float width, float height, float fraction, DisplayColor32 bg, DisplayColor32 fill);
        void DrawText(float x, float y, string text, int scale, DisplayColor32 color, int align = -1);
        void AddButton(string name, float x, float y, float width, float height, string label, DisplayColor32 fill, DisplayColor32 border, DisplayColor32 textColor, int textScale = 2);
    }

    /// <summary>Implemented by blocks or controllers that render onto and receive touch events from linked native displays.</summary>
    public interface IInteractiveDisplayProvider
    {
        void RenderDisplay(IInteractiveDisplayCanvas canvas, string displayKey);
        void OnDisplayTouch(string displayKey, float x, float y, bool down, string? buttonName);
    }
}
