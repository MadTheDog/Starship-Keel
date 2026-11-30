using System;
using System.Buffers.Binary;
using System.Text;

namespace Sevo.Framework.Runtime
{
    // Native command saves read one MessagePack value. Preserve every byte in that value;
    // tag a separate trailing payload that Keel strips before the original load method.
    internal static class MachineSaveExtension
    {
        private const int Limit = 256 * 1024;
        private static readonly byte[] Marker = Encoding.ASCII.GetBytes("KEEL-MACHINE-JOB-1");
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static byte[] Append(byte[] native, string snapshot)
        {
            if (native == null || native.Length == 0) throw new InvalidOperationException("Missing native machine save.");
            var json = Utf8.GetBytes(snapshot);
            if (json.Length == 0 || json.Length > Limit) throw new InvalidOperationException("Invalid machine snapshot size.");
            var bytes = new byte[checked(native.Length + json.Length + sizeof(int) + Marker.Length)];
            Buffer.BlockCopy(native, 0, bytes, 0, native.Length);
            Buffer.BlockCopy(json, 0, bytes, native.Length, json.Length);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(native.Length + json.Length), json.Length);
            Buffer.BlockCopy(Marker, 0, bytes, bytes.Length - Marker.Length, Marker.Length);
            return bytes;
        }

        internal static bool TryExtract(byte[] data, out byte[] native, out string? snapshot)
        {
            native = data;
            snapshot = null;
            if (data == null || data.Length <= Marker.Length + sizeof(int) ||
                !data.AsSpan(data.Length - Marker.Length).SequenceEqual(Marker)) return false;
            int end = data.Length - Marker.Length - sizeof(int);
            int size = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(end));
            if (size < 1 || size > Limit || size >= end) throw new InvalidOperationException("Invalid tagged machine save.");
            snapshot = Utf8.GetString(data, end - size, size);
            native = data.AsSpan(0, end - size).ToArray();
            return true;
        }
    }
}
