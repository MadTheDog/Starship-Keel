using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluateModalMenus(ModuleDefinition module)
        {
            const string capability = "modalMenus";
            const string playerState = "PlayerState";
            const string templateWindow = "UI.UITemplateWindow";
            const string playerActions = "PlayerActions";

            try
            {
                var stateType = module.GetType(playerState)
                    ?? throw new InvalidOperationException("Missing native PlayerState type.");

                var menuActive = stateType.Fields.SingleOrDefault(field =>
                    field.Name == "menuActive" && field.IsStatic && field.FieldType.FullName == templateWindow);
                if (menuActive == null)
                    throw new InvalidOperationException("Missing native PlayerState.menuActive field.");

                if (Method(module, playerState, "SetInMenu", true, "System.Void", templateWindow, "System.Boolean") is not { IsPublic: true, HasBody: true }
                    || Method(module, playerState, "get_InMenu", true, "System.Boolean") is not { IsPublic: true }
                    || Method(module, playerState, "get_EscapeLock", true, "System.Boolean") is not { IsPublic: true }
                    || Method(module, playerState, "get_BlockActivate", true, "System.Boolean") is not { IsPublic: true }
                    || Method(module, playerState, "set_BlockActivate", true, "System.Void", "System.Boolean") is not { IsPublic: true }
                    || Method(module, playerState, "get_InLoadingScreen", true, "System.Boolean") is not { IsPublic: true }
                    || Method(module, playerState, "get_IsQuittingToDesktopOrTitle", true, "System.Boolean") is not { IsPublic: true }
                    || Method(module, playerState, "get_sessionMode", true, "PlayerState/SessionMode") is not { IsPublic: true }
                    || !Field(module, playerState, "InMenuLastFrame", "System.Int32", true))
                    throw new InvalidOperationException("Native PlayerState modal menu state contract changed.");

                if (!Field(module, templateWindow, "HasInputInFocus", "System.Boolean", true))
                    throw new InvalidOperationException("Native UITemplateWindow.HasInputInFocus contract changed.");

                if (!Field(module, playerActions, "WasInWindows", "System.Boolean", true))
                    throw new InvalidOperationException("Native PlayerActions.WasInWindows handoff contract changed.");

                return new CapabilityResult(capability, true,
                    "Validated native modal menu ownership, cursor lock, activate suppression, and focus handoff contracts.");
            }
            catch (Exception exception)
            {
                return new CapabilityResult(capability, false, exception.Message);
            }
        }
    }
}
