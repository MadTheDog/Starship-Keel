using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;

internal static class Keel027CapabilitiesTests
{
    public static int Run()
    {
        int checks = 0;
        var dll = ".refs/game/Assembly-CSharp.dll";
        if (!File.Exists(dll)) throw new FileNotFoundException("Missing reference assembly: " + dll);

        // 1. Positive + negative Cecil contract audits for all 4 Keel 0.2.7 capabilities
        using (var mod = ModuleDefinition.ReadModule(dll))
        {
            AssertTrue(ContractAudit.EvaluateBlockInspection(mod).Available, "blockInspection must admit 26w49a.");
            AssertTrue(ContractAudit.EvaluatePhysicalWiring(mod).Available, "physicalWiring must admit 26w49a.");
            AssertTrue(ContractAudit.EvaluateStorageTransportPipeline(mod).Available, "storageTransportPipeline must admit 26w49a.");
            AssertTrue(ContractAudit.EvaluateInteractiveDisplays(mod).Available, "interactiveDisplays must admit 26w49a.");
            checks += 4;

            // Negative mutation: blockInspection
            var disp = mod.GetType("UI.UI_BrickGizmoDisplay");
            var setText = disp.Methods.Single(m => m.Name == "SetText");
            setText.Name = "RenamedSetText";
            AssertTrue(!ContractAudit.EvaluateBlockInspection(mod).Available, "blockInspection must reject missing SetText.");
            setText.Name = "SetText";
            checks++;

            // Negative mutation: physicalWiring
            var slider = mod.GetType("VoxelEngine.CommandManualController");
            var onData = slider.Methods.Single(m => m.Name == "OnDataUpdated");
            onData.Name = "RenamedOnDataUpdated";
            AssertTrue(!ContractAudit.EvaluatePhysicalWiring(mod).Available, "physicalWiring must reject missing OnDataUpdated.");
            onData.Name = "OnDataUpdated";
            checks++;

            // Negative mutation: storageTransportPipeline
            var sj = mod.GetType("VoxelEngine.StorageJobs");
            var sched = sj.Methods.Single(m => m.Name == "ScheduleFromGraph");
            sched.Name = "RenamedScheduleFromGraph";
            AssertTrue(!ContractAudit.EvaluateStorageTransportPipeline(mod).Available, "storageTransportPipeline must reject missing ScheduleFromGraph.");
            sched.Name = "ScheduleFromGraph";
            checks++;

            // Negative mutation: interactiveDisplays
            var cd = mod.GetType("VoxelEngine.CommandDisplay");
            var cbl = cd.Methods.Single(m => m.Name == "CanBeLinkTargetFromCommand");
            cbl.Name = "RenamedCanBeLinkTargetFromCommand";
            AssertTrue(!ContractAudit.EvaluateInteractiveDisplays(mod).Available, "interactiveDisplays must reject missing CanBeLinkTargetFromCommand.");
            cbl.Name = "CanBeLinkTargetFromCommand";
            checks++;
        }

        // 2. BlockInspectionReport formatting
        var report = new BlockInspectionReport();
        AssertTrue(!report.HasContent, "Empty report should have no content.");
        report.AddMetric("Power", "85/120 kW", "#5CE07A");
        report.AddCheck("Cooled", true);
        report.AddCheck("Input OK", false);
        report.AddWarning("Output near cap");
        string txt = report.BuildText();
        AssertTrue(report.HasContent && txt.Contains("Power: <color=#5CE07A>85/120 kW</color>") && txt.Contains("[OK]") && txt.Contains("[X]") && txt.Contains("[!]"),
            "BlockInspectionReport formatting mismatch: " + txt);
        checks += 2;

        // 3. FunctionalBlockLifetime pulse, analog, and manual activation dispatch
        int pulses = 0;
        float lastAnalog = -1f;
        (float x, float y, float z) lastHit = default;
        var ctx = new object();
        var lifetime = new FunctionalBlockLifetime<object>(
            ctx,
            _ => new TestWiringBehavior(() => pulses++, v => lastAnalog = v, (x, y, z) => lastHit = (x, y, z)),
            ex => throw ex);
        lifetime.Start(false);
        lifetime.EmitPulseInput();
        lifetime.EmitPulseInput();
        lifetime.SetAnalogInput(1.75f); // clamps to 1
        lifetime.SetAnalogInput(0.42f);
        lifetime.NotifyManualActivate(0.1f, 0.2f, 0.3f);
        AssertTrue(pulses == 2, "Expected 2 pulses, got " + pulses);
        AssertTrue(Math.Abs(lastAnalog - 0.42f) < 1e-4f, "Expected analog 0.42, got " + lastAnalog);
        AssertTrue(Math.Abs(lastHit.x - 0.1f) < 1e-4f && Math.Abs(lastHit.z - 0.3f) < 1e-4f, "Manual activate coords mismatch.");
        lifetime.Stop();
        AssertTrue(lifetime.Behavior == null, "Stopped lifetime must clear behavior.");
        checks += 4;

        // 4. InteractiveDisplayCanvas rasterization & hit-testing
        var canvas = new InteractiveDisplayCanvas(160, 90);
        canvas.BeginFrame("run");
        canvas.Clear(new DisplayColor32(10, 14, 20));
        canvas.DrawBar(10, 10, 100, 12, 0.5f, new DisplayColor32(30, 30, 30), new DisplayColor32(60, 220, 110));
        canvas.DrawText(10, 30, "TEST 100%", 2, new DisplayColor32(255, 255, 255));
        canvas.AddButton("run", 20, 50, 80, 24, "START", new DisplayColor32(40, 80, 120), new DisplayColor32(240, 160, 40), new DisplayColor32(255, 255, 255), 1);
        AssertTrue(canvas.FindButtonAt(50, 60) == "run", "Button hit-test should hit 'run'.");
        AssertTrue(canvas.FindButtonAt(5, 5) == null, "Button hit-test outside rect should return null.");
        AssertTrue(canvas.Pixels.Any(p => p.g > 200 && p.r < 100), "Progress bar fill pixel should be rendered.");
        AssertTrue(canvas.Pixels.Any(p => p.r == 255 && p.g == 255 && p.b == 255), "Text pixel should be rendered.");
        checks += 4;

        // 5. Keel 0.2.8 gizmo sanitization & front-facing quad winding checks
        var sb = new System.Text.StringBuilder("Ore Mill <sprite=-1><size=80%>Status: RUNNING</size>");
        BlockInspectionService.SanitizeGizmoText(sb);
        string cleaned = sb.ToString();
        AssertTrue(!cleaned.Contains("<sprite=-1>") && cleaned.Contains("\n<size=80%>Status: RUNNING"),
            "SanitizeGizmoText failed: " + cleaned);
        var tris = InteractiveDisplayService.BuildFrontFacingQuadTriangles();
        AssertTrue(tris.Length == 6 && tris[0] == 0 && tris[1] == 3 && tris[2] == 2 && tris[3] == 0 && tris[4] == 2 && tris[5] == 1,
            "Front-facing quad winding mismatch.");
        checks += 2;

        Console.WriteLine($"Keel 0.2.7/0.2.8 capabilities tests passed ({checks} checks).");
        return checks;
    }

    private sealed class TestWiringBehavior : FunctionalBlockBehavior
    {
        private readonly Action onPulse;
        private readonly Action<float> onAnalog;
        private readonly Action<float, float, float> onManual;
        public TestWiringBehavior(Action onPulse, Action<float> onAnalog, Action<float, float, float> onManual)
        {
            this.onPulse = onPulse;
            this.onAnalog = onAnalog;
            this.onManual = onManual;
        }
        public override void OnPulseInput() => onPulse();
        public override void OnAnalogInput(float normalizedValue) => onAnalog(normalizedValue);
        public override void OnManualActivate(float localHitX, float localHitY, float localHitZ) => onManual(localHitX, localHitY, localHitZ);
    }

    private static void AssertTrue(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }
}
