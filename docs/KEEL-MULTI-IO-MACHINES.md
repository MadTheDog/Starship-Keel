# Multi-input and multi-output machines

Enable `EnableMultiIoMachines` and `EnableBlockAssemblies` in a managed solo profile. Declare recipes during your dependent plugin's Awake. Registration closes after native resources are ready.

A `MultiIoMachineRecipe` specifies a durable recipe key and machine class, up to eight item inputs and outputs and four fluid inputs and outputs, duration, power demand, and heat generation. An unattended grid can run a machine from stored power. The processor reserves every input before work starts, pauses when the grid is stalled or lacks stored energy, and waits for space for the complete output batch. Per-item fractional yield carries into subsequent cycles.

## Stock machines

Use class `stock:assembler`, `stock:crusher`, or `stock:furnace`. Once the stock adapter verifies the command and save contracts, it runs declared recipes in active idle machines. Crushers require their drill bit and automatic inventory processing. The furnace adapter uses the Arc Furnace. Native jobs retain priority. The adapter uses the command's inventory by default and honors its pull and push controls. See the game's BepInEx log for admission of the three stock adapters. An incompatible stock adapter leaves the explicitly bound machine API available.

Item keys resolve published Keel items, stock crafting-part or crystal prefab IDs written as `stock:<id>`, stock ores (`stock:ore:<iron|copper|coal|gold|silver|cobalt>`), or stock ingots (`stock:ingot:<iron|copper|gold|silver|cobalt|silicon>`). Fluid keys resolve a registered Keel fluid or an exact stock fuel enum name such as `stock:water`. A mod can assign dedicated cargo and fluid tanks to a stock machine with `TryBindStockPort`. Supply a controller, two selected storage placements, and a mapping from fluid key to compatible, already configured tank. Select live placements on the same grid. Rebind these external ports after loading. Native conveyor and pipe jobs perform transfers using ordinary topology, filters, and transfer modes.

The stock adapter stores the paid job and fractional yield with the command's native save data. Blueprint exports omit paid jobs. The original MessagePack prefix stays intact. Keel checks the native single-value reader before adding its tagged job data. Removing the adapter discards the ability to finish a paid job once that world is saved again.

## Mod-owned machines

A functional block can bind its processing state to its native save with `MultiIoMachineRegistration.BindFunctionalMachine(context, "owner:class")`. Hold the returned runner for that placement and call `TickPlacement` once per simulation tick from a game-thread callback when native containers are unlocked. Pass elapsed simulation seconds. A `NativeMachinePort` provides native item and fluid processing. Call `RefreshRoutes(recipes, pullInputs, pushOutputs)` to update conveyor requests and dispose of the port at despawn. For mod-owned storage, implement `IMachineProcessPort` with all-or-nothing input and output batches. The placement helper verifies grid power independently of the port and applies the interval actually worked to native power and heat accounting. Use one runner per controller.

`MachineAssemblyModifierService.TryAttach` accepts a live complete assembly and independent work-rate (0.25–4), power (0.1–8), heat (0–8), and yield (0.25–4) multipliers. Dispose of the returned handle on removal. Complete attachments compose multiplicatively, with bounds on the final result.

`CreateRunner` remains available to a mod that owns its complete persistence lifecycle. Save and load its JSON snapshot alongside the inventory funding its active job. Active snapshots record a fingerprint of inputs, outputs, class, duration, power and heat. An unknown or changed paid recipe rejects restoration and preserves the saved bytes for recovery.
