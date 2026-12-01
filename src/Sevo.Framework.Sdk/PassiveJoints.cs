using System;
using System.Numerics;

namespace Sevo.Framework.Sdk
{
    /// <summary>
    /// Configuration for putting a Rotor or Hinge into passive free-pivot mode (zero motor holding torque).
    /// </summary>
    public sealed class PassivePivotConfig
    {
        public const float MaxDamping = 50f;
        public const float MaxCoupling = 10f;
        public const float MaxAngularSpeedDegPerSec = 720f;

        /// <summary>Viscous angular damping coefficient (1/s). 0 = completely frictionless free pivot.</summary>
        public float Damping { get; }
        /// <summary>Optional lower angle limit in degrees (null inherits the mechanism's native limit or full circle).</summary>
        public float? MinAngleDegrees { get; }
        /// <summary>Optional upper angle limit in degrees (null inherits the mechanism's native limit or full circle).</summary>
        public float? MaxAngleDegrees { get; }
        /// <summary>Scale factor for gravity pendulum torque on off-axis subgrid mass (0 disables gravity swing).</summary>
        public float GravityCoupling { get; }
        /// <summary>Scale factor for inertial swing torque from parent acceleration (0 disables inertial swing).</summary>
        public float InertialCoupling { get; }
        /// <summary>Maximum angular speed clamp in degrees per second for numerical stability.</summary>
        public float MaxAngularSpeedDegreesPerSecond { get; }

        public PassivePivotConfig(
            float damping = 0.25f,
            float? minAngleDegrees = null,
            float? maxAngleDegrees = null,
            float gravityCoupling = 1f,
            float inertialCoupling = 1f,
            float maxAngularSpeedDegreesPerSecond = 360f)
        {
            if (!float.IsFinite(damping) || damping < 0f || damping > MaxDamping)
                throw new ArgumentOutOfRangeException(nameof(damping), $"Damping must be within [0, {MaxDamping}].");
            if (minAngleDegrees.HasValue && (!float.IsFinite(minAngleDegrees.Value) || Math.Abs(minAngleDegrees.Value) > 3600f))
                throw new ArgumentOutOfRangeException(nameof(minAngleDegrees), "Min angle must be finite and within [-3600, 3600].");
            if (maxAngleDegrees.HasValue && (!float.IsFinite(maxAngleDegrees.Value) || Math.Abs(maxAngleDegrees.Value) > 3600f))
                throw new ArgumentOutOfRangeException(nameof(maxAngleDegrees), "Max angle must be finite and within [-3600, 3600].");
            if (minAngleDegrees.HasValue && maxAngleDegrees.HasValue && maxAngleDegrees.Value < minAngleDegrees.Value)
                throw new ArgumentOutOfRangeException(nameof(maxAngleDegrees), "MaxAngleDegrees cannot be smaller than MinAngleDegrees.");
            if (!float.IsFinite(gravityCoupling) || gravityCoupling < 0f || gravityCoupling > MaxCoupling)
                throw new ArgumentOutOfRangeException(nameof(gravityCoupling), $"GravityCoupling must be within [0, {MaxCoupling}].");
            if (!float.IsFinite(inertialCoupling) || inertialCoupling < 0f || inertialCoupling > MaxCoupling)
                throw new ArgumentOutOfRangeException(nameof(inertialCoupling), $"InertialCoupling must be within [0, {MaxCoupling}].");
            if (!float.IsFinite(maxAngularSpeedDegreesPerSecond) || maxAngularSpeedDegreesPerSecond <= 0f || maxAngularSpeedDegreesPerSecond > MaxAngularSpeedDegPerSec)
                throw new ArgumentOutOfRangeException(nameof(maxAngularSpeedDegreesPerSecond), $"MaxAngularSpeed must be within (0, {MaxAngularSpeedDegPerSec}].");

            Damping = damping;
            MinAngleDegrees = minAngleDegrees;
            MaxAngleDegrees = maxAngleDegrees;
            GravityCoupling = gravityCoupling;
            InertialCoupling = inertialCoupling;
            MaxAngularSpeedDegreesPerSecond = maxAngularSpeedDegreesPerSecond;
        }
    }

    public readonly struct PassivePivotState
    {
        public float AngleDegrees { get; }
        public float AngularVelocityDegreesPerSecond { get; }
        public bool HitLimit { get; }

        public PassivePivotState(float angleDegrees, float angularVelocityDegreesPerSecond, bool hitLimit)
        {
            AngleDegrees = angleDegrees;
            AngularVelocityDegreesPerSecond = angularVelocityDegreesPerSecond;
            HitLimit = hitLimit;
        }
    }

    /// <summary>
    /// Pure deterministic semi-implicit Euler integrator for a 1-DOF passive free-pivot joint with zero motor holding torque.
    /// </summary>
    public static class PassivePivotSolver
    {
        private const float RadToDeg = 180f / MathF.PI;
        private const float DegToRad = MathF.PI / 180f;

        /// <summary>
        /// Advances a passive pivot joint by <paramref name="deltaTime"/> under angular acceleration derived from
        /// parent acceleration, gravity, and optional external torque (divided by effective moment of inertia).
        /// </summary>
        public static PassivePivotState Step(
            float currentAngleDegrees,
            float currentAngularVelocityDegPerSec,
            float angularAccelerationRadPerSecSq,
            float deltaTime,
            PassivePivotConfig config,
            bool wrapFullCircle,
            float nativeMinAngleDegrees,
            float nativeMaxAngleDegrees)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (!float.IsFinite(currentAngleDegrees) || !float.IsFinite(currentAngularVelocityDegPerSec)
                || !float.IsFinite(angularAccelerationRadPerSecSq) || !float.IsFinite(deltaTime) || deltaTime <= 0f)
                return new PassivePivotState(
                    float.IsFinite(currentAngleDegrees) ? currentAngleDegrees : 0f,
                    0f,
                    false);

            float dt = Math.Min(deltaTime, 0.1f);
            float omega = currentAngularVelocityDegPerSec + angularAccelerationRadPerSecSq * RadToDeg * dt;

            // Exponential viscous damping (unconditionally stable for any damping >= 0).
            if (config.Damping > 0f)
                omega *= MathF.Exp(-config.Damping * dt);

            omega = Math.Clamp(omega, -config.MaxAngularSpeedDegreesPerSecond, config.MaxAngularSpeedDegreesPerSecond);
            float nextAngle = currentAngleDegrees + omega * dt;
            bool hitLimit = false;

            bool hasExplicitLimits = config.MinAngleDegrees.HasValue || config.MaxAngleDegrees.HasValue;
            if (wrapFullCircle && !hasExplicitLimits)
            {
                nextAngle = Wrap360(nextAngle);
            }
            else
            {
                float lo = config.MinAngleDegrees ?? nativeMinAngleDegrees;
                float hi = config.MaxAngleDegrees ?? nativeMaxAngleDegrees;
                if (hi < lo) (lo, hi) = (hi, lo);
                if (nextAngle <= lo)
                {
                    nextAngle = lo;
                    if (omega < 0f) omega = 0f;
                    hitLimit = true;
                }
                else if (nextAngle >= hi)
                {
                    nextAngle = hi;
                    if (omega > 0f) omega = 0f;
                    hitLimit = true;
                }
            }

            return new PassivePivotState(nextAngle, omega, hitLimit);
        }

        /// <summary>
        /// Computes angular acceleration (rad/s^2) around <paramref name="worldAxis"/> induced by gravity,
        /// parent linear/angular acceleration, and optional external torque on a child body whose COM lies at
        /// <paramref name="worldLeverArm"/> relative to the pivot.
        /// </summary>
        public static float ComputeAngularAccelerationRadPerSecSq(
            Vector3 worldAxis,
            Vector3 worldLeverArm,
            Vector3 worldGravity,
            Vector3 parentLinearAccel,
            Vector3 parentAngularAccelRadPerSecSq,
            float externalTorqueNm,
            float childMassKg,
            float effectiveInertiaKgM2,
            PassivePivotConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            float axisLen = worldAxis.Length();
            if (!float.IsFinite(axisLen) || axisLen < 1e-5f) return 0f;
            var axis = worldAxis / axisLen;

            float mass = float.IsFinite(childMassKg) && childMassKg > 0.01f ? childMassKg : 1f;
            float inertia = float.IsFinite(effectiveInertiaKgM2) && effectiveInertiaKgM2 > 0.01f
                ? effectiveInertiaKgM2
                : Math.Max(0.25f, mass * (worldLeverArm.LengthSquared() + 0.5f));

            // Specific force felt in the parent frame: gravity - parent linear acceleration.
            var apparentAccel = worldGravity * config.GravityCoupling - parentLinearAccel * config.InertialCoupling;
            var leverTorque = Vector3.Cross(worldLeverArm, apparentAccel * mass);
            float projectedTorque = Vector3.Dot(leverTorque, axis);

            if (float.IsFinite(externalTorqueNm))
                projectedTorque += externalTorqueNm;

            // Relative angular acceleration when the parent itself rotates about the pivot axis:
            // to stay oriented in world space (free pivot), child lags by -dot(parentAlpha, axis).
            float inertialAngularLag = -Vector3.Dot(parentAngularAccelRadPerSecSq, axis) * config.InertialCoupling;
            float alpha = projectedTorque / inertia + inertialAngularLag;
            return float.IsFinite(alpha) ? alpha : 0f;
        }

        public static float Wrap360(float degrees)
        {
            float m = degrees % 360f;
            return m < 0f ? m + 360f : m;
        }

        public static float DegreesToRadians(float degrees) => degrees * DegToRad;
    }

    /// <summary>
    /// Configuration for a two-body articulated hitch constraint coupling two independent ParentEntity grids
    /// with zero rotational resistance around the hitch pivot point.
    /// </summary>
    public sealed class ArticulatedHitchConfig
    {
        public const float MaxAllowedForce = 1_000_000_000f;
        public const float MaxRestLengthMeters = 512f;

        /// <summary>Spring stiffness in N/m pulling the two anchor points together.</summary>
        public float Stiffness { get; }
        /// <summary>Linear velocity damping in N*s/m suppressing bounce/oscillation.</summary>
        public float Damping { get; }
        /// <summary>Maximum force magnitude in Newtons applied equally and oppositely to both grids.</summary>
        public float MaxForce { get; }
        /// <summary>Rest separation between anchors in meters (0 = ball/pin hitch, > 0 = towbar/cable length).</summary>
        public float RestLengthMeters { get; }
        /// <summary>When true, behaves like a slack tow cable (only pulls when stretched past RestLengthMeters).</summary>
        public bool TensionOnly { get; }
        /// <summary>Optional maximum stretch in meters past RestLengthMeters before the hitch auto-breaks.</summary>
        public float? BreakDistanceMeters { get; }

        public ArticulatedHitchConfig(
            float stiffness,
            float damping,
            float maxForce = 5_000_000f,
            float restLengthMeters = 0f,
            bool tensionOnly = false,
            float? breakDistanceMeters = null)
        {
            if (!float.IsFinite(stiffness) || stiffness <= 0f || stiffness > MaxAllowedForce)
                throw new ArgumentOutOfRangeException(nameof(stiffness), "Stiffness must be finite and positive.");
            if (!float.IsFinite(damping) || damping < 0f || damping > MaxAllowedForce)
                throw new ArgumentOutOfRangeException(nameof(damping), "Damping must be finite and non-negative.");
            if (!float.IsFinite(maxForce) || maxForce <= 0f || maxForce > MaxAllowedForce)
                throw new ArgumentOutOfRangeException(nameof(maxForce), $"MaxForce must be within (0, {MaxAllowedForce}].");
            if (!float.IsFinite(restLengthMeters) || restLengthMeters < 0f || restLengthMeters > MaxRestLengthMeters)
                throw new ArgumentOutOfRangeException(nameof(restLengthMeters), $"RestLengthMeters must be within [0, {MaxRestLengthMeters}].");
            if (breakDistanceMeters.HasValue && (!float.IsFinite(breakDistanceMeters.Value) || breakDistanceMeters.Value <= 0f || breakDistanceMeters.Value > 4096f))
                throw new ArgumentOutOfRangeException(nameof(breakDistanceMeters), "BreakDistanceMeters must be finite and within (0, 4096].");

            Stiffness = stiffness;
            Damping = damping;
            MaxForce = maxForce;
            RestLengthMeters = restLengthMeters;
            TensionOnly = tensionOnly;
            BreakDistanceMeters = breakDistanceMeters;
        }
    }

    public readonly struct ArticulatedHitchStepResult
    {
        public Vector3 ForceOnGridA { get; }
        public Vector3 ForceOnGridB { get; }
        public float SeparationMeters { get; }
        public float StretchMeters { get; }
        public bool Broken { get; }

        public ArticulatedHitchStepResult(Vector3 forceOnGridA, Vector3 forceOnGridB,
            float separationMeters, float stretchMeters, bool broken)
        {
            ForceOnGridA = forceOnGridA;
            ForceOnGridB = forceOnGridB;
            SeparationMeters = separationMeters;
            StretchMeters = stretchMeters;
            Broken = broken;
        }
    }

    /// <summary>
    /// Pure Newton-3rd-law spring-damper ball/towbar hitch solver between two independent rigidbody anchor points.
    /// Applies zero rotational resistance around the pivot point so coupled grids articulate freely in pitch, yaw, and roll.
    /// </summary>
    public static class ArticulatedHitchSolver
    {
        public static ArticulatedHitchStepResult Solve(
            double ax, double ay, double az, Vector3 velA,
            double bx, double by, double bz, Vector3 velB,
            ArticulatedHitchConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            double dx = bx - ax;
            double dy = by - ay;
            double dz = bz - az;
            if (!double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(dz)
                || !IsFinite(velA) || !IsFinite(velB))
                return new ArticulatedHitchStepResult(Vector3.Zero, Vector3.Zero, 0f, 0f, broken: true);

            double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            double stretch = dist - config.RestLengthMeters;

            if (config.BreakDistanceMeters.HasValue && Math.Abs(stretch) > config.BreakDistanceMeters.Value)
                return new ArticulatedHitchStepResult(Vector3.Zero, Vector3.Zero, (float)dist, (float)stretch, broken: true);

            Vector3 forceOnA;
            if (config.RestLengthMeters <= 1e-6f)
            {
                // Zero-length ball/pin hitch: full isotropic 3D spring + 3D velocity damping (smooth through dist == 0).
                if (config.TensionOnly && dist <= 1e-6d)
                    return new ArticulatedHitchStepResult(Vector3.Zero, Vector3.Zero, (float)dist, (float)stretch, broken: false);

                var disp = new Vector3((float)dx, (float)dy, (float)dz);
                var relVel = velB - velA;
                forceOnA = disp * config.Stiffness + relVel * config.Damping;
            }
            else
            {
                if (config.TensionOnly && stretch <= 0d)
                    return new ArticulatedHitchStepResult(Vector3.Zero, Vector3.Zero, (float)dist, (float)stretch, broken: false);
                if (dist <= 1e-6d)
                    return new ArticulatedHitchStepResult(Vector3.Zero, Vector3.Zero, 0f, (float)stretch, broken: false);

                var dir = new Vector3((float)(dx / dist), (float)(dy / dist), (float)(dz / dist));
                float relSpeedAlongAxis = Vector3.Dot(velB - velA, dir);
                float scalarForce = (float)(stretch * config.Stiffness) + relSpeedAlongAxis * config.Damping;
                if (config.TensionOnly && scalarForce < 0f) scalarForce = 0f;
                forceOnA = dir * scalarForce;
            }

            float magSq = forceOnA.LengthSquared();
            if (!float.IsFinite(magSq) || magSq <= 1e-12f)
                return new ArticulatedHitchStepResult(Vector3.Zero, Vector3.Zero, (float)dist, (float)stretch, broken: false);

            float maxF = config.MaxForce;
            if (magSq > maxF * maxF)
                forceOnA *= maxF / MathF.Sqrt(magSq);

            return new ArticulatedHitchStepResult(forceOnA, -forceOnA, (float)dist, (float)stretch, broken: false);
        }

        private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }
}
