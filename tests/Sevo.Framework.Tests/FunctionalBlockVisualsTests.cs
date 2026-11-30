using Mono.Cecil;
using Sevo.Framework.Runtime;

internal static class FunctionalBlockVisualsTests
{
    internal static int Run(ModuleDefinition module)
    {
        int checks = 0;
        void Check(bool ok, string message) { checks++; if (!ok) throw new Exception("FunctionalBlockVisualsTests: " + message); }
        void Reject(Action action, string message)
        {
            checks++;
            try { action(); }
            catch (ArgumentException) { return; }
            throw new Exception("FunctionalBlockVisualsTests expected ArgumentException: " + message);
        }

        // 1. Contract audit passes on current assembly and survives synthetic MVID change.
        var initial = ContractAudit.EvaluateFunctionalBlockVisuals(module);
        Check(initial.Available, "functionalBlockVisuals audit passes: " + initial.Reason);
        var originalMvid = module.Mvid;
        module.Mvid = Guid.NewGuid();
        try
        {
            Check(ContractAudit.EvaluateFunctionalBlockVisuals(module).Available,
                "functionalBlockVisuals survives unrelated MVID change");
        }
        finally { module.Mvid = originalMvid; }

        // 2. Single-dependency break isolates functionalBlockVisuals without breaking base functionalCommands.
        var brickType = module.GetType("VoxelEngine.Brick");
        var subShapesField = brickType.Fields.Single(f => f.Name == "SubShapes");
        subShapesField.Name = "RenamedSubShapes";
        try
        {
            Check(!ContractAudit.EvaluateFunctionalBlockVisuals(module).Available,
                "missing Brick.SubShapes disables functionalBlockVisuals");
            Check(ContractAudit.EvaluateFunctionalCommands(module).Available,
                "functionalBlockVisuals failure stays isolated from functionalCommands");
        }
        finally { subShapesField.Name = "SubShapes"; }

        var subShapeType = module.GetType("VoxelEngine.SubShape");
        var shapeField = subShapeType.Fields.Single(f => f.Name == "shape");
        shapeField.Name = "RenamedShape";
        try
        {
            Check(!ContractAudit.EvaluateFunctionalBlockVisuals(module).Available,
                "missing SubShape.shape disables functionalBlockVisuals");
        }
        finally { shapeField.Name = "shape"; }

        // A singleton copies its root shape. Retaining another field write is insufficient.
        var ctor = module.GetType("VoxelEngine.VoxelItemCollider").Methods.Single(m => m.IsConstructor && !m.IsStatic);
        var singletonShapeStore = ctor.Body.Instructions.Single(i => i.OpCode.Code == Mono.Cecil.Cil.Code.Stfld
            && i.Operand is FieldReference field && field.DeclaringType.FullName == "VoxelEngine.SubShape" && field.Name == "shape");
        var savedSource = singletonShapeStore.Previous.OpCode;
        singletonShapeStore.Previous.OpCode = Mono.Cecil.Cil.OpCodes.Ldc_I4_0;
        try
        {
            Check(!ContractAudit.EvaluateFunctionalBlockVisuals(module).Available,
                "native singleton constructor writing an unrelated default shape must reject");
        }
        finally { singletonShapeStore.Previous.OpCode = savedSource; }

        // 3. Compound collider bounds & count validation (package-free checks).
        CompoundColliderValidation.ValidateCount(2, "subShapes");
        CompoundColliderValidation.ValidateBounds(0f, 1.5f, 0f, 2f, 3f, 2f, "bounds");
        checks += 2;
        Reject(() => CompoundColliderValidation.ValidateCount(0, "subShapes"), "empty subShapes rejected");
        Reject(() => CompoundColliderValidation.ValidateCount(CompoundColliderValidation.MaxSubShapes + 1, "subShapes"),
            "oversized subShape list rejected");
        Reject(() => CompoundColliderValidation.ValidateBounds(0f, 0f, 0f, 1f, 0f, 1f, "bounds"),
            "zero-extent bounds rejected");
        Reject(() => CompoundColliderValidation.ValidateBounds(float.NaN, 0f, 0f, 1f, 1f, 1f, "bounds"),
            "non-finite center rejected");
        Reject(() => CompoundColliderValidation.ValidateBounds(0f, 0f, 0f, 100f, 1f, 1f, "bounds"),
            "excessive extent rejected");

        // 4. BlockGridOptions & BlockResizeOptions validation.
        var fixedGrid = new BlockGridOptions(gridLevel: 3, minGridSize: 3, maxGridSize: 3, isDynamicGridSize: false,
            resize: new BlockResizeOptions(canResize: true, vertical: true, maxScaleX: 0, maxScaleY: 8, maxScaleZ: 0, unit: 1f));
        Check(fixedGrid.GridLevel == 3 && fixedGrid.MinGridSize == 3 && fixedGrid.MaxGridSize == 3
            && fixedGrid.Resize?.MaxScaleY == 8, "valid fixed grid and single-axis resize options accepted");

        Reject(() => new BlockGridOptions(minGridSize: -1), "negative minGridSize rejected");
        Reject(() => new BlockGridOptions(minGridSize: 4, maxGridSize: 2), "maxGridSize < minGridSize rejected");
        Reject(() => new BlockGridOptions(gridLevel: 2, minGridSize: 3, maxGridSize: 5), "gridLevel below minGridSize rejected");
        Reject(() => new BlockResizeOptions(canResize: true, maxScaleX: -1), "negative resize axis bound rejected");
        Reject(() => new BlockResizeOptions(canResize: true, unit: 0f), "non-positive resize unit rejected");

        // 5. Public API surface preserves existing overloads and exposes new options types + RegisterBlock.
        using (var runtime = AssemblyDefinition.ReadAssembly(typeof(ContractAudit).Assembly.Location))
        {
            var reg = runtime.MainModule.GetType("Sevo.Framework.Runtime.ContentRegistration").Methods;
            Check(reg.Any(m => m.IsPublic && m.Name == "RegisterFunctionalBlock" && m.Parameters.Count == 7
                && m.Parameters[6].ParameterType.FullName == "Sevo.Framework.Runtime.FunctionalBlockOptions"),
                "RegisterFunctionalBlock exposes FunctionalBlockOptions overload");
            Check(reg.Any(m => m.IsPublic && m.Name == "RegisterBlock" && m.Parameters.Count == 6
                && m.Parameters[5].ParameterType.FullName == "Sevo.Framework.Runtime.FunctionalBlockOptions"),
                "RegisterBlock exposes FunctionalBlockOptions for ordinary blocks");
            Check(runtime.MainModule.GetType("Sevo.Framework.Runtime.BlockVisualDefinition") != null
                && runtime.MainModule.GetType("Sevo.Framework.Runtime.CompoundColliderDefinition") != null
                && runtime.MainModule.GetType("Sevo.Framework.Runtime.CompoundColliderSubShape") != null,
                "public visual and compound collider types exist");
        }

        return checks;
    }
}
