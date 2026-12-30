using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluateBlockInspection(ModuleDefinition module)
        {
            const string capability = "blockInspection";
            try
            {
                void Require(bool ok, string reason)
                {
                    if (!ok) throw new InvalidOperationException(reason);
                }

                var display = module.GetType("UI.UI_BrickGizmoDisplay");
                Require(display != null, "Missing UI.UI_BrickGizmoDisplay.");
                Require(display!.Fields.Any(f => f.Name == "BrickGizmoDisplayable" && f.IsStatic), "Missing UI_BrickGizmoDisplay.BrickGizmoDisplayable.");
                Require(display.Fields.Any(f => f.Name == "sb" && f.FieldType.FullName == "System.Text.StringBuilder"), "Missing UI_BrickGizmoDisplay.sb.");
                Require(display.Methods.Any(m => m.Name == "SetText" && !m.IsStatic && m.Parameters.Count == 0), "Missing UI_BrickGizmoDisplay.SetText().");
                Require(display.Methods.Any(m => m.Name == "OnRender" && !m.IsStatic && m.Parameters.Count == 1), "Missing UI_BrickGizmoDisplay.OnRender.");
                Require(display.Methods.Any(m => m.Name == "SetNewGizmoDisplayable" && m.IsStatic && m.Parameters.Count == 1), "Missing UI_BrickGizmoDisplay.SetNewGizmoDisplayable.");

                var iface = module.GetType("UI.IBrickGizmoDisplayable");
                Require(iface != null && iface.Methods.Any(m => m.Name == "GetGizmo" && m.Parameters.Count == 1), "Missing UI.IBrickGizmoDisplayable.GetGizmo.");
                Require(iface!.Methods.Any(m => m.Name == "GetBrick" && m.Parameters.Count == 0), "Missing UI.IBrickGizmoDisplayable.GetBrick.");

                var propAttr = module.GetType("UI.CommandInfoProperty");
                Require(propAttr != null && propAttr.Methods.Any(m => m.IsConstructor && m.Parameters.Count == 4), "Missing UI.CommandInfoProperty 4-arg constructor.");

                var actionLink = module.GetType("VoxelEngine.ActionLink");
                Require(actionLink != null, "Missing VoxelEngine.ActionLink.");
                Require(actionLink!.Fields.Any(f => f.Name == "CommandSelected" && f.IsStatic), "Missing ActionLink.CommandSelected.");
                Require(actionLink.Methods.Any(m => m.Name == "OnIsSelected" && !m.IsStatic && m.Parameters.Count == 0), "Missing ActionLink.OnIsSelected.");

                return new CapabilityResult(capability, true, "Native Link Tool gizmo display and inspection hooks validated.");
            }
            catch (Exception ex)
            {
                return new CapabilityResult(capability, false, ex.Message);
            }
        }
    }
}
