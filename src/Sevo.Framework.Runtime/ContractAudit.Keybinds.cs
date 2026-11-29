using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluateKeybinds(ModuleDefinition module)
        {
            const string capability = "keybinds";
            const string controlKey = "Common.Settings.ControlKey";
            const string separator = "Common.Settings.ControlKeySeparator";
            const string keymapping = "UI.UI_Keymapping";

            try
            {
                if (Method(module, controlKey, "get_INDEX", true, "System.Collections.Generic.List`1<Common.Settings.ControlKey>") is not { IsPublic: true }
                    || Method(module, controlKey, ".ctor", false, "System.Void", "System.String", "System.String", "System.Int32", "System.Boolean") is not { IsPublic: true }
                    || Method(module, controlKey, "Separator", false, controlKey, separator) is not { IsPublic: true }
                    || Method(module, controlKey, "LoadAll", true, "System.Void") is not { IsPublic: true, HasBody: true }
                    || Method(module, controlKey, "PushToIniAll", true, "System.Void") is not { IsPublic: true, HasBody: true }
                    || Method(module, controlKey, "SetKeyUI", false, "System.Void", "UnityEngine.GameObject") is not { IsPublic: true, HasBody: true }
                    || Method(module, controlKey, "get_GetKey", false, "System.Boolean") is not { IsPublic: true }
                    || Method(module, controlKey, "get_GetKeyDown", false, "System.Boolean") is not { IsPublic: true }
                    || Method(module, controlKey, "get_GetKeyUp", false, "System.Boolean") is not { IsPublic: true }
                    || Method(module, controlKey, "get_Code", false, "System.String") is not { IsPublic: true }
                    || Method(module, controlKey, "get_SecondaryKey", false, controlKey) is not { IsPublic: true }
                    || !Field(module, controlKey, "commandLabel", "System.String", false))
                    throw new InvalidOperationException("Native ControlKey registration, persistence, or polling contract changed.");

                if (Method(module, separator, ".ctor", false, "System.Void", "System.String") is not { IsPublic: true }
                    || Method(module, separator, "Prefix", false, separator, "System.String") is not { IsPublic: true })
                    throw new InvalidOperationException("Native ControlKeySeparator contract changed.");

                if (Method(module, keymapping, "Start", false, "System.Void") is not { HasBody: true })
                    throw new InvalidOperationException("Native UI_Keymapping initialization contract changed.");

                return new CapabilityResult(capability, true,
                    "Validated native Controls registry, section separators, key mapping UI, and keys.cfg persistence.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }
    }
}
