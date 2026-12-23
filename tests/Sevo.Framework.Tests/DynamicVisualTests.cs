using Mono.Cecil;
using Sevo.Framework.Runtime;
using UnityEngine;

internal static class DynamicVisualTests
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool ok, string msg)
        {
            if (!ok) throw new Exception("DynamicVisualTests: " + msg);
            checks++;
        }

        using var module = ModuleDefinition.ReadModule(".refs/game/Assembly-CSharp.dll");
        var visuals = ContractAudit.EvaluateDynamicBlockVisuals(module);
        Check(visuals.Available, visuals.Reason);
        var lights = ContractAudit.EvaluateDynamicBlockLights(module);
        Check(lights.Available, lights.Reason);
        var particles = ContractAudit.EvaluateBlockParticles(module);
        Check(particles.Available, particles.Reason);

        var origMvid = module.Mvid;
        try
        {
            module.Mvid = Guid.NewGuid();
            Check(ContractAudit.EvaluateDynamicBlockVisuals(module).Available, "dynamicBlockVisuals must be MVID-independent");
            Check(ContractAudit.EvaluateDynamicBlockLights(module).Available, "dynamicBlockLights must be MVID-independent");
            Check(ContractAudit.EvaluateBlockParticles(module).Available, "blockParticles must be MVID-independent");
        }
        finally
        {
            module.Mvid = origMvid;
        }

        // Verify negative contract rejection cleanly isolates each capability.
        var sky = module.GetType("Manager.SkyTransformData");
        var reg = sky.Methods.Single(m => m.Name == "RegisterAndUpdate");
        reg.Name = "ChangedRegisterAndUpdate";
        try
        {
            Check(!ContractAudit.EvaluateDynamicBlockVisuals(module).Available, "reject missing RegisterAndUpdate");
            Check(ContractAudit.EvaluateDynamicBlockLights(module).Available, "lights stay independent");
            Check(ContractAudit.EvaluateBlockParticles(module).Available, "particles stay independent");
        }
        finally { reg.Name = "RegisterAndUpdate"; }

        var lrr = module.GetType("VoxelEngine.LightRendererResources");
        var regLight = lrr.Methods.Single(m => m.Name == "RegisterLight");
        regLight.Name = "ChangedRegisterLight";
        try
        {
            Check(!ContractAudit.EvaluateDynamicBlockLights(module).Available, "reject missing RegisterLight");
            Check(ContractAudit.EvaluateDynamicBlockVisuals(module).Available, "visuals stay independent");
        }
        finally { regLight.Name = "RegisterLight"; }

        var asset = module.GetType("Manager.AssetRepoSystems");
        var psField = asset.Fields.Single(f => f.Name == "PS_furnaceLava");
        psField.Name = "ChangedFurnaceLava";
        try
        {
            Check(!ContractAudit.EvaluateBlockParticles(module).Available, "reject missing PS_furnaceLava");
        }
        finally { psField.Name = "PS_furnaceLava"; }

        // Verify VisualPart catalog registration and RegisterPreviewPart validation.
        var catalog = new RegistrationCatalog();
        catalog.Register("example.anim", "rotor_part", 1, _ => new object(), null, ContentKind.VisualPart);
        var sealedDefs = catalog.Seal();
        Check(sealedDefs.Count == 1 && sealedDefs[0].Kind == ContentKind.VisualPart && !sealedDefs[0].IsFunctional && !sealedDefs[0].RequiresWeaponAttachments,
            "VisualPart seals without functional or weapon-attachment requirement");

        DynamicBlockVisualService.RegisterPreviewPart("example.anim:host", "example.anim:rotor_part", Vector3.up, Quaternion.identity);
        Check(Enum.GetNames(typeof(BlockParticlePreset)).Length == 16, "16 mod-agnostic particle presets exposed");
        return checks;
    }
}
