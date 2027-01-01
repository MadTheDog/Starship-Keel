using System;
using System.IO;
using System.Text;

namespace Sevo.Framework.Sdk
{
    /// <summary>Read-only server values for a loaded grid. Missing sections have their availability flag cleared.</summary>
    public readonly struct GridTelemetry
    {
        public readonly string GridId;
        public readonly bool HasPower, IsStalled, AreSystemsOnline, HasHeat;
        public readonly float PowerOutput, PowerCapacity, PowerStored, StockRatio, FlowIn, FlowOut, MaxStock;
        public float PowerLevel => PowerCapacity > 0 ? PowerStored / PowerCapacity : 0;

        internal GridTelemetry(string id, bool power, bool stalled, bool online, float output, float capacity,
            float stored, bool heat, float ratio, float input, float flowOut, float max)
        {
            GridId = id;
            HasPower = power;
            IsStalled = stalled;
            AreSystemsOnline = online;
            PowerOutput = output;
            PowerCapacity = capacity;
            PowerStored = stored;
            HasHeat = heat;
            StockRatio = ratio;
            FlowIn = input;
            FlowOut = flowOut;
            MaxStock = max;
        }

        internal byte[] Encode()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
            writer.Write((byte)1);
            writer.Write(GridId);
            writer.Write(HasPower);
            writer.Write(IsStalled);
            writer.Write(AreSystemsOnline);
            writer.Write(PowerOutput);
            writer.Write(PowerCapacity);
            writer.Write(PowerStored);
            writer.Write(HasHeat);
            writer.Write(StockRatio);
            writer.Write(FlowIn);
            writer.Write(FlowOut);
            writer.Write(MaxStock);
            return stream.ToArray();
        }

        internal static bool TryDecode(byte[] bytes, out GridTelemetry sample)
        {
            sample = default;
            if (bytes == null || bytes.Length > 512) return false;
            try
            {
                using var reader = new BinaryReader(new MemoryStream(bytes));
                if (reader.ReadByte() != 1) return false;
                var value = new GridTelemetry(reader.ReadString(), reader.ReadBoolean(), reader.ReadBoolean(),
                    reader.ReadBoolean(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadBoolean(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                if (value.GridId.Length == 0 || reader.BaseStream.Position != bytes.Length
                    || !float.IsFinite(value.PowerOutput) || !float.IsFinite(value.PowerCapacity)
                    || !float.IsFinite(value.PowerStored) || !float.IsFinite(value.StockRatio)
                    || !float.IsFinite(value.FlowIn) || !float.IsFinite(value.FlowOut) || !float.IsFinite(value.MaxStock))
                    return false;
                sample = value;
                return true;
            }
            catch (IOException) { return false; }
            catch (FormatException) { return false; }
        }
    }
}
