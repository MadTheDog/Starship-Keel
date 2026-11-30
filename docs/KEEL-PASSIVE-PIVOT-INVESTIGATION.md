# Passive stock rotor and hinge investigation

**Issue #11 remains open.** Stock rotors and hinges move an attached grid by publishing its local pose from a commanded angle. On Steam build **26882366 / 26w48a**, the payload shares the parent rigidbody. Removing motor hold or setting command velocity to zero leaves the payload attached at a commanded angle. The current Keel release, **0.2.3**, exposes forces on independent grids. It has no passive-pivot capability.

## Native evidence

| Path | Observation |
| --- | --- |
| Block and pose | `TabMechanism` creates both stock blocks with `CommandBrick<RotatorSystem>`. `SetJobData` associates an angle state with a child entity. `MechanismJob.Execute` reads that state and calls `RotatorJobData.ApplyRotationLocal` to write local rotation and position to the child transform. |
| Body and mass | `ChildrenEntity.get_Parent` returns the root parent. `VoxelEntity.get_SkyRigidbody` resolves through that parent's rigidbody. `EntityRigidbody.AddWeight` updates per-entity mass information and the body's aggregate properties. `SkyRigidbody.Handle.Register` requires a `ParentEntity` and its world collider. A stock child is a different entity type. |
| Forces and contacts | `AddForceAtSystemPosition` accumulates force and torque on the resolved body. Entity publication copies the ultimate master rigidbody ID to entity data. Native contact resolution applies impulses through the rigidbody IDs of the contact pair. `ChildrenEntitySystem.OnContactRegister` records the time, and obstruction rollback restores the previous command pose. |
| Candidate constraint | `SkyRigidbody.LinkConstrainData` contains master and child body IDs. A scan of managed game IL found no direct access to these fields or the `linkDatas` container. The rigidbody scheduler supplies body and transform arrays to the simulation job. The two ID fields do not establish an active hinge solver. |
| Reconstruction | Stock save/load serializes `RotatorSaveData`, including the child ID, angle, and configured motion settings. Loading repopulates the rotator job. A mod could identify a selected joint again on load, but this does not give the child a physical body or a relative angular velocity. |

## Implementation paths

A managed integrator would need the torque applied to the payload about the pivot axis, the payload's effective inertia, and the corresponding reaction on the towing grid. The existing force accumulator combines contributions to both sides. For example, applying the same force at the same world point on either side can produce the same root-body force and torque, while the correct pivot response depends on which side received the force. A post-step reader cannot recover that information. Feeding contact effects back after the stock solver has applied the entire impulse would also count that impulse twice unless the solver distributes it between the bodies.

A separate-body implementation would have to partition payload mass and collision ownership, route forces and contacts to their originating bodies, constrain the two anchors and two angular axes, and leave rotation around the pivot axis free. It would also have to reconcile the solved angle with native transform publication, obstruction handling, power and command switching, and save/reload. The existing body-registration path accepts a parent entity with a world collider. Replacing the attached child with an independent grid changes native attachment and saved child identity. A demonstrated child-body registration and contact-routing path, or a game-provided articulation API, is the missing prerequisite.

An articulated hauler and a freely swinging crane would use the same joint-level contract. A disposable acceptance fixture should distinguish a push on the payload from a push on the parent, verify the parent's reaction, exercise damping and travel limits, restore active mode at the solved pose, and reload with an offset load. These experiments require an actual physics adapter.

## Reproduce the inspection

Run from the Keel checkout with private references populated. The script reads metadata and IL and exits with an error if a recorded relationship changes and needs review.

```powershell
./tools/Inspect-PassivePivotContracts.ps1 -GameAssembly ./.refs/game/Assembly-CSharp.dll
```

The inspection matched the Keel project reference (MVID `739313c2-a424-46bc-be5e-7221b99ad1fb`) and the isolated 26w48a assembly (MVID `ee8d7839-6610-42cc-bf38-6d789afe46b8`). The MVIDs identify the inspected files. The script checks relationships in each assembly. This investigation provides static evidence only.
