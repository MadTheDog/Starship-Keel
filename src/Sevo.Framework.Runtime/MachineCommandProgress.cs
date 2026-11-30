using System;
using System.Text;
using Sevo.Framework.Sdk;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    public partial class KeelFunctionalCommand
    {
        private const string MachineHeader = "KeelMachine1\n";
        private MachineProcessRunner? machineRunner;
        private string? machineClass;
        private byte[]? savedMachine;

        internal MachineProcessRunner BindMachine(string classKey)
        {
            if (machineRunner != null)
            {
                if (machineClass != classKey) throw new InvalidOperationException("This placement already has another machine class.");
                return machineRunner;
            }
            var runner = MultiIoMachineRegistration.CreateRunner(classKey);
            if (savedMachine != null)
            {
                if (savedMachine.Length > 300 * 1024) throw new InvalidOperationException("Oversized native machine snapshot.");
                string data = new UTF8Encoding(false, true).GetString(savedMachine);
                string prefix = MachineHeader + classKey + "\n";
                if (!data.StartsWith(prefix, StringComparison.Ordinal))
                    throw new InvalidOperationException("Unexpected saved machine payload or class.");
                runner.LoadSnapshotJson(data.Substring(prefix.Length));
            }
            machineClass = classKey;
            machineRunner = runner;
            return runner;
        }

        public override void OnSaveLoaded(byte[] customData, bool onInit)
        {
            base.OnSaveLoaded(customData, onInit);
            machineRunner = null;
            machineClass = null;
            savedMachine = customData == null || customData.Length == 0 ? null : (byte[])customData.Clone();
        }

        public override byte[] GetCustomData(bool isBlueprintExport)
        {
            // A blueprint has no reservation from the source world's inputs.
            if (isBlueprintExport) return base.GetCustomData(true);
            if (machineRunner != null)
                return Encoding.UTF8.GetBytes(MachineHeader + machineClass + "\n" + machineRunner.SaveSnapshotJson());
            return savedMachine == null ? base.GetCustomData(false) : (byte[])savedMachine.Clone();
        }
    }
}
