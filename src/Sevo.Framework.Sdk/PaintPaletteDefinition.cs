using System;
using System.Collections.Generic;
using System.Globalization;

namespace Sevo.Framework.Sdk
{
    /// <summary>Engine-neutral 32-bit RGBA paint color used by Starship Keel palette APIs.</summary>
    public readonly struct PaintColor32 : IEquatable<PaintColor32>
    {
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
        public byte A { get; }

        public PaintColor32(byte r, byte g, byte b, byte a = 255)
        {
            R = r;
            G = g;
            B = b;
            A = a;
        }

        public uint Pack() => (uint)(R | (G << 8) | (B << 16) | (A << 24));

        public static PaintColor32 Unpack(uint packed) => new PaintColor32(
            (byte)(packed & 0xFF),
            (byte)((packed >> 8) & 0xFF),
            (byte)((packed >> 16) & 0xFF),
            (byte)((packed >> 24) & 0xFF));

        public string ToHex(bool includeAlpha = false) => includeAlpha
            ? $"#{R:X2}{G:X2}{B:X2}{A:X2}"
            : $"#{R:X2}{G:X2}{B:X2}";

        public static bool TryParseHex(string? text, out PaintColor32 color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var s = text!.Trim();
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
            if (s.Length != 6 && s.Length != 8) return false;
            if (!byte.TryParse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
                || !byte.TryParse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
                || !byte.TryParse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                return false;
            byte a = 255;
            if (s.Length == 8 && !byte.TryParse(s.Substring(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a))
                return false;
            color = new PaintColor32(r, g, b, a);
            return true;
        }

        public bool Equals(PaintColor32 other) => R == other.R && G == other.G && B == other.B && A == other.A;
        public override bool Equals(object? obj) => obj is PaintColor32 other && Equals(other);
        public override int GetHashCode() => unchecked((int)Pack());
        public override string ToString() => ToHex();
        public static bool operator ==(PaintColor32 left, PaintColor32 right) => left.Equals(right);
        public static bool operator !=(PaintColor32 left, PaintColor32 right) => !left.Equals(right);
    }

    /// <summary>Named collection of paint swatches contributed to the native Codex Paints tab and Paint Selection menu.</summary>
    public sealed class PaintPaletteDefinition
    {
        public string Name { get; }
        public IReadOnlyList<PaintColor32> Colors { get; }

        public PaintPaletteDefinition(string name, IEnumerable<PaintColor32> colors)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Palette name is required.", nameof(name));
            if (colors == null)
                throw new ArgumentNullException(nameof(colors));
            Name = name.Trim();
            var list = new List<PaintColor32>();
            foreach (var c in colors)
                list.Add(new PaintColor32(c.R, c.G, c.B, 255));
            Colors = list.AsReadOnly();
        }
    }
}
