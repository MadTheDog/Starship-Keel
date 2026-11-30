# Keel multi-I/O machine processing and generalized assembly modifiers

Opt-in capability (`[Experimental] EnableMultiIoMachines` or `SEVO_KEEL_EXPERIMENTAL_MULTI_IO_MACHINES=1`) providing:

1. **Multi-I/O machine recipes (`MultiIoMachineRecipe`, `MultiIoMachineRegistration`):**
   - Declare recipes with up to 8 item inputs, 4 fluid inputs, 8 item outputs/byproducts, 4 fluid outputs, duration, power demand (`PowerWatts`), and heat output (`HeatWatts`), scoped to a mod-defined machine class key (`owner:class`) or stock machine key (`stock:crusher`, `stock:furnace`, `stock:assembler`).
2. **Save-safe processing engine (`MachineProcessRunner`, `IMachineProcessPort`):**
   - Connects any participating `FunctionalBlockBehavior` or storage-backed machine to item/fluid inventories, stalled-grid pausing (`MultiIoMachineRegistration.IsGridPoweredAndUnstalled`), output back-pressure, fractional yield carryover, and JSON job snapshots (`SaveSnapshotJson` / `LoadSnapshotJson`).
3. **Generalized assembly modifiers (`MachineAssemblyModifiers`, `MachineAssemblyModifierService`):**
   - Extends `BlockAssemblyBinding` modifiers to any participating stock or mod machine with independent bounded multipliers for **work rate** (`0.25x–4x`), **power consumption** (`0.1x–8x`), **heat generation** (`0x–8x`), and **output yield/recovery** (`0.25x–4x`). Multiple snap-on upgrade assemblies compose multiplicatively and revert automatically if an assembly becomes incomplete or is disposed.
