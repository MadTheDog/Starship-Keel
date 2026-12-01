using System.Numerics;
using Mono.Cecil;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;

internal static class PassiveJointsTests
{
    internal static int Run(ModuleDefinition module)
    {
        int checks = 0;
        void Check(bool ok, string message) { checks++; if (!ok) throw new Exception("PassiveJointsTests: " + message); }
        void Reject(Action action, string message)
        {
            checks++;
            try { action(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return; }
            throw new Exception("PassiveJointsTests expected rejection: " + message);
        }

        // 1. Contract audits pass on target game assembly and survive synthetic MVID changes.
        var pivotAudit = ContractAudit.EvaluatePassivePivots(module);
        Check(pivotAudit.Available, "passivePivots contract audit passes: " + pivotAudit.Reason);
        var hitchAudit = ContractAudit.EvaluateArticulatedHitches(module);
        Check(hitchAudit.Available, "articulatedHitches contract audit passes: " + hitchAudit.Reason);

        var originalMvid = module.Mvid;
        module.Mvid = Guid.NewGuid();
        try
        {
            Check(ContractAudit.EvaluatePassivePivots(module).Available, "passivePivots survives MVID change");
            Check(ContractAudit.EvaluateArticulatedHitches(module).Available, "articulatedHitches survives MVID change");
        }
        finally { module.Mvid = originalMvid; }

        // 2. Single-dependency break isolates passivePivots without breaking articulatedHitches.
        var rotator = module.GetType("VoxelEngine.RotatorSystem");
        var forceState = rotator.Methods.Single(m => m.Name == "ForceState");
        forceState.Name = "RenamedForceState";
        try
        {
            Check(!ContractAudit.EvaluatePassivePivots(module).Available,
                "missing RotatorSystem.ForceState disables passivePivots");
            Check(ContractAudit.EvaluateArticulatedHitches(module).Available,
                "passivePivots failure stays isolated from articulatedHitches");
        }
        finally { forceState.Name = "ForceState"; }

        // 3. Single-dependency break on point motion isolates articulatedHitches without breaking passivePivots.
        var skyData = module.GetType("Manager.SkyRigidbody/Data");
        var velAtPoint = skyData.Methods.Single(m => m.Name == "VelocityAtSystemPoint");
        velAtPoint.Name = "RenamedVelocityAtSystemPoint";
        try
        {
            Check(!ContractAudit.EvaluateArticulatedHitches(module).Available,
                "missing SkyRigidbody.Data.VelocityAtSystemPoint disables articulatedHitches");
            Check(ContractAudit.EvaluatePassivePivots(module).Available,
                "articulatedHitches failure stays isolated from passivePivots");
        }
        finally { velAtPoint.Name = "VelocityAtSystemPoint"; }

        // 4. PassivePivotConfig validation.
        Reject(() => new PassivePivotConfig(damping: -0.1f), "negative damping rejected");
        Reject(() => new PassivePivotConfig(minAngleDegrees: 45f, maxAngleDegrees: -45f), "inverted angle limits rejected");
        Reject(() => new PassivePivotConfig(maxAngularSpeedDegreesPerSecond: 0f), "zero max angular speed rejected");

        // 5. Path A PassivePivotSolver physics checks:
        //    (a) Zero motor hold: an off-axis pendulum in gravity accelerates naturally and damps over time.
        var hingeCfg = new PassivePivotConfig(damping: 0.5f, minAngleDegrees: -60f, maxAngleDegrees: 60f, gravityCoupling: 1f, inertialCoupling: 1f);
        float alpha = PassivePivotSolver.ComputeAngularAccelerationRadPerSecSq(
            worldAxis: Vector3.UnitZ,
            worldLeverArm: new Vector3(2f, 0f, 0f),
            worldGravity: new Vector3(0f, -9.81f, 0f),
            parentLinearAccel: Vector3.Zero,
            parentAngularAccelRadPerSecSq: Vector3.Zero,
            externalTorqueNm: 0f,
            childMassKg: 100f,
            effectiveInertiaKgM2: 400f,
            hingeCfg);
        Check(alpha < -1f, "off-axis pendulum experiences gravity swing torque around pivot axis");

        //    (b) Angle limits clamp cleanly and zero outward angular velocity.
        var clamped = PassivePivotSolver.Step(
            currentAngleDegrees: 58f, currentAngularVelocityDegPerSec: 120f,
            angularAccelerationRadPerSecSq: 0f, deltaTime: 0.05f,
            config: hingeCfg, wrapFullCircle: false, nativeMinAngleDegrees: -90f, nativeMaxAngleDegrees: 90f);
        Check(clamped.HitLimit && clamped.AngleDegrees == 60f && clamped.AngularVelocityDegreesPerSecond == 0f,
            "passive hinge clamps at upper limit and zeroes outward velocity");

        //    (c) Full-circle rotor wraps 0..360 when no explicit limits are given.
        var rotorCfg = new PassivePivotConfig(damping: 0f);
        var wrapped = PassivePivotSolver.Step(
            currentAngleDegrees: 355f, currentAngularVelocityDegPerSec: 200f,
            angularAccelerationRadPerSecSq: 0f, deltaTime: 0.05f,
            config: rotorCfg, wrapFullCircle: true, nativeMinAngleDegrees: 0f, nativeMaxAngleDegrees: 360f);
        Check(!wrapped.HitLimit && wrapped.AngleDegrees >= 0f && wrapped.AngleDegrees < 10f,
            "unconstrained full-circle passive rotor wraps smoothly past 360 degrees");

        //    (d) Viscous damping strictly reduces angular speed under zero torque.
        var damped = PassivePivotSolver.Step(
            currentAngleDegrees: 0f, currentAngularVelocityDegPerSec: 100f,
            angularAccelerationRadPerSecSq: 0f, deltaTime: 0.1f,
            config: new PassivePivotConfig(damping: 2f), wrapFullCircle: true, nativeMinAngleDegrees: 0f, nativeMaxAngleDegrees: 360f);
        Check(damped.AngularVelocityDegreesPerSecond > 0f && damped.AngularVelocityDegreesPerSecond < 100f,
            "viscous damping smoothly decays free-pivot velocity");

        //    (e) External torque drives joint directly when gravity/acceleration are zero.
        float extAlpha = PassivePivotSolver.ComputeAngularAccelerationRadPerSecSq(
            Vector3.UnitY, Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero,
            externalTorqueNm: 500f, childMassKg: 50f, effectiveInertiaKgM2: 250f, rotorCfg);
        Check(Math.Abs(extAlpha - 2f) < 0.001f, "external torque produces expected angular acceleration");

        // 6. Path B ArticulatedHitchConfig validation & ArticulatedHitchSolver checks.
        Reject(() => new ArticulatedHitchConfig(stiffness: 0f, damping: 10f), "non-positive stiffness rejected");
        Reject(() => new ArticulatedHitchConfig(stiffness: 1000f, damping: -1f), "negative damping rejected");
        Reject(() => new ArticulatedHitchConfig(stiffness: 1000f, damping: 10f, breakDistanceMeters: 0f), "zero break distance rejected");

        //    (a) Ball hitch (restLength == 0): equal-and-opposite Newton-3rd-law forces pulling anchors together.
        var ballCfg = new ArticulatedHitchConfig(stiffness: 10_000f, damping: 500f, maxForce: 1_000_000f, restLengthMeters: 0f, breakDistanceMeters: 5f);
        var ballRes = ArticulatedHitchSolver.Solve(
            0d, 0d, 0d, Vector3.Zero,
            1d, 0d, 0d, new Vector3(2f, 0f, 0f),
            ballCfg);
        Check(!ballRes.Broken && Math.Abs(ballRes.ForceOnGridA.X - 11_000f) < 0.01f
            && (ballRes.ForceOnGridA + ballRes.ForceOnGridB).Length() < 1e-4f,
            "ball hitch applies equal-and-opposite spring+damper force pulling Grid A toward Grid B");

        //    (b) Slack tow cable (tensionOnly == true, restLength == 4m): zero force when slack (dist < 4m), pulls when taut (dist > 4m).
        var cableCfg = new ArticulatedHitchConfig(stiffness: 5_000f, damping: 100f, maxForce: 500_000f, restLengthMeters: 4f, tensionOnly: true, breakDistanceMeters: 3f);
        var slack = ArticulatedHitchSolver.Solve(0d, 0d, 0d, Vector3.Zero, 3d, 0d, 0d, Vector3.Zero, cableCfg);
        Check(!slack.Broken && slack.ForceOnGridA == Vector3.Zero && slack.ForceOnGridB == Vector3.Zero,
            "tension-only tow cable applies zero force when slack");
        var taut = ArticulatedHitchSolver.Solve(0d, 0d, 0d, Vector3.Zero, 5d, 0d, 0d, Vector3.Zero, cableCfg);
        Check(!taut.Broken && Math.Abs(taut.ForceOnGridA.X - 5_000f) < 0.01f && Math.Abs(taut.ForceOnGridB.X + 5_000f) < 0.01f,
            "tension-only tow cable pulls symmetrically when stretched past rest length");

        //    (c) Break distance triggers auto-release cleanly with zero force.
        var snapped = ArticulatedHitchSolver.Solve(0d, 0d, 0d, Vector3.Zero, 10d, 0d, 0d, Vector3.Zero, cableCfg);
        Check(snapped.Broken && snapped.ForceOnGridA == Vector3.Zero && snapped.ForceOnGridB == Vector3.Zero,
            "excessive stretch triggers clean break with zero force");

        //    (d) MaxForce clamps huge displacement safely.
        var clampedForce = ArticulatedHitchSolver.Solve(0d, 0d, 0d, Vector3.Zero, 2d, 0d, 0d, Vector3.Zero,
            new ArticulatedHitchConfig(stiffness: 1_000_000f, damping: 0f, maxForce: 50_000f));
        Check(!clampedForce.Broken && Math.Abs(clampedForce.ForceOnGridA.Length() - 50_000f) < 0.1f,
            "hitch force magnitude clamps safely to MaxForce");

        return checks;
    }
}
