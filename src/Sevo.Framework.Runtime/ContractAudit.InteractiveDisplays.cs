using System;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluateInteractiveDisplays(ModuleDefinition module)
        {
            const string capability = "interactiveDisplays";
            try
            {
                void Require(bool ok, string reason)
                {
                    if (!ok) throw new InvalidOperationException(reason);
                }

                var display = module.GetType("VoxelEngine.CommandDisplay");
                Require(display != null && display.Methods.Any(m => m.Name == "CanBeLinkTargetFromCommand" && m.Parameters.Count == 1),
                    "Missing CommandDisplay.CanBeLinkTargetFromCommand.");

                var act = module.GetType("VoxelEngine.ActionActivate");
                Require(act != null && act.Fields.Any(f => f.Name == "CommandOver" && f.IsStatic),
                    "Missing ActionActivate.CommandOver.");
                Require(act!.Methods.Any(m => m.Name == "TryActivate" && m.Parameters.Count == 1),
                    "Missing ActionActivate.TryActivate.");

                var brick = module.GetType("VoxelEngine.Brick");
                Require(brick != null && brick.Properties.Any(p => p.Name == "VoxelMesh")
                        && brick.Properties.Any(p => p.Name == "VoxelMaterials"),
                    "Missing Brick.VoxelMesh or VoxelMaterials.");

                var vm = module.GetType("VoxelEngine.VoxelMesh");
                Require(vm != null && vm.Fields.Any(f => f.Name == "meshBuffer")
                        && vm.Fields.Any(f => f.Name == "ResizeMode")
                        && vm.Methods.Any(m => m.Name == "GetBounds" && m.Parameters.Count == 1)
                        && vm.Methods.Any(m => m.Name == "ResizePoint" && m.Parameters.Count == 2),
                    "Missing VoxelMesh resize/meshBuffer contracts.");

                var mb = module.GetType("Common.MeshBuffer");
                Require(mb != null && mb.Fields.Any(f => f.Name == "vertices") && mb.Fields.Any(f => f.Name == "triangles"),
                    "Missing Common.MeshBuffer vertices/triangles.");

                var ck = module.GetType("Common.Settings.ControlKey");
                Require(ck != null && ck.Fields.Any(f => f.Name == "Activate" && f.IsStatic),
                    "Missing ControlKey.Activate.");

                return new CapabilityResult(capability, true, "Native CommandDisplay geometry and raycast touch contracts validated.");
            }
            catch (Exception ex)
            {
                return new CapabilityResult(capability, false, ex.Message);
            }
        }
    }
}
