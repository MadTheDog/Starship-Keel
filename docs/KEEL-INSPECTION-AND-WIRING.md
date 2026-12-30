# Block Inspection & Physical Wiring (Keel 0.2.7)

## Link Tool Telemetry (`blockInspection`)
- `IBlockInspectionProvider` (`PopulateInspection(BlockInspectionReport report)`): implement on any `FunctionalBlockBehavior` to publish live metrics, `[OK]`/`[X]` checks, warnings, and errors directly inside Starship EVO's Link Tool HUD (`UI_BrickGizmoDisplay`).
- `BlockInspectionService.RegisterInspector(ownerId, (coord, command, report) => ...)`: attaches telemetry to *any* native command block (including pipes, valves, filters, routers, and storage units that do not implement `IBrickGizmoDisplayable`).
- `IBlockDeviceFieldProvider`: opt-in key/value interface queried via `BlockInspectionService.TryReadDeviceFields` / `TryWriteDeviceField` for linked displays and programmable controllers.

## Expanded Physical Wiring (`physicalWiring`)
- `FunctionalBlockOptions.AllowMultipleInputs`: when `true`, accepts multiple same-entity `CommandSwitch` / held `CommandEventGate` sources (OR-aggregated) plus `CommandButton` pulses and `CommandManualController` analog sliders (`0..1`).
- `FunctionalBlockOptions.AllowManualActivation`: enables `[E]`/`[F]` direct activation invoking `FunctionalBlockBehavior.OnManualActivate(localX, localY, localZ)`.
- `KeelLogicOutputCommand` implements `ICommandDisplayableStateSource` (exposing `Value` as `StateDataDefaultPercent`) and accepts links to `CommandEventGate`, `CommandGauge`, `CommandIndicator`, and `CommandDisplay`.
