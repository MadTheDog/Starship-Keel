# Keel passive free-pivot joints and articulated hitches

Starship EVO's stock Rotors (`TabMechanism.ROTATOR`) and Hinges (`TabMechanism.HINGE`) are kinematic `RotatorSystem` subgrids (`ChildrenEntity`) attached to a parent `ParentEntity` rigidbody—they have no native Unity `HingeJoint` or motor torque. Keel therefore provides two complementary opt-in capabilities so mods can choose the exact articulation model their build needs:

## 1. Passive / Free-Pivot Joint Mode (`passivePivots`)

Enable via `[Experimental] EnablePassivePivots = true` or `SEVO_KEEL_EXPERIMENTAL_PASSIVE_PIVOTS=1` in a managed disposable solo profile.

- **Service:** `PassivePivotService` (`Sevo.Framework.Runtime`) + `PassivePivotConfig` / `PassivePivotSolver` (`Sevo.Framework.Sdk`).
- **How it works:**
  - Call `PassivePivotService.TryEnablePassiveMode(placement, config, out var handle)` on a live Rotor or Hinge.
  - Suppresses motorized `ChildrenEntitySystem.StartMoving` drive while preserving native subgrid attachment, power/wiring, config window (`Activate`), and save/load angle persistence (`RotatorSaveData.currentAngle`).
  - Each frame before physics simulation, integrates angular velocity and joint angle under parent linear/angular acceleration (`InertialCoupling`), gravity pendulum torque (`GravityCoupling`), and optional mod-supplied external contact/guideway torques (`handle.ApplyExternalTorque(torqueNm)` or `PassivePivotService.TryApplyExternalTorque(placement, torqueNm)`), with exponential viscous `Damping` and optional `MinAngleDegrees` / `MaxAngleDegrees` limits.
  - Dispose the handle (`handle.Dispose()`) to cleanly restore normal motorized behavior.
- **Best for:** Passive swinging crane hooks, single-grid articulated linkages, compliant suspension arms, and subgrids that must keep native wiring/power sharing.

## 2. Two-Body Articulated Hitch Constraints (`articulatedHitches`)

Enable via `[Experimental] EnableArticulatedHitches = true` or `SEVO_KEEL_EXPERIMENTAL_ARTICULATED_HITCHES=1` alongside `gridPhysics` and `gridPointMotion`.

- **Service:** `ArticulatedHitchService` (`Sevo.Framework.Runtime`) + `ArticulatedHitchConfig` / `ArticulatedHitchSolver` (`Sevo.Framework.Sdk`).
- **How it works:**
  - Call `ArticulatedHitchService.TryCreateHitch(gridA, localAnchorA, gridB, localAnchorB, config, out var handle, onBroken)` on two independent dynamic `ParentEntity` grids.
  - Runs automatically inside `GridPhysicsStep` with its own force budget, reading high-precision system positions (`Vector3l`) and point velocities via `GridForceService.TryReadPointMotion`, and applying equal-and-opposite spring/damper constraint forces (`+F` on Grid A, `-F` on Grid B) via `GridForceService.TryApplyAtGridPoint`.
  - Applies **zero rotational holding torque** around the hitch pivot point so coupled train cars, towed trailers, or bogies articulate naturally in pitch, yaw, and roll with full native collisions on each body.
  - Supports zero-length ball/pin hitches (`RestLengthMeters = 0`), fixed-length rigid towbars (`RestLengthMeters > 0, TensionOnly = false`), slack tow cables (`TensionOnly = true`), and optional `BreakDistanceMeters` auto-release callbacks.
- **Best for:** Multi-car articulated trains, towed planetary trailers, and multi-body cranes/haulers requiring true independent two-body physics and terrain collision.
